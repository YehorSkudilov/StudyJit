namespace StudyJit.Api.Subscriptions;

/// <summary>
/// One store subscription of an account (Subscriptions): StudyJit Pro, bought in Google Play or the App Store and checked
/// with the store by the API (<see cref="GooglePlayBilling"/>, <see cref="AppStoreBilling"/>). One row per purchase token:
/// Google gives a new token on resubscribing (the old one is <see cref="LinkedPurchaseToken"/>); the App Store's is the
/// subscription's original transaction id, the same across renewals. Gone with the account.
/// </summary>
public class Subscription
{
    public int Id { get; set; }
    public string UserId { get; set; } = "";

    /// <summary><see cref="GooglePlayBilling.Provider"/> or <see cref="AppStoreBilling.Provider"/>.</summary>
    public string Provider { get; set; } = GooglePlayBilling.Provider;

    /// <summary>Google Play: studyjit_pro (the plan is <see cref="BasePlanId"/>); App Store: the plan's product.</summary>
    public string ProductId { get; set; } = "";
    public string? BasePlanId { get; set; }

    public string PurchaseToken { get; set; } = "";
    public string? LinkedPurchaseToken { get; set; }

    /// <summary>
    /// The store's state in Google's words (ACTIVE, CANCELED, IN_GRACE_PERIOD, ON_HOLD, PAUSED, EXPIRED, PENDING); the
    /// App Store's are mapped onto them. See <see cref="ProAccess"/> for which give Pro.
    /// </summary>
    public string State { get; set; } = "PENDING";

    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? ExpiresAt { get; set; }
    public bool AutoRenewing { get; set; }

    /// <summary>A sandbox or license-tester purchase: not counted as a paying subscriber.</summary>
    public bool Test { get; set; }

    public DateTimeOffset LastCheckedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>One AI generation a user without Pro made (a study set, an exam, a regenerate): counts towards the free ones.</summary>
public class GenerationUse
{
    public long Id { get; set; }
    public string UserId { get; set; } = "";
    public DateTimeOffset At { get; set; }
}
