using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using StudyJit.Api.Auth;
using StudyJit.Api.Controllers;
using StudyJit.Api.Data;
using StudyJit.Api.Files;
using StudyJit.Api.Quizzes;
using StudyJit.Api.Subscriptions;

namespace StudyJit.Api.Admin;

public record DayCount(string Date, int Count);

public record AdminUserRow(
    string Id,
    string Email,
    string Name,
    DateTimeOffset CreatedAt,
    List<string> Roles,
    string Status,
    bool EmailVerified,
    int Quizzes,
    int Files,
    long StorageBytes,
    bool Pro,
    DateTimeOffset? ProGrantedUntil,
    DateTimeOffset? LastUsedAt,
    DateTimeOffset? DeactivatedAt,
    int? DeactivatedDays,
    bool KeepActive);

public record DashboardResponse(
    int TotalUsers,
    int NewUsers7d,
    int NewUsers30d,
    int DisabledUsers,
    int DeactivatedUsers,
    int Admins,
    int ProMembers,
    int QuizzesTotal,
    int QuizzesGenerated,
    int QuestionsTotal,
    int FilesTotal,
    long StorageBytes,
    int Queued,
    int Generating,
    int Failed,
    List<DayCount> SignupsByDay,
    List<DayCount> QuizzesByDay,
    List<AdminUserRow> RecentUsers);

public record AdminQuizRow(
    int Id,
    string Name,
    string UserId,
    string UserEmail,
    string Status,
    int? QueueNumber,
    int NumQuestions,
    int Questions,
    decimal? LastScore,
    int Files,
    DateTimeOffset CreatedAt);

public record AdminFileRow(int Id, string Name, long Size, string? MimeType, DateTimeOffset UploadedAt);

public record AdminUserDetail(AdminUserRow User, string? Bio, int ActiveSessions, List<AdminQuizRow> Quizzes, List<AdminFileRow> Files);

public record GenerationResponse(bool OpenAiConfigured, List<AdminQuizRow> Running, List<AdminQuizRow> Queued, List<AdminQuizRow> RecentFailed);

public record SetDisabledRequest(bool Disabled);

/// <param name="Deactivated">As when it isn't used for a while; false: active again, without a code.</param>
public record SetDeactivatedRequest(bool Deactivated);

/// <param name="KeepActive">Never deactivated for not being used.</param>
public record SetKeepActiveRequest(bool KeepActive);

public record CreateUserRequest(string? Email, string? Name, string? Password);

/// <param name="Until">Pro until then (year 9999: for good); null takes it back.</param>
public record SetProRequest(DateTimeOffset? Until);

