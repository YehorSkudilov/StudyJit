using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using StudyJit.Api.Admin;
using StudyJit.Api.Contracts;
using StudyJit.Api.Data;
using StudyJit.Api.Subscriptions;

namespace StudyJit.Api.Ads;

/// <summary>
/// A rewarded ad a user without Pro watched (or is about to): the AI generations it gives once AdMob's servers say it was
/// watched (<see cref="GrantedAt"/>), and how many of them are used. As in Gym Book.
/// </summary>
public class AdReward
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string UserId { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? GrantedAt { get; set; }
    /// <summary>AdMob's transaction id, once granted: the same callback twice grants once.</summary>
    public string? TransactionId { get; set; }
    public int Uses { get; set; }
    public int Used { get; set; }
}

/// <summary>
/// Ads in the phone apps, and the AI generations rewarded ads give users without StudyJit Pro. A rewarded ad goes: the
/// app asks for a token (<see cref="StartAsync"/>) and hands it to the ad; once the ad is watched AdMob's servers call the
/// API (AdsController's callback, checked by <see cref="AdMobVerifier"/>), and only then is it granted
/// (<see cref="GrantAsync"/>); each generation then uses one (<see cref="TryUseAsync"/>). The app saying it was watched
/// never grants anything. As in Gym Book, with one kind (AI generations).
/// </summary>
public class AdRewards(ApiDbContext db, ServerSettings settings, IServiceProvider services, TimeProvider time)
{
    // ProAccess uses this class too, so it's resolved when needed rather than injected.
    ProAccess Pro => services.GetRequiredService<ProAccess>();

    /// <summary>What the app needs to show ads, for <paramref name="platform"/> (android or ios).</summary>
    public async Task<AdsResponse> StatusAsync(string userId, string platform, CancellationToken ct)
    {
        var s = await settings.AdsAsync(ct);
        var show = s.Enabled && platform is "android" or "ios" && !await Pro.IsMemberAsync(userId, ct);
        var response = new AdsResponse
        {
            Show = show,
            GraceDays = s.GraceDays,
            FeedEvery = s.FeedEvery,
            InterstitialsPerDay = s.InterstitialsPerDay,
            AccountCreatedAt = await db.Users.Where(u => u.Id == userId).Select(u => (DateTimeOffset?)u.CreatedAt).FirstOrDefaultAsync(ct),
        };
        if (!show)
            return response;
        response.NativeUnit = s.Unit(platform, "native");
        response.InterstitialUnit = s.Unit(platform, "interstitial");
        // Rewarded ads only while generating needs Pro: when it's free for everyone there's nothing to earn.
        if (!await Pro.HasProAsync(userId, ct) && s.RewardGenerations > 0)
        {
            response.RewardedUnit = s.Unit(platform, "rewarded");
            response.RewardGenerations = s.RewardGenerations;
            response.Credits = await CreditsAsync(userId, s, ct);
            response.RewardedLeftToday = Math.Max(0, s.RewardedPerDay - await WatchedTodayAsync(userId, ct));
        }
        return response;
    }

    /// <summary>The AI generations left from ads watched.</summary>
    public async Task<int> CreditsAsync(string userId, CancellationToken ct) => await CreditsAsync(userId, await settings.AdsAsync(ct), ct);

    async Task<int> CreditsAsync(string userId, AdSettings s, CancellationToken ct)
    {
        var since = time.GetUtcNow() - s.CreditWindow;
        return await db.AdRewards.Where(r => r.UserId == userId && r.GrantedAt > since && r.Used < r.Uses).SumAsync(r => r.Uses - r.Used, ct);
    }

    Task<int> WatchedTodayAsync(string userId, CancellationToken ct)
    {
        var since = time.GetUtcNow().AddDays(-1);
        return db.AdRewards.CountAsync(r => r.UserId == userId && r.GrantedAt > since, ct);
    }

