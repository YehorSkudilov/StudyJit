using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using StudyJit.Api.Auth;
using StudyJit.Api.Data;
using StudyJit.Api.Files;
using StudyJit.Api.Quizzes;

namespace StudyJit.Api.Controllers;

public record QuestionDto(int Id, string Question, List<string> Options, string Correct, string Explanation);

public record TermDto(string Term, string Definition);

public record StatementDto(int Id, string Statement, [property: JsonPropertyName("is_true")] bool IsTrue, string Explanation);

public record ShortAnswerDto(int Id, string Question, string Answer, List<string> Alternatives, string Explanation);

public record WrittenAnswerDto(int Id, string Question, string Kind,
    [property: JsonPropertyName("model_answer")] string ModelAnswer,
    [property: JsonPropertyName("key_points")] List<string> KeyPoints);

/// <summary>
/// One of a set's files that is lecture slides. Format "pdf" opens in the website's slide viewer; "presentation"
/// (PowerPoint, Keynote, …) is offered as a download.
/// </summary>
public record SlideDeckDto(int Id, string Name, long Size, string Format);

public record QuizSummary(
    int Id,
    string Name,
    string? Description,
    [property: JsonPropertyName("generation_status")] string GenerationStatus,
    [property: JsonPropertyName("num_questions")] int NumQuestions,
    [property: JsonPropertyName("folder_id")] int? FolderId,
    [property: JsonPropertyName("course_id")] int? CourseId,
    [property: JsonPropertyName("last_score")] decimal? LastScore,
    List<QuestionDto> Questions,
    string Kind,
    [property: JsonPropertyName("source_ids")] List<int> SourceIds,
    /// <summary>How many questions it has, also when they're left out.</summary>
    [property: JsonPropertyName("question_count")] int QuestionCount,
    /// <summary>Changes whenever the questions, the guide or the cheat sheet are written again, so a saved copy can be told from an old one.</summary>
    string Version,
    /// <summary>How far the generation running now has got; null when none is.</summary>
    GenerationProgressDto? Progress = null,
    [property: JsonPropertyName("queue_number")] int? QueueNumber = null);

public record QuizDetail(
    int Id,
    string Name,
    string? Description,
    string? Prompt,
    [property: JsonPropertyName("num_questions")] int NumQuestions,
    [property: JsonPropertyName("generation_status")] string GenerationStatus,
    [property: JsonPropertyName("last_score")] decimal? LastScore,
    [property: JsonPropertyName("queue_number")] int? QueueNumber,
    [property: JsonPropertyName("course_id")] int? CourseId,
    [property: JsonPropertyName("folder_id")] int? FolderId,
    string Kind,
    [property: JsonPropertyName("source_ids")] List<int> SourceIds,
    string? Summary,
    [property: JsonPropertyName("cheat_sheet")] string? CheatSheet,
    List<QuestionDto> Questions,
    List<TermDto> Terms,
    List<StatementDto> Statements,
    [property: JsonPropertyName("short_answers")] List<ShortAnswerDto> ShortAnswers,
    [property: JsonPropertyName("written_answers")] List<WrittenAnswerDto> WrittenAnswers,
    GenerationProgressDto? Progress,
    /// <summary>The slides among the files it's made from, in name order (Lecture 2 before Lecture 10).</summary>
    List<SlideDeckDto> Slides,
    /// <summary>How much room the cheat sheet has: full, letter_2, letter_1 or card.</summary>
    [property: JsonPropertyName("cheat_sheet_size")] string CheatSheetSize,
    [property: JsonPropertyName("cheat_sheet_handwritten")] bool CheatSheetHandwritten,
    /// <summary>The order the cheat sheet's sections are shown in: forward, reverse or custom.</summary>
    [property: JsonPropertyName("cheat_sheet_order")] string CheatSheetOrder,
    /// <summary>For a custom order, the section titles in order.</summary>
    [property: JsonPropertyName("cheat_sheet_sections")] List<string> CheatSheetSections,
    /// <summary>While queued or generating, the parts being written; empty for all of them.</summary>
    [property: JsonPropertyName("queued_parts")] List<string> QueuedParts);

