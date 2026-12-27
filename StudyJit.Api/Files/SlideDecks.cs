using System.Collections.Concurrent;
using System.Text;
using System.Text.RegularExpressions;

namespace StudyJit.Api.Files;

/// <summary>
/// Tells which of a set's files are lecture slides, so the set can offer them to page through. PowerPoint, Keynote and
/// Impress files are slides by their type. A PDF is slides when it was exported from a presentation app, or when most
/// of its pages are landscape (slides are 4:3 or 16:9; notes, papers and textbooks are portrait). Cheap and best
/// effort: only the start and end of a PDF are read, and each answer is kept for as long as the file is unchanged.
/// </summary>
public static partial class SlideDecks
{
    /// <summary>Presentation files the browser can't render; they're offered as downloads.</summary>
    static readonly string[] PresentationExtensions = [".pptx", ".ppt", ".pptm", ".ppsx", ".pps", ".odp", ".key"];

    /// <summary>How much of a PDF's start and end is read; page sizes and the writer's name sit there.</summary>
    const int HeadBytes = 4 * 1024 * 1024;
    const int TailBytes = 1024 * 1024;
    /// <summary>Most compressed object streams opened looking for page sizes.</summary>
    const int MaxObjectStreams = 40;
    /// <summary>Width over height from which a page counts as landscape (A4 landscape is 1.41, 4:3 slides 1.33).</summary>
    const double LandscapeRatio = 1.2;

    /// <summary>
    /// Files come from anyone, and one made for it can keep a pattern busy for hours: one that takes this long (ms), or a
    /// file that takes <see cref="MaxWork"/> in all, isn't slides.
    /// </summary>
    const int MatchTimeout = 1000;
    static readonly TimeSpan MaxWork = TimeSpan.FromSeconds(3);

    static readonly ConcurrentDictionary<(string Path, long Size, DateTime Modified), bool> Known = new();

    /// <summary>"pdf" for slides the viewer can show, "presentation" for slides to download, null for anything else.</summary>
    public static async Task<string?> FormatAsync(string path, string name, CancellationToken ct)
    {
        var ext = Path.GetExtension(name).ToLowerInvariant();
        if (PresentationExtensions.Contains(ext))
            return "presentation";
        if (ext != ".pdf")
            return null;
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists)
                return null;
            var key = (path, info.Length, info.LastWriteTimeUtc);
            if (!Known.TryGetValue(key, out var slides))
            {
                try
                {
                    slides = await PdfIsSlidesAsync(path, info.Length, ct);
                }
                catch (TimeoutException)
                {
                    slides = false;
                }
                Known[key] = slides;
            }
            return slides ? "pdf" : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    static async Task<bool> PdfIsSlidesAsync(string path, long length, CancellationToken ct)
    {
        byte[] bytes;
        await using (var file = File.OpenRead(path))
        {
            if (length <= HeadBytes + TailBytes)
            {
                bytes = new byte[length];
                await file.ReadExactlyAsync(bytes, ct);
            }
            else
            {
                bytes = new byte[HeadBytes + TailBytes];
                await file.ReadExactlyAsync(bytes.AsMemory(0, HeadBytes), ct);
                file.Seek(-TailBytes, SeekOrigin.End);
                await file.ReadExactlyAsync(bytes.AsMemory(HeadBytes, TailBytes), ct);
            }
        }
        var raw = Encoding.Latin1.GetString(bytes);
        var work = System.Diagnostics.Stopwatch.StartNew();

        // Page sizes are in the page objects, which newer PDFs pack into compressed object streams.
        var texts = new List<string> { raw };
        foreach (Match stream in ObjectStream().Matches(raw).Take(MaxObjectStreams))
        {
            var start = stream.Index + stream.Length;
            OutOfTime(work);
            var end = raw.IndexOf("endstream", start, StringComparison.Ordinal);
            if (end < 0)
                continue;
            if (FilePeek.Inflate(bytes[start..end]) is { } inflated)
                texts.Add(inflated);
        }

        if (texts.Any(text => MadeByPresentationApp(text, work)))
            return true;

        int landscape = 0, portrait = 0;
        foreach (var text in texts)
            foreach (Match box in MediaBox().Matches(text))
            {
                OutOfTime(work);
                if (!TryNumber(box.Groups[1].Value, out var x0) || !TryNumber(box.Groups[2].Value, out var y0)
                    || !TryNumber(box.Groups[3].Value, out var x1) || !TryNumber(box.Groups[4].Value, out var y1))
                    continue;
                double width = Math.Abs(x1 - x0), height = Math.Abs(y1 - y0);
                if (width <= 0 || height <= 0)
                    continue;
                if (width / height >= LandscapeRatio)
                    landscape++;
                else
                    portrait++;
            }
        return landscape > 0 && landscape >= portrait;
    }

    /// <summary>Whether the PDF's Creator or Producer (or its XMP CreatorTool) is a presentation app.</summary>
    static bool MadeByPresentationApp(string raw, System.Diagnostics.Stopwatch work)
    {
        foreach (Match field in InfoField().Matches(raw))
        {
            OutOfTime(work);
            var value = field.Groups[1].Success ? field.Groups[1].Value : HexText(field.Groups[2].Value);
            if (PresentationApp().IsMatch(value))
                return true;
        }
        return CreatorTool().Matches(raw).Any(m => PresentationApp().IsMatch(m.Groups[1].Value));
    }

    static void OutOfTime(System.Diagnostics.Stopwatch work)
    {
        if (work.Elapsed > MaxWork)
            throw new TimeoutException();
    }

    static string HexText(string hex)
    {
        var digits = new string(hex.Where(Uri.IsHexDigit).ToArray());
        if (digits.Length % 2 == 1)
            digits += "0";
        var data = Convert.FromHexString(digits);
        return data.Length >= 2 && data[0] == 0xFE && data[1] == 0xFF
            ? Encoding.BigEndianUnicode.GetString(data, 2, data.Length - 2)
            : Encoding.Latin1.GetString(data);
    }

    static bool TryNumber(string text, out double value) =>
        double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out value);

    [GeneratedRegex(@"/(?:Creator|Producer)\s*(?:\(((?:[^()\\]|\\.){0,2000})\)|<([0-9A-Fa-f\s]{1,4000})>)", RegexOptions.None, MatchTimeout)]
    private static partial Regex InfoField();

    [GeneratedRegex(@"<xmp:CreatorTool>([^<]{0,2000})</xmp:CreatorTool>", RegexOptions.None, MatchTimeout)]
    private static partial Regex CreatorTool();

    [GeneratedRegex(@"PowerPoint|Keynote|Impress|Google Slides|Beamer|Prezi|Canva", RegexOptions.IgnoreCase, MatchTimeout)]
    private static partial Regex PresentationApp();

    [GeneratedRegex(@"/MediaBox\s{0,20}\[\s{0,20}(-?[\d.]{1,30})\s{1,20}(-?[\d.]{1,30})\s{1,20}(-?[\d.]{1,30})\s{1,20}(-?[\d.]{1,30})\s{0,20}\]", RegexOptions.None, MatchTimeout)]
    private static partial Regex MediaBox();

    [GeneratedRegex(@"<<(?=[^>]{0,1000}/Type\s{0,20}/ObjStm)(?=[^>]{0,1000}/FlateDecode)[^>]{0,1000}>>\s{0,20}stream\r?\n", RegexOptions.None, MatchTimeout)]
    private static partial Regex ObjectStream();
}
