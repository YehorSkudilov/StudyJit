using StudyJit.Models;

namespace StudyJit.Services.Pro;

/// <summary>
/// StudyJit Pro: whether there is any (the server says, from the web admin's "Subscriptions enabled"; off until an admin
/// turns it on), and the signed-in account's. While it's off nothing in the app mentions Pro. Pro is the account's, so it
/// works on every device signed in to it, and the website. As in Gym Book and My Recipe Book.
/// </summary>
public class ProService(ApiClient api, AuthSession session, IStoreBilling store)
{
    // The last answer, so Profile knows at once whether to show Pro (and never does before the server has said so).
    const string EnabledKey = "pro.enabled";

    public bool IsEnabled { get; private set; } = Preferences.Default.Get(EnabledKey, false);

    /// <summary>The account's Pro, once asked (signed in); null signed out or not asked yet.</summary>
    public SubscriptionStatusResponse? Status => session.IsSignedIn ? _status : null;

    SubscriptionStatusResponse? _status;

    /// <summary>Has Pro's features: there's no Pro, or it's free for everyone, or the account has it.</summary>
    public bool HasPro => !IsEnabled || Status is { Active: true };

    /// <summary>Subscribed or given Pro (not just free for everyone right now): no ads.</summary>
    public bool HasOwnPro => Status is { Active: true, FreeForEveryone: false };

    public IStoreBilling Store => store;

    /// <summary>Whether Pro is on, or the account's changed.</summary>
    public event EventHandler? Changed;

    /// <summary>The account's Pro from the server, quietly (offline or signed out, the last answer stands).</summary>
    public async Task RefreshQuietlyAsync()
    {
        try
        {
            await RefreshStatusAsync();
        }
        catch (Exception)
        {
            // Offline: asked again next time.
        }
    }

    /// <summary>The account's Pro from the server; throws <see cref="ApiException"/> when it can't be asked.</summary>
    public async Task<SubscriptionStatusResponse?> RefreshStatusAsync()
    {
        await session.EnsureLoadedAsync();
        if (!session.IsSignedIn)
            return Set(null);
        return Set(await api.SubscriptionStatusAsync());
    }

    /// <summary>A purchase from the store, for the server to check.</summary>
    public async Task<SubscriptionStatusResponse> VerifyAsync(string token)
    {
        var status = await api.VerifySubscriptionAsync(token, store.Store ?? throw new ApiException("Nothing can be bought on this device."));
        Set(status);
        return status;
    }

    SubscriptionStatusResponse? Set(SubscriptionStatusResponse? status)
    {
        _status = status;
        if (status != null && status.SubscriptionsEnabled != IsEnabled)
        {
            IsEnabled = status.SubscriptionsEnabled;
            Preferences.Default.Set(EnabledKey, IsEnabled);
        }
        Changed?.Invoke(this, EventArgs.Empty);
        return status;
    }

    /// <summary>The account's id, sent with a purchase; null signed out.</summary>
    public string? AccountId => session.UserId;
}
