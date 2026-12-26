using Microsoft.EntityFrameworkCore;
using StudyJit.Api.Data;

namespace StudyJit.Api.Quizzes;

/// <summary>
/// Quizzes waiting for generation, worked through a few at a time by <see cref="QuizGenerationWorker"/> (each is a slow,
/// paid OpenAI call). The order lives here; each quiz's QueueNumber in the database mirrors it for the web app to show.
/// </summary>
public class QuizGenerationQueue(IServiceScopeFactory scopes)
{
    readonly object _lock = new();
    readonly List<int> _waiting = [];
    readonly Dictionary<int, string[]?> _parts = [];
    readonly SemaphoreSlim _signal = new(0);
    readonly HashSet<int> _running = [];

    /// <summary>
    /// Queues a quiz unless it's already waiting; returns its place in the queue. A quiz that's generating right now is
    /// queued again, so changes made meanwhile (e.g. new files) are picked up. <paramref name="parts"/> limits what's
    /// written (see <see cref="QuizPart"/>; null for everything); asking again while it waits adds to them.
    /// </summary>
    public async Task<int> EnqueueAsync(int quizId, IEnumerable<string>? parts = null, CancellationToken ct = default)
    {
        int place;
        string[]? queued;
        lock (_lock)
        {
            var asked = QuizPart.Normalize(parts);
            if (!_waiting.Contains(quizId))
            {
                _waiting.Add(quizId);
                _parts[quizId] = asked;
                _signal.Release();
            }
            else if (_parts.GetValueOrDefault(quizId) is { } waiting)
                _parts[quizId] = asked == null ? null : QuizPart.Normalize(waiting.Union(asked));
            queued = _parts[quizId];
            place = _waiting.IndexOf(quizId) + 1;
        }
        using (var scope = scopes.CreateScope())
        {
            var list = queued?.ToList() ?? [];
            await scope.ServiceProvider.GetRequiredService<ApiDbContext>().Quizzes.Where(q => q.Id == quizId)
                .ExecuteUpdateAsync(s => s.SetProperty(q => q.QueuedParts, list), ct);
        }
        await RenumberAsync(ct);
        return place;
    }

    /// <summary>The next quiz to generate, and the parts to write (null for everything).</summary>
    public async Task<(int QuizId, string[]? Parts)> DequeueAsync(CancellationToken ct)
    {
        while (true)
        {
            lock (_lock)
            {
                // Never the same quiz twice at once (it's queued again while it runs, to pick up changes): that one
                // waits until the run in progress is done.
                var at = _waiting.FindIndex(id => !_running.Contains(id));
                if (at >= 0)
                {
                    var next = _waiting[at];
                    _waiting.RemoveAt(at);
                    _parts.Remove(next, out var parts);
                    _running.Add(next);
                    return (next, parts);
                }
            }
            // Released whenever a quiz is queued or one finishes; it counts, so no wake-up is missed.
            await _signal.WaitAsync(ct);
        }
    }

    public void Finished(int quizId)
    {
        lock (_lock)
            _running.Remove(quizId);
        _signal.Release();
    }

    /// <summary>What's running and what's waiting, in order.</summary>
    public (int[] Running, int[] Waiting) Snapshot()
    {
        lock (_lock)
            return (_running.ToArray(), _waiting.ToArray());
    }

    /// <summary>Writes each waiting quiz's place to the database.</summary>
    public async Task RenumberAsync(CancellationToken ct = default)
    {
        int[] waiting;
        lock (_lock)
            waiting = _waiting.ToArray();
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApiDbContext>();
        for (var i = 0; i < waiting.Length; i++)
        {
            var id = waiting[i];
            var place = i + 1;
            await db.Quizzes.Where(q => q.Id == id && q.GenerationStatus == GenerationStatus.Queued)
                .ExecuteUpdateAsync(s => s.SetProperty(q => q.QueueNumber, place), ct);
        }
    }
}

/// <summary>Generates queued quizzes, a few at a time. At startup it picks up quizzes left queued or running by a restart.</summary>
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
                await queue.RenumberAsync(stoppingToken);
                using var scope = scopes.CreateScope();
                await scope.ServiceProvider.GetRequiredService<QuizGenerator>().GenerateAsync(quizId, parts, stoppingToken);
            }
            catch (Exception e) when (e is not OperationCanceledException)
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
                var left = await db.Quizzes
                    .Where(q => q.GenerationStatus == GenerationStatus.Queued || q.GenerationStatus == GenerationStatus.Pending)
                    .OrderBy(q => q.GenerationStatus == GenerationStatus.Pending ? 0 : 1).ThenBy(q => q.QueueNumber).ThenBy(q => q.Id)
                    .Select(q => new { q.Id, q.QueuedParts }).ToListAsync(stoppingToken);
                if (left.Count > 0)
                    log.LogInformation("Picking up {Count} quiz(es) left in the generation queue.", left.Count);
                foreach (var quiz in left)
                {
                    await db.Quizzes.Where(q => q.Id == quiz.Id).ExecuteUpdateAsync(s => s.SetProperty(q => q.GenerationStatus, GenerationStatus.Queued), stoppingToken);
                    await queue.EnqueueAsync(quiz.Id, quiz.QueuedParts, stoppingToken);
                }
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
