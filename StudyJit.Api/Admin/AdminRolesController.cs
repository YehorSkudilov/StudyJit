using System.Text.RegularExpressions;
using StudyJit.Api.Auth;
using StudyJit.Api.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace StudyJit.Api.Admin;

/// <summary>The signed-in admin's roles and everything they allow together, for the web admin to show only that.</summary>
/// <param name="Role">Their roles as one name ("Support + Marketing").</param>
public record AdminMeDto(string Role, List<string> Roles, bool FullAccess, List<string> Permissions);

/// <param name="Members">How many people have it.</param>
public record AdminRoleDto(string Name, string Description, bool FullAccess, List<string> Permissions, bool BuiltIn, int Members);

/// <summary>Someone with a role, or who could be given one. Accounts have no usernames here: Username is always null.</summary>
public record AdminPersonDto(string Id, string Email, string? Username, List<string> Roles, bool EmailVerified);

public record AdminRolesResponse(List<AdminRoleDto> Roles, IReadOnlyList<AdminPermission> Catalogue);

/// <param name="Name">A new name renames it (and moves its people with it); built-in roles keep theirs.</param>
public record AdminRoleRequest(string Name, string? Description, bool FullAccess, List<string>? Permissions);

/// <summary>Someone's roles, any number (none: no admin access).</summary>
public record SetRolesRequest(List<string>? Roles);

