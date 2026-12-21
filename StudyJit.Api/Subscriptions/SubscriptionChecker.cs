using Microsoft.EntityFrameworkCore;
using StudyJit.Api.Data;

namespace StudyJit.Api.Subscriptions;

/// <summary>
/// Every few hours (Subscriptions__CheckHours, 6 by default), asks the stores again about every subscription still in
/// force, so a refund, a renewal or a lapsed payment reaches the database without store notifications. Quiet while
/// neither store is set up or there's nothing to check.
/// </summary>
public class SubscriptionChecker(IServiceScopeFactory scopes, IConfiguration config, ILogger<SubscriptionChecker> log) : BackgroundService
{
    static readonly string[] CheckedStates = ["ACTIVE", "IN_GRACE_PERIOD", "CANCELED", "ON_HOLD", "PAUSED"];

    // The stores have their own quotas: one subscription every two seconds.
    static readonly TimeSpan Spacing = TimeSpan.FromSeconds(2);

    TimeSpan Interval => TimeSpan.FromHours(Math.Clamp(config.GetValue("Subscriptions:CheckHours", 6.0), 0.25, 48));

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        // Out of the way of startup (migrations, the first requests).
        try
        {
            await Task.Delay(TimeSpan.FromMinutes(2), stop);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        while (!stop.IsCancellationRequested)
        {
            try
            {
                await CheckAllAsync(stop);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                log.LogWarning(e, "Checking subscriptions with the stores failed");
            }
            try
            {
                await Task.Delay(Interval, stop);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    async Task CheckAllAsync(CancellationToken stop)
    {
        List<(string UserId, string Token, string Provider)> due;
        using (var scope = scopes.CreateScope())
        {
            var play = scope.ServiceProvider.GetRequiredService<GooglePlayBilling>();
            var appStore = scope.ServiceProvider.GetRequiredService<AppStoreBilling>();
            if (!play.IsConfigured && !appStore.IsConfigured)
                return;

            if (play.IsConfigured)
            {
                try
                {
                    var ended = await play.EndVoidedAsync(DateTimeOffset.UtcNow - Interval - TimeSpan.FromHours(1), stop);
                    if (ended > 0)
                        log.LogInformation("Ended {Count} refunded Google Play subscriptions", ended);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    log.LogWarning(e, "Couldn't read Google Play's refunds");
                }
            }

            var db = scope.ServiceProvider.GetRequiredService<ApiDbContext>();
            var providers = new List<string>();
            if (play.IsConfigured)
                providers.Add(GooglePlayBilling.Provider);
            if (appStore.IsConfigured)
                providers.Add(AppStoreBilling.Provider);
            due = (await db.Subscriptions
                    .Where(s => providers.Contains(s.Provider) && CheckedStates.Contains(s.State))
                    .Select(s => new { s.UserId, s.PurchaseToken, s.Provider })
                    .ToListAsync(stop))
                .Select(s => (s.UserId, s.PurchaseToken, s.Provider)).ToList();
        }

        foreach (var (userId, token, provider) in due)
        {
            using var scope = scopes.CreateScope();
            try
            {
                if (provider == AppStoreBilling.Provider)
                    await scope.ServiceProvider.GetRequiredService<AppStoreBilling>().VerifyAsync(userId, token, stop);
                else
                    await scope.ServiceProvider.GetRequiredService<GooglePlayBilling>().VerifyAsync(userId, token, stop);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                log.LogWarning(e, "Couldn't check a {Provider} subscription of {User}", provider, userId);
            }
            await Task.Delay(Spacing, stop);
        }
    }
}
