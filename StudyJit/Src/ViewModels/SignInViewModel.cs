using AppSkeleton;
using AppSkeleton.Auth;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StudyJit.Services;

namespace StudyJit.ViewModels;

/// <summary>
/// The sign-in sheet: signing in, creating an account when the server allows sign-up, setting a new password with an
/// emailed code, or opening an account paused for not being used again with one (where signing in to it leads).
/// </summary>
public partial class SignInViewModel(ApiClient api, AuthSession session) : BaseViewModel
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSignIn), nameof(Heading), nameof(ActionText), nameof(SwitchText), nameof(ShowForgot))]
    public partial bool IsRegister { get; set; }

    /// <summary>Asking for a code to reset the password with.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSignIn), nameof(Heading), nameof(ActionText), nameof(ShowPassword), nameof(ShowSwitch), nameof(ForgotText))]
    public partial bool IsForgot { get; set; }

    /// <summary>The code was asked for: entering it with the new password.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSignIn), nameof(Heading), nameof(ActionText), nameof(ShowSwitch), nameof(ForgotText), nameof(PasswordHint), nameof(ShowCode))]
    public partial bool IsReset { get; set; }

    [ObservableProperty]
    public partial string Code { get; set; } = "";

    /// <summary>The paused account being opened again: only its emailed code is asked for.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPaused), nameof(IsSignIn), nameof(Heading), nameof(Detail), nameof(HasDetail), nameof(ActionText), nameof(ShowEmail),
        nameof(ShowPassword), nameof(ShowCode), nameof(ShowForgot), nameof(ShowSwitch))]
    public partial PausedAccount? Paused { get; set; }

    /// <summary>Why the last session ended, when that's because the account was paused.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Detail), nameof(HasDetail))]
    public partial string? Notice { get; set; }

    /// <summary>"Resend code (0:42)".</summary>
    public CResendTimer Resend { get; } = new();

    public bool IsPaused => Paused != null;
    public string? Detail => Paused?.Subtitle ?? Notice;
    public bool HasDetail => Detail != null;
    public bool ShowEmail => !IsPaused;
    public bool ShowCode => IsReset || IsPaused;

    public bool IsSignIn => !IsRegister && !IsForgot && !IsReset && !IsPaused;
    public string Heading => IsPaused ? PausedAccount.Title
        : IsForgot ? "We'll email you a code to set a new password"
        : IsReset ? "If that email has an account, a code is on its way"
        : IsRegister ? "Create your account" : "Welcome back";
    public string ActionText => IsPaused ? PausedAccount.SubmitText : IsForgot ? "Email me a code" : IsReset ? "Set new password" : IsRegister ? "Create account" : "Sign in";
    public string PasswordHint => IsReset ? "New password" : "Password";
    public string ForgotText => IsForgot || IsReset ? "Back to sign in" : "Forgot password?";
    public bool ShowPassword => !IsForgot && !IsPaused;
    public bool ShowForgot => !IsRegister && !IsPaused;
    public bool ShowSwitch => SignUpEnabled && !IsForgot && !IsReset && !IsPaused;
    public string SwitchText => IsRegister ? "Already have an account? Sign in" : "New to StudyJit? Create an account";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowSwitch))]
    public partial bool SignUpEnabled { get; set; } = true;

    [ObservableProperty]
    public partial string Name { get; set; } = "";

    [ObservableProperty]
    public partial string Email { get; set; } = "";

    [ObservableProperty]
    public partial string Password { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage))]
    public partial string? Message { get; set; }

    public bool HasMessage => Message != null;

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    /// <summary>Set when signing in worked; the sheet closes itself.</summary>
    public event EventHandler? SignedIn;

    protected override async Task OnAppearingAsync()
    {
        await ResumePausedAsync();
        SignUpEnabled = await api.SignUpEnabledAsync();
    }

    /// <summary>
    /// Back to the emailed code of a paused account if the app was closed in the middle of it; else, after a session that
    /// ended for that reason, says so.
    /// </summary>
    async Task ResumePausedAsync()
    {
        if (!IsSignIn || IsBusy)
            return;
        if (await PausedAccount.LoadAsync() is { } kept && IsSignIn && !IsBusy)
            ShowPaused(kept);
        else if (!IsPaused)
            Notice = session.EndedNotice;
    }

    /// <summary>The sign-in was right, but the account was paused: on to its emailed code.</summary>
    void ShowPaused(PausedAccount account)
    {
        (IsRegister, IsForgot, IsReset) = (false, false, false);
        Password = Code = "";
        Notice = null;
        Paused = account;
        Resend.Start(account.ResendAt - DateTimeOffset.UtcNow);
        Message = account.CodeSent ? null : PausedAccount.NotSentText;
    }

    /// <summary>The paused one stays paused, and its code goes unused.</summary>
    [RelayCommand]
    void UseAnotherAccount()
    {
        PausedAccount.Forget();
        Paused = null;
        Resend.Reset();
        Code = "";
        Message = null;
    }

    [RelayCommand]
    async Task ResendCode()
    {
        if (IsBusy || Paused is not { } paused || !Resend.CanResend)
            return;
        Message = null;
        await RunAsync(async () =>
        {
            await api.SendReactivationCodeAsync(paused);
            Resend.Sent();
            Paused = paused with { CodeSent = true, ResendAt = DateTimeOffset.UtcNow + CResendTimer.Cooldown };
            await Paused.SaveAsync();
        });
    }

    /// <summary>Done on the keyboard: goes on where the code is all that's asked for.</summary>
    [RelayCommand]
    Task CodeEntered() => IsPaused ? Submit() : Task.CompletedTask;

    [RelayCommand]
    void Switch()
    {
        IsRegister = !IsRegister;
        Message = null;
    }

    /// <summary>To the forgotten password, or back from it.</summary>
    [RelayCommand]
    void Forgot()
    {
        (IsForgot, IsReset) = (!IsForgot && !IsReset, false);
        Message = null;
        Password = Code = "";
    }

    [RelayCommand]
    async Task Submit()
    {
        if (IsBusy)
            return;
        Message = null;
        if (IsForgot && string.IsNullOrWhiteSpace(Email))
        {
            Message = "Enter your email.";
            return;
        }
        if (IsReset && (string.IsNullOrWhiteSpace(Code) || string.IsNullOrEmpty(Password)))
        {
            Message = "Enter the code from the email and a new password.";
            return;
        }
        if (IsPaused && string.IsNullOrWhiteSpace(Code))
        {
            Message = "Enter the code from the email.";
            return;
        }
        if (!IsForgot && !IsReset && !IsPaused && (string.IsNullOrWhiteSpace(Email) || string.IsNullOrEmpty(Password) || (IsRegister && string.IsNullOrWhiteSpace(Name))))
        {
            Message = IsRegister ? "Enter your name, email and a password." : "Enter your email and password.";
            return;
        }
        await RunAsync(async () =>
        {
            if (IsForgot)
            {
                await api.ForgotPasswordAsync(Email.Trim());
                Password = "";
                (IsForgot, IsReset) = (false, true);
                return;
            }
            if (Paused is { } paused)
                await api.ReactivateAsync(paused, Code.Trim());
            else if (IsReset)
                await api.ResetPasswordAsync(Email.Trim(), Code.Trim(), Password);
            else if (IsRegister)
                await api.RegisterAsync(Name.Trim(), Email.Trim(), Password);
            else
                await api.SignInAsync(Email.Trim(), Password);
            Password = Code = "";
            IsReset = false;
            SignedIn?.Invoke(this, EventArgs.Empty);
        });
    }

    async Task RunAsync(Func<Task> action)
    {
        IsBusy = true;
        try
        {
            await action();
        }
        catch (ApiException e)
        {
            if (e.Body is { } b && PausedAccount.From(b.Code, b.Ticket, b.TicketExpiresAt, b.Email, b.InactiveDays, b.CodeSent, b.RetryAfter) is { } account)
            {
                await account.SaveAsync();
                ShowPaused(account);
                return;
            }
            if (IsPaused)
            {
                // The ticket ran out: sign in again, which sends a new code.
                if (e.Body?.Code == PausedAccount.TicketInvalid)
                    UseAnotherAccount();
                else if (e.RetryAfter is { } wait)
                    Resend.Start(wait);
            }
            Message = PausedAccount.Explain(e.Body?.Code) ?? e.Message;
        }
        catch (Exception)
        {
            Message = "Something went wrong. Please try again.";
        }
        finally
        {
            IsBusy = false;
        }
    }
}
