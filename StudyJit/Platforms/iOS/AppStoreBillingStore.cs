using System.Diagnostics;
using Foundation;
using StudyJit.Models;
using StudyJit.Services.Pro;
using StoreKit;

namespace StudyJit;

/// <summary>
/// StudyJit Pro through the App Store (StoreKit; .NET binds StoreKit 1), ported from BudgetBuddy's (itself Gym
/// Book's, which passed App Review). The plans are two auto-renewable subscriptions in one group in App Store Connect,
/// <see cref="ProProducts.MonthlyProductId"/> and <see cref="ProProducts.YearlyProductId"/>; a free trial is a
/// subscription's introductory offer. The server checks each transaction with the App Store Server API, and the account's
/// id goes with each payment (its appAccountToken). Watching the payment queue from launch (MauiProgram), so a
/// transaction that finished while the app was closed is finished here too, as Apple requires; with no products there
/// are never any, and it stays silent.
/// </summary>
public class AppStoreBillingStore : IStoreBilling
{
    readonly Observer _observer;
    // The App Store's products for this storefront; read and written from StoreKit's threads too, so under the lock.
    readonly Dictionary<string, SKProduct> _products = [];
    readonly Lock _productsLock = new();

    public AppStoreBillingStore()
    {
        // The App Store account's country changed: its prices (and currency) are another country's, so ask again.
        _observer = new Observer(() => { lock (_productsLock) _products.Clear(); });
        SKPaymentQueue.DefaultQueue.AddTransactionObserver(_observer);
    }

    bool TryGetProduct(string id, out SKProduct product)
    {
        lock (_productsLock)
            return _products.TryGetValue(id, out product!);
    }

    public string? Store => "AppStore";
    public string? StoreName => "the App Store";

    public async Task<IReadOnlyList<PlanOffer>> GetOffersAsync()
    {
        try
        {
            await LoadProductsAsync();
            var offers = new List<PlanOffer>();
            foreach (var id in ProProducts.Plans)
            {
                if (!TryGetProduct(id, out var product))
                    continue;
                var trial = product.IntroductoryPrice is { PaymentMode: SKProductDiscountPaymentMode.FreeTrial } intro ? TrialText(intro.SubscriptionPeriod) : null;
                offers.Add(new PlanOffer(id, Price(product), (decimal)product.Price.DoubleValue,
                    product.SubscriptionPeriod?.Unit == SKProductPeriodUnit.Year ? "year" : "month", trial,
                    product.PriceLocale.CurrencyCode));
            }
            return offers;
        }
        catch (Exception e)
        {
            Debug.WriteLine($"[AppStore] Couldn't load the plans: {e}");
            return [];
        }
    }

    public async Task<StorePurchase> PurchaseAsync(string planId, string accountId)
    {
        try
        {
            if (!SKPaymentQueue.CanMakePayments)
                return new StorePurchase(null, planId, "Purchases are turned off on this device (Settings › Screen Time › Content & Privacy Restrictions).");
            if (!TryGetProduct(planId, out _))
                await LoadProductsAsync();
            if (!TryGetProduct(planId, out var product))
                return new StorePurchase(null, planId, "That plan isn't available from the App Store right now. Please try again later.");

            var payment = SKMutablePayment.PaymentWithProduct(product);
            payment.ApplicationUsername = accountId;
            var transactionId = await _observer.BuyAsync(planId, () => SKPaymentQueue.DefaultQueue.AddPayment(payment));
            return new StorePurchase(transactionId, planId);
        }
        catch (StoreKitException e)
        {
            return new StorePurchase(null, planId, e.Message);
        }
        catch (Exception e)
        {
            Debug.WriteLine($"[AppStore] Purchase failed: {e}");
            return new StorePurchase(null, planId, "Something went wrong with the App Store. Please try again.");
        }
    }

    public Task<StorePurchase?> GetUnclaimedAsync() => Task.FromResult(_observer.TakeUnclaimed().LastOrDefault());

    public async Task<IReadOnlyList<StorePurchase>> RestoreAsync()
    {
        var restored = await _observer.RestoreAsync(() => SKPaymentQueue.DefaultQueue.RestoreCompletedTransactions());
        // The server finds a subscription by any one of its transactions.
        return [.. restored.DistinctBy(r => r.PlanId)];
    }

    async Task LoadProductsAsync()
    {
        var done = new TaskCompletionSource<SKProductsResponse>();
        var request = new SKProductsRequest(new NSSet<NSString>(ProProducts.Plans.Select(id => new NSString(id)).ToArray()))
        {
            Delegate = new ProductsDelegate(done),
        };
        request.Start();
        var response = await done.Task;
        // A full answer replaces what was saved (an empty one, from a network error, keeps it).
        lock (_productsLock)
        {
            if (response.Products is { Length: > 0 })
                _products.Clear();
            foreach (var product in response.Products ?? [])
                _products[product.ProductIdentifier] = product;
        }
        // Unknown ids: the Paid Apps agreement isn't active, or the ids differ from App Store Connect's.
        if (response.InvalidProducts is { Length: > 0 } invalid)
            Debug.WriteLine($"[AppStore] Unknown product ids: {string.Join(", ", invalid)}");
    }

