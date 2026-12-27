using Microsoft.EntityFrameworkCore;
using StudyJit.Api.Data;

namespace StudyJit.Api.Quizzes;

/// <summary>
/// Quizzes waiting for generation, worked through a few at a time by <see cref="QuizGenerationWorker"/> (each is a slow,
/// paid OpenAI call). The order lives here; each quiz's QueueNumber in the database mirrors it for the web app to show.
/// </summary>
public class QuizGenerationQueue(IServiceScopeFactory scopes)
{
    /// <summary>
    /// How long after someone's last upload their changed study sets wait for the next file: several files uploaded
    /// together are one generation, not one each.
    /// </summary>
    static readonly TimeSpan SettleTime = TimeSpan.FromSeconds(8);

    readonly object _lock = new();
    readonly List<int> _waiting = [];
    readonly Dictionary<int, string[]?> _parts = [];
    readonly SemaphoreSlim _signal = new(0);
    readonly HashSet<int> _running = [];
    readonly Dictionary<int, string> _owners = [];
    /// <summary>The study sets a waiting exam is written from.</summary>
    readonly Dictionary<int, List<int>> _sources = [];
    /// <summary>Waiting because their files changed: held while their owner is still uploading.</summary>
    readonly HashSet<int> _settling = [];
    /// <summary>Accounts deactivated for not being used: what they have waiting stays so until they're back (<see cref="Hold"/>).</summary>
    readonly HashSet<string> _held = [];
    readonly Dictionary<string, (int Active, long Last)> _uploads = [];
    /// <summary>One renumbering at a time: two at once could each wait for the other's rows.</summary>
    readonly SemaphoreSlim _renumbering = new(1, 1);

    /// <summary>
    /// Queues a quiz unless it's already waiting; returns its place in the queue. A quiz that's generating right now is
    /// queued again, so changes made meanwhile (e.g. new files) are picked up. <paramref name="parts"/> limits what's
    /// written (see <see cref="QuizPart"/>; null for everything); asking again while it waits adds to them.
    /// </summary>
    public async Task<int> EnqueueAsync(int quizId, IEnumerable<string>? parts = null, CancellationToken ct = default)
    {
        await EnqueueManyAsync([(quizId, parts)], ct: ct);
        lock (_lock)
            return Moving().IndexOf(quizId) + 1;
    }

    /// <summary>
    /// Queues several, in order (see <see cref="EnqueueAsync"/>). <paramref name="settle"/>: their files changed, so they
    /// wait until their owner has finished uploading (<see cref="Uploading"/>).
    /// </summary>
    public async Task EnqueueManyAsync(IReadOnlyCollection<(int Id, IEnumerable<string>? Parts)> quizzes, bool settle = false, CancellationToken ct = default)
    {
        if (quizzes.Count == 0)
            return;
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApiDbContext>();
        var ids = quizzes.Select(q => q.Id).ToList();
        // One deleted meanwhile isn't found: nothing to generate.
        var found = await db.Quizzes.Where(q => ids.Contains(q.Id))
            .Select(q => new
            {
                q.Id, q.UserId, q.SourceQuizIds, q.QueuedParts,
                Deactivated = db.AccountUses.Any(u => u.UserId == q.UserId && u.DeactivatedAt != null),
            }).ToDictionaryAsync(q => q.Id, ct);
        var changed = new List<(int Id, List<string> Parts)>();
        lock (_lock)
        {
            foreach (var (id, parts) in quizzes)
            {
                if (!found.TryGetValue(id, out var quiz))
                    continue;
                // Known from the database too: after a restart nothing else says it.
                if (quiz.Deactivated)
                    _held.Add(quiz.UserId);
                else
                    _held.Remove(quiz.UserId);
                var asked = QuizPart.Normalize(parts);
                if (!_waiting.Contains(id))
                {
                    _waiting.Add(id);
                    _owners[id] = quiz.UserId;
                    _sources[id] = quiz.SourceQuizIds;
                    _parts[id] = asked;
                    if (settle)
                        _settling.Add(id);
                    _signal.Release();
                }
                else if (_parts.GetValueOrDefault(id) is { } waiting)
                    _parts[id] = asked == null ? null : QuizPart.Normalize(waiting.Union(asked));
                var queued = _parts[id]?.ToList() ?? [];
                if (!queued.SequenceEqual(quiz.QueuedParts))
                    changed.Add((id, queued));
            }
        }
        foreach (var same in changed.GroupBy(c => string.Join(',', c.Parts)))
        {
            var (which, list) = (same.Select(c => c.Id).ToList(), same.First().Parts);
            await db.Quizzes.Where(q => which.Contains(q.Id)).ExecuteUpdateAsync(s => s.SetProperty(q => q.QueuedParts, list), ct);
        }
        await RenumberAsync(ct);
    }

