using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StudyJit.Services;
using StudyJit.Services.Ads;
using StudyJit.Services.Offline;
using StudyJit.Services.Pro;

namespace StudyJit.ViewModels;

/// <summary>The Profile tab: the account, StudyJit Pro, links to the website, the app's version, signing out.</summary>
public partial class ProfileViewModel(ApiClient api, AuthSession session, SyncService sync, ConnectionState connection, DialogService dialogs, ProService pro, AdsService ads)
    : BaseViewModel
{
    [ObservableProperty]
    public partial string Name { get; set; } = "";

    [ObservableProperty]
    public partial string Email { get; set; } = "";

    [ObservableProperty]
    public partial string Initials { get; set; } = "";

    public string Version => $"StudyJit {AppInfo.Current.VersionString} ({AppInfo.Current.BuildString})";

    public bool HasWebsite => ApiConfig.WebAddress != null;

    /// <summary>There's StudyJit Pro (the web admin's switch): its row shows.</summary>
    [ObservableProperty]
    public partial bool ShowPro { get; set; }

    [ObservableProperty]
    public partial string ProText { get; set; } = "";

    /// <summary>Google's consent form says the user's region needs a way to change ad consent.</summary>
    [ObservableProperty]
    public partial bool ShowAdChoices { get; set; }

    protected override async Task OnAppearingAsync()
    {
        Name = session.Name ?? "";
        Email = session.Email ?? "";
        Initials = string.Concat(Name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(2).Select(w => char.ToUpperInvariant(w[0])));
        ShowProState();
        await pro.RefreshQuietlyAsync();
        ShowProState();
    }

    void ShowProState()
    {
        ShowPro = pro.IsEnabled;
        ProText = pro.HasOwnPro ? "Active" : pro.Status is { FreeForEveryone: true } ? "Free for everyone right now" : "Unlimited AI, no ads";
        ShowAdChoices = ads.PrivacyOptionsRequired;
    }

    [RelayCommand]
    Task OpenPro() => GoTo(Routes.Pro);

    [RelayCommand]
    Task AdChoices() => ads.ShowPrivacyOptionsAsync();

    [RelayCommand]
    Task EditAccount() => GoTo(Routes.Account);

    [RelayCommand]
    Task OpenWebsite(string path) =>
        ApiConfig.WebAddress is { } web ? Browser.Default.OpenAsync(new Uri(web, path), BrowserLaunchMode.SystemPreferred) : Task.CompletedTask;

    [ObservableProperty]
    public partial string SignOutText { get; set; } = "Sign out";

    /// <summary>Longest wait for what was studied to go up before signing out.</summary>
    static readonly TimeSpan SendTime = TimeSpan.FromSeconds(15);

    [RelayCommand]
    async Task SignOut()
    {
        if (!await dialogs.Confirm("Sign out?", "Your courses and study sets stay in your account.", "Sign out"))
            return;
        // What was studied offline goes up first: signing out clears this device.
        SignOutText = "Signing out…";
        try
        {
            await Task.WhenAny(sync.SyncNowAsync(download: false), Task.Delay(SendTime));
            if (await Task.Run(() => sync.Pending) > 0 && !await dialogs.Confirm("Not synced yet",
                    $"Some of your practice on this device hasn't reached your account{(connection.IsOffline ? " (you're offline)" : "")}. Signing out now loses it.",
                    "Sign out anyway", "Stay signed in"))
                return;
            await api.SignOutAsync();
        }
        finally
        {
            SignOutText = "Sign out";
        }
    }
}
