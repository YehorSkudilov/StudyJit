using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using StudyJit.Api.Data;

namespace StudyJit.Api.Subscriptions;

/// <summary>
/// The App Store (AppStore__*): an In-App Purchase key from App Store Connect (Users and Access › Integrations › In-App
/// Purchase), for the App Store Server API. Not the App Store Connect API key that uploads builds: Apple refuses that one
/// here. Unset: iOS purchases can't be checked, and nothing else changes.
/// </summary>
public class AppStoreOptions
{
    public string BundleId { get; set; } = "com.yehorskudilov.studyjit";
    public string IssuerId { get; set; } = "";
    public string KeyId { get; set; } = "";

    /// <summary>The .p8 key's contents (PEM): as they are, with \n for line breaks, or base64-encoded.</summary>
    public string PrivateKey { get; set; } = "";

    public bool IsConfigured => BundleId.Length > 0 && IssuerId.Length > 0 && KeyId.Length > 0 && PrivateKey.Length > 0;
}

/// <summary>
/// Checks an iOS purchase with the App Store Server API (Get All Subscription Statuses) and writes its
/// <see cref="Subscription"/> row, whose token is the subscription's original transaction id. Ported from BudgetBuddy's
/// (itself Gym Book's, which went through App Review): TestFlight and App Review purchases are sandbox ones, and Apple
/// refuses production lookups until the app has a release, so a new purchase is looked up in Sandbox first.
/// </summary>
public class AppStoreBilling(ApiDbContext db, IHttpClientFactory http, AppStoreOptions options, ILogger<AppStoreBilling> log)
{
    public const string Provider = "AppStore";
    public const string ClientName = "AppStoreServerApi";

    const string ProductionHost = "https://api.storekit.apple.com";
    const string SandboxHost = "https://api.storekit-sandbox.apple.com";

    readonly HttpClient _http = http.CreateClient(ClientName);
    ECDsa? _key;

    public bool IsConfigured => options.IsConfigured;

    /// <param name="transactionId">Any transaction of the subscription: the purchase's own, or the original one.</param>
    public async Task<Subscription> VerifyAsync(string userId, string transactionId, CancellationToken ct = default)
    {
        if (!options.IsConfigured)
            throw new StoreUnavailableException("App Store purchases can't be checked right now. Please try again later.");

        var known = await db.Subscriptions.FirstOrDefaultAsync(s => s.Provider == Provider && s.PurchaseToken == transactionId, ct);
        var info = await LookUpAsync(transactionId, sandboxFirst: known?.Test ?? true, ct);

        var row = known?.PurchaseToken == info.OriginalTransactionId
            ? known
            : await db.Subscriptions.FirstOrDefaultAsync(s => s.Provider == Provider && s.PurchaseToken == info.OriginalTransactionId, ct);

        // Two accounts signed in on one Apple ID could otherwise share one subscription by restoring it.
        if (row != null && row.UserId != userId)
            throw new InvalidOperationException("This App Store subscription is already linked to a different StudyJit account.");
        // The app sends the account's id with each payment (appAccountToken).
        if (row == null && info.AppAccountToken is { } token && Guid.TryParse(token, out var tokenUser) &&
            Guid.TryParse(userId, out var user) && tokenUser != user
            // One bought by an account that's been deleted goes to whoever holds it now: nobody else could use it.
            && await db.Users.AnyAsync(u => u.Id == tokenUser.ToString(), ct))
            throw new InvalidOperationException("This App Store subscription was bought from a different StudyJit account.");
        if (row == null)
            db.Subscriptions.Add(row = new Subscription { UserId = userId, Provider = Provider, PurchaseToken = info.OriginalTransactionId });

        row.ProductId = info.ProductId;
        row.State = info.State;
        row.ExpiresAt = info.ExpiresAt;
        row.StartedAt ??= info.PurchasedAt;
        row.AutoRenewing = info.AutoRenewing;
        row.Test = info.Sandbox;
        row.LastCheckedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        return row;
    }

    async Task<Info> LookUpAsync(string transactionId, bool sandboxFirst, CancellationToken ct)
    {
        var order = sandboxFirst ? new[] { true, false } : [false, true];
        var refusals = new List<string>();
        var onlyNotFound = true;

        foreach (var sandbox in order)
        {
            var host = sandbox ? SandboxHost : ProductionHost;
            for (var attempt = 1; ; attempt++)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, $"{host}/inApps/v1/subscriptions/{Uri.EscapeDataString(transactionId)}");
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token());
                using var response = await _http.SendAsync(request, ct);
                if (response.IsSuccessStatusCode)
                {
                    using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
                    return Read(json.RootElement, sandbox);
                }

