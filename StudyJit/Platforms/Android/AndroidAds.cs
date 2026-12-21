using Android.App;
using Android.Content;
using Android.Graphics.Drawables;
using Android.Views;
using Android.Widget;
using Google.Android.Gms.Ads;
using Google.Android.Gms.Ads.NativeAd;
using Google.Android.Gms.Ads.Rewarded;
using StudyJit.Controls;
using StudyJit.Services.Ads;
using Microsoft.Maui.Handlers;
using Microsoft.Maui.Platform;
using Xamarin.Google.UserMesssagingPlatform;
using AView = Android.Views.View;
using NativeAd = Google.Android.Gms.Ads.NativeAd.NativeAd;

namespace StudyJit;

/// <summary>
/// Google AdMob on Android (Xamarin.GooglePlayServices.Ads), with Google's consent form (User Messaging Platform) for the
/// regions that need one, as in Gym Book. The app's AdMob id is in AndroidManifest.xml (from the csproj's AdMobAndroidAppId).
/// </summary>
public sealed class AndroidAdPlatform : IAdPlatform
{
    IConsentInformation? _consent;

    public bool IsSupported => true;

    public bool PrivacyOptionsRequired =>
        _consent?.PrivacyOptionsRequirementStatus?.Equals(ConsentInformationPrivacyOptionsRequirementStatus.Required) == true;

    public async Task<bool> StartAsync()
    {
        if (Microsoft.Maui.ApplicationModel.Platform.CurrentActivity is not { } activity)
            return false;
        _consent = UserMessagingPlatform.GetConsentInformation(activity);
        var updated = new TaskCompletionSource();
        _consent.RequestConsentInfoUpdate(activity, new ConsentRequestParameters.Builder().Build(),
            new ConsentUpdated(() => updated.TrySetResult()), new ConsentUpdateFailed(() => updated.TrySetResult()));
        await updated.Task;
        // Shows the form only where it's needed and not answered yet.
        var answered = new TaskCompletionSource();
        UserMessagingPlatform.LoadAndShowConsentFormIfRequired(activity, new FormDismissed(() => answered.TrySetResult()));
        await answered.Task;
        if (!_consent.CanRequestAds())
            return false;
        // Google asks for it to start off the UI thread.
        await Task.Run(() => MobileAds.Initialize(activity.ApplicationContext!));
        return true;
    }

    public Task ShowPrivacyOptionsAsync()
    {
        if (Microsoft.Maui.ApplicationModel.Platform.CurrentActivity is not { } activity)
            return Task.CompletedTask;
        var done = new TaskCompletionSource();
        UserMessagingPlatform.ShowPrivacyOptionsForm(activity, new FormDismissed(() => done.TrySetResult()));
        return done.Task;
    }

    public async Task<bool> ShowRewardedAsync(string unit, string token)
    {
        if (Microsoft.Maui.ApplicationModel.Platform.CurrentActivity is not { } activity)
            return false;
        var loaded = new TaskCompletionSource<RewardedAd?>();
        RewardedAd.Load(activity, unit, new AdRequest.Builder().Build(), new RewardedLoaded(loaded));
        if (await loaded.Task is not { } ad)
            return false;
        ad.SetServerSideVerificationOptions(new ServerSideVerificationOptions.Builder().SetCustomData(token).Build());
        var earned = false;
        var closed = new TaskCompletionSource();
        ad.FullScreenContentCallback = new FullScreenClosed(() => closed.TrySetResult());
        ad.Show(activity, new RewardEarned(() => earned = true));
        await closed.Task;
        return earned;
    }

    sealed class ConsentUpdated(Action done) : Java.Lang.Object, IConsentInformationOnConsentInfoUpdateSuccessListener
    {
        public void OnConsentInfoUpdateSuccess() => done();
    }

    sealed class ConsentUpdateFailed(Action done) : Java.Lang.Object, IConsentInformationOnConsentInfoUpdateFailureListener
    {
        public void OnConsentInfoUpdateFailure(FormError p0) => done();
    }

    sealed class FormDismissed(Action done) : Java.Lang.Object, IConsentFormOnConsentFormDismissedListener
    {
        public void OnConsentFormDismissed(FormError? p0) => done();
    }

