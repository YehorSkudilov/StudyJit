using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using StudyJit.Api.Auth;
using StudyJit.Api.Data;

namespace StudyJit.Api.Controllers;

public record ProfileResponse(string Id, string Name, string Email, string? Bio);

public record UpdateProfileRequest(string? Name, string? Email, string? Bio, string? CurrentPassword, string? NewPassword);

public record MessageResponse(string Message);

/// <param name="Session">After a password change, which signs out every session: a fresh one for this device to keep.</param>
public record ProfileUpdatedResponse(string Message, AuthResponse? Session);

/// <summary>The signed-in user's own profile.</summary>
[Route("api/users")]
public class UsersController(UserManager<AppUser> users, SignInManager<AppUser> signIn, ICurrentUser me, TokenService tokens, ApiDbContext db) : ApiControllerBase
{
    [HttpGet]
    [ProducesResponseType<ProfileResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get()
    {
        var user = await users.FindByIdAsync(me.Id);
        if (user == null)
            return NotFoundError("User not found.");
        return Ok(new ProfileResponse(user.Id, user.Name, user.Email ?? "", user.Bio));
    }

    /// <summary>
    /// Changes the name, email and bio; with both passwords, the password too (which signs out other sessions). A new
    /// email needs the current password as well, and counts as unverified until a code sent to it is entered: a verified
    /// email is what admin access and linking a Google, Apple or Microsoft sign-in rest on.
    /// </summary>
    [HttpPatch]
    [EnableRateLimiting(RateLimits.Account)]
    [ProducesResponseType<ProfileUpdatedResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Update(UpdateProfileRequest request, CancellationToken ct)
    {
        var user = await users.FindByIdAsync(me.Id);
        if (user == null)
            return NotFoundError("User not found.");

        // Everything is checked before anything is saved, so a refused email doesn't leave a changed password behind.
        var name = request.Name?.Trim();
        if (name?.Length > 255)
            return BadRequestError("Keep the name under 255 characters.");
        if (request.Bio?.Length > 4000)
            return BadRequestError("Keep the bio under 4,000 characters.");
        var email = request.Email?.Trim();
        var newEmail = !string.IsNullOrEmpty(email) && !string.Equals(email, user.Email, StringComparison.OrdinalIgnoreCase);
        var newPassword = !string.IsNullOrEmpty(request.CurrentPassword) && !string.IsNullOrEmpty(request.NewPassword);
        if (newEmail)
        {
            if (email!.Length > 254 || !new EmailAddressAttribute().IsValid(email))
                return BadRequestError("That isn't a valid email address.");
            if (await users.FindByEmailAsync(email) != null)
                return ConflictError("Another account already uses this email.");
            // Otherwise an account given a role for its (never proved) email could take the role to another address.
            if (!user.EmailConfirmed && await db.AdminUserRoles.AnyAsync(r => r.UserId == user.Id, ct))
                return Error(StatusCodes.Status403Forbidden, "This account has admin access: verify its current email before changing it.");
        }
        if (newPassword || (newEmail && await users.HasPasswordAsync(user)))
        {
            if (string.IsNullOrEmpty(request.CurrentPassword))
                return BadRequestError("Enter your current password to change your email.");
            var check = await signIn.CheckPasswordSignInAsync(user, request.CurrentPassword, lockoutOnFailure: true);
            if (check.IsLockedOut)
                return Error(StatusCodes.Status403Forbidden, "Too many wrong passwords. Try again in 15 minutes.");
            if (!check.Succeeded)
                return BadRequestError("Current password is incorrect.");
        }

        if (newEmail)
        {
            user.Email = email;
            user.UserName = email;
            user.EmailConfirmed = false;
        }
        if (!string.IsNullOrEmpty(name))
            user.Name = name;
        user.Bio = request.Bio;

        // Each saves the rest of the changes too. A new email changes the security stamp, which codes already sent rest on.
        var result = newPassword ? await users.ChangePasswordAsync(user, request.CurrentPassword!, request.NewPassword!)
            : newEmail ? await users.UpdateSecurityStampAsync(user)
            : await users.UpdateAsync(user);
        if (!result.Succeeded)
            return BadRequestError(result.Errors.First().Description);
        AuthResponse? session = null;
        if (newPassword)
        {
            await tokens.RevokeAllAsync(user.Id, ct);
            session = await tokens.IssueAsync(user, ct: ct);
        }
        return Ok(new ProfileUpdatedResponse("Profile updated successfully", session));
    }
}
