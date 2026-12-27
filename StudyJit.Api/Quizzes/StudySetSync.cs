using Microsoft.EntityFrameworkCore;
using StudyJit.Api.Auth;
using StudyJit.Api.Data;
using StudyJit.Api.Subscriptions;

namespace StudyJit.Api.Quizzes;

/// <summary>
/// Keeps a course's study sets in step with its folders: each folder with files has one study set, made and generated
/// on its own, and regenerated (with the exams built on it) whenever the folder's files change.
/// </summary>
public class StudySetSync(ApiDbContext db, QuizGenerationQueue queue, OpenAiQuizClient openAi, IServiceProvider services,
    Attempts attempts, TimeProvider clock, ILogger<StudySetSync> log)
{
    public const int DefaultQuestions = 20;

    /// <summary>
    /// After files were added to, removed from or moved between these folders: makes the study set of a folder that
    /// has files and none yet, deletes the set of one left empty, and queues the rest for regenerating.
    /// </summary>
    public async Task FoldersChangedAsync(IEnumerable<int?> folderIds, CancellationToken ct)
    {
        var ids = folderIds.OfType<int>().Distinct().ToList();
        if (ids.Count == 0)
            return;
        var folders = await db.Folders.Where(f => ids.Contains(f.Id) && f.CourseId != null).ToListAsync(ct);
        var withFiles = await db.Files.Where(f => f.FolderId != null && ids.Contains(f.FolderId.Value)).Select(f => f.FolderId!.Value).Distinct().ToListAsync(ct);
        var sets = (await db.Quizzes.Where(q => q.FolderId != null && ids.Contains(q.FolderId.Value) && q.Kind == QuizKind.Set).ToListAsync(ct)).ToLookup(q => q.FolderId);
        var toQueue = new List<Quiz>();
        foreach (var folder in folders)
        {
            var set = sets[folder.Id].FirstOrDefault();
            if (!withFiles.Contains(folder.Id))
            {
                if (set != null)
                    await RemoveSetAsync(set, ct);
                continue;
            }
            if (set == null)
            {
                set = new Quiz
                {
                    UserId = folder.UserId,
                    CourseId = folder.CourseId,
                    FolderId = folder.Id,
                    Kind = QuizKind.Set,
                    Name = folder.Name,
                    Description = "",
                    Prompt = "",
                    NumQuestions = DefaultQuestions,
                    CreatedAt = clock.GetUtcNow(),
                };
                db.Quizzes.Add(set);
            }
            toQueue.Add(set);
        }
        await db.SaveChangesAsync(ct);
        // Counts as one AI generation (StudyJit Pro, see ProAccess); without one left the sets are kept, not generated, and
        // the app offers generating them once there is. Ones already waiting will read the change when it's their turn.
        if (toQueue.Any(q => !queue.IsWaiting(q.Id)) && openAi.IsConfigured && !await services.GetRequiredService<ProAccess>().TryGenerateAsync(toQueue[0].UserId, ct))
            return;
        await QueueAsync(toQueue, ct, settle: true);
    }

    /// <summary>The folder's study set takes its new name.</summary>
    public async Task FolderRenamedAsync(Folder folder, CancellationToken ct)
    {
        var name = folder.Name;
        await db.Quizzes.Where(q => q.FolderId == folder.Id && q.Kind == QuizKind.Set).ExecuteUpdateAsync(s => s.SetProperty(q => q.Name, name), ct);
    }

    /// <summary>Before a folder is deleted: its study set goes with it.</summary>
    public async Task FolderDeletingAsync(int folderId, CancellationToken ct)
    {
        if (await SetOf(folderId, ct) is { } set)
            await RemoveSetAsync(set, ct);
    }

    /// <summary>
    /// Deletes a study set. The exams built on it are rebuilt without it; one left covering nothing keeps the questions
    /// it has.
    /// </summary>
    async Task RemoveSetAsync(Quiz set, CancellationToken ct)
    {
        var exams = await ExamsOn(set.Id, ct);
        foreach (var exam in exams)
            exam.SourceQuizIds = exam.SourceQuizIds.Where(id => id != set.Id).ToList();
        db.Quizzes.Remove(set);
        await db.SaveChangesAsync(ct);
        await QueueAsync(exams.Where(e => e.SourceQuizIds.Count > 0).ToList(), ct);
    }

    /// <summary>
    /// Queues the quizzes for (re)generation. The exams built on a study set follow once it's done (see
    /// <see cref="SetGeneratedAsync"/>), so they're written from its new material.
    /// </summary>
    async Task QueueAsync(List<Quiz> quizzes, CancellationToken ct, string[]? parts = null, bool settle = false)
    {
        if (!openAi.IsConfigured || quizzes.Count == 0)
            return;
        // Past what an account may generate, sets stay as they are (the user can generate them again later): moving files
        // about would otherwise start paid AI calls without end.
        var allowed = quizzes.Where(q => queue.IsWaiting(q.Id) || attempts.TryGenerate(q.UserId)).ToList();
        if (allowed.Count < quizzes.Count)
            log.LogWarning("User {User} has reached the generation limit; {Count} set(s) not queued.", quizzes[0].UserId, quizzes.Count - allowed.Count);
        quizzes = allowed;
        foreach (var quiz in quizzes.Where(q => q.GenerationStatus != GenerationStatus.Pending))
            quiz.GenerationStatus = GenerationStatus.Queued;
        await db.SaveChangesAsync(ct);
        // They're marked as queued now, so they have to get into the queue even if whoever asked has gone.
        await queue.EnqueueManyAsync([.. quizzes.Select(q => (q.Id, (IEnumerable<string>?)parts))], settle, CancellationToken.None);
    }

    /// <summary>
    /// After a study set is (re)generated, however that started: the exams that cover it are rebuilt. When only some
    /// parts were (<paramref name="parts"/>), the exams rewrite just the ones they read from a set, its study guide and
    /// cheat sheet; other parts of a set (its questions, terms, …) don't feed an exam, so nothing follows them.
    /// </summary>
    public async Task SetGeneratedAsync(int setId, string[]? parts, CancellationToken ct)
    {
        string[]? follow = null;
        if (parts != null)
        {
            follow = parts.Intersect([QuizPart.Summary, QuizPart.CheatSheet]).ToArray();
            if (follow.Length == 0)
                return;
        }
        await QueueAsync(await ExamsOn(setId, ct), ct, follow);
    }

    Task<Quiz?> SetOf(int folderId, CancellationToken ct) =>
        db.Quizzes.FirstOrDefaultAsync(q => q.FolderId == folderId && q.Kind == QuizKind.Set, ct);

    Task<List<Quiz>> ExamsOn(int setId, CancellationToken ct) =>
        db.Quizzes.Where(q => q.Kind == QuizKind.Exam && q.SourceQuizIds.Contains(setId)).ToListAsync(ct);
}
