using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StudyJit.Models;
using StudyJit.Services;
using StudyJit.Services.Offline;

namespace StudyJit.ViewModels;

/// <summary>
/// Profile › Account: name, email and bio, changing the password (which signs out other devices), and deleting the
/// account (the stores require it in the app).
/// </summary>
public partial class AccountViewModel(ApiClient api, StudyData data, AuthSession session, DialogService dialogs) : BaseViewModel
{
    bool _loaded;

    [ObservableProperty]
    public partial string Name { get; set; } = "";

    [ObservableProperty]
    public partial string Email { get; set; } = "";

    [ObservableProperty]
    public partial string Bio { get; set; } = "";

    [ObservableProperty]
    public partial string CurrentPassword { get; set; } = "";

    [ObservableProperty]
    public partial string NewPassword { get; set; } = "";

    [ObservableProperty]
    public partial bool IsSaving { get; set; }

    protected override Task OnAppearingAsync() => _loaded ? Task.CompletedTask : LoadAsync<Profile>(() => null, data.ProfileAsync, profile =>
    {
        (Name, Email, Bio) = (profile.Name, profile.Email, profile.Bio ?? "");
        _loaded = true;
    }, true);

    [RelayCommand]
    async Task Save()
    {
        if (string.IsNullOrWhiteSpace(Name) || string.IsNullOrWhiteSpace(Email))
        {
            await dialogs.Alert("Name and email", "Both are needed.");
            return;
        }
        var changingPassword = NewPassword.Length > 0;
        if (changingPassword && CurrentPassword.Length == 0)
        {
            await dialogs.Alert("Current password", "Enter your current password to set a new one.");
            return;
        }
        // The email is what a forgotten password is reset with, so changing it needs the password (when there is one).
        var changingEmail = !string.Equals(Email.Trim(), session.Email, StringComparison.OrdinalIgnoreCase);
        IsSaving = true;
        try
        {
            await api.UpdateProfileAsync(new UpdateProfileRequest(Name.Trim(), Email.Trim(), Bio,
                (changingPassword || changingEmail) && CurrentPassword.Length > 0 ? CurrentPassword : null, changingPassword ? NewPassword : null));
            await session.SetProfileAsync(Name.Trim(), Email.Trim());
            CurrentPassword = NewPassword = "";
            if (changingPassword)
                await dialogs.Alert("Password changed", "Other devices signed in to your account have been signed out.");
            await GoBack();
        }
        catch (Exception e)
        {
            await dialogs.Error(e, "Couldn't save");
        }
        finally
        {
            IsSaving = false;
        }
    }

    [RelayCommand]
    async Task DeleteAccount()
    {
        if (!await dialogs.Confirm("Delete your account?",
                "This permanently deletes your account, your courses, study sets, files and practice history, on every device. " +
                "It can't be undone. A StudyJit Pro subscription bought in a store isn't cancelled by this: cancel it in the store.",
                "Continue", "Cancel"))
            return;
        var typed = await dialogs.Prompt("Type DELETE to confirm", "Your account and everything in it is deleted for good.", "Delete account",
            placeholder: "DELETE");
        if (typed == null)
            return;
        if (!string.Equals(typed.Trim(), "DELETE", StringComparison.OrdinalIgnoreCase))
        {
            await dialogs.Alert("Not deleted", "The confirmation didn't match, so nothing was deleted.");
            return;
        }
        IsSaving = true;
        try
        {
            // Signs out here too, which brings back the sign-in sheet.
            await api.DeleteAccountAsync();
        }
        catch (Exception e)
        {
            await dialogs.Error(e, "Couldn't delete the account");
        }
        finally
        {
            IsSaving = false;
        }
    }
}