/// <summary>
/// The web admin's Access tab: roles and what each may see and do (<see cref="AdminPermissions"/>), and who has which
/// (any number each: <see cref="SetRoles"/>). SuperAdmin can't be changed; nobody changes a role they have themselves
/// (but a SuperAdmin), or their own roles, and nobody but a SuperAdmin handles a role that allows more than they may do
/// themselves (<see cref="BeyondMineAsync"/>), so nobody can give themselves more, through another account either.
/// </summary>
[ApiController]
[Route("api/admin")]
[Authorize(Policy = AuthPolicies.AdminAccess)]
public partial class AdminRolesController(ApiDbContext db, AdminAccess access, TimeProvider time, ILogger<AdminRolesController> log)
    : ControllerBase
{
    /// <summary>Any admin: their own role and permissions.</summary>
    [HttpGet("me")]
    public async Task<ActionResult<AdminMeDto>> Me(CancellationToken ct)
    {
        if (await access.OfAsync(User, ct) is not { } role)
            return Forbid();
        return new AdminMeDto(role.Name, [.. role.Names], role.FullAccess, role.Effective());
    }

    [HttpGet("roles")]
    [Authorize(Policy = AdminPolicyProvider.Prefix + AdminPermissions.AccessManage)]
    public async Task<AdminRolesResponse> Roles(CancellationToken ct)
    {
        var roles = await db.AdminRoles.AsNoTracking().ToListAsync(ct);
        var members = await db.AdminUserRoles.GroupBy(r => r.RoleName).Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.Key, g => g.Count, ct);
        return new AdminRolesResponse(
            [.. roles.OrderBy(r => r.Name == AdminRoles.SuperAdmin ? 0 : r.Name == AdminRoles.Admin ? 1 : 2).ThenBy(r => r.Name)
                .Select(r => Dto(r, members.GetValueOrDefault(r.Name)))],
            AdminPermissions.All);
    }

    [HttpPost("roles")]
    [Authorize(Policy = AdminPolicyProvider.Prefix + AdminPermissions.AccessManage)]
    public async Task<ActionResult<AdminRoleDto>> Create(AdminRoleRequest request, CancellationToken ct)
    {
        if (Invalid(request, out var name, out var permissions) is { } problem)
            return problem;
        if (await BeyondMineAsync([new AdminRoleInfo(name, request.FullAccess, permissions.ToHashSet())], ct) is { } beyond)
            return beyond;
        if (await db.AdminRoles.AnyAsync(r => r.Name.ToLower() == name.ToLower(), ct))
            return Problem(409, $"There's already a role called {name}.");
        var now = time.GetUtcNow();
        var role = new AdminRoleDefinition
        {
            Name = name, Description = request.Description?.Trim() ?? "", FullAccess = request.FullAccess, Permissions = permissions,
            CreatedAt = now, UpdatedAt = now,
        };
        db.AdminRoles.Add(role);
        await db.SaveChangesAsync(ct);
        access.Changed();
        log.LogInformation("Admin {Admin} made the role {Role}", CallerId, name);
        return Dto(role, 0);
    }

    [HttpPut("roles/{name}")]
    [Authorize(Policy = AdminPolicyProvider.Prefix + AdminPermissions.AccessManage)]
    public async Task<ActionResult<AdminRoleDto>> Update(string name, AdminRoleRequest request, CancellationToken ct)
    {
        var role = await db.AdminRoles.FirstOrDefaultAsync(r => r.Name == name, ct);
        if (role == null)
            return Problem(404, "That role doesn't exist any more.");
        if (await UnchangeableAsync(role, ct) is { } refused)
            return refused;
        if (Invalid(request, out var newName, out var permissions) is { } problem)
            return problem;
        if (await BeyondMineAsync([Info(role), new AdminRoleInfo(newName, request.FullAccess, permissions.ToHashSet())], ct) is { } beyond)
            return beyond;
        if (role.BuiltIn && newName != role.Name)
            return Problem(400, $"{role.Name} is built in: it keeps its name.");
        if (newName != role.Name && await db.AdminRoles.AnyAsync(r => r.Name.ToLower() == newName.ToLower() && r.Name != role.Name, ct))
            return Problem(409, $"There's already a role called {newName}.");

        List<string> movedPeople = [];
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (newName != role.Name)
        {
            // The name is the key: a new row, the people moved over, the old one gone.
            var renamed = new AdminRoleDefinition { Name = newName, CreatedAt = role.CreatedAt };
            db.AdminRoles.Add(renamed);
            await db.SaveChangesAsync(ct);
            movedPeople = await db.AdminUserRoles.Where(r => r.RoleName == role.Name).Select(r => r.UserId).ToListAsync(ct);
            await db.AdminUserRoles.Where(r => r.RoleName == role.Name).ExecuteUpdateAsync(r => r.SetProperty(x => x.RoleName, newName), ct);
            db.AdminRoles.Remove(role);
            role = renamed;
        }
        role.Description = request.Description?.Trim() ?? "";
        role.FullAccess = request.FullAccess;
        role.Permissions = permissions;
        role.UpdatedAt = time.GetUtcNow();
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        access.Changed();
        // Their role is remembered by name for a little while: they'd be locked out until it's read again.
        foreach (var id in movedPeople)
            access.UserChanged(id);
        log.LogInformation("Admin {Admin} changed the role {Role}{Renamed}: {Access}", CallerId, name, newName != name ? $" (now {newName})" : "",
            role.FullAccess ? "full access" : string.Join(", ", role.Permissions));
        return Dto(role, await db.AdminUserRoles.CountAsync(r => r.RoleName == role.Name, ct));
    }

    /// <summary>Only a role nobody has: its people are moved to another role (or have their access taken away) first.</summary>
    [HttpDelete("roles/{name}")]
    [Authorize(Policy = AdminPolicyProvider.Prefix + AdminPermissions.AccessManage)]
    public async Task<IActionResult> Delete(string name, CancellationToken ct)
    {
        var role = await db.AdminRoles.FirstOrDefaultAsync(r => r.Name == name, ct);
        if (role == null)
            return NoContent();
        if (role.BuiltIn)
            return Problem(400, $"{role.Name} is built in and can't be deleted.");
        if (await UnchangeableAsync(role, ct) is { } refused)
            return refused;
        if (await BeyondMineAsync([Info(role)], ct) is { } beyond)
            return beyond;
        var members = await db.AdminUserRoles.CountAsync(r => r.RoleName == role.Name, ct);
        if (members > 0)
            return Problem(409, $"{members} {(members == 1 ? "person has" : "people have")} this role. Take it off them first.");
        db.AdminRoles.Remove(role);
        await db.SaveChangesAsync(ct);
        access.Changed();
        log.LogInformation("Admin {Admin} deleted the role {Role}", CallerId, name);
        return NoContent();
    }

    // ---- Who has which role ----

    /// <summary>Everyone with a role; with <paramref name="q"/>, also the accounts whose email has it (to give one a role).</summary>
    [HttpGet("people")]
    [Authorize(Policy = AdminPolicyProvider.Prefix + AdminPermissions.AccessManage)]
    public async Task<List<AdminPersonDto>> People([FromQuery] string? q, CancellationToken ct)
    {
        var query = db.Users.AsNoTracking();
        var search = q?.Trim().ToLowerInvariant();
        query = string.IsNullOrEmpty(search)
            ? query.Where(u => db.AdminUserRoles.Any(r => r.UserId == u.Id))
            : query.Where(u => u.Email!.ToLower().Contains(search) || u.Name.ToLower().Contains(search));
        var people = await query.OrderBy(u => !db.AdminUserRoles.Any(r => r.UserId == u.Id)).ThenBy(u => u.Email).Take(50)
            .Select(u => new
            {
                u.Id,
                u.Email,
                Roles = db.AdminUserRoles.Where(r => r.UserId == u.Id).OrderBy(r => r.RoleName).Select(r => r.RoleName).ToList(),
                u.EmailConfirmed,
            })
            .ToListAsync(ct);
        return [.. people.Select(p => new AdminPersonDto(p.Id, p.Email ?? "", null, p.Roles, p.EmailConfirmed))];
    }

    /// <summary>
    /// Sets the account's roles, any number (none: no admin access); it has what any of them allows. Only a SuperAdmin
    /// makes someone a SuperAdmin or changes a SuperAdmin's roles, and nobody changes their own (so the SuperAdmin doing
    /// it is always left).
    /// </summary>
    [HttpPost("people/{id}/roles")]
    [Authorize(Policy = AdminPolicyProvider.Prefix + AdminPermissions.AccessManage)]
    public async Task<IActionResult> SetRoles(string id, SetRolesRequest request, CancellationToken ct)
    {
        if (id == CallerId)
            return Problem(400, "You can't change your own roles.");
        var all = await access.RolesAsync(ct);
        var wanted = new List<string>();
        foreach (var name in (request.Roles ?? []).Where(n => !string.IsNullOrWhiteSpace(n)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (all.GetValueOrDefault(name.Trim()) is not { } role)
                return Problem(400, $"There's no role called {name}.");
            wanted.Add(role.Name);
        }
        if (!await db.Users.AnyAsync(u => u.Id == id, ct))
            return Problem(404, "User not found.");
        var current = await db.AdminUserRoles.Where(r => r.UserId == id).ToListAsync(ct);
        var isSuper = (await access.OfAsync(User, ct))?.IsSuperAdmin == true;
        if (!isSuper && (wanted.Contains(AdminRoles.SuperAdmin) || current.Any(r => r.RoleName == AdminRoles.SuperAdmin)))
            return Problem(403, "Only a SuperAdmin can make someone a SuperAdmin or change a SuperAdmin's roles.");
        // The roles given and the ones taken away; the rest stay as they are.
        var had = current.Select(r => r.RoleName).ToList();
        if (await BeyondMineAsync([.. wanted.Except(had).Concat(had.Except(wanted)).Select(n => all.GetValueOrDefault(n)).OfType<AdminRoleInfo>()], ct) is { } beyond)
            return beyond;
        db.AdminUserRoles.RemoveRange(current.Where(r => !wanted.Contains(r.RoleName)));
        db.AdminUserRoles.AddRange(wanted.Where(n => current.All(r => r.RoleName != n)).Select(n => new AdminUserRole { UserId = id, RoleName = n }));
        await db.SaveChangesAsync(ct);
        access.UserChanged(id);
        log.LogInformation("Admin {Admin} set the roles of {User} to {Roles}", CallerId, id, wanted.Count == 0 ? "none" : string.Join(", ", wanted));
        return NoContent();
    }

    /// <summary>SuperAdmin never changes; and only a SuperAdmin changes the role they have themselves.</summary>
    async Task<ObjectResult?> UnchangeableAsync(AdminRoleDefinition role, CancellationToken ct)
    {
        if (role.Name == AdminRoles.SuperAdmin)
            return Problem(400, "SuperAdmin always has full access and can't be changed.");
        var mine = await access.OfAsync(User, ct);
        if (mine != null && !mine.IsSuperAdmin && mine.Names.Contains(role.Name, StringComparer.OrdinalIgnoreCase))
            return Problem(403, "That's one of your own roles: someone else with Manage admin access (or a SuperAdmin) has to change it.");
        return null;
    }

    /// <summary>Refuses, for anyone but a SuperAdmin, roles that allow something the caller may not do themselves.</summary>
    async Task<ObjectResult?> BeyondMineAsync(IEnumerable<AdminRoleInfo> roles, CancellationToken ct)
    {
        var mine = await access.OfAsync(User, ct);
        if (mine == null)
            return Problem(403, "This account no longer has admin access.");
        return mine.IsSuperAdmin || roles.All(mine.Covers)
            ? null
            : Problem(403, "That role allows more than yours do. Someone with that access (or a SuperAdmin) has to do this.");
    }

    static AdminRoleInfo Info(AdminRoleDefinition r) => new(r.Name, r.FullAccess, r.Permissions.ToHashSet());

    ObjectResult? Invalid(AdminRoleRequest request, out string name, out List<string> permissions)
    {
        name = Spaces().Replace(request.Name?.Trim() ?? "", " ");
        permissions = [];
        if (name.Length is 0 or > AdminRoleDefinition.NameLength || !NameChars().IsMatch(name))
            return Problem(400, $"Give it a name of up to {AdminRoleDefinition.NameLength} letters, digits, spaces, dashes or underscores.");
        if (request.Description?.Trim().Length > 300)
            return Problem(400, "Keep the description under 300 characters.");
        var unknown = (request.Permissions ?? []).FirstOrDefault(p => !AdminPermissions.IsKnown(p));
        if (unknown != null)
            return Problem(400, $"Unknown permission \"{unknown}\".");
        var picked = (request.Permissions ?? []).ToHashSet();
        // An action comes with seeing its tab (the tab is where it's done).
        foreach (var p in AdminPermissions.All.Where(p => !p.IsView && picked.Contains(p.Key)))
            if (AdminPermissions.All.FirstOrDefault(v => v.IsView && v.Tab == p.Tab) is { } view)
                picked.Add(view.Key);
        permissions = [.. AdminPermissions.All.Select(p => p.Key).Where(picked.Contains)];
        return null;
    }

    ObjectResult Problem(int status, string title) => Problem(title: title, statusCode: status);

    string CallerId => User.FindFirst("sub")?.Value ?? "";

    static AdminRoleDto Dto(AdminRoleDefinition r, int members) =>
        new(r.Name, r.Description, r.FullAccess || r.Name == AdminRoles.SuperAdmin, r.FullAccess || r.Name == AdminRoles.SuperAdmin
            ? [.. AdminPermissions.All.Select(p => p.Key)]
            : r.Permissions, r.BuiltIn, members);

    [GeneratedRegex(@"^[\p{L}\p{N} _-]+$")]
    private static partial Regex NameChars();
    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
