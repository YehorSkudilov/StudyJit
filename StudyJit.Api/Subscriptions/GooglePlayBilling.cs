using Google.Apis.AndroidPublisher.v3;
using Google.Apis.AndroidPublisher.v3.Data;
using Google.Apis.Auth.OAuth2;
using Google.Apis.Services;
using Microsoft.EntityFrameworkCore;
using StudyJit.Api.Data;

namespace StudyJit.Api.Subscriptions;

/// <summary>
/// Google Play (GooglePlay__*): a Google Cloud service account with access to the app in Play Console (Users and
/// permissions › the service account › "View financial data" and "Manage orders and subscriptions"), its JSON key
/// base64-encoded. Unset: Android purchases can't be checked, and nothing else changes.
/// </summary>
public class GooglePlayOptions
{
    public string ServiceAccountJsonBase64 { get; set; } = "";
    public string PackageName { get; set; } = "com.yehorskudilov.studyjit";

    public bool IsConfigured => ServiceAccountJsonBase64.Length > 0 && PackageName.Length > 0;
}

/// <summary>
/// Checks a Google Play purchase with the Android Publisher API (subscriptionsv2), acknowledges it (Play refunds a
/// purchase that isn't acknowledged within three days), and writes its <see cref="Subscription"/> row. As in BudgetBuddy.
/// </summary>
public class GooglePlayBilling(ApiDbContext db, GooglePlayOptions options, ILogger<GooglePlayBilling> log)
{
    public const string Provider = "GooglePlay";
    /// <summary>The state of a subscription whose money went back: over, whatever Play still says about it.</summary>
    public const string Refunded = "REFUNDED";

    static AndroidPublisherService? _client;
    static readonly Lock ClientLock = new();

    public bool IsConfigured => options.IsConfigured;

    AndroidPublisherService Client()
    {
        if (!options.IsConfigured)
            throw new StoreUnavailableException("Google Play purchases can't be checked right now. Please try again later.");
        lock (ClientLock)
        {
            if (_client != null)
                return _client;
            var json = Convert.FromBase64String(options.ServiceAccountJsonBase64);
            var credential = CredentialFactory.FromStream<ServiceAccountCredential>(new MemoryStream(json))
                .ToGoogleCredential()
                .CreateScoped(AndroidPublisherService.Scope.Androidpublisher);
            return _client = new AndroidPublisherService(new BaseClientService.Initializer
            {
                HttpClientInitializer = credential,
                ApplicationName = "StudyJit.Api",
            });
        }
    }

    public async Task<Subscription> VerifyAsync(string userId, string purchaseToken, CancellationToken ct = default)
    {
        var client = Client();
        SubscriptionPurchaseV2 purchase;
        try
        {
            purchase = await client.Purchases.Subscriptionsv2.Get(options.PackageName, purchaseToken).ExecuteAsync(ct);
        }
        catch (Google.GoogleApiException e) when (e.HttpStatusCode is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.BadRequest)
        {
            throw new InvalidOperationException("Google Play doesn't know that purchase.");
        }
        catch (Google.GoogleApiException e)
        {
            log.LogError(e, "Google Play couldn't check a purchase");
            throw new StoreUnavailableException("Google Play couldn't be reached to check this purchase. Please try again later.");
        }

        var row = await db.Subscriptions.FirstOrDefaultAsync(s => s.PurchaseToken == purchaseToken, ct);
        // Two accounts on one Google account could otherwise share one subscription by sending the same token.
        if (row != null && row.UserId != userId)
            throw new InvalidOperationException("This purchase is already linked to a different StudyJit account.");
        // The app sends the account's id with the purchase (obfuscated account id).
        if (row == null && purchase.ExternalAccountIdentifiers?.ObfuscatedExternalAccountId is { Length: > 0 } account && account != userId
            // One bought by an account that's been deleted goes to whoever holds it now: nobody else could use it.
            && await db.Users.AnyAsync(u => u.Id == account, ct))
            throw new InvalidOperationException("This purchase was made from a different StudyJit account.");
        if (row == null)
            db.Subscriptions.Add(row = new Subscription { UserId = userId, Provider = Provider, PurchaseToken = purchaseToken });

        var line = purchase.LineItems?.FirstOrDefault();
        row.ProductId = line?.ProductId ?? row.ProductId;
        row.BasePlanId = line?.OfferDetails?.BasePlanId;
        row.LinkedPurchaseToken = purchase.LinkedPurchaseToken;
        // subscriptionsv2 says SUBSCRIPTION_STATE_ACTIVE; stored as ACTIVE.
        if (row.State != Refunded)
            row.State = purchase.SubscriptionState?.Replace("SUBSCRIPTION_STATE_", "") ?? "PENDING";
        row.ExpiresAt = line?.ExpiryTimeDateTimeOffset;
        row.StartedAt = purchase.StartTimeDateTimeOffset ?? row.StartedAt;
        row.AutoRenewing = line?.AutoRenewingPlan?.AutoRenewEnabled ?? false;
        row.Test = purchase.TestPurchase != null;
        row.LastCheckedAt = DateTimeOffset.UtcNow;

        if (purchase.AcknowledgementState == "ACKNOWLEDGEMENT_STATE_PENDING")
        {
            try
            {
                // Acknowledge is only on the v1 resource.
                await client.Purchases.Subscriptions
                    .Acknowledge(new SubscriptionPurchasesAcknowledgeRequest(), options.PackageName, row.ProductId, purchaseToken)
                    .ExecuteAsync(ct);
            }
            catch (Exception e)
            {
                // The row is still saved; the next check tries again.
                log.LogWarning(e, "Couldn't acknowledge a Google Play purchase");
            }
        }

        await db.SaveChangesAsync(ct);
        return row;
    }

    /// <summary>Refunds and chargebacks since <paramref name="since"/>: their subscriptions end now.</summary>
    public async Task<int> EndVoidedAsync(DateTimeOffset since, CancellationToken ct)
    {
        var request = Client().Purchases.Voidedpurchases.List(options.PackageName);
        request.StartTime = since.ToUnixTimeMilliseconds();
        // Subscriptions too: without it, only one-time products are listed.
        request.Type = 1;
        var tokens = new List<string>();
        for (var page = 0; page < 50; page++)
        {
            var answer = await request.ExecuteAsync(ct);
            tokens.AddRange((answer.VoidedPurchases ?? []).Select(v => v.PurchaseToken).OfType<string>());
            if (answer.TokenPagination?.NextPageToken is not { Length: > 0 } next)
                break;
            request.Token = next;
        }
        if (tokens.Count == 0)
            return 0;
        var rows = await db.Subscriptions.Where(s => s.Provider == Provider && tokens.Contains(s.PurchaseToken)).ToListAsync(ct);
        foreach (var row in rows)
        {
            row.State = Refunded;
            row.LastCheckedAt = DateTimeOffset.UtcNow;
        }
        await db.SaveChangesAsync(ct);
        return rows.Count;
    }
}

/// <summary>The store couldn't be asked (not set up, refused, down): not the purchase's fault. The message can be shown.</summary>
public class StoreUnavailableException(string message) : Exception(message);
