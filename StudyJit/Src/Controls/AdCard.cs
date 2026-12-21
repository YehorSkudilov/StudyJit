using System.ComponentModel;
using StudyJit.Services.Ads;

namespace StudyJit.Controls;

/// <summary>
/// The native view a native ad is drawn in (the platform's AdSlotHandler: AdMob's native ad view, laid out like the app's
/// cards). Says whether an ad came (<see cref="Report"/>).
/// </summary>
public class AdSlot : View
{
    public required string Unit { get; init; }

    public event Action<bool>? Result;

    /// <summary>From the handler: an ad loaded (true) or none came (false).</summary>
    public void Report(bool loaded) => Result?.Invoke(loaded);
}

/// <summary>
/// A native ad card for people without Pro, on screens people browse (never while studying), with "Remove ads with
/// Pro" under it, as in Gym Book. When no ad can be shown (none came, or ads can't be asked for on this device now), a
/// card saying ads aren't available and offering Pro takes its place, so nobody sees a blank gap or a silent failure
/// (no card at all while there's no Pro to offer). Takes no room when ads are off (Pro, the first days, iPhone,
/// Windows and the Mac). Just put it in a layout: <c>&lt;controls:AdCard /&gt;</c>.
/// </summary>
public class AdCard : ContentView
{
    // The card's parts (the handler lays it out with these), and the whole: padding, header, media, footer, gaps.
    public const double HeaderHeight = 44;
    public const double MediaHeight = 170;
    public const double FooterHeight = 40;
    public const double CardHeight = 14 + HeaderHeight + 10 + MediaHeight + 10 + FooterHeight + 14;

    AdsService? _ads;
    AdSlot? _slot;
    bool _promo;

    public AdCard()
    {
        IsVisible = false;
        Loaded += (_, _) => Attach();
        Unloaded += (_, _) => Detach();
    }

    void Attach()
    {
        _ads ??= IPlatformApplication.Current?.Services.GetService<AdsService>();
        if (_ads == null || !_ads.IsSupported)
            return;
        _ads.PropertyChanged -= OnAdsChanged;
        _ads.PropertyChanged += OnAdsChanged;
        Update();
    }

    void Detach()
    {
        if (_ads != null)
            _ads.PropertyChanged -= OnAdsChanged;
        Clear();
    }

    void OnAdsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AdsService.ShowCards) or nameof(AdsService.NativeUnit) or nameof(AdsService.ShowPromo))
            MainThread.BeginInvokeOnMainThread(Update);
    }

    void Update()
    {
        if (_ads is not { ShowPromo: true } ads)
        {
            Clear();
            return;
        }
        // Ads can't be asked for now (consent refused, the SDK didn't start, no unit): Pro in the card's place.
        if (!ads.ShowCards || ads.NativeUnit.Length == 0)
        {
            ShowPromoCard();
            return;
        }
        if (_slot?.Unit == ads.NativeUnit)
            return;
        Clear();
        _slot = new AdSlot { Unit = ads.NativeUnit, HeightRequest = CardHeight };
        _slot.Result += OnResult;
        // Hidden until the ad has come (or hasn't: then the Pro card).
        Content = new VerticalStackLayout { Spacing = 2, Children = { _slot, RemoveAdsLink() } };
    }

    void OnResult(bool loaded) => MainThread.BeginInvokeOnMainThread(() =>
    {
        if (loaded)
            IsVisible = true;
        else
            ShowPromoCard();
    });

    void ShowPromoCard()
    {
        if (_promo)
            return;
        Clear();
        if (_ads is not { CanOfferPro: true })
            return;
        _promo = true;
        var title = new Label { Text = "Ads aren't available right now", FontFamily = "OpenSansSemibold", FontSize = 16 };
        title.SetDynamicResource(Label.TextColorProperty, "TextPrimary");
        var text = new Label { Text = $"Get {Models.ProProducts.Name} for no ads and unlimited AI study sets, without watching anything.", FontSize = 13 };
        text.SetDynamicResource(Label.TextColorProperty, "TextSecondary");
        var button = new Button
        {
            Text = "See Pro",
            Style = (Style)Application.Current!.Resources["PrimaryButton"],
            Margin = new Thickness(0, 4, 0, 0),
        };
        button.Clicked += (_, _) => OpenPro();
        Content = new Border
        {
            Style = (Style)Application.Current.Resources["Card"],
            Content = new VerticalStackLayout { Spacing = 6, Children = { title, text, button } },
        };
        IsVisible = true;
    }

    View RemoveAdsLink()
    {
        var link = new Button
        {
            Text = "Remove ads with Pro",
            Style = (Style)Application.Current!.Resources["GhostButton"],
            FontSize = 13,
            HorizontalOptions = LayoutOptions.End,
            IsVisible = _ads?.CanOfferPro == true,
        };
        link.Clicked += (_, _) => OpenPro();
        return link;
    }

    static void OpenPro() => _ = Shell.Current?.GoToAsync(Routes.Pro);

    void Clear()
    {
        if (_slot != null)
            _slot.Result -= OnResult;
        _slot = null;
        _promo = false;
        Content = null;
        IsVisible = false;
    }
}
