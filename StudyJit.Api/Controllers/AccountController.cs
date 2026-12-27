using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using StudyJit.Api.Admin;
using StudyJit.Api.Auth;
using StudyJit.Api.Data;
using StudyJit.Api.Files;

namespace StudyJit.Api.Controllers;

public record VerifyEmailRequest(string Code);
public record ChangePasswordRequest(string CurrentPassword, string NewPassword);

/// <summary>Your own account (GET api/account).</summary>
public record AccountResponse(string UserId, string Email, string Name, DateTimeOffset CreatedAt, bool HasPassword, bool EmailVerified);

/// <summary>
/// Your own account, from the app, the website or the web admin: verifying its email, its password, and deleting it.
/// Open before the email is verified: this is where it gets verified.
/// </summary>
[Route("api/account")]
[EnableRateLimiting(RateLimits.Account)]
public class AccountController(
    UserManager<AppUser> users,
    SignInManager<AppUser> signIn,
    TokenService tokens,
    EmailSender email,
    Attempts attempts,
    ApiDbContext db,
    FileStorage storage,
    AdminAccess admins,
    ICurrentUser me,
    ILogger<AccountController> log) : ApiControllerBase
{
    [HttpGet]
    [DisableRateLimiting]
    public async Task<ActionResult<AccountResponse>> Get()
    {
        if (await users.FindByIdAsync(me.Id) is not { } user)
            return Unauthorized();
        return new AccountResponse(user.Id, user.Email ?? "", user.Name, user.CreatedAt, await users.HasPasswordAsync(user), user.EmailConfirmed);
    }

    /// <summary>
    /// Deletes the account and everything in it for good: courses, study sets, files (on disk too), progress and its
    /// sessions. App Store and Play rules ask that an account can be deleted from inside the app; the app asks first. A
    /// store subscription isn't cancelled by this: that's done in the store.
    /// </summary>
    [HttpDelete]
    public async Task<IActionResult> Delete(CancellationToken ct)
    {
        var id = me.Id;
        if (await db.AdminUserRoles.AnyAsync(r => r.UserId == id && r.RoleName == AdminRoles.SuperAdmin, ct)
            && !await db.AdminUserRoles.AnyAsync(r => r.UserId != id && r.RoleName == AdminRoles.SuperAdmin, ct))
            return Error(StatusCodes.Status409Conflict, "You're the only SuperAdmin. Make someone else a SuperAdmin first (web admin › Access).");
        await tokens.RevokeAllAsync(id, ct);
        var deleted = await db.Users.Where(u => u.Id == id).ExecuteDeleteAsync(ct);
        if (deleted == 0)
            return Unauthorized();
        storage.DeleteUserFolder(id);
        admins.UserChanged(id);
        log.LogInformation("Account {User} deleted by its owner", id);
        return NoContent();
    }

    /// <summary>Emails a code for <see cref="VerifyEmail"/>. Nothing to do when the email is already verified.</summary>
    [HttpPost("verify-email/send")]
    public async Task<IActionResult> SendVerificationCode(CancellationToken ct)
    {
        if (await users.FindByIdAsync(me.Id) is not { } user)
            return Unauthorized();
        if (user.EmailConfirmed)
            return NoContent();
        if (user.Email == null || !email.IsAvailable)
            return Error(StatusCodes.Status503ServiceUnavailable, EmailSender.NotSetUp);

        var code = await users.GenerateEmailConfirmationTokenAsync(user);
        try
        {
            if (!await email.SendCodeAsync(user.Email, "verify-email", new CodeEmail(
                    "Verify your StudyJit email",
                    "Verify your email",
                    "Enter this code in StudyJit to finish setting up your account.",
                    code,
                    "If you didn't create a StudyJit account, you can ignore this email."), ct))
                return Error(StatusCodes.Status429TooManyRequests, email.WaitMessage(user.Email, "verify-email", Response));
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            log.LogError(e, "Couldn't send an email verification code");
            return Error(StatusCodes.Status503ServiceUnavailable, "Couldn't send the email. Please try again later.");
        }
        return NoContent();
    }

    /// <summary>
    /// Marks the email verified with the emailed code. The access token still says unverified until it's renewed, so the
    /// web admin refreshes its session afterwards.
    /// </summary>
    [HttpPost("verify-email")]
    public async Task<IActionResult> VerifyEmail(VerifyEmailRequest request)
    {
        if (await users.FindByIdAsync(me.Id) is not { } user)
            return Unauthorized();
        if (user.EmailConfirmed)
            return NoContent();
        // Only a code that was really sent, and a few tries at it, so the six digits can't be guessed.
        if (user.Email == null || !email.WasSent(user.Email, "verify-email"))
            return BadRequestError("That code is wrong or has expired.");
        if (!attempts.TryCode(user.Id, "verify-email"))
            return Error(StatusCodes.Status403Forbidden, "Too many wrong codes. Try again in 15 minutes.");

        var result = await users.ConfirmEmailAsync(user, (request.Code ?? "").Trim());
        if (!result.Succeeded)
            return BadRequestError("That code is wrong or has expired.");
        attempts.CodeRight(user.Id, "verify-email");
        return NoContent();
    }

    /// <summary>Changes the password. Every other session is signed out; the response is a fresh session for this one.</summary>
    [HttpPost("password")]
    public async Task<ActionResult<AuthResponse>> ChangePassword(ChangePasswordRequest request, CancellationToken ct)
    {
        if (await users.FindByIdAsync(me.Id) is not { } user)
            return Unauthorized();

        var check = await signIn.CheckPasswordSignInAsync(user, request.CurrentPassword ?? "", lockoutOnFailure: true);
        if (!check.Succeeded)
            return Error(StatusCodes.Status403Forbidden, "Incorrect password.");
        var result = await users.ChangePasswordAsync(user, request.CurrentPassword ?? "", request.NewPassword ?? "");
        if (!result.Succeeded)
            return BadRequestError(result.Errors.First().Description);
        await tokens.RevokeAllAsync(user.Id, ct);
        return await tokens.IssueAsync(user, ct: ct);
    }
}
