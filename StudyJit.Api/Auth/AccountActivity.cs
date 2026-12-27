using System.Data.Common;
using AppSkeleton.Server.Accounts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;
using StudyJit.Api.Admin;
using StudyJit.Api.Data;
using StudyJit.Api.Quizzes;

namespace StudyJit.Api.Auth;

/// <summary>A session was asked for on a deactivated account; answered as <see cref="AccountPaused.SessionEnded"/>.</summary>
public class AccountDeactivatedException(int? days) : Exception("This account is deactivated.")
{
    public int? Days { get; } = days;
}

/// <summary>
/// Accounts not used for a while (<see cref="InactiveAccounts"/>, the rule every app shares): notes when each is used,
/// deactivates the ones that are due (the daily job for all of them, a sign-in or refresh for its own) and reactivates
/// them. Deactivated is neither disabled nor deleted: everything stays as it is, store subscriptions included, but there
/// are no sessions, and study sets still queued wait (<see cref="QuizGenerationQueue.Hold"/>), until the owner enters the
/// emailed code. Every change is one statement that checks the row as it is then, so any number of them can run at once.
/// </summary>
public class AccountActivity(ApiDbContext db, ServerSettings settings, EmailSender email, IConfiguration config, RecentlyUsedAccounts recent,
    QuizGenerationQueue generation, TimeProvider clock, ILogger<AccountActivity> log)
{
    /// <summary>
    /// Notes that the account is used now. False when it's deactivated, and then nothing is noted: whatever asked must not
    /// go on. (True for an account that's gone: its own errors say so.)
    /// </summary>
    public async Task<bool> UsedAsync(string userId, CancellationToken ct = default)
    {
        var now = InactiveAccounts.Now(clock);
        var written = await db.Database.ExecuteSqlAsync($"""
            INSERT INTO account_use ("UserId", "LastUsedAt", "KeepActive")
            SELECT u."Id", {now}, false FROM "AspNetUsers" u WHERE u."Id" = {userId}
            ON CONFLICT ("UserId") DO UPDATE SET "LastUsedAt" = GREATEST(account_use."LastUsedAt", EXCLUDED."LastUsedAt")
            WHERE account_use."DeactivatedAt" IS NULL
            """, ct);
        if (written == 0 && await db.AccountUses.AnyAsync(u => u.UserId == userId && u.DeactivatedAt != null, ct))
            return false;
        recent.Noted(userId);
        // In case a set was queued in the very moment the account was reactivated: it would wait for nothing.
        generation.Release(userId);
        return true;
    }

    /// <summary>The account's row while it's deactivated, else null. Deactivates it first when it's due and the job hasn't got to it.</summary>
    public async Task<AccountUse?> DeactivatedAsync(string userId, CancellationToken ct = default)
    {
        await DeactivateDueAsync(userId, ct);
        return await db.AccountUses.AsNoTracking().FirstOrDefaultAsync(u => u.UserId == userId && u.DeactivatedAt != null, ct);
    }

    /// <summary>
    /// Whether a code can be asked of its owner. Not of an admin (never deactivated, so one who became an admin since isn't
    /// held up either), nor where no code can be sent: those just sign in.
    /// </summary>
    public async Task<bool> NeedsCodeAsync(AppUser user, CancellationToken ct = default) =>
        email.IsAvailable && !string.IsNullOrWhiteSpace(user.Email) && !AdminBootstrapper.IsBootstrapEmail(config, user.Email)
        && !await db.AdminUserRoles.AnyAsync(r => r.UserId == user.Id, ct);

    /// <summary>
    /// Deactivates every account that's due (or <paramref name="only"/> that one, if it is) and signs them out. Returns how
    /// many.
    /// </summary>
    public async Task<int> DeactivateDueAsync(string? only = null, CancellationToken ct = default)
    {
        var days = await settings.InactiveDaysAsync(ct);
        var now = InactiveAccounts.Now(clock);
        // Without a way to send the code nobody could come back.
        if (days == 0 || !email.IsAvailable || InactiveAccounts.Cutoff(now, days, await ClockStartAsync(ct)) is not { } cutoff)
            return 0;
        var bootstrap = AdminBootstrapper.Emails(config).Select(e => e.ToUpperInvariant()).ToArray();
        // Left alone: admins, accounts an admin exempted, ones whose email isn't verified (the code might reach nobody, or
        // somebody else), and disabled ones (their own state; checked again when they sign in once enabled). A refresh token
        // since the cutoff also counts as use, whatever the row says.
        var ids = await db.Database.SqlQuery<string>($"""
            INSERT INTO account_use ("UserId", "LastUsedAt", "DeactivatedAt", "DeactivatedDays", "KeepActive")
            SELECT u."Id",
                GREATEST(u."CreatedAt", (SELECT max(t."CreatedAt") FROM "RefreshTokens" t WHERE t."UserId" = u."Id")),
                {now}, {days}, false
            FROM "AspNetUsers" u
            LEFT JOIN account_use a ON a."UserId" = u."Id"
            WHERE ({only}::text IS NULL OR u."Id" = {only})
                AND a."DeactivatedAt" IS NULL AND a."KeepActive" IS NOT TRUE
                AND COALESCE(a."LastUsedAt", u."CreatedAt") <= {cutoff}
                AND u."EmailConfirmed" AND u."NormalizedEmail" IS NOT NULL AND NOT (u."NormalizedEmail" = ANY ({bootstrap}))
                AND (u."LockoutEnd" IS NULL OR u."LockoutEnd" < {AccountStatus.DisabledFrom})
                AND NOT EXISTS (SELECT 1 FROM admin_user_roles r WHERE r."UserId" = u."Id")
                AND NOT EXISTS (SELECT 1 FROM "RefreshTokens" t WHERE t."UserId" = u."Id" AND t."CreatedAt" > {cutoff})
            ON CONFLICT ("UserId") DO UPDATE SET "DeactivatedAt" = EXCLUDED."DeactivatedAt", "DeactivatedDays" = EXCLUDED."DeactivatedDays"
            WHERE account_use."DeactivatedAt" IS NULL AND NOT account_use."KeepActive" AND account_use."LastUsedAt" <= {cutoff}
            RETURNING "UserId" AS "Value"
            """).ToListAsync(ct);
        await EndSessionsAsync(ids, now, ct);
        if (only != null && ids.Count > 0)
            log.LogInformation("Account {User} deactivated: not used for {Days} days", only, days);
        return ids.Count;
    }

    /// <summary>An admin deactivates it by hand. False when it was already.</summary>
    public async Task<bool> DeactivateAsync(string userId, CancellationToken ct = default)
    {
        var now = InactiveAccounts.Now(clock);
        var changed = await db.Database.ExecuteSqlAsync($"""
            INSERT INTO account_use ("UserId", "LastUsedAt", "DeactivatedAt", "KeepActive")
            SELECT u."Id", GREATEST(u."CreatedAt", (SELECT max(t."CreatedAt") FROM "RefreshTokens" t WHERE t."UserId" = u."Id")), {now}, false
            FROM "AspNetUsers" u WHERE u."Id" = {userId}
            ON CONFLICT ("UserId") DO UPDATE SET "DeactivatedAt" = EXCLUDED."DeactivatedAt", "DeactivatedDays" = NULL
            WHERE account_use."DeactivatedAt" IS NULL
            """, ct);
        await EndSessionsAsync([userId], now, ct);
        return changed > 0;
    }

    /// <summary>
    /// Active again, its days counted from now, and what it had queued goes on. With <paramref name="deactivatedAt"/> (a
    /// ticket's) only if that's the deactivation it's in, so a ticket works once. False when there was nothing to end.
    /// </summary>
    public async Task<bool> ReactivateAsync(string userId, DateTimeOffset? deactivatedAt = null, CancellationToken ct = default)
    {
        var now = InactiveAccounts.Now(clock);
        var at = deactivatedAt?.ToUniversalTime();
        if (await db.AccountUses
            .Where(u => u.UserId == userId && u.DeactivatedAt != null && (at == null || u.DeactivatedAt == at))
            .ExecuteUpdateAsync(u => u
                .SetProperty(x => x.DeactivatedAt, (DateTimeOffset?)null)
                .SetProperty(x => x.DeactivatedDays, (int?)null)
                .SetProperty(x => x.LastUsedAt, now), ct) == 0)
            return false;
        generation.Release(userId);
        return true;
    }

    /// <summary>
    /// The admin's exemption, on or off. Taken away, the days count from now: else an account exempt for long would be
    /// deactivated the same night.
    /// </summary>
    public Task SetKeepActiveAsync(string userId, bool keep, CancellationToken ct = default)
    {
        var now = InactiveAccounts.Now(clock);
        return db.Database.ExecuteSqlAsync($"""
            INSERT INTO account_use ("UserId", "LastUsedAt", "KeepActive")
            SELECT u."Id", GREATEST(u."CreatedAt", (SELECT max(t."CreatedAt") FROM "RefreshTokens" t WHERE t."UserId" = u."Id")), {keep}
            FROM "AspNetUsers" u WHERE u."Id" = {userId}
            ON CONFLICT ("UserId") DO UPDATE SET "KeepActive" = {keep},
                "LastUsedAt" = CASE WHEN account_use."KeepActive" AND NOT {keep} THEN {now} ELSE account_use."LastUsedAt" END
            """, ct);
    }

    /// <summary>
    /// Its sessions from before now (one that starts at this very moment belongs to a reactivation), and what it has queued
    /// waits: each study set is paid for.
    /// </summary>
    async Task EndSessionsAsync(List<string> ids, DateTimeOffset now, CancellationToken ct)
    {
        if (ids.Count == 0)
            return;
        foreach (var id in ids)
        {
            generation.Hold(id);
            recent.Forget(id);
        }
        await db.RefreshTokens.Where(t => ids.Contains(t.UserId) && t.RevokedAt == null && t.CreatedAt <= now)
            .ExecuteUpdateAsync(t => t.SetProperty(x => x.RevokedAt, now), ct);
    }

    // ---------- The clock's start, and the daily job ----------

    static DateTimeOffset? _clockStart;

    /// <summary>
    /// When this feature first ran on this server. Nobody's days are counted from before it, so putting it on a server with
    /// old accounts deactivates none of them at once. Null until it's written (at startup).
    /// </summary>
    async Task<DateTimeOffset?> ClockStartAsync(CancellationToken ct) =>
        _clockStart ??= await db.Settings.Where(s => s.Key == InactiveAccounts.ClockStartKey).Select(s => (DateTimeOffset?)s.UpdatedAt).FirstOrDefaultAsync(ct);

    /// <summary>Writes the clock's start, the first time only (every start of the server asks).</summary>
    public async Task StartClockAsync(CancellationToken ct = default)
    {
        var now = InactiveAccounts.Now(clock);
        if (await db.Database.ExecuteSqlAsync($"""
            INSERT INTO "Settings" ("Key", "Value", "UpdatedAt") VALUES ({InactiveAccounts.ClockStartKey}, {now.ToString("u")}, {now})
            ON CONFLICT ("Key") DO NOTHING
            """, ct) > 0)
            log.LogInformation("Counting days without use from now on: nothing before now counts against an account");
    }

    /// <summary>
    /// The daily job: deactivates what's due, once a day however many servers (or restarts) ask. Null when it isn't time;
    /// else how many. The time and number are kept in the settings (<see cref="InactiveAccounts.LastRunKey"/>).
    /// </summary>
    public async Task<int?> RunDailyAsync(CancellationToken ct = default)
    {
        var now = InactiveAccounts.Now(clock);
        var before = now - InactiveAccounts.JobRunsEvery;
        // Whoever moves the time on does the run.
        if (await db.Database.ExecuteSqlAsync($"""
            INSERT INTO "Settings" ("Key", "Value", "UpdatedAt") VALUES ({InactiveAccounts.LastRunKey}, 'running', {now})
            ON CONFLICT ("Key") DO UPDATE SET "Value" = 'running', "UpdatedAt" = {now} WHERE "Settings"."UpdatedAt" <= {before}
            """, ct) == 0)
            return null;
        var count = await DeactivateDueAsync(ct: ct);
        await db.Settings.Where(s => s.Key == InactiveAccounts.LastRunKey)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Value, $"{now:yyyy-MM-ddTHH:mm:ssZ} {count}"), ct);
        log.LogInformation("Deactivated {Count} accounts not used for {Days} days", count, await settings.InactiveDaysAsync(ct));
        return count;
    }
}

