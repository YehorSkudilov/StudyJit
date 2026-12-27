using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using StudyJit.Api.Auth;
using StudyJit.Api.Data;

namespace StudyJit.Api.Admin;

/// <summary>
/// Who may use the web admin: anyone with one or more roles (admin_user_roles, <see cref="AdminUserRole"/>), which
/// <see cref="TokenService"/> puts in the access token's "role" claims; what each role may see and do is in admin_roles
/// (<see cref="AdminRoleDefinition"/>, changed in the web admin's Access tab), checked on every request, and someone with
/// several has what any of them allows.
/// <list type="bullet">
///   <item><see cref="SuperAdmin"/>: everything, always; only a SuperAdmin can make or change a SuperAdmin.</item>
///   <item><see cref="Admin"/>: built in, full access to begin with; it can be narrowed down like any other.</item>
/// </list>
/// The first SuperAdmin comes from Admin__BootstrapEmails (see <see cref="AdminBootstrapper"/>).
/// </summary>
public static class AdminRoles
{
    public const string Admin = "Admin";
    public const string SuperAdmin = "SuperAdmin";
}

/// <summary>One thing a web admin role can be allowed: seeing a tab, or doing something on it.</summary>
/// <param name="Key">What's stored in a role and checked by the "admin:…" policies, e.g. "deployments.run".</param>
/// <param name="Tab">The web admin tab it belongs to (its screen id); an action needs its tab's view too.</param>
/// <param name="IsView">Seeing the tab (and reading what's on it), rather than an action on it.</param>
public record AdminPermission(string Key, string Tab, string Label, string Description, bool IsView);

/// <summary>
/// Everything a web admin role can be allowed, tab by tab: each tab's view, then the actions on it. The API checks these
/// on every admin endpoint ([Authorize(Policy = "admin:…")], <see cref="AdminPolicyProvider"/>); the web admin only hides
/// what would be refused. A role with full access has all of them, including any added later. The shared screens' keys
/// (logs, stats, deployments) are AppSkeleton.Server's (AdminPolicies).
/// </summary>
public static class AdminPermissions
{
    public const string Dashboard = "dashboard.view";
    public const string Users = "users.view";
    public const string UsersManage = "users.manage";
    public const string UsersPro = "users.pro";
    public const string UsersDelete = "users.delete";
    public const string Generation = "generation.view";
    public const string GenerationManage = "generation.manage";
    public const string Bugs = "bugs.view";
    public const string BugsManage = "bugs.manage";
    public const string AccessManage = "access.manage";
    public const string Settings = "settings.view";
    public const string SettingsEdit = "settings.edit";
    public const string Deployments = AppSkeleton.Server.Admin.AdminPolicies.DeploymentsPermission;
    public const string DeploymentsRun = AppSkeleton.Server.Admin.AdminPolicies.DeploymentsRunPermission;
    public const string Logs = AppSkeleton.Server.Admin.AdminPolicies.LogsPermission;
    public const string Stats = AppSkeleton.Server.Admin.AdminPolicies.StatsPermission;

    /// <summary>In the order the web admin lists them: by tab, as the menu has them, each tab's view first.</summary>
    public static readonly IReadOnlyList<AdminPermission> All =
    [
        new(Dashboard, "dashboard", "See the dashboard", "Totals, sign-ups, study sets and the generation queue at a glance.", true),

        new(Users, "users", "See users", "The user list and each user's study sets, files and Pro.", true),
        new(UsersManage, "users", "Manage users", "Make accounts, disable, deactivate and enable them, and sign them out.", false),
        new(UsersPro, "users", "Give Pro", "Give StudyJit Pro without a store, or take it back.", false),
        new(UsersDelete, "users", "Delete accounts", "Delete an account and everything in it, for good.", false),

        new(Generation, "generation", "See generation", "The AI generation queue and recent failures.", true),
        new(GenerationManage, "generation", "Retry generation", "Queue a failed study set again.", false),

        new(Bugs, "bugs", "See bugs", "Crashes and errors from the app, the server and the web admin, one report per distinct error.", true),
        new(BugsManage, "bugs", "Manage bugs", "Mark bugs in progress, done or ignored, open them again, and add a note.", false),

        new(Deployments, "deployments", "See deployments", "Workflows and their runs.", true),
        new(DeploymentsRun, "deployments", "Run deployments", "Run, cancel and re-run workflows (publishing the app and the server).", false),
        new(Logs, "logs", "See server logs", "The server's latest log lines: requests, warnings and errors.", true),
        new(Stats, "stats", "See server stats", "The server's CPU and memory, and each endpoint's requests, timing and errors.", true),

        new(Settings, "settings", "See settings", "Sign-up, accounts nobody uses, StudyJit Pro (subscriptions, what's free) and the ads.", true),
        new(SettingsEdit, "settings", "Change settings", "Change the settings, or reset them.", false),

        new(AccessManage, "access", "Manage admin access", "Make and change roles, and give people a role (only a SuperAdmin can make or change a SuperAdmin).", false),
    ];