    sealed class RewardedLoaded(TaskCompletionSource<RewardedAd?> result) : RewardedAdLoadCallback
    {
        public override void OnAdLoaded(RewardedAd p0) => result.TrySetResult(p0);
        public override void OnAdFailedToLoad(LoadAdError p0) => result.TrySetResult(null);
    }

    sealed class FullScreenClosed(Action done) : FullScreenContentCallback
    {
        public override void OnAdDismissedFullScreenContent() => done();
        public override void OnAdFailedToShowFullScreenContent(AdError p0) => done();
    }

    sealed class RewardEarned(Action earned) : Java.Lang.Object, IOnUserEarnedRewardListener
    {
        public void OnUserEarnedReward(Google.Android.Gms.Ads.Rewarded.IRewardItem p0) => earned();
    }
}

/// <summary>
/// A native ad as a card like the app's own (Surface, rounded, the "Ad" badge Google requires): the advertiser's icon
/// and headline, its picture or video (Google's MediaView), the text and its button. Built in code, at
/// <see cref="AdCard.CardHeight"/>.
/// </summary>
public sealed class AdSlotHandler() : ViewHandler<AdSlot, FrameLayout>(ViewMapper)
{
    NativeAd? _ad;
    AdLoader? _loader;

    protected override FrameLayout CreatePlatformView() => new(Context);

    protected override void ConnectHandler(FrameLayout platformView)
    {
        base.ConnectHandler(platformView);
        Load();
    }

    protected override void DisconnectHandler(FrameLayout platformView)
    {
        platformView.RemoveAllViews();
        _ad?.Destroy();
        _ad = null;
        _loader = null;
        base.DisconnectHandler(platformView);
    }

    void Load()
    {
        if (VirtualView is not { Unit.Length: > 0 } slot)
            return;
        _loader = new AdLoader.Builder(Context, slot.Unit)
            .ForNativeAd(new Loaded(ad => MainThread.BeginInvokeOnMainThread(() => Show(ad))))
            .WithAdListener(new Failed(() => MainThread.BeginInvokeOnMainThread(() => VirtualView?.Report(false))))
            .Build();
        _loader.LoadAd(new AdRequest.Builder().Build());
    }

