namespace StudyJit.Services.Pro;

/// <summary>
/// Buying StudyJit Pro in the platform's store: Google Play on Android (Platforms/Android/PlayBillingStore.cs),
/// the App Store on iPhone and iPad (Platforms/iOS/AppStoreBillingStore.cs). Windows and Mac sell nothing
/// (<see cref="NoStoreBilling"/>): Pro bought on a phone works there, because it's the account's. The server checks
/// every purchase with the store before it counts.
/// </summary>
public interface IStoreBilling
{
    /// <summary>What the server is told the purchase is from: "GooglePlay" or "AppStore"; null where nothing can be bought.</summary>
    string? Store { get; }

    /// <summary>For the small print: "Google Play", "the App Store".</summary>
    string? StoreName { get; }

    /// <summary>
    /// The plans this store has (ProProducts.Plans, in that order), with the store's own prices; empty when it has none.
    /// Apple wants the price on the purchase screen (guideline 3.1.2).
    /// </summary>
    Task<IReadOnlyList<PlanOffer>> GetOffersAsync();

    /// <summary>Buys a plan for the account <paramref name="accountId"/> (sent with the purchase, so the server can tell whose it is).</summary>
    Task<StorePurchase> PurchaseAsync(string planId, string accountId);

    /// <summary>
    /// A purchase the store finished that the server may not know yet (bought on another device, or finished while the
    /// app was closed). Never asks the user anything.
    /// </summary>
    Task<StorePurchase?> GetUnclaimedAsync();

    /// <summary>Restore purchases (Apple wants the button): what this store account owns. May ask for the Apple ID password.</summary>
    Task<IReadOnlyList<StorePurchase>> RestoreAsync();
}

/// <param name="Price">The store's price, in the user's currency ("$2.99").</param>
/// <param name="Amount">The same as a number, to work out the yearly saving.</param>
/// <param name="Period">"month" or "year".</param>
/// <param name="Trial">The free trial this user can have ("3-day free trial"), or null.</param>
/// <param name="Currency">The store's currency code for <paramref name="Price"/> ("CAD"), or null.</param>
public record PlanOffer(string PlanId, string Price, decimal Amount, string Period, string? Trial, string? Currency = null)
{
    public bool IsYearly => Period == "year";

    /// <summary>The price with its currency spelled out ("$99.99 CAD"): "$" alone doesn't say which dollar.</summary>
    public string PriceWithCurrency =>
        string.IsNullOrEmpty(Currency) || Price.Contains(Currency, StringComparison.OrdinalIgnoreCase)
            ? Price
            : $"{Price} {Currency}";
}

/// <param name="Token">The purchase token (Google Play) or transaction id (App Store); null when it didn't go through.</param>
/// <param name="Error">Why not, ready to show; null when it went through or was cancelled.</param>
public record StorePurchase(string? Token, string? PlanId, string? Error = null)
{
    public bool Succeeded => Token != null;
}

/// <summary>Windows and Mac: nothing to buy here.</summary>
public class NoStoreBilling : IStoreBilling
{
    public string? Store => null;
    public string? StoreName => null;
    public Task<IReadOnlyList<PlanOffer>> GetOffersAsync() => Task.FromResult<IReadOnlyList<PlanOffer>>([]);
    public Task<StorePurchase> PurchaseAsync(string planId, string accountId) => Task.FromResult(new StorePurchase(null, planId));
    public Task<StorePurchase?> GetUnclaimedAsync() => Task.FromResult<StorePurchase?>(null);
    public Task<IReadOnlyList<StorePurchase>> RestoreAsync() => Task.FromResult<IReadOnlyList<StorePurchase>>([]);
}
