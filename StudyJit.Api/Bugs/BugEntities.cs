using System.Text.Json.Serialization;

namespace StudyJit.Api.Bugs;

/// <summary>Where a bug report is: open, being worked on, fixed, or left alone. Sent by name ("Open"), as the web admin reads it.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<BugStatus>))]
public enum BugStatus { Open, InProgress, Done, Ignored }

/// <summary>
/// One time an error happened (server_errors): a request that failed on the server, an error the server logged, a crash
/// or error in the app, or an error in the web admin's pages. Each is filed under its <see cref="ErrorReport"/>. Kept
/// <see cref="ErrorReports.KeepDays"/> days.
/// </summary>
public class ServerError
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public DateTimeOffset At { get; set; }
    /// <summary>The request's method ("GET"), or "CRASH" / "APP" for one from the app, "LOG" for an error the server logged.</summary>
    public string Method { get; set; } = "";
    /// <summary>The request's path, or where in the app it was caught.</summary>
    public string Path { get; set; } = "";
    /// <summary>The web admin account signed in, if any. Not a foreign key: the occurrence stays after the account goes.</summary>
    public string? UserId { get; set; }
    /// <summary>The innermost exception's type and message.</summary>
    public string Type { get; set; } = "";
    public string Message { get; set; } = "";
    /// <summary>The whole exception with its stack and inner exceptions.</summary>
    public string Detail { get; set; } = "";
    public string TraceId { get; set; } = "";
    /// <summary>Where it happened: "server", "admin", or the app's platform ("android", "ios", "windows", "maccatalyst").</summary>
    public string Source { get; set; } = "server";
    public Guid? ReportId { get; set; }
    /// <summary>The app's version, and the device and system, for one from the app.</summary>
    public string? AppVersion { get; set; }
    public string? Device { get; set; }
}

/// <summary>
/// An internal bug report (error_reports), made by itself from errors: one per distinct error (its
/// <see cref="Fingerprint"/>: where it happened, its type and the top of its stack), however often it happens. Its
/// occurrences are <see cref="ServerError"/>s. Fixed ones are marked done; one that happens again after that is opened
/// again, marked as come back.
/// </summary>
public class ErrorReport
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Fingerprint { get; set; } = "";
    public string Source { get; set; } = "server";
    public string Type { get; set; } = "";
    /// <summary>The latest occurrence's message and whole exception.</summary>
    public string Message { get; set; } = "";
    public string Detail { get; set; } = "";
    /// <summary>The first of the app's own stack frames: where to look.</summary>
    public string Where { get; set; } = "";
    public DateTimeOffset FirstSeen { get; set; }
    public DateTimeOffset LastSeen { get; set; }
    public int Count { get; set; }
    /// <summary>
    /// Who it happened to (up to <see cref="MaxUsers"/>), to count them: an admin account's id, or "device:" and the app's
    /// install id (the app has no accounts; a random id, nothing that names anyone).
    /// </summary>
    public List<string> UserIds { get; set; } = [];
    public const int MaxUsers = 200;
    public string? LatestVersion { get; set; }
    public BugStatus Status { get; set; }
    public DateTimeOffset? StatusChangedAt { get; set; }
    /// <summary>It was done (or ignored) and happened again.</summary>
    public bool Regressed { get; set; }
    public string? Note { get; set; }
}

/// <summary>Where bug reports come from: the server, the web admin, and the app (its platform).</summary>
public static class BugSources
{
    public const string Server = "server", Admin = "admin";
}

/// <summary>A bug report in the web admin's list. Issue and IssueUrl: Gym Book files them on GitHub; here always empty.</summary>
public record BugRow(Guid Id, string Source, string Type, string Message, string Where, DateTimeOffset FirstSeen, DateTimeOffset LastSeen,
    int Count, int Users, string? LatestVersion, BugStatus Status, bool Regressed, string? Note, int? Issue = null, string? IssueUrl = null);

/// <summary>One time a bug happened: when, to whom (an admin account), on what.</summary>
public record BugOccurrence(Guid Id, DateTimeOffset At, string? UserEmail, string? AppVersion, string? Device, string Method, string Path,
    string Message, string Detail);

/// <summary>A bug report opened: its row, the latest whole exception, its latest occurrences, and the whole thing as text (Copy).</summary>
public record BugDetail(BugRow Bug, string Detail, List<BugOccurrence> Occurrences, string Ticket);

public record BugStatusRequest(BugStatus Status, string? Note);