    /// <summary>
    /// The account was deactivated for not being used: what it has waiting isn't generated (each is paid for) until
    /// <see cref="Release"/>. One that's running is finished.
    /// </summary>
    public void Hold(string userId)
    {
        lock (_lock)
            _held.Add(userId);
    }

    /// <summary>The account is active again: what it had waiting goes on.</summary>
    public void Release(string userId)
    {
        lock (_lock)
        {
            if (!_held.Remove(userId))
                return;
        }
        _signal.Release();
    }

    bool IsHeld(int id) => _held.Count > 0 && _owners.TryGetValue(id, out var owner) && _held.Contains(owner);

    /// <summary>The ones waiting for their turn, in order: without those of deactivated accounts, which hold up nobody.</summary>
    List<int> Moving() => _waiting.Where(id => !IsHeld(id)).ToList();

    /// <summary>Someone is uploading, until the result is disposed: their changed study sets wait for the files still coming.</summary>
    public IDisposable Uploading(string userId)
    {
        Count(1);
        return new Upload(() => Count(-1));

        void Count(int change)
        {
            lock (_lock)
            {
                foreach (var done in _uploads.Where(u => u.Value.Active == 0 && Settled(u.Value.Last)).Select(u => u.Key).ToList())
                    _uploads.Remove(done);
                _uploads[userId] = (_uploads.GetValueOrDefault(userId).Active + change, Environment.TickCount64);
            }
        }
    }

    sealed class Upload(Action finished) : IDisposable
    {
        public void Dispose() => finished();
    }

    static bool Settled(long last) => Environment.TickCount64 - last >= SettleTime.TotalMilliseconds;

    /// <summary>Its owner is still uploading files.</summary>
    bool IsSettling(int id) =>
        _settling.Contains(id) && _owners.TryGetValue(id, out var owner) && _uploads.TryGetValue(owner, out var upload)
        && (upload.Active > 0 || !Settled(upload.Last));

    /// <summary>
    /// Whether it can run now. Never the same quiz twice at once (it's queued again while it runs, to pick up changes). An
    /// exam waits for the study sets it's written from, so it isn't written from old ones and then again.
    /// </summary>
    bool IsReady(int id) =>
        !_running.Contains(id) && !IsSettling(id) && !IsHeld(id)
        && !(_sources.TryGetValue(id, out var sources) && sources.Any(s => s != id && (_running.Contains(s) || _waiting.Contains(s))));

    /// <summary>Whether it's waiting for its turn (asking again then changes nothing but the parts).</summary>
    public bool IsWaiting(int quizId)
    {
        lock (_lock)
            return _waiting.Contains(quizId);
    }

    /// <summary>The next quiz to generate, and the parts to write (null for everything).</summary>
    public async Task<(int QuizId, string[]? Parts)> DequeueAsync(CancellationToken ct)
    {
        while (true)
        {
            bool settling;
            lock (_lock)
            {
                // In order, but someone with fewer running goes first, so one person's long list doesn't hold up everyone else's.
                var ready = _waiting.Where(IsReady).ToList();
                if (ready.Count > 0)
                {
                    var next = ready.MinBy(id => _running.Count(r => _owners.GetValueOrDefault(r) == _owners.GetValueOrDefault(id)));
                    _waiting.Remove(next);
                    _parts.Remove(next, out var parts);
                    _sources.Remove(next);
                    _settling.Remove(next);
                    _running.Add(next);
                    // More can run: several become ready at once when an upload settles or an exam's last set finishes.
                    if (ready.Count > 1)
                        _signal.Release();
                    return (next, parts);
                }
                settling = _waiting.Any(IsSettling);
            }
            // Released whenever a quiz is queued or one finishes; it counts, so no wake-up is missed. Nothing tells when an
            // upload has settled, so that's looked at every second.
            await _signal.WaitAsync(settling ? 1000 : Timeout.Infinite, ct);
        }
    }