    static readonly HashSet<string> Keys = [.. All.Select(p => p.Key)];

    public static bool IsKnown(string key) => Keys.Contains(key);
}

/// <summary>One of a person's web admin roles (admin_user_roles): someone can have several, and has what any of them allows.</summary>
public class AdminUserRole
{
    public string UserId { get; set; } = "";
    public string RoleName { get; set; } = "";
}

/// <summary>
/// A web admin role (admin_roles): what the people given it (<see cref="AdminUserRole"/>) may see and do. SuperAdmin and
/// Admin are built in; SuperAdmin always has full access and can't be changed. The rest are made in the Access tab.
/// </summary>
public class AdminRoleDefinition
{
    public const int NameLength = 40;

    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    /// <summary>Everything, including permissions added later; <see cref="Permissions"/> is then ignored.</summary>
    public bool FullAccess { get; set; }
    /// <summary>Keys from <see cref="AdminPermissions"/>.</summary>
    public List<string> Permissions { get; set; } = [];
    /// <summary>SuperAdmin and Admin: can't be renamed or deleted.</summary>
    public bool BuiltIn { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>
/// A role as checks need it, or someone's roles together (<see cref="Roles"/>): its name ("Admin + Support" for several),
/// and whether it allows a permission (any of them does).
/// </summary>
public sealed record AdminRoleInfo(string Name, bool FullAccess, IReadOnlySet<string> Permissions, IReadOnlyList<string>? Roles = null)
{
    /// <summary>The role names it's made of: just its own, or each of someone's.</summary>
    public IReadOnlyList<string> Names => Roles ?? [Name];

    public bool IsSuperAdmin => Names.Contains(AdminRoles.SuperAdmin);

    /// <summary>Someone's roles as one: everything any of them allows, full access if any has it.</summary>
    public static AdminRoleInfo? Combine(IReadOnlyList<AdminRoleInfo> roles) => roles.Count switch
    {
        0 => null,
        1 => roles[0],
        _ => new AdminRoleInfo(string.Join(" + ", roles.Select(r => r.Name)), roles.Any(r => r.FullAccess),
            roles.SelectMany(r => r.Permissions).ToHashSet(), [.. roles.Select(r => r.Name)]),
    };

    public bool Can(string permission) => FullAccess || Permissions.Contains(permission);

    /// <summary>Allows everything <paramref name="other"/> does.</summary>
    public bool Covers(AdminRoleInfo other) => FullAccess || (!other.FullAccess && other.Permissions.All(Permissions.Contains));

    /// <summary>Every permission it has, in the catalogue's order.</summary>
    public List<string> Effective() => [.. AdminPermissions.All.Select(p => p.Key).Where(Can)];
}

/// <summary>
/// The roles, read from the database and kept for a short while (every admin request checks one), dropped as soon as one
/// changes here. Also makes sure the built-in roles exist.
/// </summary>
public class AdminAccess(IServiceScopeFactory scopes, IMemoryCache cache, TimeProvider time, ILogger<AdminAccess> log)
{
    const string CacheKey = "admin:roles";

    public async Task<IReadOnlyDictionary<string, AdminRoleInfo>> RolesAsync(CancellationToken ct = default)
    {
        if (cache.TryGetValue(CacheKey, out IReadOnlyDictionary<string, AdminRoleInfo>? kept) && kept != null)
            return kept;
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApiDbContext>();
        var roles = (await db.AdminRoles.AsNoTracking().ToListAsync(ct))
            .ToDictionary(r => r.Name, r => new AdminRoleInfo(r.Name, r.FullAccess || r.Name == AdminRoles.SuperAdmin, r.Permissions.ToHashSet()),
                StringComparer.OrdinalIgnoreCase);
        cache.Set(CacheKey, (IReadOnlyDictionary<string, AdminRoleInfo>)roles, TimeSpan.FromSeconds(30));
        return roles;
    }

    /// <summary>
    /// The signed-in admin's roles together, as they are now (not as their access token has them, which lasts up to its
    /// lifetime), so taking someone's access away or changing their roles takes effect at once; null for anyone else.
    /// </summary>
    public async Task<AdminRoleInfo?> OfAsync(System.Security.Claims.ClaimsPrincipal user, CancellationToken ct = default)
    {
        // Only admins' tokens carry a role: everyone else is turned away without a lookup.
        if (user.FindFirst(AuthPolicies.RoleClaim) == null || user.FindFirst("sub")?.Value is not { } id)
            return null;
        return await OfUserAsync(id, ct);
    }

    /// <summary>Someone's roles together (<see cref="AdminRoleInfo.Combine"/>); null without any.</summary>
    public async Task<AdminRoleInfo?> OfUserAsync(string userId, CancellationToken ct = default)
    {
        var all = await RolesAsync(ct);
        return AdminRoleInfo.Combine([.. (await NamesOfAsync(userId, ct)).Select(n => all.GetValueOrDefault(n)).OfType<AdminRoleInfo>()]);
    }

    /// <summary>The names of someone's roles, kept for a little while (every admin request asks).</summary>
    public async Task<IReadOnlyList<string>> NamesOfAsync(string userId, CancellationToken ct = default)
    {
        var key = UserKey(userId);
        if (cache.TryGetValue(key, out IReadOnlyList<string>? names) && names != null)
            return names;
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApiDbContext>();
        names = await db.AdminUserRoles.Where(r => r.UserId == userId).OrderBy(r => r.RoleName).Select(r => r.RoleName).ToListAsync(ct);
        cache.Set(key, names, TimeSpan.FromSeconds(30));
        return names;
    }

    /// <summary>Someone's role changed (or their account went): the next request reads it again.</summary>
    public void UserChanged(string userId) => cache.Remove(UserKey(userId));

    static string UserKey(string id) => $"admin:user:{id}";

    public void Changed() => cache.Remove(CacheKey);

    /// <summary>At startup: the built-in SuperAdmin and Admin roles (both full access), when they're missing.</summary>
    public async Task EnsureRolesAsync(CancellationToken ct = default)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApiDbContext>();
        var existing = await db.AdminRoles.Select(r => r.Name).ToListAsync(ct);
        var now = time.GetUtcNow();
        void Add(string name, string description)
        {
            if (existing.Contains(name, StringComparer.OrdinalIgnoreCase))
                return;
            db.AdminRoles.Add(new AdminRoleDefinition { Name = name, Description = description, FullAccess = true, BuiltIn = true, CreatedAt = now, UpdatedAt = now });
        }
        Add(AdminRoles.SuperAdmin, "Everything, always. Only a SuperAdmin can make or change a SuperAdmin.");
        Add(AdminRoles.Admin, "Everything, for now. Narrow it down whenever you like.");
        if (db.ChangeTracker.HasChanges())
        {
            await db.SaveChangesAsync(ct);
            log.LogInformation("Admin roles: added the built-in roles");
            Changed();
        }
    }
}

/// <summary>
/// Makes the accounts in Admin:BootstrapEmails (Admin__BootstrapEmails, comma-separated) SuperAdmins at startup, so
/// there's someone to hand out the other roles. An account made after startup gets it on its first sign-in or session
/// refresh with its email verified (<see cref="TokenService.IssueAsync"/> asks <see cref="IsBootstrapEmail"/>), so no restart is needed.
/// Accounts that already have a role keep it, so a SuperAdmin can still change it from the web admin. Admin access needs
/// a verified email as well (a code emailed to it), so signing up with someone else's bootstrap email gets nothing.
/// </summary>
public static class AdminBootstrapper
{
    public static async Task RunAsync(IServiceProvider services, IConfiguration config)
    {
        var emails = Emails(config);
        if (emails.Length == 0)
            return;

        var db = services.GetRequiredService<ApiDbContext>();
        var log = services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(AdminBootstrapper));
        foreach (var email in emails)
        {
            var normalized = email.ToUpperInvariant();
            var user = await db.Users.FirstOrDefaultAsync(u => u.NormalizedEmail == normalized);
            if (user == null)
            {
                log.LogWarning("Admin bootstrap: a bootstrap email has no account yet; it's made a SuperAdmin once it signs up and is verified.");
                continue;
            }
            if (await db.AdminUserRoles.AnyAsync(r => r.UserId == user.Id))
                continue;
            if (!user.EmailConfirmed)
            {
                log.LogWarning("Admin bootstrap: an account's bootstrap email isn't verified yet; it's made a SuperAdmin once it is.");
                continue;
            }

            db.AdminUserRoles.Add(new AdminUserRole { UserId = user.Id, RoleName = AdminRoles.SuperAdmin });
            log.LogInformation("Admin bootstrap: {User} is now a SuperAdmin.", user.Id);
        }
        await db.SaveChangesAsync();
    }

