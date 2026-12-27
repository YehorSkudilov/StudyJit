using Microsoft.EntityFrameworkCore;
using StudyJit.Api.Data;

namespace StudyJit.Api.Quizzes;

/// <summary>
/// Generates one quiz's questions, study guide, key terms and the rest from its topic and linked files, replacing what it
/// had; or just some of those parts (e.g. only the cheat sheet), leaving the others as they are.
/// </summary>
public class QuizGenerator(ApiDbContext db, OpenAiQuizClient openAi, StudySetSync studySets, GenerationProgress progress,
    QuizGenerationQueue queue, ILogger<QuizGenerator> log)
{
    static readonly string[] TextExtensions = [".txt", ".md", ".csv", ".json", ".html", ".htm", ".xml", ".rtf"];
    static readonly string[] DocumentExtensions = [".pdf", ".doc", ".docx", ".pptx"];
    static readonly Dictionary<string, string> ImageTypes = new()
    {
        [".png"] = "image/png", [".jpg"] = "image/jpeg", [".jpeg"] = "image/jpeg", [".gif"] = "image/gif", [".webp"] = "image/webp",
    };

    /// <summary>Most text inlined from one file, and images sent, so a request stays within the model's limits.</summary>
    const int MaxTextChars = 150_000;
    /// <summary>
    /// Most text put straight into the request in all (about 150k tokens): PDFs, Word and PowerPoint files read here
    /// count towards it, and any past it go to OpenAI's file search instead, as do files with no text to read here.
    /// </summary>
    const int MaxInlineChars = 600_000;
    const long MaxImageBytes = 10 * 1024 * 1024;
    const int MaxImages = 10;
    /// <summary>Most image data in all: every request of a generation carries them.</summary>
    const long MaxImagesBytes = 40 * 1024 * 1024;
    /// <summary>Bigger files aren't sent to OpenAI to read.</summary>
    const long MaxDocumentBytes = 200 * 1024 * 1024;
    /// <summary>Documents read at once, over all the generations running: each can take a lot of memory.</summary>
    static readonly SemaphoreSlim Reading = new(4, 4);

    /// <summary>The files a quiz is made from: its own, its study set's folder's, and for an exam its study sets' (<paramref name="sources"/>).</summary>
    public static Task<List<StoredFile>> FilesOfAsync(ApiDbContext db, Quiz quiz, List<Quiz> sources, CancellationToken ct)
    {
        var quizIds = sources.Select(q => q.Id).Append(quiz.Id).ToList();
        var folderIds = sources.Select(q => q.FolderId).Append(quiz.FolderId).OfType<int>().ToList();
        return db.Files.AsNoTracking().Where(f => f.UserId == quiz.UserId && (
                db.QuizFiles.Any(l => l.FileId == f.Id && quizIds.Contains(l.QuizId))
                || (f.FolderId != null && folderIds.Contains(f.FolderId.Value) && f.CourseId == quiz.CourseId)))
            .ToListAsync(ct);
    }

    static string NaturalKey(string name) =>
        System.Text.RegularExpressions.Regex.Replace(name, @"\d+", m => m.Value.PadLeft(10, '0'));

    static async Task<string?> ReadDocumentAsync(string path, CancellationToken ct)
    {
        await Reading.WaitAsync(ct);
        try
        {
            return await Task.Run(() => DocumentText.Read(path), ct);
        }
        finally
        {
            Reading.Release();
        }
    }

    /// <summary>A text file's first <paramref name="chars"/> characters, without reading the rest.</summary>
    static async Task<string> ReadStartAsync(string path, int chars, CancellationToken ct)
    {
        if (chars <= 0)
            return "";
        using var reader = new StreamReader(path);
        var buffer = new char[(int)Math.Min(chars, reader.BaseStream.Length)];
        var read = await reader.ReadBlockAsync(buffer.AsMemory(), ct);
        return new string(buffer, 0, read);
    }

    /// <summary>Writes the quiz's <paramref name="parts"/> (see <see cref="QuizPart"/>), or all of them when null.</summary>
    public async Task GenerateAsync(int quizId, string[]? parts, CancellationToken ct)
    {
        var writing = QuizPart.Normalize(parts) ?? QuizPart.All;
        var quiz = await db.Quizzes.FirstOrDefaultAsync(q => q.Id == quizId, ct);
        if (quiz == null)
            return;
        quiz.GenerationStatus = GenerationStatus.Pending;
        quiz.QueueNumber = null;
        await db.SaveChangesAsync(ct);
        progress.Start(quizId, writing);

        try
        {
            var source = new QuizSource
            {
                Name = quiz.Name, Description = quiz.Description, Prompt = quiz.Prompt, IsExam = quiz.Kind == QuizKind.Exam,
                Parts = writing, CheatSheetSize = quiz.CheatSheetSize, CheatSheetHandwritten = quiz.CheatSheetHandwritten,
            };
            // The quiz's own files; a study set's folder's files; and an exam's study sets' files, guides and cheat sheets.
            var sources = quiz.Kind == QuizKind.Exam && quiz.SourceQuizIds.Count > 0
                ? await db.Quizzes.AsNoTracking().Where(q => quiz.SourceQuizIds.Contains(q.Id) && q.UserId == quiz.UserId).ToListAsync(ct)
                : [];
            // In lecture order (Week 2 before Week 10), which the exam's cheat sheet follows.
            sources = sources.OrderBy(q => NaturalKey(q.Name), StringComparer.OrdinalIgnoreCase).ToList();
            source.SetNames.AddRange(sources.Select(q => q.Name));
            var files = await FilesOfAsync(db, quiz, sources, ct);
            foreach (var set in sources.Where(s => !string.IsNullOrWhiteSpace(s.Summary)))
                source.Texts.Add(($"Study guide: {set.Name}", set.Summary!));
            foreach (var set in sources.Where(s => !string.IsNullOrWhiteSpace(s.CheatSheet)))
                source.Texts.Add(($"Cheat sheet: {set.Name}", set.CheatSheet!));
            // Documents are read here, all at once (a big PDF takes a moment), so their text goes straight into the request.
            var present = files.Where(f => File.Exists(f.Path)).OrderBy(f => NaturalKey(f.Name), StringComparer.OrdinalIgnoreCase).ToList();
            foreach (var missing in files.Except(present))
                log.LogWarning("Quiz {QuizId}: {File} is missing on disk.", quizId, missing.Path);
            var documentTexts = await Task.WhenAll(present.Select(f => DocumentExtensions.Contains(Path.GetExtension(f.Name).ToLowerInvariant())
                ? ReadDocumentAsync(f.Path, ct)
                : Task.FromResult<string?>(null)));
            var inlined = source.Texts.Sum(t => t.Text.Length);
            var imageBytes = 0L;
            foreach (var (file, documentText) in present.Zip(documentTexts))
            {
                var ext = Path.GetExtension(file.Name).ToLowerInvariant();
                if (TextExtensions.Contains(ext))
                {
                    var text = await ReadStartAsync(file.Path, Math.Min(MaxTextChars, MaxInlineChars - inlined), ct);
                    if (text.Length > 0)
                        source.Texts.Add((file.Name, text));
                    inlined += text.Length;
                }
                else if (DocumentExtensions.Contains(ext))
                {
                    // Whole or not at all: one that won't fit is searched through OpenAI instead, so none of it is lost.
                    if (documentText != null && inlined + documentText.Length <= MaxInlineChars)
                    {
                        source.Texts.Add((file.Name, documentText));
                        inlined += documentText.Length;
                    }
                    else if (file.Size <= MaxDocumentBytes)
                        source.Documents.Add(file.Path);
                }
                else if (ImageTypes.TryGetValue(ext, out var mime) && file.Size <= MaxImageBytes && source.Images.Count < MaxImages
                    && imageBytes + file.Size <= MaxImagesBytes)
                {
                    source.Images.Add((mime, await File.ReadAllBytesAsync(file.Path, ct)));
                    imageBytes += file.Size;
                }
                // Audio and video aren't read (yet).
            }

            var generated = await openAi.GenerateAsync(source, change => progress.Update(quizId, change), ct);
            progress.Update(quizId, p => p with { Stage = "saving" });
            bool Writes(string part) => writing.Contains(part);
            // The old ones go only together with the new ones being saved.
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            if (Writes(QuizPart.Questions))
            {
                await db.QuizQuestions.Where(q => q.QuizId == quizId).ExecuteDeleteAsync(ct);
                db.QuizQuestions.AddRange(generated.Questions.Select(q => new QuizQuestion
                {
                    QuizId = quizId, Question = q.Question, Options = q.Options, CorrectAnswer = q.Correct, Explanation = q.Explanation,
                }));
            }
            if (Writes(QuizPart.Terms))
            {
                await db.QuizTerms.Where(t => t.QuizId == quizId).ExecuteDeleteAsync(ct);
                db.QuizTerms.AddRange(generated.Terms.Select(t => new QuizTerm { QuizId = quizId, Term = t.Term, Definition = t.Definition }));
            }
            if (Writes(QuizPart.TrueFalse))
            {
                await db.QuizStatements.Where(s => s.QuizId == quizId).ExecuteDeleteAsync(ct);
                db.QuizStatements.AddRange(generated.Statements.Select(s => new QuizStatement
                {
                    QuizId = quizId, Statement = s.Statement, IsTrue = s.IsTrue, Explanation = s.Explanation,
                }));
            }
            if (Writes(QuizPart.ShortAnswers))
            {
                await db.QuizShortAnswers.Where(s => s.QuizId == quizId).ExecuteDeleteAsync(ct);
                db.QuizShortAnswers.AddRange(generated.ShortAnswers.Select(s => new QuizShortAnswer
                {
                    QuizId = quizId, Question = s.Question, Answer = s.Answer, Alternatives = s.Alternatives, Explanation = s.Explanation,
                }));
            }
            if (Writes(QuizPart.WrittenAnswers))
            {
                await db.QuizWrittenAnswers.Where(w => w.QuizId == quizId).ExecuteDeleteAsync(ct);
                db.QuizWrittenAnswers.AddRange(generated.WrittenAnswers.Select(w => new QuizWrittenAnswer
                {
                    QuizId = quizId, Question = w.Question, Kind = w.Kind, ModelAnswer = w.ModelAnswer, KeyPoints = w.KeyPoints,
                }));
            }
            if (Writes(QuizPart.Summary))
                quiz.Summary = generated.Summary;
            if (Writes(QuizPart.CheatSheet))
                quiz.CheatSheet = generated.CheatSheet;
            quiz.GenerationStatus = Finished(GenerationStatus.Success);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            log.LogInformation("Quiz {QuizId} generated ({Parts}) with {Count} questions and {Terms} terms.", quizId,
                string.Join(", ", writing), generated.Questions.Count, generated.Terms.Count);
            if (quiz.Kind == QuizKind.Set)
                await studySets.SetGeneratedAsync(quizId, QuizPart.Normalize(writing), ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // The server is stopping: back in the queue for when it's up again (see QuizGenerationWorker).
            db.ChangeTracker.Clear();
            await db.Quizzes.Where(q => q.Id == quizId)
                .ExecuteUpdateAsync(s => s.SetProperty(q => q.GenerationStatus, GenerationStatus.Queued), CancellationToken.None);
            throw;
        }
        catch (Exception e)
        {
            log.LogWarning(e, "Quiz {QuizId} generation failed.", quizId);
            db.ChangeTracker.Clear();
            var status = Finished(GenerationStatus.Failed);
            await db.Quizzes.Where(q => q.Id == quizId)
                .ExecuteUpdateAsync(s => s.SetProperty(q => q.GenerationStatus, status).SetProperty(q => q.QueueNumber, (int?)null), CancellationToken.None);
        }
        finally
        {
            progress.Finish(quizId);
        }

        // Asked for again while it ran (e.g. more files): it's waiting, not done.
        string Finished(string status) => queue.IsWaiting(quizId) ? GenerationStatus.Queued : status;
    }
}