    void Show(NativeAd ad)
    {
        if (VirtualView == null || PlatformView == null)
        {
            ad.Destroy();
            return;
        }
        _ad?.Destroy();
        _ad = ad;
        var context = Context;
        int Dp(double dp) => (int)context.ToPixels(dp);
        var text = Color("TextPrimary").ToPlatform();
        var muted = Color("TextSecondary").ToPlatform();

        var view = new NativeAdView(context);
        var card = new LinearLayout(context) { Orientation = Orientation.Vertical };
        card.SetPadding(Dp(14), Dp(14), Dp(14), Dp(14));
        var background = new GradientDrawable();
        background.SetColor(Color("Surface").ToPlatform().ToArgb());
        background.SetCornerRadius(Dp(16));
        background.SetStroke(Dp(1), Color("Stroke").ToPlatform());
        card.Background = background;

        // Icon | headline, and "Ad · advertiser" under it.
        var top = new LinearLayout(context) { Orientation = Orientation.Horizontal };
        top.SetGravity(GravityFlags.CenterVertical);
        var icon = new ImageView(context);
        if (ad.Icon?.Drawable is { } drawable)
            icon.SetImageDrawable(drawable);
        else
            icon.Visibility = ViewStates.Gone;
        top.AddView(icon, new LinearLayout.LayoutParams(Dp(40), Dp(40)) { RightMargin = Dp(10) });
        var titles = new LinearLayout(context) { Orientation = Orientation.Vertical };
        var headline = new TextView(context) { Text = ad.Headline };
        headline.SetTextColor(text);
        headline.SetTextSize(Android.Util.ComplexUnitType.Sp, 15);
        headline.SetTypeface(null, Android.Graphics.TypefaceStyle.Bold);
        headline.SetMaxLines(1);
        headline.Ellipsize = Android.Text.TextUtils.TruncateAt.End;
        titles.AddView(headline);
        var attribution = new LinearLayout(context) { Orientation = Orientation.Horizontal };
        var badge = new TextView(context) { Text = "Ad" };
        badge.SetTextColor(Color("Accent").ToPlatform());
        badge.SetTextSize(Android.Util.ComplexUnitType.Sp, 11);
        badge.SetTypeface(null, Android.Graphics.TypefaceStyle.Bold);
        var badgeBackground = new GradientDrawable();
        badgeBackground.SetColor(Color("AccentSoft").ToPlatform().ToArgb());
        badgeBackground.SetCornerRadius(Dp(6));
        badge.Background = badgeBackground;
        badge.SetPadding(Dp(6), Dp(1), Dp(6), Dp(1));
        attribution.AddView(badge);
        var advertiser = new TextView(context) { Text = ad.Advertiser ?? "" };
        advertiser.SetTextColor(muted);
        advertiser.SetTextSize(Android.Util.ComplexUnitType.Sp, 12);
        advertiser.SetMaxLines(1);
        advertiser.Ellipsize = Android.Text.TextUtils.TruncateAt.End;
        attribution.AddView(advertiser, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent) { LeftMargin = Dp(6) });
        titles.AddView(attribution, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent) { TopMargin = Dp(2) });
        top.AddView(titles, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
        card.AddView(top, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Dp(AdCard.HeaderHeight)));

        // The picture or video: Google's own view, which it fills in.
        var media = new MediaView(context);
        card.AddView(media, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Dp(AdCard.MediaHeight)) { TopMargin = Dp(10) });

        // The text | the button.
        var bottom = new LinearLayout(context) { Orientation = Orientation.Horizontal };
        bottom.SetGravity(GravityFlags.CenterVertical);
        var body = new TextView(context) { Text = ad.Body ?? "" };
        body.SetTextColor(muted);
        body.SetTextSize(Android.Util.ComplexUnitType.Sp, 13);
        body.SetMaxLines(2);
        body.Ellipsize = Android.Text.TextUtils.TruncateAt.End;
        bottom.AddView(body, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1) { RightMargin = Dp(10) });
        var action = new TextView(context) { Text = ad.CallToAction ?? "" };
        action.SetTextColor(Color("White").ToPlatform());
        action.SetTextSize(Android.Util.ComplexUnitType.Sp, 13);
        action.SetTypeface(null, Android.Graphics.TypefaceStyle.Bold);
        action.Gravity = GravityFlags.Center;
        action.SetPadding(Dp(14), 0, Dp(14), 0);
        var actionBackground = new GradientDrawable();
        actionBackground.SetColor(Color("Accent").ToPlatform().ToArgb());
        actionBackground.SetCornerRadius(Dp(10));
        action.Background = actionBackground;
        if (string.IsNullOrEmpty(ad.CallToAction))
            action.Visibility = ViewStates.Gone;
        bottom.AddView(action, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, Dp(36)));
        card.AddView(bottom, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Dp(AdCard.FooterHeight)) { TopMargin = Dp(10) });

        view.AddView(card, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
        view.HeadlineView = headline;
        view.IconView = icon;
        view.AdvertiserView = advertiser;
        view.BodyView = body;
        view.CallToActionView = action;
        view.MediaView = media;
        view.SetNativeAd(ad);

        PlatformView.RemoveAllViews();
        PlatformView.AddView(view, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
        VirtualView.Report(true);
    }

    // The app's colours (Resources/Styles/Colors.xaml).
    static Microsoft.Maui.Graphics.Color Color(string key) =>
        Microsoft.Maui.Controls.Application.Current?.Resources.TryGetValue(key, out var value) == true && value is Microsoft.Maui.Graphics.Color c
            ? c
            : Colors.Gray;

    sealed class Loaded(Action<NativeAd> loaded) : Java.Lang.Object, NativeAd.IOnNativeAdLoadedListener
    {
        public void OnNativeAdLoaded(NativeAd p0) => loaded(p0);
    }

    sealed class Failed(Action failed) : AdListener
    {
        public override void OnAdFailedToLoad(LoadAdError p0) => failed();
    }
}
