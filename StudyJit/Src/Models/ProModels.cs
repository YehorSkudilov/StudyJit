namespace StudyJit.Models;

// StudyJit Pro and the ads: the app's copies of StudyJit.Api/Contracts/Contracts.cs (keep them in step).

/// <summary>
/// StudyJit Pro's plans, what the app buys in each store: Google Play has one subscription (<see cref="PlayProductId"/>)
/// with a monthly and a yearly base plan; the App Store has two auto-renewable subscriptions in one group.
/// </summary>
public static class ProProducts
{
    public const string Name = "StudyJit Pro";
    public const string PlayProductId = "studyjit_pro";
    public const string MonthlyProductId = "studyjit_pro_monthly";
    public const string YearlyProductId = "studyjit_pro_yearly";

    /// <summary>The plans, in the order the Pro page shows them.</summary>
    public static readonly string[] Plans = [YearlyProductId, MonthlyProductId];
}

/// <summary>The account's Pro (GET api/subscriptions/status, and the answer to verify).</summary>
/// <param name="SubscriptionsEnabled">False: there's no Pro at all; everything is free and the app says nothing about it.</param>
/// <param name="Active">Has Pro: subscribed, given by an admin, or Pro is free for everyone right now.</param>
/// <param name="FreeForEveryone">Only because Pro isn't required right now (no subscription of its own).</param>
/// <param name="GrantedUntil">Pro an admin gave the account, until then (year 9999: for good); null for none.</param>
/// <param name="FreeGenerations">AI generations a month without Pro.</param>
/// <param name="FreeGenerationsLeft">Of those, how many are left now.</param>
public record SubscriptionStatusResponse(bool SubscriptionsEnabled, bool Active, bool FreeForEveryone, SubscriptionInfo? Subscription,
    DateTimeOffset? GrantedUntil, int FreeGenerations, int FreeGenerationsLeft);

/// <param name="Provider">Where it's managed: "GooglePlay" or "AppStore".</param>
public record SubscriptionInfo(string Provider, string ProductId, string? BasePlanId, string State, DateTimeOffset? ExpiresAt, bool AutoRenewing);

/// <summary>What the app needs to show ads (GET api/ads?platform=android|ios), all set in the web admin's Settings.</summary>
public class AdsResponse
{
    public bool Show { get; set; }
    public int GraceDays { get; set; }
    public int FeedEvery { get; set; } = 8;
    public int InterstitialsPerDay { get; set; }
    public DateTimeOffset? AccountCreatedAt { get; set; }
    public string NativeUnit { get; set; } = "";
    public string RewardedUnit { get; set; } = "";
    public string InterstitialUnit { get; set; } = "";
    /// <summary>The AI generations one rewarded ad gives (0: rewarded ads aren't offered).</summary>
    public int RewardGenerations { get; set; }
    /// <summary>AI generations left from rewarded ads already watched.</summary>
    public int Credits { get; set; }
    public int RewardedLeftToday { get; set; }
}

/// <summary>The token a rewarded ad carries to AdMob, which sends it back to the API once the ad is watched.</summary>
public class AdRewardResponse
{
    public string Token { get; set; } = "";
    public int Uses { get; set; }
}

public record AccountInfo(string UserId, string Email, string Name, DateTimeOffset CreatedAt, bool HasPassword, bool EmailVerified);