                var body = await response.Content.ReadAsStringAsync(ct);
                var code = ErrorCode(body);
                // Worth asking once more shortly: not found *yet* (a purchase seconds old), an internal error, the rate limit.
                if (attempt == 1 && (code is 4040002 or 4040004 or 4040006 or 5000001 or 4290000
                        || (int)response.StatusCode >= 500 || response.StatusCode == HttpStatusCode.TooManyRequests))
                {
                    await Task.Delay(TimeSpan.FromSeconds(2), ct);
                    continue;
                }
                if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.BadRequest)
                {
                    // 4040010 and 4000006: the other environment's transaction. Anything else is a setting to fix.
                    if (code is not (4040010 or 4000006))
                        onlyNotFound = false;
                    refusals.Add($"{(sandbox ? "Sandbox" : "Production")}: {(int)response.StatusCode} {body}");
                    break;
                }
                // 401 is almost always the key: AppStore__KeyId must be an In-App Purchase key, with its issuer id.
                log.LogError("App Store Server API answered {Status} from {Host}: {Body} (keyId={KeyId}, bundleId={BundleId})",
                    (int)response.StatusCode, host, body, options.KeyId, options.BundleId);
                throw new StoreUnavailableException("The App Store couldn't be reached to check this purchase. Please try again later.");
            }
        }

        if (!onlyNotFound)
        {
            log.LogError("The App Store couldn't look up a transaction (bundleId={BundleId}): {Refusals}", options.BundleId, string.Join(" | ", refusals));
            throw new StoreUnavailableException("The App Store couldn't check this purchase. Please try again later.");
        }
        throw new InvalidOperationException("The App Store doesn't know that purchase.");
    }

    // The latest-expiring subscription among those returned (one per subscription group).
    Info Read(JsonElement root, bool sandbox)
    {
        Info? best = null;
        foreach (var group in root.GetProperty("data").EnumerateArray())
        foreach (var last in group.GetProperty("lastTransactions").EnumerateArray())
        {
            var tx = Payload(last.GetProperty("signedTransactionInfo").GetString()!);
            if (tx.TryGetProperty("bundleId", out var bundle) && bundle.GetString() != options.BundleId)
                continue;
            var renewal = last.TryGetProperty("signedRenewalInfo", out var r) && r.GetString() is { } signed ? Payload(signed) : default;
            DateTimeOffset? expires = tx.TryGetProperty("expiresDate", out var e) ? DateTimeOffset.FromUnixTimeMilliseconds(e.GetInt64()) : null;

            // Apple's status: 1 active, 2 expired, 3 billing retry, 4 grace period, 5 revoked; stored in Google's words.
            var status = last.GetProperty("status").GetInt32();
            var state = status switch { 1 => "ACTIVE", 3 => "ON_HOLD", 4 => "IN_GRACE_PERIOD", _ => "EXPIRED" };
            if (tx.TryGetProperty("revocationDate", out _))
                state = "EXPIRED";
            // A grace period gives Pro up to its own end, past the transaction's expiry.
            if (status == 4 && renewal.ValueKind == JsonValueKind.Object && renewal.TryGetProperty("gracePeriodExpiresDate", out var grace))
                expires = DateTimeOffset.FromUnixTimeMilliseconds(grace.GetInt64());

            var info = new Info(
                tx.GetProperty("originalTransactionId").GetString()!,
                tx.GetProperty("productId").GetString() ?? "",
                state,
                expires,
                tx.TryGetProperty("originalPurchaseDate", out var p) ? DateTimeOffset.FromUnixTimeMilliseconds(p.GetInt64()) : DateTimeOffset.UtcNow,
                renewal.ValueKind == JsonValueKind.Object && renewal.TryGetProperty("autoRenewStatus", out var auto) && auto.GetInt32() == 1,
                tx.TryGetProperty("appAccountToken", out var account) ? account.GetString() : null,
                sandbox);
            if (best == null || (info.ExpiresAt ?? DateTimeOffset.MinValue) > (best.ExpiresAt ?? DateTimeOffset.MinValue))
                best = info;
        }
        return best ?? throw new InvalidOperationException("The App Store has no subscription for that purchase.");
    }

    static int ErrorCode(string body)
    {
        try
        {
            using var json = JsonDocument.Parse(body);
            return json.RootElement.TryGetProperty("errorCode", out var code) && code.TryGetInt32(out var value) ? value : 0;
        }
        catch (JsonException)
        {
            return 0;
        }
    }

    // The payload of a JWS from Apple, which came over TLS from Apple for our own key's token.
    static JsonElement Payload(string jws)
    {
        var part = jws.Split('.')[1].Replace('-', '+').Replace('_', '/');
        part = part.PadRight(part.Length + (4 - part.Length % 4) % 4, '=');
        using var doc = JsonDocument.Parse(Convert.FromBase64String(part));
        return doc.RootElement.Clone();
    }

    // ES256 with the In-App Purchase key, valid for 10 minutes.
    string Token()
    {
        if (_key == null)
        {
            var key = ECDsa.Create();
            key.ImportFromPem(DecodeKey(options.PrivateKey));
            _key = key;
        }
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var header = Base64Url(JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object> { ["alg"] = "ES256", ["kid"] = options.KeyId, ["typ"] = "JWT" }));
        var payload = Base64Url(JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object>
        {
            ["iss"] = options.IssuerId,
            ["iat"] = now,
            ["exp"] = now + 600,
            ["aud"] = "appstoreconnect-v1",
            ["bid"] = options.BundleId,
        }));
        var signature = Base64Url(_key.SignData(Encoding.ASCII.GetBytes($"{header}.{payload}"), HashAlgorithmName.SHA256));
        return $"{header}.{payload}.{signature}";
    }

    static string DecodeKey(string value)
    {
        value = value.Trim();
        if (value.StartsWith("-----", StringComparison.Ordinal))
            return value.Replace("\\n", "\n");
        try
        {
            return Encoding.UTF8.GetString(Convert.FromBase64String(value));
        }
        catch (FormatException)
        {
            return value;
        }
    }

    static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    record Info(string OriginalTransactionId, string ProductId, string State, DateTimeOffset? ExpiresAt, DateTimeOffset PurchasedAt,
        bool AutoRenewing, string? AppAccountToken, bool Sandbox);
}
