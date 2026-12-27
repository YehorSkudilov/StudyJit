using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;

namespace StudyJit.Api.Files;

/// <summary>
/// Downloads a YouTube video with yt-dlp (installed in the Docker image, with ffmpeg to merge video and audio), reporting
/// progress as it goes. YouTube only: yt-dlp fetches any address it's given, and from here that includes the server's own
/// network.
/// </summary>
public partial class YouTubeDownloader(FileStorage storage, ILogger<YouTubeDownloader> log)
{
    static readonly string[] Hosts = ["youtube.com", "youtu.be", "youtube-nocookie.com"];
    /// <summary>Longest video, in seconds, and longest a download may take.</summary>
    const int MaxDuration = 6 * 3600;
    static readonly TimeSpan MaxTime = TimeSpan.FromMinutes(45);

    /// <summary>Downloads at once over everyone, and who has one running.</summary>
    readonly SemaphoreSlim _slots = new(4, 4);
    readonly ConcurrentDictionary<string, bool> _busy = new();

    /// <summary>The link as it's given to yt-dlp, or null when it isn't one to YouTube. One without https:// is fine.</summary>
    internal static Uri? YouTubeLink(string url)
    {
        if (!url.Contains("://", StringComparison.Ordinal))
            url = "https://" + url;
        if (url.Length > 2000 || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            return null;
        var host = uri.IdnHost.TrimEnd('.').ToLowerInvariant();
        return Hosts.Any(h => host == h || host.EndsWith("." + h, StringComparison.Ordinal))
            ? new Uri($"https://{host}{uri.PathAndQuery}")
            : null;
    }

    /// <summary>
    /// Progress is 0–100 over the whole job: the video stream is the first half, audio up to 90, merging the rest.
    /// Returns the downloaded file's path (in <paramref name="folder"/>), or throws an <see cref="InvalidOperationException"/> with a message safe to show.
    /// </summary>
    public async Task<string> DownloadAsync(string userId, string url, string folder, Func<double, Task> progress, CancellationToken ct)
    {
        if (YouTubeLink(url) is not { } uri)
            throw new InvalidOperationException("That isn't a YouTube link.");
        if (!_busy.TryAdd(userId, true))
            throw new InvalidOperationException("Another video is still downloading. Wait for it to finish first.");
        try
        {
            if (!await _slots.WaitAsync(TimeSpan.FromSeconds(30), ct))
                throw new InvalidOperationException("The server is busy with other downloads. Please try again in a few minutes.");
            try
            {
                using var time = CancellationTokenSource.CreateLinkedTokenSource(ct);
                time.CancelAfter(MaxTime);
                try
                {
                    return await RunAsync(uri, folder, progress, time.Token);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    throw new InvalidOperationException("That download took too long. Try a shorter video.");
                }
            }
            finally
            {
                _slots.Release();
            }
        }
        finally
        {
            _busy.TryRemove(userId, out _);
        }
    }

    async Task<string> RunAsync(Uri uri, string folder, Func<double, Task> progress, CancellationToken ct)
    {
        var start = new ProcessStartInfo("yt-dlp")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var arg in new[]
        {
            uri.AbsoluteUri,
            // Nothing from a settings file, and no other site, wherever the link leads.
            "--ignore-config",
            "--use-extractors", "youtube.*",
            "--max-filesize", storage.MaxFileBytes.ToString(CultureInfo.InvariantCulture),
            "--match-filters", $"!is_live & duration<={MaxDuration}",
            "--socket-timeout", "30",
            "--output", Path.Combine(folder, "%(title).150B.%(ext)s"),
            "--format", "bestvideo+bestaudio/best",
            "--merge-output-format", "mp4",
            "--remux-video", "mp4",
            "--postprocessor-args", "ffmpeg:-c:v copy -c:a aac -b:a 192k",
            "--restrict-filenames",
            "--no-playlist",
            "--no-warnings",
            "--newline",
            // The final path, after merging and moving, on its own line (--print implies --quiet, so ask for progress).
            "--print", "after_move:filepath",
            "--progress",
        })
            start.ArgumentList.Add(arg);

        Process process;
        try
        {
            process = Process.Start(start) ?? throw new InvalidOperationException("Couldn't start the downloader.");
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            log.LogError(e, "yt-dlp isn't installed.");
            throw new InvalidOperationException("Downloading isn't available on this server.");
        }

        void Stop()
        {
            try
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                // It just ended.
            }
        }

        using (process)
        using (ct.Register(Stop))
        try
        {
            string? finalPath = null;
            var errors = new List<string>();
            var phase = 0; // 0 video, 1 audio, 2 merging
            var firstDone = false;
            var gate = new SemaphoreSlim(1, 1);

            // Both streams carry lines worth reading, one at a time.
            async Task Handle(string line)
            {
                await gate.WaitAsync(ct);
                try
                {
                    var trimmed = line.Trim();
                    if (trimmed.StartsWith(folder, StringComparison.Ordinal) && File.Exists(trimmed))
                        finalPath = trimmed;
                    else if (line.StartsWith("ERROR", StringComparison.Ordinal))
                        errors.Add(line);
                    else if (line.Contains("[download] Destination:") && firstDone)
                        phase = Math.Max(phase, 1);
                    else if (line.Contains("[Merger]") || line.Contains("[VideoRemuxer]"))
                    {
                        phase = 2;
                        await progress(95);
                    }
                    else if (PercentPattern().Match(line) is { Success: true } m
                             && double.TryParse(m.Groups[1].Value, CultureInfo.InvariantCulture, out var percent))
                    {
                        if (percent >= 100)
                            firstDone = true;
                        var overall = phase switch { 0 => percent * 0.5, 1 => 50 + percent * 0.4, _ => 90 + percent * 0.1 };
                        await progress(Math.Min(overall, 99.5));
                    }
                }
                finally
                {
                    gate.Release();
                }
            }

            async Task Pump(StreamReader reader)
            {
                while (await reader.ReadLineAsync(ct) is { } line)
                    await Handle(line);
            }

            await Task.WhenAll(Pump(process.StandardOutput), Pump(process.StandardError));
            await process.WaitForExitAsync(ct);

            if (process.ExitCode != 0 || finalPath == null)
            {
                log.LogWarning("yt-dlp failed ({Code}) for {Url}: {Errors}", process.ExitCode, uri, string.Join(" | ", errors));
                throw new InvalidOperationException("Download failed. Check the link and try again.");
            }
            return finalPath;
        }
        finally
        {
            // The browser went away: it doesn't carry on for nobody.
            Stop();
        }
    }

    [GeneratedRegex(@"\[download\]\s+([\d.]+)%")]
    private static partial Regex PercentPattern();
}
