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
                await tokens.RevokeAllAsync(user.Id, ct);
                user.EmailConfirmed = true;
                await users.UpdateAsync(user);
            }

            if (!(await users.AddLoginAsync(user, new UserLoginInfo(identity.Provider, identity.Subject, name))).Succeeded)
                return Error(StatusCodes.Status500InternalServerError, $"Couldn't link your {name} account.");
        }
        // Password sign-in refuses a locked account through Identity's lockout; a provider's sign-in checks itself.
        if (await users.IsLockedOutAsync(user))
            return Error(StatusCodes.Status403Forbidden, Admin.AccountStatus.IsDisabled(user) ? "This account has been disabled." : "This account is locked. Try again later.");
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
        // Wrong codes count towards the lockout, so the six digits can't be guessed.
        if (user == null || await users.IsLockedOutAsync(user))
            return BadRequestError("That code is wrong or has expired.");

        var result = await users.ResetPasswordAsync(user, (request.Code ?? "").Trim(), request.NewPassword ?? "");
        if (!result.Succeeded)
        {
            if (result.Errors.Any(e => e.Code == nameof(IdentityErrorDescriber.InvalidToken)))
            {
                await users.AccessFailedAsync(user);
                return BadRequestError("That code is wrong or has expired.");
            }
            return BadRequestError(result.Errors.First().Description);
        }

        // The code proved the inbox is theirs.
        user.EmailConfirmed = true;
        await users.UpdateAsync(user);
        await users.ResetAccessFailedCountAsync(user);
        await tokens.RevokeAllAsync(user.Id, ct);
        return Ok(await tokens.IssueAsync(user, ct: ct));
    }

    /// <summary>Exchanges a refresh token for a new access and refresh token. Each refresh token works once.</summary>
    [HttpPost("refresh")]
    [ProducesResponseType<AuthResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Refresh(RefreshRequest request, CancellationToken ct)
    {
        var response = string.IsNullOrEmpty(request.RefreshToken) ? null : await tokens.RefreshAsync(request.RefreshToken, ct);
        return response == null ? Error(StatusCodes.Status401Unauthorized, "Your session has expired. Please sign in again.") : Ok(response);
    }

    /// <summary>Signs out the session the refresh token belongs to. Anonymous: holding the refresh token is the proof.</summary>
    [HttpPost("logout")]
    [ProducesResponseType<SuccessResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Logout(RefreshRequest request, CancellationToken ct)
    {
        if (!string.IsNullOrEmpty(request.RefreshToken))
            await tokens.RevokeAsync(request.RefreshToken, ct);
        return Ok(Success());
    }

    /// <summary>A name for an account made without one: the part of the email before the @.</summary>
    static string NameFrom(string email) => email.Split('@')[0] is { Length: > 0 } local ? (local.Length > 100 ? local[..100] : local) : "Student";
}
