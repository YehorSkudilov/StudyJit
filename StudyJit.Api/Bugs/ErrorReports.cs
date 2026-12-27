using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using StudyJit.Api.Data;

namespace StudyJit.Api.Bugs;

/// <summary>
/// Turns errors into internal bug reports (the web admin's Bugs), from the server (requests that failed, errors it
/// logged), the web admin's pages and the app (crashes and errors it caught): each kept as an occurrence
/// (<see cref="ServerError"/>) and filed under the one report for its error (<see cref="ErrorReport"/>), found by its
/// fingerprint: where it happened, its type and the top of its stack (the app's own frames, without line numbers or
/// compiler-made names), so the same error never makes a second report however its message varies. A report that was
/// done (or ignored) and happens again is opened again, marked as come back. As in Gym Book.
/// </summary>
public partial class ErrorReports(TimeProvider time, ILogger<ErrorReports> log)
{
    /// <summary>How long occurrences are kept (their reports stay).</summary>
    public const int KeepDays = 30;
    const int MaxDetail = 32_000;
    const int Frames = 4;
    /// <summary>Longest line of a stack that's read; the pattern for compiler-made names takes the square of it.</summary>
    const int MaxFrame = 1000;
    const string OwnPrefix = "StudyJit";

    /// <summary>One error: kept as an occurrence and counted in its report (made if it's the first). Saves.</summary>
    /// <param name="person">Who it happened to, to count people: an admin account's id, or "device:" and the app's install id.</param>
    public async Task RecordAsync(ApiDbContext db, string source, string type, string message, string detail, string? userId,
        string? appVersion = null, string? device = null, string method = "", string path = "", string traceId = "",
        DateTimeOffset? at = null, string? person = null)
    {
        var nowUtc = time.GetUtcNow();
        var now = at is { } a && a <= nowUtc && a > nowUtc.AddDays(-KeepDays) ? a : nowUtc;
        // Clipped before anything looks for patterns in them.
        (message, detail) = (Clip(message, 4096), Clip(detail, MaxDetail));
        var fingerprint = Fingerprint(source, type, detail, message);
        person ??= userId;
        for (var attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                var report = await db.ErrorReports.FirstOrDefaultAsync(r => r.Fingerprint == fingerprint);
                if (report == null)
                {
                    report = new ErrorReport
                    {
                        Fingerprint = fingerprint, Source = Clip(source, 32), Type = Clip(type, 256), Where = Clip(Where(detail), 512), FirstSeen = now,
                        Status = BugStatus.Open,
                    };
                    db.ErrorReports.Add(report);
                }
                else if (report.Status is BugStatus.Done && ComesBack(source, appVersion, report.LatestVersion))
                {
                    // Fixed, and here again: open again, marked as come back. (From an app no newer than the one it was last
                    // seen on, the fix isn't in it yet: that doesn't reopen it.)
                    report.Status = BugStatus.Open;
                    report.Regressed = true;
                    report.StatusChangedAt = nowUtc;
                }
                report.Message = Clip(message, 2048);
                report.Detail = Clip(detail, MaxDetail);
                if (now > report.LastSeen)
                    report.LastSeen = now;
                report.Count++;
                if (person is { Length: > 0 } p && !report.UserIds.Contains(p) && report.UserIds.Count < ErrorReport.MaxUsers)
                    report.UserIds = [.. report.UserIds, Clip(p, 128)];
                if (appVersion is { Length: > 0 })
                    report.LatestVersion = Clip(appVersion, 64);
                db.ServerErrors.Add(new ServerError
                {
                    At = now,
                    Method = Clip(method, 16),
                    Path = Clip(path, 512),
                    UserId = userId,
                    Type = Clip(type, 256),
                    Message = Clip(message, 2048),
                    Detail = Clip(detail, MaxDetail),
                    TraceId = Clip(traceId, 128),
                    Source = Clip(source, 32),
                    ReportId = report.Id,
                    AppVersion = appVersion is { Length: > 0 } ? Clip(appVersion, 64) : null,
                    Device = device is { Length: > 0 } ? Clip(device, 256) : null,
                });
                await db.SaveChangesAsync(CancellationToken.None);
                // Older occurrences go (their reports stay, with their counts).
                await db.ServerErrors.Where(e => e.At < nowUtc.AddDays(-KeepDays)).ExecuteDeleteAsync(CancellationToken.None);
                // So do the app's and the admin web's reports of something that happened once, months ago, and nobody touched:
                // anyone can send those.
                await db.ErrorReports.Where(r => r.Source != BugSources.Server && r.Count == 1 && r.Status == BugStatus.Open && r.LastSeen < nowUtc.AddDays(-KeepDays * 3))
                    .ExecuteDeleteAsync(CancellationToken.None);
                return;
            }
            catch (DbUpdateException) when (attempt == 0)
            {
                // The same new error twice at once: the other one made the report; count this one in it.
                db.ChangeTracker.Clear();
            }
        }
        log.LogWarning("Couldn't file a {Type} error under a bug report", type);
    }

    /// <summary>A done report happening again counts as come back: on the server, or from a newer app than it was last seen on.</summary>
    static bool ComesBack(string source, string? appVersion, string? lastVersion) =>
        source is BugSources.Server or BugSources.Admin || appVersion == null || lastVersion == null
        || !Version.TryParse(appVersion, out var now) || !Version.TryParse(lastVersion, out var last) || now > last;

    /// <summary>The first of the app's own frames ("StudyJit.ViewModels.SetViewModel.Load"), else the first frame a release build doesn't shorten.</summary>
    public static string Where(string detail)
    {
        var frames = FramesOf(detail);
        return frames.FirstOrDefault(f => f.StartsWith(OwnPrefix, StringComparison.Ordinal)) ?? frames.FirstOrDefault(f => !Minified(f))
            ?? frames.FirstOrDefault() ?? "";
    }

    /// <summary>
    /// The error's identity, as a hash: where it happened, its type and its top frames, the app's own. Without any of the
    /// app's own (a crash inside Android's code, or a web admin error with no stack), the frames a release build doesn't
    /// rename and the message with its ids and numbers taken out, so the same crash keeps one report from build to build.
    /// </summary>
    public static string Fingerprint(string source, string type, string detail, string message)
    {
        var frames = FramesOf(detail);
        var own = frames.Where(f => f.StartsWith(OwnPrefix, StringComparison.Ordinal)).Take(Frames).ToList();
        var key = own.Count > 0
            ? $"{source}|{type}|{string.Join("|", own)}"
            : $"{source}|{type}|{string.Join("|", frames.Where(f => !Minified(f)).Take(Frames))}|{Variable().Replace(message, "#")}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))).ToLowerInvariant();
    }

    // A frame a release build renamed: its class or method shortened to a letter or two ("u.f", "FragmentManager.f0").
    static bool Minified(string frame)
    {
        var parts = frame.Split('.');
        return parts.Length >= 2 && parts[^2..].SelectMany(p => p.Split('$')).Any(p => ShortName().IsMatch(p));
    }

    [GeneratedRegex(@"^[A-Za-z]{1,2}[0-9]*$")]
    private static partial Regex ShortName();

    // What changes between two occurrences of the same error: ids, hashes, addresses and numbers.
    [GeneratedRegex(@"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}|0x[0-9a-fA-F]+|\{[0-9a-fA-F]+\}|\d+")]
    private static partial Regex Variable();

    /// <summary>The stack's frames, each as just the method: no file, line or compiler-made numbers (.NET's "at X.Y()", and Chrome's "at f (url)").</summary>
    static List<string> FramesOf(string detail) =>
        [.. detail.Split('\n')
            .Select(l => l.Trim())
            .Where(l => l.StartsWith("at ", StringComparison.Ordinal))
            .Select(l => l.Length > MaxFrame ? l[3..MaxFrame] : l[3..])
            .Select(l => l.Split(" in ", 2)[0])
            .Select(l => CompilerNumbers().Replace(l, ""))
            .Select(l => l.Split('(', 2)[0].Trim())
            .Where(l => l.Length > 0)];

    // "<>c__DisplayClass12_0", "<Save>b__5", "<Save>d__17": numbers the compiler picks, which change between builds.
    [GeneratedRegex(@"(?<=__\w*?)\d+(_\d+)?|`\d+|\+<>c__DisplayClass\d+_\d+")]
    private static partial Regex CompilerNumbers();

    static string Clip(string value, int length) => value.Length <= length ? value : value[..length];
}
