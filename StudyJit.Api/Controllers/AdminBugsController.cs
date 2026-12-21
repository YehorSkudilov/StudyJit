using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using StudyJit.Api.Bugs;
using StudyJit.Api.Data;

namespace StudyJit.Api.Controllers;

/// <summary>
/// The web admin's Bugs (the kit's shared screen): the internal bug reports errors make by themselves (see
/// <see cref="ErrorReports"/>), one per distinct error, from the server, the web admin and the app. Filtered by status
/// (open and being worked on by default, so done ones are hidden), where they happened and words in them; opened, with the
/// latest whole exception and occurrences. As in Gym Book.
/// </summary>
[ApiController]
[Route("api/admin/bugs")]
[Authorize(Policy = "admin:bugs.view")]
public class AdminBugsController(ApiDbContext db, TimeProvider time, ILogger<AdminBugsController> log) : ControllerBase
{
    /// <summary>
    /// <paramref name="status"/>: "open" (open and in progress; the default), "done", "ignored", "regressed" or "all";
    /// <paramref name="source"/>: "server", "admin", "app" (any of the app's platforms) or a platform; <paramref name="sort"/>:
    /// "last" (the default), "count", "users" or "first".
    /// </summary>
    [HttpGet]
    public async Task<List<BugRow>> List([FromQuery] string? status, [FromQuery] string? source, [FromQuery] string? q, [FromQuery] string? sort,
        CancellationToken ct)
    {
        var bugs = db.ErrorReports.AsNoTracking();
        bugs = (status ?? "open") switch
        {
            "done" => bugs.Where(b => b.Status == BugStatus.Done),
            "ignored" => bugs.Where(b => b.Status == BugStatus.Ignored),
            "regressed" => bugs.Where(b => b.Regressed && b.Status != BugStatus.Done && b.Status != BugStatus.Ignored),
            "all" => bugs,
            _ => bugs.Where(b => b.Status == BugStatus.Open || b.Status == BugStatus.InProgress),
        };
        if (source is { Length: > 0 } s)
            bugs = s == "app" ? bugs.Where(b => b.Source != BugSources.Server && b.Source != BugSources.Admin) : bugs.Where(b => b.Source == s);
        if (q?.Trim() is { Length: > 0 } words)
        {
            var like = $"%{words.Replace("%", "").Replace("_", "")}%";
            bugs = bugs.Where(b => EF.Functions.ILike(b.Type, like) || EF.Functions.ILike(b.Message, like) || EF.Functions.ILike(b.Where, like));
        }
        bugs = sort switch
        {
            "count" => bugs.OrderByDescending(b => b.Count),
            "users" => bugs.OrderByDescending(b => b.UserIds.Count).ThenByDescending(b => b.Count),
            "first" => bugs.OrderByDescending(b => b.FirstSeen),
            _ => bugs.OrderByDescending(b => b.LastSeen),
        };
        return [.. (await bugs.Take(300).ToListAsync(ct)).Select(Row)];
    }

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<BugDetail>> Get(Guid id, CancellationToken ct)
    {
        if (await db.ErrorReports.AsNoTracking().FirstOrDefaultAsync(b => b.Id == id, ct) is not { } bug)
            return NotFound();
        var occurrences = await db.ServerErrors.AsNoTracking().Where(e => e.ReportId == id).OrderByDescending(e => e.At).Take(50)
            .Select(e => new BugOccurrence(e.Id, e.At, db.Users.Where(u => u.Id == e.UserId).Select(u => u.Email).FirstOrDefault(),
                e.AppVersion, e.Device, e.Method, e.Path, e.Message, e.Detail))
            .ToListAsync(ct);
        return new BugDetail(Row(bug), bug.Detail, occurrences, Ticket(bug, occurrences));
    }

    /// <summary>Moves a bug along: in progress, done (hidden from the default list), ignored, or open again; with a note.</summary>
    [HttpPost("{id:guid}/status")]
    [Authorize(Policy = "admin:bugs.manage")]
    public async Task<ActionResult<BugRow>> SetStatus(Guid id, BugStatusRequest request, CancellationToken ct)
    {
        if (await db.ErrorReports.FirstOrDefaultAsync(b => b.Id == id, ct) is not { } bug)
            return NotFound();
        if (!Enum.IsDefined(request.Status))
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "That isn't a status.");
        bug.Status = request.Status;
        bug.StatusChangedAt = time.GetUtcNow();
        // Dealt with again: it's no longer a comeback.
        if (request.Status != BugStatus.Open)
            bug.Regressed = false;
        if (request.Note != null)
            bug.Note = request.Note.Trim() is { Length: > 0 } note ? note[..Math.Min(note.Length, 2000)] : null;
        await db.SaveChangesAsync(ct);
        log.LogInformation("Admin {Admin} set bug {Bug} to {Status}", User.FindFirst("sub")?.Value, id, request.Status);
        return Row(bug);
    }

    // The whole thing, to paste anywhere (an issue, a chat with Claude): what, where, how often, the note, the stack and the
    // latest occurrences. No emails: it's pasted into other tools.
    static string Ticket(ErrorReport r, List<BugOccurrence> occurrences)
    {
        var kind = r.Source switch
        {
            BugSources.Server => "Server error",
            BugSources.Admin => "Admin web error",
            _ => $"App crash/error ({r.Source})",
        };
        var sb = new StringBuilder();
        sb.AppendLine($"[Bug] {kind}: {r.Type.Split('.').Last()}{(r.Where.Length > 0 ? $" in {r.Where}" : "")}").AppendLine();
        sb.AppendLine($"- **Where:** `{r.Where}`");
        sb.AppendLine($"- **Type:** `{r.Type}`");
        sb.AppendLine($"- **Source:** {r.Source}");
        sb.AppendLine($"- **Seen:** {r.Count} times, by {r.UserIds.Count} people · first {r.FirstSeen:yyyy-MM-dd HH:mm} UTC · last {r.LastSeen:yyyy-MM-dd HH:mm} UTC");
        if (r.LatestVersion != null)
            sb.AppendLine($"- **Latest app version:** {r.LatestVersion}");
        sb.AppendLine($"- **Status:** {r.Status}{(r.Regressed ? " (came back after a fix)" : "")} · report `{r.Id}`");
        if (r.Note != null)
            sb.AppendLine($"- **Note:** {r.Note}");
        sb.AppendLine().AppendLine("**Message**").AppendLine().AppendLine(Fence(r.Message));
        sb.AppendLine().AppendLine("**Latest stack**").AppendLine().AppendLine(Fence(r.Detail));
        if (occurrences.Count > 0)
        {
            sb.AppendLine().AppendLine($"**Latest occurrences ({occurrences.Count})**").AppendLine();
            foreach (var o in occurrences)
                sb.AppendLine($"- {o.At:yyyy-MM-dd HH:mm} UTC · {(o.AppVersion is { } v ? $"v{v}" : "server")}{(o.Device is { Length: > 0 } d ? $" · {d}" : "")}"
                    + $"{(o.Method.Length > 0 ? $" · {o.Method}" : "")}{(o.Path.Length > 0 ? $" {o.Path}" : "")}");
        }
        return sb.ToString();
    }

    static string Fence(string text) => "```\n" + text.Replace("```", "'''") + "\n```";

    static BugRow Row(ErrorReport b) => new(b.Id, b.Source, b.Type, b.Message, b.Where, b.FirstSeen, b.LastSeen, b.Count, b.UserIds.Count,
        b.LatestVersion, b.Status, b.Regressed, b.Note);
}