/// <summary>
/// The web admin's StudyJit screens (StudyJit.AdminWeb): the dashboard, users and the generation queue. Each endpoint
/// needs the permission its roles allow (Admin/AdminRoles.cs).
/// </summary>
[Route("api/admin")]
[Authorize(Policy = AuthPolicies.AdminAccess)]
public class AdminController(ApiDbContext db, Microsoft.AspNetCore.Identity.UserManager<AppUser> userManager, ICurrentUser me, TokenService tokens, FileStorage storage, QuizGenerationQueue queue,
    OpenAiQuizClient openAi, AdminAccess admins, AccountActivity activity, EmailSender email, IConfiguration config, TimeProvider clock, ILogger<AdminController> log) : ApiControllerBase
{
    const string P = AdminPolicyProvider.Prefix;

    [HttpGet("dashboard")]
    [Authorize(Policy = P + AdminPermissions.Dashboard)]
    [ProducesResponseType<DashboardResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Dashboard(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var since30 = now.AddDays(-30);
        var since7 = now.AddDays(-7);
        var signups = await db.Users.Where(u => u.CreatedAt >= since30).Select(u => u.CreatedAt).ToListAsync(ct);
        var quizDates = await db.Quizzes.Where(q => q.CreatedAt >= since30).Select(q => q.CreatedAt).ToListAsync(ct);

        return Ok(new DashboardResponse(
            TotalUsers: await db.Users.CountAsync(ct),
            NewUsers7d: signups.Count(d => d >= since7),
            NewUsers30d: signups.Count,
            DisabledUsers: await db.Users.CountAsync(u => u.LockoutEnd >= AccountStatus.DisabledFrom, ct),
            DeactivatedUsers: await db.AccountUses.CountAsync(u => u.DeactivatedAt != null, ct),
            Admins: await db.AdminUserRoles.Select(r => r.UserId).Distinct().CountAsync(ct),
            ProMembers: await db.Users.CountAsync(u => (u.ProGrantedUntil != null && u.ProGrantedUntil > now)
                || db.Subscriptions.Any(x => x.UserId == u.Id && !x.Test && ProAccess.EntitledStates.Contains(x.State) && (x.ExpiresAt == null || x.ExpiresAt > now)), ct),
            QuizzesTotal: await db.Quizzes.CountAsync(ct),
            QuizzesGenerated: await db.Quizzes.CountAsync(q => q.GenerationStatus == GenerationStatus.Success, ct),
            QuestionsTotal: await db.QuizQuestions.CountAsync(ct),
            FilesTotal: await db.Files.CountAsync(ct),
            StorageBytes: await db.Files.SumAsync(f => (long?)f.Size, ct) ?? 0,
            Queued: await db.Quizzes.CountAsync(q => q.GenerationStatus == GenerationStatus.Queued, ct),
            Generating: await db.Quizzes.CountAsync(q => q.GenerationStatus == GenerationStatus.Pending, ct),
            Failed: await db.Quizzes.CountAsync(q => q.GenerationStatus == GenerationStatus.Failed, ct),
            SignupsByDay: ByDay(signups, now),
            QuizzesByDay: ByDay(quizDates, now),
            RecentUsers: await UserRows(db.Users.OrderByDescending(u => u.CreatedAt).Take(8), ct)));
    }

    /// <summary>Up to 300 accounts, newest first. q searches email and name; filter is new, admins, pro, deactivated or disabled.</summary>
    [HttpGet("users")]
    [Authorize(Policy = P + AdminPermissions.Users)]
    [ProducesResponseType<List<AdminUserRow>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Users(string? q, string? filter, CancellationToken ct)
    {
        var users = db.Users.AsQueryable();
        if (!string.IsNullOrWhiteSpace(q))
        {
            var pattern = $"%{q.Trim()}%";
            users = users.Where(u => EF.Functions.ILike(u.Email!, pattern) || EF.Functions.ILike(u.Name, pattern));
        }
        var now = clock.GetUtcNow();
        var since7 = now.AddDays(-7);
        users = filter switch
        {
            "new" => users.Where(u => u.CreatedAt >= since7),
            "admins" => users.Where(u => db.AdminUserRoles.Any(r => r.UserId == u.Id)),
            "pro" => users.Where(u => (u.ProGrantedUntil != null && u.ProGrantedUntil > now)
                || db.Subscriptions.Any(x => x.UserId == u.Id && ProAccess.EntitledStates.Contains(x.State) && (x.ExpiresAt == null || x.ExpiresAt > now))),
            "deactivated" => users.Where(u => db.AccountUses.Any(x => x.UserId == u.Id && x.DeactivatedAt != null)),
            "disabled" => users.Where(u => u.LockoutEnd >= AccountStatus.DisabledFrom),
            _ => users,
        };
        return Ok(await UserRows(users.OrderByDescending(u => u.CreatedAt).Take(300), ct));
    }

    [HttpGet("users/{id}")]
    [Authorize(Policy = P + AdminPermissions.Users)]
    [ProducesResponseType<AdminUserDetail>(StatusCodes.Status200OK)]
    public async Task<IActionResult> UserDetail(string id, CancellationToken ct)
    {
        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == id, ct);
        if (user == null)
            return NotFoundError("User not found.");
        var now = clock.GetUtcNow();
        var row = (await UserRows(db.Users.Where(u => u.Id == id), ct)).Single();
        return Ok(new AdminUserDetail(
            row,
            user.Bio,
            await db.RefreshTokens.CountAsync(t => t.UserId == id && t.RevokedAt == null && t.ExpiresAt > now, ct),
            await QuizRows(db.Quizzes.Where(q => q.UserId == id).OrderByDescending(q => q.Id).Take(200), ct),
            await db.Files.Where(f => f.UserId == id).OrderByDescending(f => f.UploadedAt).Take(200)
                .Select(f => new AdminFileRow(f.Id, f.Name, f.Size, f.MimeType, f.UploadedAt)).ToListAsync(ct)));
    }

    /// <summary>
    /// Creates an account with the password given (the admin passes it on), e.g. while sign-up is off. Admin roles are given
    /// on the Access screen.
    /// </summary>
    [HttpPost("users")]
    [Authorize(Policy = P + AdminPermissions.UsersManage)]
    [ProducesResponseType<AdminUserRow>(StatusCodes.Status200OK)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> CreateUser(CreateUserRequest request, CancellationToken ct)
    {
        var address = request.Email?.Trim() ?? "";
        var name = request.Name?.Trim() ?? "";
        if (address.Length == 0 || name.Length == 0 || string.IsNullOrEmpty(request.Password))
            return BadRequestError("Email, name, and password are required.");
        if (await userManager.FindByEmailAsync(address) != null)
            return ConflictError("An account with this email already exists.");

        var user = new AppUser { UserName = address, Email = address, Name = name, CreatedAt = clock.GetUtcNow() };
        var result = await userManager.CreateAsync(user, request.Password);
        if (!result.Succeeded)
            return BadRequestError(result.Errors.First().Description);
        return Ok((await UserRows(db.Users.Where(u => u.Id == user.Id), ct)).Single());
    }

    /// <summary>Disables (locks out for good and signs out everywhere) or re-enables an account.</summary>
    [HttpPost("users/{id}/disabled")]
    [Authorize(Policy = P + AdminPermissions.UsersManage)]
    [ProducesResponseType<SuccessResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> SetDisabled(string id, SetDisabledRequest request, CancellationToken ct)
    {
        if (id == me.Id)
            return BadRequestError("You can't disable your own account.");
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == id, ct);
        if (user == null)
            return NotFoundError("User not found.");
        if (await IsSuperAdminAsync(id, ct) && !await IsSuperAdminAsync(me.Id, ct))
            return Error(StatusCodes.Status403Forbidden, "Only a SuperAdmin can disable a SuperAdmin.");

        user.LockoutEnd = request.Disabled ? AccountStatus.DisabledUntil : null;
        user.AccessFailedCount = 0;
        await db.SaveChangesAsync(ct);
        if (request.Disabled)
            await tokens.RevokeAllAsync(id, ct);
        return Ok(Success());
    }

    /// <summary>
    /// Deactivates the account as not being used for a while does (Auth/AccountActivity.cs): signed out everywhere, nothing
    /// deleted, open again with a code emailed to its owner when they sign in. Or reactivates it, without a code.
    /// </summary>
    [HttpPost("users/{id}/deactivated")]
    [Authorize(Policy = P + AdminPermissions.UsersManage)]
    public async Task<IActionResult> SetDeactivated(string id, SetDeactivatedRequest request, CancellationToken ct)
    {
        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == id, ct);
        if (user == null)
            return NotFoundError("User not found.");
        if (await IsSuperAdminAsync(id, ct) && !await IsSuperAdminAsync(me.Id, ct))
            return Error(StatusCodes.Status403Forbidden, "Only a SuperAdmin can change a SuperAdmin.");

        if (request.Deactivated)
        {
            // Whoever's never deactivated on their own isn't by hand either: they couldn't come back, or come back at once.
            if (AdminBootstrapper.IsBootstrapEmail(config, user.Email) || await db.AdminUserRoles.AnyAsync(r => r.UserId == id, ct))
                return BadRequestError("An admin's account can't be deactivated. Take the role away first, or disable it.");
            if (!email.IsAvailable || string.IsNullOrWhiteSpace(user.Email))
                return BadRequestError("No code could reach them to come back: email isn't set up on the server, or the account has none.");
            if (!user.EmailConfirmed)
                return BadRequestError("Their email isn't verified, so the code to come back might not reach them.");
            await activity.DeactivateAsync(id, ct);
        }
        else
            await activity.ReactivateAsync(id, ct: ct);
        log.LogInformation("Admin {Admin} {Action} the account {User}", me.Id, request.Deactivated ? "deactivated" : "reactivated", id);
        return NoContent();
    }

    /// <summary>
    /// Never deactivate this account for not being used (e.g. the one the stores' reviewers sign in with), or treat it like
    /// the others again, its days counted from now.
    /// </summary>
    [HttpPost("users/{id}/keep-active")]
    [Authorize(Policy = P + AdminPermissions.UsersManage)]
    public async Task<IActionResult> SetKeepActive(string id, SetKeepActiveRequest request, CancellationToken ct)
    {
        if (!await db.Users.AnyAsync(u => u.Id == id, ct))
            return NotFoundError("User not found.");
        if (await IsSuperAdminAsync(id, ct) && !await IsSuperAdminAsync(me.Id, ct))
            return Error(StatusCodes.Status403Forbidden, "Only a SuperAdmin can change a SuperAdmin.");
        await activity.SetKeepActiveAsync(id, request.KeepActive, ct);
        log.LogInformation("Admin {Admin} set never deactivate={Keep} on {User}", me.Id, request.KeepActive, id);
        return NoContent();
    }

    [HttpPost("users/{id}/sign-out")]
    [Authorize(Policy = P + AdminPermissions.UsersManage)]
    [ProducesResponseType<SuccessResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> SignOutEverywhere(string id, CancellationToken ct)
    {
        if (await IsSuperAdminAsync(id, ct) && !await IsSuperAdminAsync(me.Id, ct))
            return Error(StatusCodes.Status403Forbidden, "Only a SuperAdmin can sign out a SuperAdmin.");
        await tokens.RevokeAllAsync(id, ct);
        return Ok(Success());
    }

    /// <summary>Gives StudyJit Pro without a store until a date (year 9999: for good), or takes it back (null).</summary>
    [HttpPost("users/{id}/pro")]
    [Authorize(Policy = P + AdminPermissions.UsersPro)]
    [ProducesResponseType<SuccessResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> SetPro(string id, SetProRequest request, CancellationToken ct)
    {
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == id, ct);
        if (user == null)
            return NotFoundError("User not found.");
        if (request.Until is { } until && until <= clock.GetUtcNow())
            return BadRequestError("Pick a date in the future.");
        user.ProGrantedUntil = request.Until;
        await db.SaveChangesAsync(ct);
        log.LogInformation("Admin {Admin} set the Pro of {User} to {Until}", me.Id, id, request.Until?.ToString("u") ?? "none");
        return Ok(Success());
    }

    /// <summary>Deletes the account, everything it owns and its files on disk.</summary>
    [HttpDelete("users/{id}")]
    [Authorize(Policy = P + AdminPermissions.UsersDelete)]
    [ProducesResponseType<SuccessResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> DeleteUser(string id, CancellationToken ct)
    {
        if (id == me.Id)
            return BadRequestError("You can't delete your own account here.");
        if (await IsSuperAdminAsync(id, ct) && !await IsSuperAdminAsync(me.Id, ct))
            return Error(StatusCodes.Status403Forbidden, "Only a SuperAdmin can delete a SuperAdmin.");
        var deleted = await db.Users.Where(u => u.Id == id).ExecuteDeleteAsync(ct);
        if (deleted == 0)
            return NotFoundError("User not found.");
        storage.DeleteUserFolder(id);
        admins.UserChanged(id);
        log.LogInformation("Admin {Admin} deleted the account {User}", me.Id, id);
        return Ok(Success());
    }

    /// <summary>What the generator is doing: the running quizzes, the queue in order, and the latest failures.</summary>
    [HttpGet("generation")]
    [Authorize(Policy = P + AdminPermissions.Generation)]
    [ProducesResponseType<GenerationResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Generation(CancellationToken ct)
    {
        var (running, waiting) = queue.Snapshot();
        var listed = waiting.Concat(running).ToArray();
        var rows = await QuizRows(db.Quizzes.Where(q => listed.Contains(q.Id)), ct);
        var failed = await QuizRows(db.Quizzes.Where(q => q.GenerationStatus == GenerationStatus.Failed).OrderByDescending(q => q.Id).Take(30), ct);
        return Ok(new GenerationResponse(
            openAi.IsConfigured,
            running.Select(id => rows.FirstOrDefault(r => r.Id == id)).OfType<AdminQuizRow>().ToList(),
            waiting.Select(id => rows.FirstOrDefault(r => r.Id == id)).OfType<AdminQuizRow>().ToList(),
            failed));
    }

    /// <summary>Queues a quiz for generation again, e.g. after it failed.</summary>
    [HttpPost("quizzes/{id:int}/retry")]
    [Authorize(Policy = P + AdminPermissions.GenerationManage)]
    [ProducesResponseType<SuccessResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Retry(int id, CancellationToken ct)
    {
        var updated = await db.Quizzes.Where(q => q.Id == id && q.GenerationStatus != GenerationStatus.Pending)
            .ExecuteUpdateAsync(s => s.SetProperty(q => q.GenerationStatus, GenerationStatus.Queued), ct);
        if (updated == 0)
            return NotFoundError("Quiz not found, or it's generating right now.");
        await queue.EnqueueAsync(id, ct: CancellationToken.None);
        return Ok(Success());
    }

    async Task<bool> IsSuperAdminAsync(string userId, CancellationToken ct) =>
        (await admins.NamesOfAsync(userId, ct)).Contains(AdminRoles.SuperAdmin);

    async Task<List<AdminUserRow>> UserRows(IQueryable<AppUser> users, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var rows = await users.Select(u => new
        {
            User = u,
            Quizzes = db.Quizzes.Count(q => q.UserId == u.Id),
            Files = db.Files.Count(f => f.UserId == u.Id),
            Storage = db.Files.Where(f => f.UserId == u.Id).Sum(f => (long?)f.Size) ?? 0,
            Roles = db.AdminUserRoles.Where(r => r.UserId == u.Id).OrderBy(r => r.RoleName).Select(r => r.RoleName).ToList(),
            Use = db.AccountUses.FirstOrDefault(x => x.UserId == u.Id),
            LastSession = db.RefreshTokens.Where(t => t.UserId == u.Id).Max(t => (DateTimeOffset?)t.CreatedAt),
            Subscribed = db.Subscriptions.Any(x => x.UserId == u.Id && ProAccess.EntitledStates.Contains(x.State) && (x.ExpiresAt == null || x.ExpiresAt > now)),
        }).ToListAsync(ct);
        return rows.Select(r =>
        {
            var granted = r.User.ProGrantedUntil is { } g && g > now ? g : (DateTimeOffset?)null;
            return new AdminUserRow(r.User.Id, r.User.Email ?? "", r.User.Name, r.User.CreatedAt, r.Roles, AccountStatus.Of(r.User, r.Use?.DeactivatedAt != null, now),
                r.User.EmailConfirmed, r.Quizzes, r.Files, r.Storage, r.Subscribed || granted != null, granted,
                r.Use?.LastUsedAt is { } used && !(r.LastSession > used) ? used : r.LastSession, r.Use?.DeactivatedAt, r.Use?.DeactivatedDays, r.Use?.KeepActive ?? false);
        }).ToList();
    }

    Task<List<AdminQuizRow>> QuizRows(IQueryable<Quiz> quizzes, CancellationToken ct) =>
        quizzes.Join(db.Users, q => q.UserId, u => u.Id, (q, u) => new AdminQuizRow(
            q.Id, q.Name, u.Id, u.Email ?? "", q.GenerationStatus, q.QueueNumber, q.NumQuestions,
            db.QuizQuestions.Count(x => x.QuizId == q.Id), q.LastScore, db.QuizFiles.Count(l => l.QuizId == q.Id), q.CreatedAt))
        .ToListAsync(ct);

    static List<DayCount> ByDay(List<DateTimeOffset> dates, DateTimeOffset now)
    {
        var counts = dates.GroupBy(d => d.UtcDateTime.Date).ToDictionary(g => g.Key, g => g.Count());
        return Enumerable.Range(0, 30).Select(i => now.UtcDateTime.Date.AddDays(i - 29))
            .Select(day => new DayCount(day.ToString("yyyy-MM-dd"), counts.GetValueOrDefault(day))).ToList();
    }
}