public record CreateQuizRequest(
    string? Name,
    string? Description,
    string? Prompt,
    int? NumQuestions,
    [property: JsonPropertyName("folder_id")] int? FolderId,
    [property: JsonPropertyName("course_id")] int? CourseId = null);

public record CreateQuizResponse(bool Success, int QuizId, int? FolderId, string Message);

public record UpdateQuizRequest(
    int Id,
    string? Name,
    string? Description,
    string? Prompt,
    int? NumQuestions,
    decimal? LastScore,
    [property: JsonPropertyName("course_id")] int? CourseId = null,
    /// <summary>full, letter_2 (one letter page, both sides), letter_1 (one side) or card (a 3×5 index card); takes effect when the cheat sheet is next written.</summary>
    [property: JsonPropertyName("cheat_sheet_size")] string? CheatSheetSize = null,
    [property: JsonPropertyName("cheat_sheet_handwritten")] bool? CheatSheetHandwritten = null,
    /// <summary>forward (as written, e.g. lecture 1 to 9), reverse (9 to 1) or custom (cheat_sheet_sections).</summary>
    [property: JsonPropertyName("cheat_sheet_order")] string? CheatSheetOrder = null,
    /// <summary>For a custom order, the section titles in order.</summary>
    [property: JsonPropertyName("cheat_sheet_sections")] List<string>? CheatSheetSections = null);

public record SuccessMessageResponse(bool Success, string Message);

public record QuizFileRow(int Id, string Name);

public record AddQuizFileRequest(int QuizId, int FileId);

public record AddQuizFileResponse(bool Success, QuizFileRow? File, string? Message = null);

public record RemoveQuizFileRequest(
    [property: JsonPropertyName("quiz_id")] int QuizId,
    [property: JsonPropertyName("file_id")] int FileId);

/// <summary>Quizzes in the learning space, their questions, and the files they're generated from.</summary>
[Route("api/items/quizzes")]
public class QuizzesController(ApiDbContext db, ICurrentUser me, TimeProvider clock, GenerationProgress progress) : ApiControllerBase
{
    public const int MaxQuestions = 50;
    public const int MaxQuizzes = 2000;
    const int MaxName = 255;
    /// <summary>Longest prompt or description, in characters: they go into every AI request.</summary>
    public const int MaxPrompt = 20_000;

    ObjectResult? TooLong(string? name, string? description, string? prompt) =>
        name?.Trim().Length > MaxName ? BadRequestError($"Keep the name under {MaxName} characters.")
        : description?.Length > MaxPrompt || prompt?.Length > MaxPrompt ? BadRequestError($"Keep the description and the prompt under {MaxPrompt:N0} characters.")
        : null;