/// <summary>Runs <see cref="AccountActivity.RunDailyAsync"/>: looks every hour whether a day has gone by.</summary>
public class InactiveAccountsJob(IServiceScopeFactory scopes, ILogger<InactiveAccountsJob> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        try
        {
            // Out of the way of startup.
            await Task.Delay(TimeSpan.FromMinutes(3), stop);
            using var timer = new PeriodicTimer(InactiveAccounts.JobLooksEvery);
            do
            {
                try
                {
                    using var scope = scopes.CreateScope();
                    await scope.ServiceProvider.GetRequiredService<AccountActivity>().RunDailyAsync(stop);
                }
                catch (Exception e) when (!stop.IsCancellationRequested)
                {
                    log.LogError(e, "Deactivating unused accounts failed; trying again tomorrow (each one's sign-in checks it too)");
                }
            }
            while (await timer.WaitForNextTickAsync(stop));
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            // Shutting down.
        }
    }
}

/// <summary>
/// Notes the use of the account behind every signed-in request (at most every few minutes each, <see cref="RecentlyUsedAccounts"/>),
/// and refuses one whose account was deactivated while its access token was still good: 401, so the app renews its session,
/// is refused there too and goes back to signing in.
/// </summary>
public class AccountUseMiddleware(RequestDelegate next, RecentlyUsedAccounts recent, ILogger<AccountUseMiddleware> log)
{
    public async Task InvokeAsync(HttpContext context, AccountActivity activity, ApiDbContext db)
    {
        if (context.User.FindFirst("sub")?.Value is { } userId && recent.IsStale(userId)
            && context.GetEndpoint()?.Metadata.GetMetadata<IAllowAnonymous>() == null)
        {
            try
            {
                if (!await activity.UsedAsync(userId, context.RequestAborted))
                {
                    var days = await db.AccountUses.Where(u => u.UserId == userId).Select(u => u.DeactivatedDays).FirstOrDefaultAsync(context.RequestAborted);
                    var answer = (ProblemDetails)AccountPaused.SessionEnded(days).Value!;
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    await context.Response.WriteAsJsonAsync(answer, options: null, "application/problem+json", context.RequestAborted);
                    return;
                }
            }
            // InvalidOperationException: how EF wraps a database error that may pass (a dropped connection).
            catch (Exception e) when (e is DbException or InvalidOperationException { InnerException: DbException })
            {
                // Noting it must not fail what the request is for; the next one notes it.
                log.LogWarning(e, "Couldn't note the use of {User}", userId);
            }
        }
        await next(context);
    }
}

/// <summary>Answers <see cref="AccountDeactivatedException"/> (a session asked for just as the account was deactivated).</summary>
public class AccountDeactivatedFilter : IExceptionFilter
{
    public void OnException(ExceptionContext context)
    {
        if (context.Exception is not AccountDeactivatedException e)
            return;
        context.Result = AccountPaused.SessionEnded(e.Days);
        context.ExceptionHandled = true;
    }
}