    /// <summary>
    /// A token for a rewarded ad about to be shown; null when it can't give anything (ads off, rewards not offered, the user
    /// has Pro or watched today's).
    /// </summary>
    public async Task<AdRewardResponse?> StartAsync(string userId, CancellationToken ct)
    {
        var s = await settings.AdsAsync(ct);
        var uses = s.RewardGenerations;
        if (!s.Enabled || uses <= 0 || await Pro.HasProAsync(userId, ct) || await WatchedTodayAsync(userId, ct) >= s.RewardedPerDay)
            return null;
        var now = time.GetUtcNow();
        // Tokens never watched are left over; they're cleared once old.
        await db.AdRewards.Where(r => r.UserId == userId && r.GrantedAt == null && r.CreatedAt < now.AddDays(-1)).ExecuteDeleteAsync(ct);
        var reward = new AdReward { UserId = userId, CreatedAt = now, Uses = uses };
        db.AdRewards.Add(reward);
        await db.SaveChangesAsync(ct);
        return new AdRewardResponse { Token = reward.Id.ToString("N"), Uses = uses };
    }

    /// <summary>Whether <paramref name="adUnit"/> (as AdMob's callback gives it: the id after the slash) is one of our rewarded ads.</summary>
    public async Task<bool> IsOurUnitAsync(string adUnit, CancellationToken ct) => IsRewardedUnit(await settings.AdsAsync(ct), adUnit);

    internal static bool IsRewardedUnit(AdSettings settings, string adUnit) =>
        adUnit.Length > 0 && new[] { "android", "ios" }.Any(p => settings.Unit(p, "rewarded")?.Split('/')[^1] == adUnit);

    /// <summary>
    /// AdMob's servers say the ad with <paramref name="token"/> was watched. False when the token isn't one of ours,
    /// is too old, or was granted already (the same callback twice, or another with the same token), or the user has had
    /// today's rewards (any number of tokens can be asked for before the first is watched).
    /// </summary>
    public async Task<bool> GrantAsync(string token, string transactionId, CancellationToken ct)
    {
        if (!Guid.TryParseExact(token, "N", out var id) || string.IsNullOrEmpty(transactionId) || transactionId.Length > 128)
            return false;
        if (await db.AdRewards.AnyAsync(r => r.TransactionId == transactionId, ct))
            return false;
        var now = time.GetUtcNow();
        var userId = await db.AdRewards.Where(r => r.Id == id).Select(r => r.UserId).FirstOrDefaultAsync(ct);
        if (userId == null)
            return false;
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            await ProAccess.LockUserAsync(db, userId, ct);
            if (await WatchedTodayAsync(userId, ct) >= (await settings.AdsAsync(ct)).RewardedPerDay)
                return false;
            var granted = await db.AdRewards
                .Where(r => r.Id == id && r.GrantedAt == null && r.CreatedAt > now.AddHours(-2))
                .ExecuteUpdateAsync(u => u.SetProperty(r => r.GrantedAt, now).SetProperty(r => r.TransactionId, transactionId), ct);
            await transaction.CommitAsync(ct);
            return granted == 1;
        }
        catch (Npgsql.PostgresException e) when (e.SqlState == Npgsql.PostgresErrorCodes.UniqueViolation)
        {
            // The same callback twice at once.
            return false;
        }
    }

    /// <summary>Uses one of the AI generations ads gave; the reward used, or null when there's none left.</summary>
    public async Task<Guid?> TryUseAsync(string userId, CancellationToken ct)
    {
        var since = time.GetUtcNow() - (await settings.AdsAsync(ct)).CreditWindow;
        // The oldest first, so the ones about to run out go first. Taken with a check on Used, so two calls at once
        // can't both take the last one.
        var candidates = await db.AdRewards
            .Where(r => r.UserId == userId && r.GrantedAt > since && r.Used < r.Uses)
            .OrderBy(r => r.GrantedAt)
            .Select(r => new { r.Id, r.Used })
            .ToListAsync(ct);
        foreach (var c in candidates)
        {
            var taken = await db.AdRewards
                .Where(r => r.Id == c.Id && r.Used == c.Used && r.Used < r.Uses)
                .ExecuteUpdateAsync(u => u.SetProperty(r => r.Used, r => r.Used + 1), ct);
            if (taken == 1)
                return c.Id;
        }
        return null;
    }
}

/// <summary>
/// Checks AdMob's server-side verification callbacks: the query string up to "&amp;signature=" is signed (ECDSA, SHA-256)
/// with one of Google's keys, published at <see cref="KeysUrl"/> and fetched again once a day or for a key not seen.
/// </summary>
public class AdMobVerifier(HttpClient http, TimeProvider time, ILogger<AdMobVerifier> log)
{
    const string KeysUrl = "https://www.gstatic.com/admob/reward/verifier-keys.json";

