using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StudyJit.Models;
using StudyJit.Services;
using StudyJit.Services.Ads;
using StudyJit.Services.Pro;

namespace StudyJit.ViewModels;

/// <summary>A plan's card: the store's price, the yearly saving, the free trial and its button.</summary>
public class PlanCard
{
    public string Title { get; init; } = "";
    public string Price { get; init; } = "";
    public string? Badge { get; init; }
    public string? Trial { get; init; }
    public bool IsYearly { get; init; }
    public string ButtonText { get; init; } = "";
    public System.Windows.Input.ICommand? BuyCommand { get; init; }
    public bool HasBadge => Badge != null;
    public bool HasTrial => Trial != null;
}

/// <summary>One row of the Free | Pro list.</summary>
public record FeatureRow(string Text, bool Free)
{
    public bool NotFree => !Free;
}

/// <summary>
/// Profile › StudyJit Pro: its status, what Free and Pro each have, the two plans (yearly first, with what it saves),
/// restore and manage. Also what App Review checks: the store's price by each button, Restore purchases, the auto-renewal
/// terms and a link to the Terms of Use (guideline 3.1.2). Only offered while Pro is on (the server's switch); while Pro is
/// free for everyone the plans still show under a note saying so. Pro is the account's, so it works on every device signed
/// in to it and on the website. As in Gym Book and My Recipe Book.
/// </summary>
public partial class ProViewModel(ProService pro, DialogService dialogs, AdsService ads) : BaseViewModel
{
    const string AppleEula = "https://www.apple.com/legal/internet-services/itunes/dev/stdeula/";

