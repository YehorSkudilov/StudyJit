using System.ComponentModel.DataAnnotations;

namespace StudyJit.Api.Contracts;

// ---------- Errors from the app and the web admin (POST api/errors) ----------

public class ClientErrorReport
{
    [MaxLength(2048)]
    public string Type { get; set; } = "";
    [MaxLength(4096)]
    public string Message { get; set; } = "";
    /// <summary>The whole exception with its stack.</summary>
    [MaxLength(32000)]
    public string Detail { get; set; } = "";
    /// <summary>Where in the app it was caught ("crash", "unobserved task", a service), if known.</summary>
    [MaxLength(256)]
    public string? Context { get; set; }
    /// <summary>"android", "ios", "windows", "maccatalyst", or "admin" (the web admin).</summary>
    [MaxLength(32)]
    public string Platform { get; set; } = "";
    [MaxLength(64)]
    public string AppVersion { get; set; } = "";
    [MaxLength(256)]
    public string Device { get; set; } = "";
    public DateTimeOffset At { get; set; }
    /// <summary>It closed the app.</summary>
    public bool Fatal { get; set; }
}

public class ClientErrorsRequest
{
    [MaxLength(20)]
    public List<ClientErrorReport> Errors { get; set; } = [];
}

// ---------- StudyJit Pro ----------

/// <summary>
/// StudyJit Pro's plans, what the app buys in each store: Google Play has one subscription (<see cref="PlayProductId"/>)
/// with a monthly and a yearly base plan; the App Store has two auto-renewable subscriptions in one group.
/// </summary>
public static class ProProducts
{
    public const string Name = "StudyJit Pro";
    public const string PlayProductId = "studyjit_pro";
    public const string PlayMonthlyPlan = "monthly";
    public const string PlayYearlyPlan = "yearly";
    public const string MonthlyProductId = "studyjit_pro_monthly";
    public const string YearlyProductId = "studyjit_pro_yearly";
}

/// <summary>POST api/subscriptions/verify: a purchase the app just made or restored.</summary>
/// <param name="Store">"GooglePlay" (the purchase token) or "AppStore" (a transaction id).</param>
public record VerifySubscriptionRequest(string PurchaseToken, string Store);

/// <summary>The account's Pro (GET api/subscriptions/status, and the answer to verify).</summary>
/// <param name="SubscriptionsEnabled">False: there's no Pro at all; everything is free and the app says nothing about it.</param>
/// <param name="Active">Has Pro: subscribed, given by an admin, or Pro is free for everyone right now.</param>
/// <param name="FreeForEveryone">Only because Pro isn't required right now (no subscription of its own).</param>
/// <param name="Subscription">The account's latest store subscription, if any.</param>
/// <param name="GrantedUntil">Pro an admin gave the account, until then (year 9999: for good); null for none.</param>
/// <param name="FreeGenerations">AI generations a month without Pro (when Pro is required).</param>
/// <param name="FreeGenerationsLeft">Of those, how many are left now.</param>
public record SubscriptionStatusResponse(bool SubscriptionsEnabled, bool Active, bool FreeForEveryone, SubscriptionInfo? Subscription,
    DateTimeOffset? GrantedUntil, int FreeGenerations, int FreeGenerationsLeft);

/// <param name="Provider">Where it's managed: "GooglePlay" or "AppStore".</param>
public record SubscriptionInfo(string Provider, string ProductId, string? BasePlanId, string State, DateTimeOffset? ExpiresAt, bool AutoRenewing);

// ---------- Ads (Android and iOS only; Google AdMob). Pro has none. ----------

/// <summary>What the app needs to show ads (GET api/ads?platform=android|ios), all set in the web admin's Settings.</summary>
public class AdsResponse
{
    /// <summary>Show ads to this user: ads are on and the user doesn't have Pro.</summary>
    public bool Show { get; set; }
    /// <summary>No ads in an account's first days.</summary>
    public int GraceDays { get; set; }
    /// <summary>One ad card every this many rows in a list.</summary>
    public int FeedEvery { get; set; } = 8;
    /// <summary>Full-screen ads after a finished study session, at most this many a day (0: none).</summary>
    public int InterstitialsPerDay { get; set; }
    public DateTimeOffset? AccountCreatedAt { get; set; }
    /// <summary>AdMob ad unit ids for the asking app's platform (empty: that kind isn't shown).</summary>
    public string NativeUnit { get; set; } = "";
    public string RewardedUnit { get; set; } = "";
    public string InterstitialUnit { get; set; } = "";
    /// <summary>The AI generations one rewarded ad gives (0: rewarded ads aren't offered).</summary>
    public int RewardGenerations { get; set; }
    /// <summary>AI generations left from rewarded ads already watched.</summary>
    public int Credits { get; set; }
    /// <summary>How many more rewarded ads the user may watch today.</summary>
    public int RewardedLeftToday { get; set; }
}

/// <summary>
/// The token the app hands the rewarded ad (AdMob's server-side verification custom data). AdMob's servers send it back
/// to the API once the ad is watched, and only then are the generations given.
/// </summary>
public class AdRewardResponse
{
    public string Token { get; set; } = "";
    public int Uses { get; set; }
}
