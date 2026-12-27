using Microsoft.EntityFrameworkCore;
using StudyJit.Api.Admin;
using StudyJit.Api.Ads;
using StudyJit.Api.Data;

namespace StudyJit.Api.Subscriptions;

/// <summary>
/// Who has StudyJit Pro, and the way into an AI generation: the one check for what Pro unlocks. While subscriptions are
/// off (the default) or Pro isn't required, everyone may generate as before. Otherwise a user without Pro gets a few free
/// generations a month (Settings), then one per AI use a rewarded ad gave, and is asked to get Pro after that.
/// </summary>
public class ProAccess(ApiDbContext db, ServerSettings settings, AdRewards rewards, TimeProvider time)
{
    /// <summary>The states that give Pro (up to their expiry).</summary>
    public static readonly string[] EntitledStates = ["ACTIVE", "IN_GRACE_PERIOD", "CANCELED"];

    /// <summary>A store subscription of the account's own that's in force.</summary>
    public Task<bool> HasOwnSubscriptionAsync(string userId, CancellationToken ct = default)
    {
        var now = time.GetUtcNow();
        return db.Subscriptions.AnyAsync(s => s.UserId == userId && EntitledStates.Contains(s.State) && (s.ExpiresAt == null || s.ExpiresAt > now), ct);
    }

    /// <summary>Pro an admin gave, until when; null for none (or ended).</summary>
    public async Task<DateTimeOffset?> GrantedUntilAsync(string userId, CancellationToken ct = default)
    {
        var until = await db.Users.Where(u => u.Id == userId).Select(u => u.ProGrantedUntil).FirstOrDefaultAsync(ct);
        return until is { } u && u > time.GetUtcNow() ? u : null;
    }

    /// <summary>Really has Pro (bought or given), whatever the free-for-everyone switches say: Pro has no ads.</summary>
    public async Task<bool> IsMemberAsync(string userId, CancellationToken ct = default) =>
        await GrantedUntilAsync(userId, ct) != null || await HasOwnSubscriptionAsync(userId, ct);

    /// <summary>Has what Pro unlocks: a member, or Pro isn't required right now.</summary>
    public async Task<bool> HasProAsync(string userId, CancellationToken ct = default)
    {
        var pro = await settings.ProAsync(ct);
        return !pro.Enabled || !pro.Required || await IsMemberAsync(userId, ct);
    }

    /// <summary>Free generations used in the last 30 days.</summary>
    public Task<int> FreeUsedAsync(string userId, CancellationToken ct = default)
    {
        var since = time.GetUtcNow().AddDays(-30);
        return db.GenerationUses.CountAsync(g => g.UserId == userId && g.At > since, ct);
    }

    public async Task<int> FreeLeftAsync(string userId, CancellationToken ct = default) =>
        Math.Max(0, (await settings.ProAsync(ct)).FreeGenerations - await FreeUsedAsync(userId, ct));

    /// <summary>
    /// Takes one AI generation for <paramref name="userId"/>: true when they may go ahead (Pro, Pro not required, a free one
    /// left, or an AI use from an ad), false when they need Pro.
    /// </summary>
    public async Task<bool> TryGenerateAsync(string userId, CancellationToken ct = default)
    {
        if (await HasProAsync(userId, ct))
            return true;
        // Counted and taken under the user's lock, so requests sent at once can't all take the last free one.
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            await LockUserAsync(db, userId, ct);
            if (await FreeLeftAsync(userId, ct) > 0)
            {
                db.GenerationUses.Add(new GenerationUse { UserId = userId, At = time.GetUtcNow() });
                await db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
                return true;
            }
        }
        return await rewards.TryUseAsync(userId, ct) != null;
    }

    /// <summary>One at a time for this user, until the transaction ends.</summary>
    public static Task LockUserAsync(ApiDbContext db, string userId, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({userId}, 0))", ct);

    /// <summary>What a 402 says when a free user has used up their generations.</summary>
    public const string ProRequiredMessage =
        "You've used this month's free AI generations. Get StudyJit Pro for unlimited generations, or watch an ad in the app for another.";
}
