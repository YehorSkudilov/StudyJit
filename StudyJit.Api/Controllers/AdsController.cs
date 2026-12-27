using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using StudyJit.Api.Ads;
using StudyJit.Api.Auth;
using StudyJit.Api.Contracts;

namespace StudyJit.Api.Controllers;

/// <summary>
/// Ads in the phone apps (Ads/AdRewards.cs): whether to show them and which, and rewarded ads, which give users without
/// StudyJit Pro AI generations. New endpoints: apps older than ads never call them.
/// </summary>
[ApiController]
[Route("api/ads")]
public class AdsController(AdRewards rewards, ICurrentUser me, ILogger<AdsController> log) : ControllerBase
{
    /// <summary>What to show this user; <paramref name="platform"/> is android or ios (anything else gets no ads).</summary>
    [HttpGet]
    public Task<AdsResponse> Status([FromQuery] string? platform, CancellationToken ct) =>
        rewards.StatusAsync(me.Id, (platform ?? "").ToLowerInvariant(), ct);

    /// <summary>A token for a rewarded ad about to be shown; 409 when it wouldn't give anything.</summary>
    [HttpPost("rewards")]
    [EnableRateLimiting(RateLimits.Account)]
    public async Task<ActionResult<AdRewardResponse>> StartReward(CancellationToken ct) =>
        await rewards.StartAsync(me.Id, ct) is { } token
            ? token
            : Problem(statusCode: StatusCodes.Status409Conflict, title: "There's no ad to watch right now.");

    /// <summary>
    /// AdMob's server-side verification callback (set as each rewarded ad unit's callback URL in AdMob): a watched ad,
    /// signed by Google. Always 200 once the signature checks out, even for a token that isn't ours (AdMob's own test
    /// call when the URL is saved), so AdMob doesn't retry.
    /// </summary>
    [HttpGet("reward")]
    [AllowAnonymous]
    public async Task<IActionResult> RewardCallback([FromServices] AdMobVerifier verifier, CancellationToken ct)
    {
        var query = Request.QueryString.Value?.TrimStart('?') ?? "";
        // Only what's signed counts: the query can carry more after the signature.
        if (await verifier.VerifyAsync(query, ct) is not { } signed)
            return BadRequest();
        var token = signed.GetValueOrDefault("custom_data", "");
        var transaction = signed.GetValueOrDefault("transaction_id", "");
        // Google signs every AdMob publisher's callbacks with the same keys: one for somebody else's ad unit is signed too.
        if (!await rewards.IsOurUnitAsync(signed.GetValueOrDefault("ad_unit", ""), ct) || !await rewards.GrantAsync(token, transaction, ct))
            log.LogInformation("AdMob reward callback not granted (token {Token}, transaction {Transaction})", token, transaction);
        return Ok();
    }
}