    public void Finished(int quizId)
    {
        lock (_lock)
        {
            _running.Remove(quizId);
            if (!_waiting.Contains(quizId))
                _owners.Remove(quizId);
        }
        _signal.Release();
    }

    /// <summary>What's running and what's waiting, in order.</summary>
    public (int[] Running, int[] Waiting) Snapshot()
    {
        lock (_lock)
            return (_running.ToArray(), _waiting.ToArray());
    }

    /// <summary>Writes each waiting quiz's place to the database, where it changed.</summary>
    public async Task RenumberAsync(CancellationToken ct = default)
    {
        await _renumbering.WaitAsync(ct);
        try
        {
            int[] waiting;
            lock (_lock)
                waiting = [.. Moving()];
            if (waiting.Length == 0)
                return;
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApiDbContext>();
            await db.Database.ExecuteSqlAsync($"""
                UPDATE "Quizzes" AS q SET "QueueNumber" = v.place::int
                FROM unnest({waiting}) WITH ORDINALITY AS v(id, place)
                WHERE q."Id" = v.id AND q."GenerationStatus" = {GenerationStatus.Queued} AND q."QueueNumber" IS DISTINCT FROM v.place::int
                """, ct);
        }
        finally
        {
            _renumbering.Release();
        }
    }
}

/// <summary>
/// Generates queued quizzes, a few at a time. At startup it picks up the quizzes a restart left queued. One still marked as
/// running was cut off by a crash, which its files may have caused (a restart puts running ones back in the queue): it's
/// marked failed, for the user to try again, rather than bringing the server down over and over.
/// </summary>
public class QuizGenerationWorker(QuizGenerationQueue queue, IServiceScopeFactory scopes, ILogger<QuizGenerationWorker> log) : BackgroundService
{
    /// <summary>How many quizzes generate at the same time.</summary>
    const int Concurrency = 3;

    async Task RunAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var (quizId, parts) = await queue.DequeueAsync(stoppingToken);
            try
            {
                try
                {
                    await queue.RenumberAsync(stoppingToken);
                }
                catch (Exception e) when (!stoppingToken.IsCancellationRequested)
                {
                    // Only the numbers shown while waiting.
                    log.LogWarning(e, "Renumbering the generation queue failed.");
                }
                using var scope = scopes.CreateScope();
                await scope.ServiceProvider.GetRequiredService<QuizGenerator>().GenerateAsync(quizId, parts, stoppingToken);
            }
            // A call that timed out is a cancellation too, but not this worker's: it goes on with the next one.
            catch (Exception e) when (!stoppingToken.IsCancellationRequested)
            {
                log.LogError(e, "Generating quiz {QuizId} failed unexpectedly.", quizId);
            }
            finally
            {
                queue.Finished(quizId);
            }
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            using (var scope = scopes.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<ApiDbContext>();
                var cut = await db.Quizzes.Where(q => q.GenerationStatus == GenerationStatus.Pending)
                    .ExecuteUpdateAsync(s => s.SetProperty(q => q.GenerationStatus, GenerationStatus.Failed), stoppingToken);
                if (cut > 0)
                    log.LogWarning("{Count} quiz(es) were cut off while generating; marked as failed.", cut);
                var left = await db.Quizzes
                    .Where(q => q.GenerationStatus == GenerationStatus.Queued)
                    .OrderBy(q => q.QueueNumber).ThenBy(q => q.Id)
                    .Select(q => new { q.Id, q.QueuedParts }).ToListAsync(stoppingToken);
                if (left.Count > 0)
                    log.LogInformation("Picking up {Count} quiz(es) left in the generation queue.", left.Count);
                await queue.EnqueueManyAsync([.. left.Select(q => (q.Id, (IEnumerable<string>?)q.QueuedParts))], ct: stoppingToken);
            }

            // A few at once: each mostly waits on OpenAI, so a batch of study sets (e.g. regenerating a whole course)
            // finishes several times sooner. Rate limits are retried (see OpenAiQuizClient).
            await Task.WhenAll(Enumerable.Range(0, Concurrency).Select(_ => RunAsync(stoppingToken)));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down: whatever was queued or running is picked up again at the next start.
        }
    }
}
