using System.Collections.Concurrent;

namespace StudyJit.Api.Auth;

/// <summary>
/// Counts tries at something in a window, in memory: wrong codes for an account, study sets queued. Taken
/// atomically, which Identity's own count of wrong passwords isn't (guesses sent at once are counted as one). The server
/// runs as one instance; a restart starts the counts again.
/// </summary>
public class Attempts(TimeProvider time)
{
    /// <summary>Emailed codes an account may try in <see cref="CodeWindow"/>, right or wrong.</summary>
    public const int Codes = 5;
    public static readonly TimeSpan CodeWindow = TimeSpan.FromMinutes(15);

    const int PruneAt = 10_000;

    readonly record struct Count(DateTimeOffset Until, int Used);

    readonly ConcurrentDictionary<string, Count> _counts = new();

    /// <summary>One more try at <paramref name="key"/>; false when <paramref name="max"/> were made in this window already.</summary>
    public bool TryTake(string key, int max, TimeSpan window)
    {
        var now = time.GetUtcNow();
        if (_counts.Count >= PruneAt)
            foreach (var old in _counts.Where(c => c.Value.Until <= now))
                _counts.TryRemove(old);
        // Stops at one over, so the count says whether this try was within it.
        return _counts.AddOrUpdate(key, _ => new Count(now + window, 1),
            (_, c) => c.Until <= now ? new Count(now + window, 1) : c with { Used = Math.Min(c.Used, max) + 1 }).Used <= max;
    }

    /// <summary>
    /// A try at an emailed code for this account. Counted for each <paramref name="purpose"/> (as given to
    /// <see cref="EmailSender"/>): anyone can ask for a password reset and guess at it, which mustn't keep the owner from the others.
    /// </summary>
    public bool TryCode(string userId, string purpose) => TryTake($"code:{purpose}:{userId}", Codes, CodeWindow);

    /// <summary>Sets and exams an account may have generated, however that's asked for: each is a dozen paid AI calls.</summary>
    public const int GenerationsAnHour = 100, GenerationsADay = 300;

    /// <summary>One more set or exam queued for this account; false when it has had enough for now.</summary>
    public bool TryGenerate(string userId) =>
        TryTake($"generate-hour:{userId}", GenerationsAnHour, TimeSpan.FromHours(1)) && TryTake($"generate-day:{userId}", GenerationsADay, TimeSpan.FromDays(1));

    /// <summary>The code was right: the next one starts afresh.</summary>
    public void CodeRight(string userId, string purpose) => _counts.TryRemove($"code:{purpose}:{userId}", out _);
}