    /// <summary>
    /// The quizzes in a folder ("root" or empty for the top), or with course={id} a course's quizzes, or with
    /// course=all every quiz, or with ids=1,2 just those; newest first. questions=false leaves their questions out (question_count
    /// has how many there are): lists and checks on what's generating need no more, and the questions are most of the answer.
    /// </summary>
    [HttpGet("getAll")]
    [ProducesResponseType<List<QuizSummary>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> List(string? folder, string? course, CancellationToken ct, string? ids = null, bool questions = true)
    {
        var userId = me.Id;
        var query = db.Quizzes.Where(q => q.UserId == userId);
        if (ids != null)
        {
            var asked = ids.Split(',').Select(id => int.TryParse(id, out var n) ? n : 0).ToList();
            query = query.Where(q => asked.Contains(q.Id));
        }
        else if (course == "all") { }
        else if (int.TryParse(course, out var courseId))
            query = query.Where(q => q.CourseId == courseId);
        else
        {
            var folderId = FoldersController.ParseFolder(folder);
            query = query.Where(q => q.FolderId == folderId);
        }
        var rows = await query.OrderByDescending(q => q.Id).Select(q => new
        {
            q.Id, q.Name, q.Description, q.GenerationStatus, q.NumQuestions, q.FolderId, q.CourseId, q.LastScore, q.Kind, q.SourceQuizIds,
            Count = q.Questions.Count, Last = q.Questions.Max(x => (int?)x.Id),
            q.QueueNumber, Guide = (q.Summary ?? "").Length, Sheet = (q.CheatSheet ?? "").Length,
        }).ToListAsync(ct);
        var written = questions
            ? (await query.SelectMany(q => q.Questions, (_, x) => new { x.QuizId, Question = new QuestionDto(x.Id, x.Question, x.Options, x.CorrectAnswer, x.Explanation) })
                .ToListAsync(ct)).ToLookup(x => x.QuizId, x => x.Question)
            : null;
        return Ok(rows.Select(q => new QuizSummary(q.Id, q.Name, q.Description, q.GenerationStatus, q.NumQuestions, q.FolderId, q.CourseId, q.LastScore,
            written == null ? [] : [.. written[q.Id].OrderBy(x => x.Id)], q.Kind, q.SourceQuizIds, q.Count, VersionOf(q.Count, q.Last, q.Guide, q.Sheet), progress.Get(q.Id), q.QueueNumber)));
    }

    static string VersionOf(int count, int? last, int guide, int sheet) => $"{count}-{last ?? 0}-{guide}-{sheet}";

    public static QuizSummary Summary(Quiz q) =>
        new(q.Id, q.Name, q.Description, q.GenerationStatus, q.NumQuestions, q.FolderId, q.CourseId, q.LastScore, Questions(q), q.Kind, q.SourceQuizIds,
            q.Questions.Count, VersionOf(q.Questions.Count, q.Questions.Count == 0 ? null : q.Questions.Max(x => x.Id),
                q.Summary?.Length ?? 0, q.CheatSheet?.Length ?? 0), QueueNumber: q.QueueNumber);

    [HttpGet("get/{id:int}")]
    [ProducesResponseType<QuizDetail>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(int id, CancellationToken ct)
    {
        var userId = me.Id;
        var q = await db.Quizzes.AsNoTracking().Include(x => x.Questions).Include(x => x.Terms)
            .Include(x => x.Statements).Include(x => x.ShortAnswers).Include(x => x.WrittenAnswers).AsSplitQuery()
            .FirstOrDefaultAsync(x => x.Id == id && x.UserId == userId, ct);
        if (q == null)
            return NotFoundError("Quiz not found.");
        return Ok(new QuizDetail(q.Id, q.Name, q.Description, q.Prompt, q.NumQuestions, q.GenerationStatus, q.LastScore, q.QueueNumber,
            q.CourseId, q.FolderId, q.Kind, q.SourceQuizIds, q.Summary, q.CheatSheet, Questions(q), q.Terms.OrderBy(x => x.Id).Select(x => new TermDto(x.Term, x.Definition)).ToList(),
            q.Statements.OrderBy(x => x.Id).Select(x => new StatementDto(x.Id, x.Statement, x.IsTrue, x.Explanation)).ToList(),
            q.ShortAnswers.OrderBy(x => x.Id).Select(x => new ShortAnswerDto(x.Id, x.Question, x.Answer, x.Alternatives, x.Explanation)).ToList(),
            q.WrittenAnswers.OrderBy(x => x.Id).Select(x => new WrittenAnswerDto(x.Id, x.Question, x.Kind, x.ModelAnswer, x.KeyPoints)).ToList(),
            progress.Get(q.Id), await Slides(q, ct), q.CheatSheetSize, q.CheatSheetHandwritten, q.CheatSheetOrder, q.CheatSheetSections,
            q.GenerationStatus is GenerationStatus.Queued or GenerationStatus.Pending ? q.QueuedParts : []));
    }

    async Task<List<SlideDeckDto>> Slides(Quiz quiz, CancellationToken ct)
    {
        var sources = quiz.Kind == QuizKind.Exam && quiz.SourceQuizIds.Count > 0
            ? await db.Quizzes.Where(q => quiz.SourceQuizIds.Contains(q.Id) && q.UserId == quiz.UserId)
                .Select(q => new Quiz { Id = q.Id, FolderId = q.FolderId }).ToListAsync(ct)
            : [];
        var decks = new List<SlideDeckDto>();
        foreach (var file in await QuizGenerator.FilesOfAsync(db, quiz, sources, ct))
            if (await SlideDecks.FormatAsync(file.Path, file.Name, ct) is { } format)
                decks.Add(new SlideDeckDto(file.Id, file.Name, file.Size, format));
        return decks.OrderBy(d => NaturalKey(d.Name), StringComparer.OrdinalIgnoreCase).ToList();
    }

    static string NaturalKey(string name) =>
        System.Text.RegularExpressions.Regex.Replace(name, @"\d+", m => m.Value.PadLeft(10, '0'));

    [HttpPost("create")]
    [ProducesResponseType<CreateQuizResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Create(CreateQuizRequest request)
    {
        var name = request.Name?.Trim();
        if (string.IsNullOrEmpty(name))
            return BadRequestError("Quiz name is required.");
        if (TooLong(name, request.Description, request.Prompt) is { } refused)
            return refused;
        if (await db.Quizzes.CountAsync(q => q.UserId == me.Id) >= MaxQuizzes)
            return BadRequestError($"You can have up to {MaxQuizzes:N0} study sets. Delete some first.");
        if (request.FolderId != null && !await OwnsQuizFolder(request.FolderId.Value))
            return NotFoundError("Folder not found.");
        if (request.CourseId != null && !await CoursesController.Owns(db, me.Id, request.CourseId.Value))
            return NotFoundError("Course not found.");

        var quiz = new Quiz
        {
            UserId = me.Id,
            FolderId = request.FolderId,
            CourseId = request.CourseId,
            Name = name,
            Description = request.Description ?? "",
            Prompt = request.Prompt ?? "",
            NumQuestions = Math.Clamp(request.NumQuestions ?? 10, 1, MaxQuestions),
            CreatedAt = clock.GetUtcNow(),
        };
        db.Quizzes.Add(quiz);
        await db.SaveChangesAsync();
        return Ok(new CreateQuizResponse(true, quiz.Id, quiz.FolderId, "Quiz created successfully"));
    }

    /// <summary>Changes the fields that are sent; lastScore records the latest attempt's score.</summary>
    [HttpPatch("update")]
    [ProducesResponseType<SuccessMessageResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Update(UpdateQuizRequest request)
    {
        var quiz = await FindQuiz(request.Id);
        if (quiz == null)
            return NotFoundError("Quiz not found.");
        // One from before there was a limit can be saved again as it is.
        if (TooLong(request.Name, request.Description == quiz.Description ? null : request.Description, request.Prompt == quiz.Prompt ? null : request.Prompt) is { } refused)
            return refused;

        if (request.Name != null)
        {
            if (request.Name.Trim().Length == 0)
                return BadRequestError("Quiz name is required.");
            quiz.Name = request.Name.Trim();
        }
        if (request.Description != null)
            quiz.Description = request.Description;
        if (request.Prompt != null)
            quiz.Prompt = request.Prompt;
        if (request.NumQuestions != null)
            quiz.NumQuestions = Math.Clamp(request.NumQuestions.Value, 1, MaxQuestions);
        if (request.CourseId != null)
        {
            if (!await CoursesController.Owns(db, me.Id, request.CourseId.Value))
                return NotFoundError("Course not found.");
            quiz.CourseId = request.CourseId;
        }
        if (request.CheatSheetSize != null)
        {
            if (!CheatSheetSize.All.Contains(request.CheatSheetSize))
                return BadRequestError("Unknown cheat sheet size.");
            quiz.CheatSheetSize = request.CheatSheetSize;
        }
        if (request.CheatSheetHandwritten != null)
            quiz.CheatSheetHandwritten = request.CheatSheetHandwritten.Value;
        if (request.CheatSheetOrder != null)
        {
            if (!CheatSheetOrder.All.Contains(request.CheatSheetOrder))
                return BadRequestError("Unknown cheat sheet order.");
            quiz.CheatSheetOrder = request.CheatSheetOrder;
        }
        if (request.CheatSheetSections != null)
            quiz.CheatSheetSections = request.CheatSheetSections.Select(t => t.Trim()).Where(t => t.Length is > 0 and <= 300)
                .Distinct().Take(200).ToList();
        if (request.LastScore != null)
            quiz.LastScore = Math.Clamp(request.LastScore.Value, 0, 999.99m);

        await db.SaveChangesAsync();
        return Ok(new SuccessMessageResponse(true, request.LastScore != null ? "Quiz updated successfully (score updated)" : "Quiz updated successfully"));
    }

    /// <summary>Moves a quiz into a learning space folder (or to the top with a null folder_id).</summary>
    [HttpPatch("move/{id:int}")]
    [ProducesResponseType<SuccessResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Move(int id, MoveItemRequest request)
    {
        if (request.FolderId != null && !await OwnsQuizFolder(request.FolderId.Value))
            return NotFoundError("Folder not found.");
        var userId = me.Id;
        var moved = await db.Quizzes.Where(q => q.Id == id && q.UserId == userId)
            .ExecuteUpdateAsync(s => s.SetProperty(q => q.FolderId, request.FolderId));
        return moved == 0 ? NotFoundError("Quiz not found.") : Ok(Success());
    }

    [HttpPost("delete")]
    [ProducesResponseType<DeletedResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Delete(DeleteItemsRequest request)
    {
        if (request.Ids is not { Length: > 0 })
            return BadRequestError("No quiz IDs provided.");
        var userId = me.Id;
        var deleted = await db.Quizzes.Where(q => q.UserId == userId && request.Ids.Contains(q.Id)).ExecuteDeleteAsync();
        return Ok(new DeletedResponse(true, deleted));
    }

    /// <summary>The files a quiz is generated from.</summary>
    [HttpGet("files/get/{id:int}")]
    [ProducesResponseType<List<QuizFileRow>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Files(int id)
    {
        if (await FindQuiz(id) == null)
            return NotFoundError("Quiz not found.");
        var files = await (from link in db.QuizFiles
                           join file in db.Files on link.FileId equals file.Id
                           where link.QuizId == id
                           orderby file.UploadedAt descending
                           select new QuizFileRow(file.Id, file.Name)).ToListAsync();
        return Ok(files);
    }

    [HttpPost("files/add")]
    [ProducesResponseType<AddQuizFileResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> AddFile(AddQuizFileRequest request)
    {
        var userId = me.Id;
        if (await FindQuiz(request.QuizId) == null)
            return NotFoundError("Quiz not found.");
        var file = await db.Files.Where(f => f.Id == request.FileId && f.UserId == userId).Select(f => new QuizFileRow(f.Id, f.Name)).FirstOrDefaultAsync();
        if (file == null)
            return NotFoundError("File not found.");
        if (await db.QuizFiles.AnyAsync(l => l.QuizId == request.QuizId && l.FileId == request.FileId))
            return Ok(new AddQuizFileResponse(false, file, "File already linked to this quiz."));

        db.QuizFiles.Add(new QuizFile { QuizId = request.QuizId, FileId = request.FileId, LinkedAt = clock.GetUtcNow() });
        await db.SaveChangesAsync();
        return Ok(new AddQuizFileResponse(true, file));
    }

    /// <summary>Unlinks a file from a quiz; the file itself stays.</summary>
    [HttpPost("files/remove")]
    [ProducesResponseType<SuccessMessageResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> RemoveFile(RemoveQuizFileRequest request)
    {
        if (await FindQuiz(request.QuizId) == null)
            return NotFoundError("Quiz not found.");
        var removed = await db.QuizFiles.Where(l => l.QuizId == request.QuizId && l.FileId == request.FileId).ExecuteDeleteAsync();
        return Ok(removed == 0
            ? new SuccessMessageResponse(false, "No matching link found")
            : new SuccessMessageResponse(true, "File unlinked successfully"));
    }

    public static List<QuestionDto> Questions(Quiz quiz) =>
        quiz.Questions.OrderBy(x => x.Id).Select(x => new QuestionDto(x.Id, x.Question, x.Options, x.CorrectAnswer, x.Explanation)).ToList();

    Task<Quiz?> FindQuiz(int id)
    {
        var userId = me.Id;
        return db.Quizzes.FirstOrDefaultAsync(q => q.Id == id && q.UserId == userId);
    }

    Task<bool> OwnsQuizFolder(int id)
    {
        var userId = me.Id;
        return db.Folders.AnyAsync(f => f.Id == id && f.UserId == userId && f.Context == FolderContext.Quizzes);
    }
}