    static readonly SemaphoreSlim Lock = new(1, 1);
    static Dictionary<string, byte[]> _keys = [];
    static DateTimeOffset _fetchedAt;

    /// <summary>What AdMob signed in <paramref name="query"/> (the raw query string, without "?"), by name; null when it isn't signed by AdMob.</summary>
    public async Task<IReadOnlyDictionary<string, string>?> VerifyAsync(string query, CancellationToken ct)
    {
        var at = query.IndexOf("&signature=", StringComparison.Ordinal);
        if (at < 0)
        {
            if (query != "")
                log.LogWarning("AdMob reward callback without a signature: {Query}", query);
            return null;
        }
        // AdMob signs the decoded query ("reward_item=AI uses"), not the URL-encoded one it sends ("AI%20uses").
        var signed = Uri.UnescapeDataString(query[..at]);
        var rest = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery("?" + query[(at + 1)..]);
        var signature = rest.TryGetValue("signature", out var sig) ? sig.ToString() : "";
        var keyId = rest.TryGetValue("key_id", out var k) ? k.ToString() : "";
        if (signature == "" || keyId == "")
            return null;

        var key = await KeyAsync(keyId, ct);
        if (key == null)
        {
            log.LogWarning("AdMob reward callback signed with unknown key {KeyId}", keyId);
            return null;
        }
        try
        {
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportSubjectPublicKeyInfo(key, out _);
            if (ecdsa.VerifyData(Encoding.UTF8.GetBytes(signed), Base64Url(signature), HashAlgorithmName.SHA256,
                    DSASignatureFormat.Rfc3279DerSequence))
                return Signed(signed);
            log.LogWarning("AdMob reward callback signature doesn't match (key {KeyId}): {Query}", keyId, query);
            return null;
        }
        catch (Exception e) when (e is CryptographicException or FormatException)
        {
            log.LogWarning(e, "AdMob reward callback signature unreadable (key {KeyId}): {Query}", keyId, query);
            return null;
        }
    }

    /// <summary>
    /// The signed text's values. The first of each name: they come in alphabetical order, so a custom_data (which the phone
    /// sets) with an "&amp;transaction_id=" in it comes after ad_unit, and can only spoil its own reward.
    /// </summary>
    internal static IReadOnlyDictionary<string, string> Signed(string signed)
    {
        var values = new Dictionary<string, string>();
        foreach (var part in signed.Split('&'))
            if (part.Split('=', 2) is [var name, var value])
                values.TryAdd(name, value);
        return values;
    }

    async Task<byte[]?> KeyAsync(string keyId, CancellationToken ct)
    {
        var stale = time.GetUtcNow() - _fetchedAt > TimeSpan.FromDays(1);
        if (!stale && _keys.TryGetValue(keyId, out var known))
            return known;
        await Lock.WaitAsync(ct);
        try
        {
            // A key not seen yet: fetched again at most every few minutes, so junk callbacks can't hammer Google.
            if (stale || (!_keys.ContainsKey(keyId) && time.GetUtcNow() - _fetchedAt > TimeSpan.FromMinutes(5)))
            {
                using var doc = JsonDocument.Parse(await http.GetStringAsync(KeysUrl, ct));
                var keys = new Dictionary<string, byte[]>();
                foreach (var item in doc.RootElement.GetProperty("keys").EnumerateArray())
                    keys[item.GetProperty("keyId").ToString()] = Convert.FromBase64String(item.GetProperty("base64").GetString()!);
                _keys = keys;
                _fetchedAt = time.GetUtcNow();
            }
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or TaskCanceledException or KeyNotFoundException or FormatException)
        {
            log.LogWarning(e, "Couldn't fetch AdMob's reward verification keys");
        }
        finally
        {
            Lock.Release();
        }
        return _keys.TryGetValue(keyId, out var key) ? key : null;
    }

    static byte[] Base64Url(string s)
    {
        var b = s.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(b.PadRight(b.Length + (4 - b.Length % 4) % 4, '='));
    }
}
