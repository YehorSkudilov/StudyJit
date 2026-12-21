using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace StudyJit.Api.Admin;

/// <summary>
/// The web admin's Settings screen (the kit's, AppSkeleton/Web/admin): sign-up, StudyJit Pro and the ads
/// (<see cref="ServerSettings"/>).
/// </summary>
[ApiController]
[Route("api/admin/config")]
public class AdminConfigController(ServerSettings settings, ILogger<AdminConfigController> log) : ControllerBase
{
    [HttpGet]
    [Authorize(Policy = AdminPolicyProvider.Prefix + AdminPermissions.Settings)]
    public Task<List<ConfigSetting>> Get(CancellationToken ct) => settings.ListAsync(ct);

    public record SetRequest(Dictionary<string, string> Values);

    [HttpPut]
    [Authorize(Policy = AdminPolicyProvider.Prefix + AdminPermissions.SettingsEdit)]
    public async Task<IActionResult> Set(SetRequest request, CancellationToken ct)
    {
        if (await settings.SetAsync(request.Values ?? [], ct) is { } error)
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: error);
        log.LogInformation("Admin {Admin} changed settings: {Settings}", User.FindFirst("sub")?.Value,
            string.Join(", ", (request.Values ?? []).Select(kv => $"{kv.Key}={kv.Value}")));
        return NoContent();
    }

    public record ResetRequest(List<string>? Keys);

    [HttpPost("reset")]
    [Authorize(Policy = AdminPolicyProvider.Prefix + AdminPermissions.SettingsEdit)]
    public async Task<IActionResult> Reset(ResetRequest request, CancellationToken ct)
    {
        await settings.ResetAsync(request.Keys, ct);
        log.LogInformation("Admin {Admin} reset settings: {Settings}", User.FindFirst("sub")?.Value,
            request.Keys is { Count: > 0 } keys ? string.Join(", ", keys) : "all");
        return NoContent();
    }
}
