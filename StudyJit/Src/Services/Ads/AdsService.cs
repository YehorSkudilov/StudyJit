using CommunityToolkit.Mvvm.ComponentModel;
using StudyJit.Models;
using StudyJit.Services.Pro;

namespace StudyJit.Services.Ads;

/// <summary>
/// Google AdMob on this platform (Android; <see cref="NoAdPlatform"/> elsewhere): asking for consent where the law needs
/// it (Google's consent form), starting the SDK, and rewarded ads. Native ad cards are <see cref="Controls.AdCard"/>,
/// drawn by the platform's handler. As in Gym Book.
/// </summary>
public interface IAdPlatform
{
    /// <summary>This platform shows ads at all.</summary>
    bool IsSupported { get; }

    /// <summary>Asks for consent if needed (once; the form remembers), then starts the SDK. True when ads may be asked for.</summary>
    Task<bool> StartAsync();

    /// <summary>The user's region needs a way to change their consent (Profile › Ad privacy choices).</summary>
    bool PrivacyOptionsRequired { get; }

    Task ShowPrivacyOptionsAsync();

    /// <summary>
    /// Shows a rewarded ad, <paramref name="token"/> sent with it for the API (AdMob's server-side verification). True once
    /// the user watched enough to earn it; the API grants it when AdMob tells it.
    /// </summary>
    Task<bool> ShowRewardedAsync(string unit, string token);
}

/// <summary>How a rewarded ad went.</summary>
public enum AdOutcome
{
    /// <summary>No ad could be shown, or it was closed before the end.</summary>
    None,
    /// <summary>Watched to the end; the generations it earns haven't reached the account yet, but they will.</summary>
    OnItsWay,
    /// <summary>The generations are there to be used (the next AI request takes one).</summary>
    Granted,
}

/// <summary>iPhone, iPad, Windows, the Mac: no ads (yet, on iPhone: see Platforms/Android/AndroidAds.cs).</summary>
public sealed class NoAdPlatform : IAdPlatform
{
    public bool IsSupported => false;
    public Task<bool> StartAsync() => Task.FromResult(false);
    public bool PrivacyOptionsRequired => false;
    public Task ShowPrivacyOptionsAsync() => Task.CompletedTask;
    public Task<bool> ShowRewardedAsync(string unit, string token) => Task.FromResult(false);
}

/// <summary>
/// Ads for people without Pro, as in Gym Book: native ad cards on the screens people browse (never while studying), each
/// with a link to Pro, and rewarded ads that give another AI generation once the month's free ones are used. What to show
/// comes from the API (api/ads, set in the web admin's Settings), so ads can be switched off or tuned without an update;
/// until it answers, and offline, none are shown.
/// </summary>
public partial class AdsService(ApiClient api, IAdPlatform platform, ProService pro) : ObservableObject
{
    AdsResponse? _status;
    bool _started;
    bool _canRequest;
    Task? _starting;

    /// <summary>Native ad cards can be asked for now (ads on, no Pro, past the first days, consent settled, a unit).</summary>
    [ObservableProperty]
    public partial bool ShowCards { get; set; }

    /// <summary>
    /// This user gets ad cards (phone, ads on, no Pro, past the first days), whether or not an ad can load now:
    /// <see cref="Controls.AdCard"/> offers Pro in the card's place when none does (when there's Pro to offer).
    /// </summary>
    [ObservableProperty]
    public partial bool ShowPromo { get; set; }

    /// <summary>The native ad unit, for <see cref="Controls.AdCard"/>.</summary>
    [ObservableProperty]
    public partial string NativeUnit { get; set; } = "";

    public bool IsSupported => platform.IsSupported;

    /// <summary>Pro can be offered in an ad's place: there's Pro (the server's switch).</summary>
    public bool CanOfferPro => pro.IsEnabled;

    /// <summary>This user gets ads (phone, ads on, no Pro), whether or not one is on screen: the Pro page's "No ads" row.</summary>
    public bool ShowsAds => platform.IsSupported && _status is { Show: true };

    /// <summary>Ad privacy choices are offered in Profile (Google's consent form says the user's region needs it).</summary>
    public bool PrivacyOptionsRequired => _started && platform.PrivacyOptionsRequired;

    bool InGrace => _status is { AccountCreatedAt: { } created, GraceDays: > 0 } s && DateTimeOffset.UtcNow < created.AddDays(s.GraceDays);

    /// <summary>
    /// Asks the API what to show, then (the first time ads are on) asks for consent and starts the SDK. Called when the app
    /// comes up and back, and when Pro changes. Never throws.
    /// </summary>
    public async Task RefreshAsync()
    {
        if (!platform.IsSupported)
            return;
        if (pro.HasOwnPro)
        {
            _status = null;
            Update();
            return;
        }
        if (await api.AdsAsync(DeviceInfo.Platform == DevicePlatform.Android ? "android" : "ios") is { } status)
            _status = status;
        if (_status is { Show: true } && !_started)
            await StartAsync();
        Update();
    }

    Task StartAsync() => _starting ??= Task.Run(async () =>
    {
        try
        {
            _canRequest = await MainThread.InvokeOnMainThreadAsync(platform.StartAsync);
        }
        catch (Exception e)
        {
            System.Diagnostics.Debug.WriteLine($"Starting ads failed: {e}");
        }
        _started = true;
        OnPropertyChanged(nameof(PrivacyOptionsRequired));
    });

    void Update()
    {
        var promo = _status is { Show: true } && !InGrace && !pro.HasOwnPro;
        var show = promo && _canRequest && _status!.NativeUnit.Length > 0;
        MainThread.BeginInvokeOnMainThread(() =>
        {
            NativeUnit = _status?.NativeUnit ?? "";
            ShowCards = show;
            ShowPromo = promo;
        });
    }

    public Task ShowPrivacyOptionsAsync() => platform.ShowPrivacyOptionsAsync();

    // ---- Rewarded ads: another AI generation for people without Pro ----

    /// <summary>AI generations left from ads already watched.</summary>
    public int Credits => _status?.Credits ?? 0;

    /// <summary>
    /// The generations one ad would give: the server offers it (ads on, Pro required, ads left today, a unit). Whether one
    /// can load now is only known by trying (<see cref="EarnAsync"/>).
    /// </summary>
    public int Reward => platform.IsSupported && _status is { Show: true, RewardedLeftToday: > 0 } s && s.RewardedUnit.Length > 0 ? s.RewardGenerations : 0;

    /// <summary>
    /// Shows a rewarded ad and waits a little for the API to grant it (AdMob tells the API, usually within seconds).
    /// </summary>
    public async Task<AdOutcome> EarnAsync()
    {
        await RefreshAsync();
        if (_status is not { } status || Reward == 0)
            return AdOutcome.None;
        if (!_started)
            await StartAsync();
        if (!_canRequest)
            return AdOutcome.None;
        var before = Credits;
        if (await api.StartAdRewardAsync() is not { } token)
            return AdOutcome.None;
        if (!await platform.ShowRewardedAsync(status.RewardedUnit, token.Token))
            return AdOutcome.None;
        // AdMob calls the API on its own; asked a few times until it shows up.
        for (var i = 0; i < 5; i++)
        {
            await Task.Delay(i == 0 ? 1000 : 1500);
            await RefreshAsync();
            if (Credits > before)
                return AdOutcome.Granted;
        }
        return AdOutcome.OnItsWay;
    }
}