    public static bool IsBootstrapEmail(IConfiguration config, string? email) =>
        !string.IsNullOrWhiteSpace(email) && Emails(config).Contains(email.Trim(), StringComparer.OrdinalIgnoreCase);

    public static string[] Emails(IConfiguration config) =>
        (config["Admin:BootstrapEmails"] ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}

/// <summary>Allows an admin endpoint only to roles with <paramref name="permission"/> (any admin role when null).</summary>
public class AdminPermissionRequirement(string? permission) : IAuthorizationRequirement
{
    public string? Permission { get; } = permission;
}

public class AdminPermissionHandler(AdminAccess access) : AuthorizationHandler<AdminPermissionRequirement>
{
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, AdminPermissionRequirement requirement)
    {
        var role = await access.OfAsync(context.User);
        if (role != null && (requirement.Permission == null || role.Can(requirement.Permission)))
            context.Succeed(requirement);
    }
}

/// <summary>
/// Makes the "admin:&lt;permission&gt;" policies the admin endpoints ask for (ours and AppSkeleton.Server's shared ones);
/// the rest as configured.
/// </summary>
public class AdminPolicyProvider(IOptions<AuthorizationOptions> options) : DefaultAuthorizationPolicyProvider(options)
{
    public const string Prefix = "admin:";

