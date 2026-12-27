using AppSkeleton.Server.Accounts;
using AppSkeleton.Server.Auth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using StudyJit.Api.Auth;
using StudyJit.Api.Data;

namespace StudyJit.Api.Controllers;

/// <param name="Name">Optional (the web admin's Create account sends none): the start of the email then.</param>
/// <param name="Username">What the web admin kit sends for a name, when it sends one.</param>
public record RegisterRequest(string Email, string Password, string? Name, string? Username = null);
public record LoginRequest(string Email, string Password);
public record RefreshRequest(string RefreshToken);
public record ExternalSignInRequest(string IdToken);
public record ForgotPasswordRequest(string Email);
public record ResetPasswordRequest(string Email, string Code, string NewPassword);
/// <param name="Ticket">From the sign-in's answer (<see cref="AccountPaused.SignIn"/>).</param>
/// <param name="Code">The one emailed then.</param>
public record ReactivateRequest(string Ticket, string Code);
public record ReactivationCodeRequest(string Ticket);

/// <summary>What the sign-in page offers.</summary>
public record AuthOptionsResponse(bool SignUpEnabled);

/// <summary>
/// Accounts, for the app, the website and the web admin (StudyJit.AdminWeb): signed in with email and password, or with
/// Google, Apple or Microsoft (each once it's configured). A new account has no admin role, so it can't use the web admin
/// until someone with Manage admin access gives it one (Access), or its email is in Admin__BootstrapEmails.
/// </summary>
[Route("api/auth")]
[AllowAnonymous]
[EnableRateLimiting(RateLimits.Auth)]
public class AuthController(
    UserManager<AppUser> users,
    SignInManager<AppUser> signIn,
    TokenService tokens,
    Admin.ServerSettings settings,
    EmailSender email,
    ExternalSignIn external,
    Attempts attempts,
    AccountActivity activity,
    ReactivationTickets tickets,
    TimeProvider clock,
    ILogger<AuthController> log) : ApiControllerBase
{
    // Used to spend the same hashing time on unknown emails as on real ones, so response timing doesn't reveal which
    // emails have accounts.
    static readonly string DummyHash = new PasswordHasher<AppUser>().HashPassword(new AppUser(), Guid.NewGuid().ToString());

    /// <summary>Whether anyone may register (an admin can turn it off and create accounts instead).</summary>
    [HttpGet("options")]
    [DisableRateLimiting]
    [ProducesResponseType<AuthOptionsResponse>(StatusCodes.Status200OK)]
    public async Task<AuthOptionsResponse> Options(CancellationToken ct) => new(await settings.SignUpEnabledAsync(ct));

    /// <summary>Creates an account and signs it in, unless an admin has turned sign-up off.</summary>
    [HttpPost("register")]
    [ProducesResponseType<AuthResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Register(RegisterRequest request, CancellationToken ct)
    {
        if (!await settings.SignUpEnabledAsync(ct))
            return Error(StatusCodes.Status403Forbidden, "Sign-up is closed. Ask an admin for an account.");
        var address = request.Email?.Trim() ?? "";
        var name = (request.Name ?? request.Username)?.Trim() is { Length: > 0 } given ? given : NameFrom(address);
        if (address.Length == 0 || string.IsNullOrEmpty(request.Password))
            return BadRequestError("Email and password are required.");
        if (address.Length > 254 || name.Length > 255)
            return BadRequestError("That email or name is too long.");
        if (await users.FindByEmailAsync(address) != null)
            return ConflictError("An account with this email already exists.");

        var user = new AppUser { UserName = address, Email = address, Name = name, CreatedAt = clock.GetUtcNow() };
        var result = await users.CreateAsync(user, request.Password);
        if (!result.Succeeded)
            return BadRequestError(result.Errors.First().Description);
        log.LogInformation("Account {User} made", user.Id);
        var response = await tokens.IssueAsync(user, ct: ct);
        response.IsNew = true;
        return Ok(response);
    }

    [HttpPost("login")]
    [ProducesResponseType<AuthResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Login(LoginRequest request, CancellationToken ct)
    {
        var user = string.IsNullOrWhiteSpace(request.Email) ? null : await users.FindByEmailAsync(request.Email.Trim());
        if (user == null || string.IsNullOrEmpty(request.Password))
        {
            new PasswordHasher<AppUser>().VerifyHashedPassword(new AppUser(), DummyHash, request.Password ?? "");
            return Error(StatusCodes.Status401Unauthorized, "Invalid email or password.");
        }

        var result = await signIn.CheckPasswordSignInAsync(user, request.Password, lockoutOnFailure: true);
        if (result.IsLockedOut)
            return Error(StatusCodes.Status403Forbidden, Admin.AccountStatus.IsDisabled(user)
                ? "This account has been disabled."
                : "Too many wrong passwords. Try again in 15 minutes.");
        if (!result.Succeeded)
            return Error(StatusCodes.Status401Unauthorized, "Invalid email or password.");
        // Asked only once the password is right, so it can't tell anyone which emails have accounts.
        if (await DeactivatedAsync(user, ct) is { } deactivated)
            return deactivated;
        return Ok(await tokens.IssueAsync(user, ct: ct));
    }

    /// <summary>Which providers are on, and the public ids to sign in with them.</summary>
    [HttpGet("providers")]
    [DisableRateLimiting]
    public AuthProvidersResponse Providers() => external.Providers();

    /// <summary>Signs in with Google, creating the account on first use or linking it to the account with the same email.</summary>
    [HttpPost("google")]
    public Task<IActionResult> Google(ExternalSignInRequest request, CancellationToken ct) =>
        ExternalSignInAsync(GoogleTokenVerifier.Provider, "Google", request, ct);

    /// <summary>Signs in with Apple, like <see cref="Google"/>.</summary>
    [HttpPost("apple")]
    public Task<IActionResult> Apple(ExternalSignInRequest request, CancellationToken ct) =>
        ExternalSignInAsync(AppleTokenVerifier.Provider, "Apple", request, ct);

    /// <summary>Signs in with a Microsoft account (personal, work or school), like <see cref="Google"/>.</summary>
    [HttpPost("microsoft")]
    public Task<IActionResult> Microsoft(ExternalSignInRequest request, CancellationToken ct) =>
        ExternalSignInAsync(MicrosoftTokenVerifier.Provider, "Microsoft", request, ct);

    /// <summary>
    /// The account for a provider's sign-in: the one it's linked to; else, with a verified email, the account with that
    /// email (linked from now on), or a new one (when sign-up is open).
    /// </summary>
    async Task<IActionResult> ExternalSignInAsync(string provider, string name, ExternalSignInRequest request, CancellationToken ct)
    {
        if (!external.IsConfigured(provider))
            return Error(StatusCodes.Status404NotFound, $"{name} sign-in isn't available.");
        if (await external.VerifyAsync(provider, request.IdToken ?? "") is not { } identity)
            return Error(StatusCodes.Status401Unauthorized, $"{name} sign-in failed. Please try again.");

        var user = await users.FindByLoginAsync(identity.Provider, identity.Subject);
        var created = false;
        if (user == null)
        {
            if (!identity.EmailVerified || string.IsNullOrWhiteSpace(identity.Email))
                return Error(StatusCodes.Status401Unauthorized, $"Your {name} account didn't share a verified email address.");

            user = await users.FindByEmailAsync(identity.Email);
            if (user == null)
            {
                if (!await settings.SignUpEnabledAsync(ct))
                    return Error(StatusCodes.Status403Forbidden, "Sign-up is closed. Ask an admin for an account.");
                user = new AppUser
                {
                    UserName = identity.Email, Email = identity.Email, EmailConfirmed = true, Name = NameFrom(identity.Email), CreatedAt = clock.GetUtcNow(),
                };
                if (!(await users.CreateAsync(user)).Succeeded)
                    return Error(StatusCodes.Status500InternalServerError, "Couldn't create the account.");
                log.LogInformation("Account {User} made with {Provider}", user.Id, name);
                created = true;
            }
            else if (!user.EmailConfirmed)
            {
                // Nobody had proved owning this address, so its password may be someone else's: signing up with another
                // person's email and waiting for them to sign in this way would otherwise hand over their account.
                // From here on only this sign-in gets in (a password can be set again with Forgot password).
                await users.RemovePasswordAsync(user);
                foreach (var login in await users.GetLoginsAsync(user))
                    await users.RemoveLoginAsync(user, login.LoginProvider, login.ProviderKey);
                await tokens.RevokeAllAsync(user.Id, ct);
                user.EmailConfirmed = true;
                await users.UpdateAsync(user);
            }

            if (!(await users.AddLoginAsync(user, new UserLoginInfo(identity.Provider, identity.Subject, name))).Succeeded)
                return Error(StatusCodes.Status500InternalServerError, $"Couldn't link your {name} account.");
        }
        // Not refused while it's locked for wrong passwords: those may be anyone's, and this sign-in isn't a guess.
        if (Admin.AccountStatus.IsDisabled(user))
            return Disabled();
        if (await DeactivatedAsync(user, ct) is { } deactivated)
            return deactivated;
        var response = await tokens.IssueAsync(user, ct: ct);
        response.IsNew = created;
        return Ok(response);
    }

    /// <summary>Emails a code for <see cref="ResetPassword"/>. The same answer whether or not the email has an account.</summary>
    [HttpPost("password/forgot")]
    public async Task<IActionResult> ForgotPassword(ForgotPasswordRequest request, CancellationToken ct)
    {
        if (!email.IsAvailable)
            return Error(StatusCodes.Status503ServiceUnavailable, EmailSender.NotSetUp);

        var user = await users.FindByEmailAsync((request.Email ?? "").Trim());
        if (user?.Email == null)
            return NoContent();

        var code = await users.GeneratePasswordResetTokenAsync(user);
        try
        {
            if (!await email.SendCodeAsync(user.Email, "reset-password", new CodeEmail(
                    "Your StudyJit password reset code",
                    "Reset your password",
                    "Enter this code in StudyJit, then choose a new password.",
                    code,
                    "If you didn't ask to reset your password, you can ignore this email. Your password stays as it is."), ct))
                return Error(StatusCodes.Status429TooManyRequests, email.WaitMessage(user.Email, "reset-password", Response));
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            log.LogError(e, "Couldn't send a password reset email");
            return Error(StatusCodes.Status503ServiceUnavailable, "Couldn't send the email. Please try again later.");
        }
        return NoContent();
    }

    /// <summary>Sets a new password with the emailed code, signs out every other session and signs this one in.</summary>
    [HttpPost("password/reset")]
    [ProducesResponseType<AuthResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ResetPassword(ResetPasswordRequest request, CancellationToken ct)
    {
        var user = await users.FindByEmailAsync((request.Email ?? "").Trim());
        // Codes have a count of their own, so the six digits can't be guessed and someone else's wrong passwords don't
        // keep the owner from resetting theirs. Only a code that was really sent counts: they're derived, not stored,
        // so there'd otherwise always be a valid one to guess at.
        if (user?.Email == null || Admin.AccountStatus.IsDisabled(user) || !email.WasSent(user.Email, "reset-password"))
            return BadRequestError("That code is wrong or has expired.");
        if (!attempts.TryCode(user.Id, "reset-password"))
            return Error(StatusCodes.Status403Forbidden, "Too many wrong codes. Try again in 15 minutes.");

        var result = await users.ResetPasswordAsync(user, (request.Code ?? "").Trim(), request.NewPassword ?? "");
        if (!result.Succeeded)
        {
            if (result.Errors.Any(e => e.Code == nameof(IdentityErrorDescriber.InvalidToken)))
                return BadRequestError("That code is wrong or has expired.");
            // The code was right, only the new password was refused.
            attempts.CodeRight(user.Id, "reset-password");
            return BadRequestError(result.Errors.First().Description);
        }
        attempts.CodeRight(user.Id, "reset-password");

        // The code proved the inbox is theirs.
        user.EmailConfirmed = true;
        user.LockoutEnd = null;
        user.AccessFailedCount = 0;
        await users.UpdateAsync(user);
        await tokens.RevokeAllAsync(user.Id, ct);
        // The emailed code proves what reactivating asks for too.
        if (await activity.ReactivateAsync(user.Id, ct: ct))
            log.LogInformation("Account {User} reactivated by resetting its password", user.Id);
        return Ok(await tokens.IssueAsync(user, ct: ct));
    }

    // ---------- Back to a deactivated account ----------

    /// <summary>
    /// For a sign-in whose password (or provider) was right: null to go on, or when the account was deactivated for not
    /// being used (Auth/AccountActivity.cs), the answer instead of a session, with a code emailed and the ticket to use it
    /// with (<see cref="Reactivate"/>).
    /// </summary>
    async Task<IActionResult?> DeactivatedAsync(AppUser user, CancellationToken ct)
    {
        if (await activity.DeactivatedAsync(user.Id, ct) is not { DeactivatedAt: { } at } use)
            return null;
        if (!await activity.NeedsCodeAsync(user, ct))
        {
            if (await activity.ReactivateAsync(user.Id, at, ct))
                log.LogInformation("Account {User} reactivated by signing in; no code needed (an admin, or no email to send one to)", user.Id);
            return null;
        }
        bool sent;
        try
        {
            // Not sent when one went out moments ago: that one still works.
            sent = await SendReactivationCodeAsync(user, use.DeactivatedDays, ct) || email.JustSent(user.Email!, AccountPaused.EmailPurpose);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            log.LogError(e, "Couldn't send a reactivation code");
            sent = false;
        }
        var (ticket, expires) = tickets.Issue(user.Id, at);
        var answer = AccountPaused.SignIn(ticket, expires, user.Email!, use.DeactivatedDays, sent, email.NextCodeIn(user.Email!, AccountPaused.EmailPurpose));
        // What app versions from before this show. They have no "Forgot password?" (the shared text's way back), but the
        // website does this, and signing in there within the minute takes the code just sent.
        ((ProblemDetails)answer.Value!).Title = $"{AccountPaused.Paused(use.DeactivatedDays)} Everything is still there. "
            + "To open it again, sign in on the StudyJit website and enter the code we email you, or update the app.";
        return answer;
    }

    async Task<bool> SendReactivationCodeAsync(AppUser user, int? days, CancellationToken ct)
    {
        var code = await users.GenerateUserTokenAsync(user, TokenOptions.DefaultEmailProvider, AccountPaused.CodePurpose);
        return await email.SendCodeAsync(user.Email!, AccountPaused.EmailPurpose, new CodeEmail(
            "Your code to open StudyJit again",
            "Welcome back",
            $"{AccountPaused.Paused(days)} Everything is still there. Enter this code in StudyJit to open it again. "
                + "Nowhere to enter it? Update the app, or sign in on the StudyJit website and enter it there.",
            code,
            "If you didn't sign in to StudyJit just now, someone else may know your password. Your account stays paused without this code; "
                + "set a new password with \"Forgot password?\"."), ct);
    }

    /// <summary>The account a sign-in's ticket is for, while it's still in the deactivation the ticket was given in.</summary>
    async Task<(AppUser User, AccountUse Use)?> TicketAsync(string? ticket, CancellationToken ct)
    {
        if (tickets.Read(ticket) is not { } read || await users.FindByIdAsync(read.AccountId) is not { Email: not null } user
            || await activity.DeactivatedAsync(user.Id, ct) is not { } use || use.DeactivatedAt != read.DeactivatedAt)
            return null;
        return (user, use);
    }

    /// <summary>Emails another code for <see cref="Reactivate"/>.</summary>
    [HttpPost("reactivate/send")]
    public async Task<IActionResult> SendReactivationCode(ReactivationCodeRequest request, CancellationToken ct)
    {
        if (await TicketAsync(request.Ticket, ct) is not var (user, use))
            return AccountPaused.Refused(AccountPaused.TicketInvalid);
        if (Admin.AccountStatus.IsDisabled(user))
            return Disabled();
        if (!email.IsAvailable)
            return Error(StatusCodes.Status503ServiceUnavailable, EmailSender.NotSetUp);
        try
        {
            if (!await SendReactivationCodeAsync(user, use.DeactivatedDays, ct))
                return Error(StatusCodes.Status429TooManyRequests, email.WaitMessage(user.Email!, AccountPaused.EmailPurpose, Response));
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            log.LogError(e, "Couldn't send a reactivation code");
            return Error(StatusCodes.Status503ServiceUnavailable, "Couldn't send the email. Please try again later.");
        }
        return NoContent();
    }

    /// <summary>
    /// Opens a deactivated account again and signs in: the ticket from signing in (proof of the password or provider) and
    /// the emailed code. Of two at once with the same ticket one gets in, and a ticket used is used up.
    /// </summary>
    [HttpPost("reactivate")]
    [ProducesResponseType<AuthResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Reactivate(ReactivateRequest request, CancellationToken ct)
    {
        if (await TicketAsync(request.Ticket, ct) is not var (user, use))
            return AccountPaused.Refused(AccountPaused.TicketInvalid);
        if (Admin.AccountStatus.IsDisabled(user))
            return Disabled();
        // A few tries, counted apart from wrong passwords (which may be anyone's), as for the password reset. Not whether one
        // was sent: the sign-in that gave the ticket sent it, and a server restarted since doesn't know.
        if (!attempts.TryCode(user.Id, AccountPaused.EmailPurpose))
            return AccountPaused.Refused(AccountPaused.TooManyTries);
        if (!await users.VerifyUserTokenAsync(user, TokenOptions.DefaultEmailProvider, AccountPaused.CodePurpose, (request.Code ?? "").Trim()))
            return AccountPaused.Refused(AccountPaused.CodeInvalid);
        if (!await activity.ReactivateAsync(user.Id, use.DeactivatedAt, ct))
            return AccountPaused.Refused(AccountPaused.TicketInvalid);
        attempts.CodeRight(user.Id, AccountPaused.EmailPurpose);
        log.LogInformation("Account {User} reactivated with the emailed code", user.Id);
        return Ok(await tokens.IssueAsync(user, ct: ct));
    }

    /// <summary>Exchanges a refresh token for a new access and refresh token. Each refresh token works once.</summary>
    [HttpPost("refresh")]
    [EnableRateLimiting(RateLimits.Session)]
    [ProducesResponseType<AuthResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Refresh(RefreshRequest request, CancellationToken ct)
    {
        AuthResponse? response;
        try
        {
            response = string.IsNullOrEmpty(request.RefreshToken) ? null : await tokens.RefreshAsync(request.RefreshToken, ct);
        }
        catch (AccountDeactivatedException e)
        {
            return AccountPaused.SessionEnded(e.Days);
        }
        return response == null ? Error(StatusCodes.Status401Unauthorized, "Your session has expired. Please sign in again.") : Ok(response);
    }

    /// <summary>Signs out the session the refresh token belongs to. Anonymous: holding the refresh token is the proof.</summary>
    [HttpPost("logout")]
    [EnableRateLimiting(RateLimits.Session)]
    [ProducesResponseType<SuccessResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Logout(RefreshRequest request, CancellationToken ct)
    {
        if (!string.IsNullOrEmpty(request.RefreshToken))
            await tokens.RevokeAsync(request.RefreshToken, ct);
        return Ok(Success());
    }

    ObjectResult Disabled() => Error(StatusCodes.Status403Forbidden, "This account has been disabled.");

    /// <summary>A name for an account made without one: the part of the email before the @.</summary>
    static string NameFrom(string email) => email.Split('@')[0] is { Length: > 0 } local ? (local.Length > 100 ? local[..100] : local) : "Student";
}
