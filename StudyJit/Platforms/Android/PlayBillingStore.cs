using System.Diagnostics;
using Android.BillingClient.Api;
using StudyJit.Models;
using StudyJit.Services.Pro;

namespace StudyJit;

/// <summary>
/// StudyJit Pro through Google Play Billing, as in BudgetBuddy: one subscription,
/// <see cref="ProProducts.PlayProductId"/>, with two base plans, one billed monthly and one yearly, told apart by their
/// billing period (so their ids don't matter). A free trial is an offer on a base plan in Play Console; Play only offers
/// it to people who haven't had one. Nothing here runs until the Pro page asks, which it only does while Pro is on.
/// </summary>
public class PlayBillingStore : IStoreBilling
{
    BillingClient? _client;
    TaskCompletionSource<StorePurchase>? _pending;

    // By plan id: the product and the offer bought for it, from the last GetOffersAsync.
    readonly Dictionary<string, (ProductDetails Details, ProductDetails.SubscriptionOfferDetails Offer)> _offers = [];

    public string? Store => "GooglePlay";
    public string? StoreName => "Google Play";

    async Task<BillingClient> ClientAsync()
    {
        if (_client is { IsReady: true })
            return _client;
        var builder = BillingClient.NewBuilder(Android.App.Application.Context)
            .EnablePendingPurchases(PendingPurchasesParams.NewBuilder().EnableOneTimeProducts().Build());
        builder.SetListener(OnPurchasesUpdated);
        _client = builder.Build();
        var result = await _client.StartConnectionAsync(() => { });
        if (result.ResponseCode != BillingResponseCode.Ok)
            throw new InvalidOperationException($"Couldn't connect to Google Play ({result.ResponseCode}).");
        return _client;
    }

    void OnPurchasesUpdated(BillingResult result, IList<Purchase>? purchases)
    {
        if (Interlocked.Exchange(ref _pending, null) is not { } pending)
            return;
        if (result.ResponseCode == BillingResponseCode.UserCancelled)
            pending.TrySetResult(new StorePurchase(null, null));
        else if (result.ResponseCode != BillingResponseCode.Ok || purchases is not { Count: > 0 })
            pending.TrySetResult(new StorePurchase(null, null, "The purchase didn't go through. Please try again."));
        else
            pending.TrySetResult(new StorePurchase(purchases[0].PurchaseToken, purchases[0].Products.FirstOrDefault()));
    }

    public async Task<IReadOnlyList<PlanOffer>> GetOffersAsync()
    {
        try
        {
            var client = await ClientAsync();
            var query = QueryProductDetailsParams.NewBuilder()
                .SetProductList([QueryProductDetailsParams.Product.NewBuilder()
                    .SetProductId(ProProducts.PlayProductId)
                    .SetProductType(BillingClient.ProductType.Subs)
                    .Build()])
                .Build();
            var answer = await client.QueryProductDetailsAsync(query);
            if (answer.Result.ResponseCode != BillingResponseCode.Ok ||
                answer.ProductDetails?.FirstOrDefault(p => p.ProductId == ProProducts.PlayProductId) is not { } details)
                return [];

            var offers = new List<PlanOffer>();
            foreach (var plan in ProProducts.Plans)
            {
                var period = plan == ProProducts.YearlyProductId ? "P1Y" : "P1M";
                if (ChooseOffer(details, period) is not { } offer)
                    continue;
                _offers[plan] = (details, offer);
                // The recurring price is the last phase; a free phase before it is the trial.
                var phases = offer.PricingPhases.PricingPhaseList;
                var recurring = phases.Last();
                var trial = phases.FirstOrDefault(p => p.PriceAmountMicros == 0);
                offers.Add(new PlanOffer(plan, recurring.FormattedPrice, recurring.PriceAmountMicros / 1_000_000m,
                    period == "P1Y" ? "year" : "month", trial == null ? null : TrialText(trial.BillingPeriod), recurring.PriceCurrencyCode));
            }
            return offers;
        }
        catch (Exception e)
        {
            Debug.WriteLine($"[Billing] Couldn't load the plans: {e}");
            return [];
        }
    }

    // The base plan billed every billingPeriod: its free-trial offer if this user can have one, else the plan itself.
    static ProductDetails.SubscriptionOfferDetails? ChooseOffer(ProductDetails details, string billingPeriod)
    {
        var options = details.GetSubscriptionOfferDetails()?
            .Where(o => o.PricingPhases.PricingPhaseList.LastOrDefault()?.BillingPeriod == billingPeriod)
            .ToList();
        if (options is not { Count: > 0 })
            return null;
        return options.FirstOrDefault(o => o.PricingPhases.PricingPhaseList.Any(p => p.PriceAmountMicros == 0))
               ?? options.FirstOrDefault(o => o.OfferId == null)
               ?? options[0];
    }

    public async Task<StorePurchase> PurchaseAsync(string planId, string accountId)
    {
        try
        {
            var client = await ClientAsync();
            if (!_offers.ContainsKey(planId))
                await GetOffersAsync();
            if (!_offers.TryGetValue(planId, out var chosen))
                return new StorePurchase(null, planId, "That plan isn't available on Google Play right now. Please try again later.");
            if (Platform.CurrentActivity is not { } activity)
                return new StorePurchase(null, planId, "Couldn't open Google Play. Please try again.");

            var flow = BillingFlowParams.NewBuilder()
                .SetProductDetailsParamsList([BillingFlowParams.ProductDetailsParams.NewBuilder()
                    .SetProductDetails(chosen.Details)
                    .SetOfferToken(chosen.Offer.OfferToken)
                    .Build()])
                .SetObfuscatedAccountId(accountId)
                .Build();
            var pending = new TaskCompletionSource<StorePurchase>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pending = pending;
            var launched = client.LaunchBillingFlow(activity, flow);
            if (launched.ResponseCode != BillingResponseCode.Ok)
            {
                _pending = null;
                return new StorePurchase(null, planId, "Couldn't open Google Play's payment screen. Please try again.");
            }
            return await pending.Task;
        }
        catch (Exception e)
        {
            _pending = null;
            Debug.WriteLine($"[Billing] Purchase failed: {e}");
            return new StorePurchase(null, planId, "Something went wrong with Google Play. Please try again.");
        }
    }

    public async Task<StorePurchase?> GetUnclaimedAsync()
    {
        try
        {
            var client = await ClientAsync();
            var result = await client.QueryPurchasesAsync(QueryPurchasesParams.NewBuilder().SetProductType(BillingClient.ProductType.Subs).Build());
            return result.Purchases?.FirstOrDefault() is { } purchase ? new StorePurchase(purchase.PurchaseToken, purchase.Products.FirstOrDefault()) : null;
        }
        catch (Exception e)
        {
            Debug.WriteLine($"[Billing] Couldn't read purchases: {e}");
            return null;
        }
    }

    public async Task<IReadOnlyList<StorePurchase>> RestoreAsync() => await GetUnclaimedAsync() is { } purchase ? [purchase] : [];

    // ISO 8601 periods: P3D, P1W, P1M.
    static string TrialText(string period)
    {
        var match = System.Text.RegularExpressions.Regex.Match(period, @"^P(\d+)([DWMY])$");
        if (!match.Success)
            return "Free trial";
        var unit = match.Groups[2].Value switch { "D" => "day", "W" => "week", "M" => "month", _ => "year" };
        return $"{match.Groups[1].Value}-{unit} free trial";
    }
}
