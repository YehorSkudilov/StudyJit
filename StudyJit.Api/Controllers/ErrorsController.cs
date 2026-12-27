using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using StudyJit.Api.Auth;
using StudyJit.Api.Bugs;
using StudyJit.Api.Data;
using StudyJit.Api.Contracts;

namespace StudyJit.Api.Controllers;

/// <summary>
/// Errors from the app (crashes, and errors it caught that shouldn't happen) and from the web admin ("admin": errors in
/// its pages), filed under internal bug reports for the web admin's Bugs (see <see cref="ErrorReports"/>). Open to all,
/// before or without signing in; limited per address.
/// </summary>
[ApiController]
[Route("api/errors")]
[AllowAnonymous]
[EnableRateLimiting(RateLimits.Public)]
public class ErrorsController(ApiDbContext db, ErrorReports reports, Attempts attempts, ILogger<ErrorsController> log) : ControllerBase
{
    static readonly HashSet<string> Platforms = ["android", "ios", "windows", "maccatalyst", BugSources.Admin, "unknown"];

    // Anyone can send these, so what's kept is bounded: an address's and everyone's together, and how much of each.
    const int AnHourPerAddress = 60, AnHour = 600, MaxDetail = 12_000;

    [HttpPost]
    [RequestSizeLimit(1024 * 1024)]
    public async Task<IActionResult> Report(ClientErrorsRequest request, [FromHeader(Name = "X-Install-Id")] string? installId)
    {
        var device = installId is { Length: > 0 and <= 64 } id ? $"device:{id}" : null;
        foreach (var e in request.Errors.Take(20))
        {
            var hour = TimeSpan.FromHours(1);
            // Answered as if they were kept: the app would send them again otherwise.
            if (!attempts.TryTake($"errors:{RateLimits.AddressOf(HttpContext)}", AnHourPerAddress, hour) || !attempts.TryTake("errors", AnHour, hour))
                break;
            var detail = e.Detail.Length > MaxDetail ? e.Detail[..MaxDetail] : e.Detail;
            var platform = e.Platform.Trim().ToLowerInvariant();
            if (!Platforms.Contains(platform))
                platform = "unknown";
            // In the Logs tab too (one line, no stack): what the app hit, among the server's own lines.
            log.LogWarning("{Kind} from {Platform} {Version}: {Type}: {Message} (at {Context})",
                e.Fatal ? "App crash" : platform == BugSources.Admin ? "Admin web error" : "App error", platform, e.AppVersion, e.Type, e.Message, e.Context);
            await reports.RecordAsync(db, platform, e.Type, e.Message,
                e.Context is { Length: > 0 } where ? $"{detail}\n(caught at: {where}{(e.Fatal ? ", closed the app" : "")})" : detail,
                null, e.AppVersion, e.Device, method: e.Fatal ? "CRASH" : "APP", path: e.Context ?? "", at: e.At, person: device);
        }
        return NoContent();
    }
}