    public override async Task<AuthorizationPolicy?> GetPolicyAsync(string policyName)
    {
        if (!policyName.StartsWith(Prefix, StringComparison.Ordinal))
            return await base.GetPolicyAsync(policyName);
        var permission = policyName[Prefix.Length..];
        if (!AdminPermissions.IsKnown(permission))
            throw new InvalidOperationException($"Unknown admin permission \"{permission}\".");
        return Build(permission);
    }

    /// <summary>A signed-in admin with a verified email whose role allows <paramref name="permission"/> (any role when null).</summary>
    public static AuthorizationPolicy Build(string? permission) =>
        new AuthorizationPolicyBuilder()
            .RequireAuthenticatedUser()
            .RequireClaim(AuthPolicies.EmailVerifiedClaim, "true")
            .AddRequirements(new AdminPermissionRequirement(permission))
            .Build();
}

/// <summary>
/// A disabled account is locked out until the end of time: sign-in (Identity's lockout) and token refresh refuse it, and
/// disabling revokes its sessions, so it's out once its current access token expires. A shorter lockout is Identity's
/// own, after too many wrong passwords.
/// </summary>
public static class AccountStatus
{
    public const string Active = "Active";
    public const string Locked = "Locked";
    public const string Disabled = "Disabled";
    /// <summary>Not used for a while (or by an admin): its owner opens it again with an emailed code (Auth/AccountActivity.cs).</summary>
    public const string Deactivated = "Deactivated";

    public static readonly DateTimeOffset DisabledUntil = DateTimeOffset.MaxValue;
    /// <summary>A lockout until then or later is a disabled account's.</summary>
    public static readonly DateTimeOffset DisabledFrom = new(9999, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public static bool IsDisabled(AppUser user) => user.LockoutEnd is { } end && end.Year >= 9999;

    public static string Of(AppUser user, bool deactivated, DateTimeOffset now) =>
        IsDisabled(user) ? Disabled : deactivated ? Deactivated : user.LockoutEnd is { } end && end > now ? Locked : Active;
}