    [ObservableProperty]
    public partial string StatusText { get; set; } = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDetail))]
    public partial string? DetailText { get; set; }

    public bool HasDetail => !string.IsNullOrEmpty(DetailText);
    [ObservableProperty]
    public partial bool IsActive { get; set; }
    [ObservableProperty]
    public partial bool FreeForEveryone { get; set; }
    [ObservableProperty]
    public partial bool CanManage { get; set; }
    [ObservableProperty]
    public partial bool ShowPlans { get; set; }
    [ObservableProperty]
    public partial bool PlansMissing { get; set; }
    [ObservableProperty]
    public partial bool CanRestore { get; set; }
    [ObservableProperty]
    public partial bool SignedOut { get; set; }
    [ObservableProperty]
    public partial string FinePrint { get; set; } = "";
    [ObservableProperty]
    public partial bool Busy { get; set; }

    public ObservableCollection<PlanCard> Plans { get; } = [];
    /// <summary>The plans' rows, and "No ads" while this user gets ads (Services/Ads).</summary>
    public IReadOnlyList<FeatureRow> Features { get; } =
    [
        new("Courses, files and every study mode", true),
        new("Studying offline", true),
        new("A few AI study sets and exams a month", true),
        new("Unlimited AI study sets and exams", false),
        new("Regenerate sets whenever you like", false),
        .. ads.ShowsAds ? [new FeatureRow("No ads", false)] : Array.Empty<FeatureRow>(),
    ];

    public string Name => ProProducts.Name;

    /// <summary>The free AI generations left this month, for a free user while Pro is required; null otherwise.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFreeLeft))]
    public partial string? FreeLeftText { get; set; }

    public bool HasFreeLeft => FreeLeftText != null;

    IReadOnlyList<PlanOffer>? _offers;
    bool _purchasing;

    IStoreBilling Store => pro.Store;

    protected override async Task OnAppearingAsync()
    {
        Show();
        await Task.WhenAll(LoadStatusAsync(), LoadOffersAsync());
        await ClaimUnclaimedAsync();
    }

    public override Task RefreshAsync() => OnAppearingAsync();

    async Task LoadStatusAsync()
    {
        try
        {
            await pro.RefreshStatusAsync();
        }
        catch (ApiException)
        {
            // Offline: what was known stays.
        }
        Show();
    }

    // Asked every time (the store account's country, so its prices, can change while the app is open); an empty answer
    // (offline) keeps the plans already showing.
    async Task LoadOffersAsync()
    {
        if (Store.Store != null)
        {
            var fresh = await Store.GetOffersAsync();
            if (fresh.Count > 0 || _offers is not { Count: > 0 })
                _offers = fresh;
        }
        Show();
    }

    // A purchase the store finished with nothing waiting for it (Ask to Buy approved, the app closed mid-purchase).
    async Task ClaimUnclaimedAsync()
    {
        if (Store.Store == null || pro.AccountId == null || pro.HasOwnPro)
            return;
        try
        {
            if (pro.Unchecked is { } kept)
                await pro.VerifyAsync(kept);
            if (!pro.HasOwnPro && await Store.GetUnclaimedAsync() is { Token: { } token })
                await pro.VerifyAsync(token);
        }
        catch (ApiException)
        {
        }
        Show();
    }

    bool CanBuy => !pro.HasOwnPro && Store.Store != null;

    void Show()
    {
        var status = pro.Status;
        SignedOut = pro.AccountId == null;
        IsActive = pro.HasOwnPro || status is { FreeForEveryone: true };
        FreeForEveryone = status is { FreeForEveryone: true };
        StatusText = pro.HasOwnPro ? "Active" : FreeForEveryone ? "Free for everyone right now" : SignedOut ? "Not signed in" : "Not subscribed";
        DetailText = pro.HasOwnPro
            ? status!.GrantedUntil is { } granted
                ? granted.Year >= 9999 ? "Given to you by StudyJit" : $"Given to you until {granted.ToLocalTime():MMM d, yyyy}"
                : ExpiryText(status.Subscription)
            : null;
        FreeLeftText = status is { Active: false, FreeGenerations: > 0 } free
            ? $"{free.FreeGenerationsLeft} of {free.FreeGenerations} free AI generations left this month"
              + (ads.Credits > 0 ? $", plus {ads.Credits} from ads" : "")
            : null;
        CanManage = pro.HasOwnPro && ManageUrl(status!.Subscription) != null;

        Plans.Clear();
        var offers = _offers ?? [];
        // Once the store has answered: both plans, yearly first. One the store has no price for (not set up there yet)
        // shows "N/A", and its button is off.
        if (CanBuy && _offers != null)
        {
            var monthly = offers.FirstOrDefault(o => !o.IsYearly);
            foreach (var yearly in new[] { true, false })
            {
                var offer = offers.FirstOrDefault(o => o.IsYearly == yearly);
                var period = yearly ? "year" : "month";
                var savings = yearly && offer != null ? Savings(offer, monthly) : null;
                Plans.Add(new PlanCard
                {
                    Title = yearly ? "Yearly" : "Monthly",
                    Price = $"{offer?.PriceWithCurrency ?? "N/A"} / {offer?.Period ?? period}",
                    IsYearly = yearly,
                    Badge = yearly ? (savings is { } p ? $"Best value · Save {p}%" : "Best value") : null,
                    Trial = offer?.Trial == null ? null : $"{char.ToUpper(offer.Trial[0])}{offer.Trial[1..]}, then {offer.PriceWithCurrency} / {offer.Period}",
                    ButtonText = offer?.Trial != null ? "Start the free trial" : yearly ? "Subscribe yearly" : "Subscribe monthly",
                    BuyCommand = offer != null
                        ? new AsyncRelayCommand(() => BuyAsync(offer.PlanId))
                        : new AsyncRelayCommand(() => Task.CompletedTask, () => false),
                });
            }
        }
        ShowPlans = Plans.Count > 0;
        PlansMissing = false;
        CanRestore = CanBuy;

        var prices = string.Join(" or ", offers.Select(o => $"{o.PriceWithCurrency} per {o.Period}"));
        FinePrint = Store.StoreName == null
            ? "Pro can't be bought on this device. Subscribe on your phone or tablet: it's kept in your account, so it works here too once you sign in."
            : $"{ProProducts.Name} is a subscription billed through {Store.StoreName}{(prices.Length > 0 ? $": {prices}" : "")}. " +
              "It renews automatically for the same period and price unless it's cancelled at least 24 hours before the end of the " +
              $"current period, and is charged to your {(Store.Store == "AppStore" ? "Apple ID" : "Google")} account. " +
              "Manage or cancel it any time from Manage subscription.";
    }

    static int? Savings(PlanOffer yearly, PlanOffer? monthly)
    {
        if (monthly is not { Amount: > 0 } || yearly.Amount <= 0)
            return null;
        var percent = (int)Math.Round((1 - yearly.Amount / (monthly.Amount * 12)) * 100);
        return percent > 0 ? percent : null;
    }

    static string? ExpiryText(SubscriptionInfo? sub) => sub?.ExpiresAt is not { } expires
        ? null
        : sub.AutoRenewing
            ? $"Renews {expires.ToLocalTime():MMM d, yyyy}"
            : $"Cancelled: Pro until {expires.ToLocalTime():MMM d, yyyy}";

    // The store it was bought in, not this device's: Premium bought on Android shows here on an iPhone too.
    static string? ManageUrl(SubscriptionInfo? sub) => sub?.Provider switch
    {
        "AppStore" => "https://apps.apple.com/account/subscriptions",
        "GooglePlay" => $"https://play.google.com/store/account/subscriptions?sku={sub.ProductId}&package={AppInfo.Current.PackageName}",
        _ => null,
    };

    async Task BuyAsync(string planId)
    {
        if (_purchasing)
            return;
        if (pro.AccountId == null || pro.AccountId is not { } account)
        {
            await dialogs.Alert("Sign in first", $"{ProProducts.Name} is kept in your account, so it works on all your devices. Sign in, then come back here.");
            return;
        }
        _purchasing = true;
        Busy = true;
        try
        {
            var purchase = await Store.PurchaseAsync(planId, account);
            if (!purchase.Succeeded)
            {
                // The purchase sheet showed the store's current price: match it.
                _ = LoadOffersAsync();
                if (purchase.Error != null)
                    await dialogs.Alert("Purchase not completed", purchase.Error);
                return;
            }
            await pro.VerifyAsync(purchase.Token!);
            Show();
            if (pro.HasOwnPro)
                await dialogs.Alert($"Welcome to {ProProducts.Name}", "Unlimited AI study sets and exams, and no ads. Thanks for supporting StudyJit.");
        }
        catch (ApiException e)
        {
            // The store took the payment but the server couldn't confirm it yet: it's sent again next time this page opens.
            await dialogs.Alert("Couldn't finish the purchase", e.Message);
        }
        finally
        {
            _purchasing = false;
            Busy = false;
        }
    }

    [RelayCommand]
    async Task Restore()
    {
        if (_purchasing || Store.Store is not { } store)
            return;
        if (pro.AccountId == null)
        {
            await dialogs.Alert("Sign in first", "Sign in, then restore your purchases here.");
            return;
        }
        _purchasing = true;
        Busy = true;
        try
        {
            var purchases = await Store.RestoreAsync();
            string? refused = null;
            foreach (var purchase in purchases.Where(p => p.Succeeded))
            {
                try
                {
                    await pro.VerifyAsync(purchase.Token!);
                    if (pro.HasOwnPro)
                        break;
                }
                catch (ApiException e)
                {
                    refused = e.Message;
                }
            }
            Show();
            if (!pro.HasOwnPro)
                await dialogs.Alert("Nothing to restore", refused ?? (purchases.Count == 0
                    ? $"No {ProProducts.Name} subscription was found for this {(store == "AppStore" ? "Apple ID" : "Google account")}."
                    : "Your subscription was found, but it isn't active any more."));
        }
        catch (Exception e)
        {
            await dialogs.Alert("Couldn't restore purchases", e.Message);
        }
        finally
        {
            _purchasing = false;
            Busy = false;
        }
    }

    [RelayCommand]
    Task Manage() => ManageUrl(pro.Status?.Subscription) is { } url ? Launcher.Default.OpenAsync(url) : Task.CompletedTask;

    [RelayCommand]
    static Task Terms() => Browser.Default.OpenAsync(AppleEula, BrowserLaunchMode.SystemPreferred);
}