    static string Price(SKProduct product)
    {
        var format = new NSNumberFormatter { NumberStyle = NSNumberFormatterStyle.Currency, Locale = product.PriceLocale };
        return format.StringFromNumber(product.Price) ?? product.Price.ToString();
    }

    static string TrialText(SKProductSubscriptionPeriod period) => period.Unit switch
    {
        SKProductPeriodUnit.Day => $"{period.NumberOfUnits}-day free trial",
        SKProductPeriodUnit.Week => $"{period.NumberOfUnits}-week free trial",
        SKProductPeriodUnit.Month => $"{period.NumberOfUnits}-month free trial",
        _ => $"{period.NumberOfUnits}-year free trial",
    };

    sealed class StoreKitException(string message) : Exception(message);

    sealed class ProductsDelegate(TaskCompletionSource<SKProductsResponse> done) : SKProductsRequestDelegate
    {
        public override void ReceivedResponse(SKProductsRequest request, SKProductsResponse response) => done.TrySetResult(response);

        public override void RequestFailed(SKRequest request, NSError error) =>
            done.TrySetException(new StoreKitException($"Couldn't reach the App Store. {error.LocalizedDescription}"));
    }

    // The payment queue's events, handed to the purchase or restore waiting for them.
    sealed class Observer(Action storefrontChanged) : SKPaymentTransactionObserver
    {
        // May come off the main thread.
        public override void DidChangeStorefront(SKPaymentQueue queue) => storefrontChanged();

        readonly Lock _lock = new();
        TaskCompletionSource<string?>? _buy;
        string? _buying;
        TaskCompletionSource<List<StorePurchase>>? _restore;
        readonly List<StorePurchase> _restored = [];
        // Finished while nothing was waiting (Ask to Buy approved, a renewal): the Pro page sends it to the server.
        readonly List<StorePurchase> _unclaimed = [];

        public Task<string?> BuyAsync(string planId, Action start)
        {
            _buy = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            _buying = planId;
            start();
            return _buy.Task;
        }

        public List<StorePurchase> TakeUnclaimed()
        {
            lock (_lock)
            {
                List<StorePurchase> taken = [.. _unclaimed];
                _unclaimed.Clear();
                return taken;
            }
        }

        public Task<List<StorePurchase>> RestoreAsync(Action start)
        {
            _restore = new TaskCompletionSource<List<StorePurchase>>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_lock)
            {
                _restored.Clear();
                _restored.AddRange(_unclaimed);
                _unclaimed.Clear();
            }
            start();
            return _restore.Task;
        }

        public override void UpdatedTransactions(SKPaymentQueue queue, SKPaymentTransaction[] transactions)
        {
            foreach (var t in transactions)
            {
                var id = t.TransactionIdentifier;
                var product = t.Payment.ProductIdentifier;
                switch (t.TransactionState)
                {
                    case SKPaymentTransactionState.Purchased:
                        queue.FinishTransaction(t);
                        if (_buy != null && product == _buying)
                        {
                            _buy.TrySetResult(id);
                            _buy = null;
                        }
                        else if (id != null)
                            lock (_lock)
                                _unclaimed.Add(new StorePurchase(id, product));
                        break;
                    case SKPaymentTransactionState.Restored:
                        queue.FinishTransaction(t);
                        if (id != null)
                            lock (_lock)
                                (_restore != null ? _restored : _unclaimed).Add(new StorePurchase(id, product));
                        break;
                    case SKPaymentTransactionState.Failed:
                        queue.FinishTransaction(t);
                        if (_buy != null && product == _buying)
                        {
                            if (t.Error != null && t.Error.Code == (int)SKError.PaymentCancelled)
                                _buy.TrySetResult(null);
                            else
                                _buy.TrySetException(new StoreKitException(t.Error?.LocalizedDescription ?? "The purchase didn't go through."));
                            _buy = null;
                        }
                        break;
                    case SKPaymentTransactionState.Deferred:
                        _buy?.TrySetException(new StoreKitException("Your purchase is waiting for approval (Ask to Buy). Pro starts once it's approved."));
                        _buy = null;
                        break;
                }
            }
        }

        public override void RestoreCompletedTransactionsFinished(SKPaymentQueue queue)
        {
            List<StorePurchase> restored;
            lock (_lock)
                restored = [.. _restored];
            _restore?.TrySetResult(restored);
            _restore = null;
        }

        public override void RestoreCompletedTransactionsFailedWithError(SKPaymentQueue queue, NSError error)
        {
            _restore?.TrySetException(new StoreKitException($"Couldn't restore purchases. {error.LocalizedDescription}"));
            _restore = null;
        }
    }
}
