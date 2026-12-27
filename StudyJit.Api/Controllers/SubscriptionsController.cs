using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using StudyJit.Api.Admin;
using StudyJit.Api.Auth;
using StudyJit.Api.Contracts;
using StudyJit.Api.Data;
using StudyJit.Api.Subscriptions;

namespace StudyJit.Api.Controllers;

/// <summary>
/// StudyJit Pro for the signed-in account: what it has, and the purchases the app makes in Google Play or the App Store,
/// which count once the store confirms them. Pro is tied to the account, so a subscription bought on a phone works on
/// every device and on the website. New endpoints: older apps never call them.
/// </summary>
[ApiController]
[Route("api/subscriptions")]
public class SubscriptionsController(
    ApiDbContext db,
    ServerSettings settings,
    ProAccess access,
    GooglePlayBilling play,
    AppStoreBilling appStore,
    ICurrentUser me,
    TimeProvider time,
    ILogger<SubscriptionsController> log) : ControllerBase
{
    string UserId => me.Id;

    [HttpGet("status")]
    public async Task<SubscriptionStatusResponse> Status(CancellationToken ct)
    {
        var sub = await LatestAsync(ct);
        // The stores are asked again every few hours only; one that renewed since (a sandbox month is minutes) would read
        // as lapsed until then, so a lapsed one is checked live first.
        if (sub is { ExpiresAt: { } expires, State: "ACTIVE" or "IN_GRACE_PERIOD" or "CANCELED" } && expires <= time.GetUtcNow() &&
            (sub.Provider == AppStoreBilling.Provider ? appStore.IsConfigured : play.IsConfigured))
        {
            try
            {
                sub = await VerifyAsync(sub.Provider, sub.PurchaseToken, ct);
            }
            catch (Exception e) when (e is InvalidOperationException or StoreUnavailableException or HttpRequestException)
            {
                log.LogWarning(e, "Couldn't check a lapsed subscription again");
            }
        }
        return await StatusAsync(sub, ct);
    }

    /// <summary>A purchase the app just made or restored: checked with the store, then the account's Pro.</summary>
    [HttpPost("verify")]
    [EnableRateLimiting(RateLimits.Account)]
    public async Task<ActionResult<SubscriptionStatusResponse>> Verify(VerifySubscriptionRequest request, CancellationToken ct)
    {
        if (request.Store is not (GooglePlayBilling.Provider or AppStoreBilling.Provider) || string.IsNullOrWhiteSpace(request.PurchaseToken) || request.PurchaseToken.Length > 512)
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "That isn't a purchase from Google Play or the App Store.");
        try
        {
            return await StatusAsync(await VerifyAsync(request.Store, request.PurchaseToken.Trim(), ct), ct);
        }
        catch (InvalidOperationException e)
        {
            return Problem(statusCode: StatusCodes.Status409Conflict, title: e.Message);
        }
        catch (StoreUnavailableException e)
        {
            return Problem(statusCode: StatusCodes.Status502BadGateway, title: e.Message);
        }
        catch (HttpRequestException e)
        {
            log.LogWarning(e, "Couldn't reach the store to check a purchase");
            return Problem(statusCode: StatusCodes.Status502BadGateway, title: "The store couldn't be reached to check this purchase. Please try again later.");
        }
    }

    Task<Subscription> VerifyAsync(string store, string token, CancellationToken ct) =>
        store == AppStoreBilling.Provider ? appStore.VerifyAsync(UserId, token, ct) : play.VerifyAsync(UserId, token, ct);

    Task<Subscription?> LatestAsync(CancellationToken ct) =>
        db.Subscriptions.Where(s => s.UserId == UserId).OrderByDescending(s => s.ExpiresAt).ThenByDescending(s => s.LastCheckedAt).FirstOrDefaultAsync(ct);

    async Task<SubscriptionStatusResponse> StatusAsync(Subscription? sub, CancellationToken ct)
    {
        var pro = await settings.ProAsync(ct);
        var own = await access.HasOwnSubscriptionAsync(UserId, ct);
        var granted = await access.GrantedUntilAsync(UserId, ct);
        var everyone = !pro.Enabled || !pro.Required;
        // The subscription shown is the one in force, if any, else the latest.
        if (own && sub != null && !ProAccess.EntitledStates.Contains(sub.State))
            sub = await LatestAsync(ct);
        return new SubscriptionStatusResponse(
            pro.Enabled,
            own || granted != null || everyone,
            !own && granted == null && everyone,
            sub == null ? null : new SubscriptionInfo(sub.Provider, sub.ProductId, sub.BasePlanId, sub.State == GooglePlayBilling.Refunded ? "EXPIRED" : sub.State, sub.ExpiresAt, sub.AutoRenewing),
            granted,
            pro.FreeGenerations,
            await access.FreeLeftAsync(UserId, ct));
    }
}
