using Microsoft.AspNetCore.Identity;

namespace StudyJit.Api.Data;

public class AppUser : IdentityUser
{
    public string Name { get; set; } = "";
    public string? Bio { get; set; }

    /// <summary>StudyJit Pro an admin gave without a store, until then (year 9999: for good); null for none.</summary>
    public DateTimeOffset? ProGrantedUntil { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}

public class RefreshToken
{
    public long Id { get; set; }
    public string UserId { get; set; } = "";
    public string TokenHash { get; set; } = "";
    /// <summary>Every token rotated from one sign-in shares this, so a replayed token can revoke the whole session.</summary>
    public Guid FamilyId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
}

/// <summary>What a folder holds: quizzes (the learning space) or files.</summary>
public static class FolderContext
{
    public const string Quizzes = "quizzes";
    public const string Files = "files";

    public static bool IsValid(string? context) => context is Quizzes or Files;
}

public class Folder
{
    public int Id { get; set; }
    public string UserId { get; set; } = "";
    public string Name { get; set; } = "";
    public int? ParentId { get; set; }
    public string Context { get; set; } = FolderContext.Quizzes;
    /// <summary>The course a files folder is in (e.g. "Week 3"); course folders are flat.</summary>
    public int? CourseId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>A course the user takes: it holds that course's study sets and files.</summary>
public class Course
{
    public int Id { get; set; }
    public string UserId { get; set; } = "";
    /// <summary>The course code, e.g. "BIO 101"; may be empty.</summary>
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>When it's taken, e.g. "Spring 2025"; may be empty.</summary>
    public string Term { get; set; } = "";
    /// <summary>A colour key the web app picks the course's colour by.</summary>
    public string Color { get; set; } = "blue";
    public DateTimeOffset CreatedAt { get; set; }
}

public class StoredFile
{
    public int Id { get; set; }
    public string UserId { get; set; } = "";
    public int? FolderId { get; set; }
    public int? CourseId { get; set; }
    public string Name { get; set; } = "";
    /// <summary>Where it is on disk, under Storage:Root.</summary>
    public string Path { get; set; } = "";
    public long Size { get; set; }
    public string? MimeType { get; set; }
    public DateTimeOffset UploadedAt { get; set; }
}

public static class GenerationStatus
{
    public const string NeverGenerated = "never_generated";
    public const string Queued = "queued";
    public const string Pending = "pending";
    public const string Success = "success";
    public const string Failed = "failed";
}

/// <summary>What a quiz is: a study set (usually one per course folder) or an exam built from study sets.</summary>
public static class QuizKind
{
    public const string Set = "set";
    public const string Exam = "exam";
}

/// <summary>
/// The parts one generation writes, in the order the AI writes them. A regeneration can be limited to some of them
/// (e.g. only the cheat sheet), leaving the others as they are.
/// </summary>
public static class QuizPart
{
    public const string Questions = "questions";
    public const string TrueFalse = "true_false";
    public const string ShortAnswers = "short_answers";
    public const string WrittenAnswers = "written_answers";
    public const string Summary = "summary";
    public const string Terms = "terms";
    public const string CheatSheet = "cheat_sheet";

    public static readonly string[] All = [Questions, TrueFalse, ShortAnswers, WrittenAnswers, Summary, Terms, CheatSheet];

    /// <summary>
    /// The known parts among <paramref name="parts"/>, in writing order; null (everything) when none are given or they
    /// are all of them.
    /// </summary>
    public static string[]? Normalize(IEnumerable<string>? parts)
    {
        var picked = parts == null ? [] : All.Where(parts.Contains).ToArray();
        return picked.Length == 0 || picked.Length == All.Length ? null : picked;
    }
}

/// <summary>
/// How much room the cheat sheet has: "full" covers everything at whatever length it takes; the others fit what the
/// student may bring into the exam (e.g. one letter page, both sides).
/// </summary>
public static class CheatSheetSize
{
    public const string Full = "full";
    public const string LetterTwoSides = "letter_2";
    public const string LetterOneSide = "letter_1";
    public const string IndexCard = "card";

    public static readonly string[] All = [Full, LetterTwoSides, LetterOneSide, IndexCard];

    /// <summary>What the sheet must fit on, and roughly how many words that holds typed and written by hand; null for full.</summary>
    public static (string Page, int Typed, int Handwritten)? Limit(string size) => size switch
    {
        LetterTwoSides => ("both sides of one letter-size (8.5×11 in) page", 2800, 1200),
        LetterOneSide => ("one side of one letter-size (8.5×11 in) page", 1400, 600),
        IndexCard => ("both sides of one 3×5 in index card", 400, 180),
        _ => null,
    };
}

/// <summary>
/// The order the cheat sheet's sections are shown and printed in: as written (the order the material teaches, e.g.
/// lecture 1 to 9), reversed (9 to 1), or the student's own (<see cref="Quiz.CheatSheetSections"/>).
/// </summary>
public static class CheatSheetOrder
{
    public const string Forward = "forward";
    public const string Reverse = "reverse";
    public const string Custom = "custom";

    public static readonly string[] All = [Forward, Reverse, Custom];
}

public class Quiz
{
    public int Id { get; set; }
    public string UserId { get; set; } = "";
    /// <summary>For a study set, the course folder it covers: that folder's files are always part of it.</summary>
    public int? FolderId { get; set; }
    public int? CourseId { get; set; }
    public string Kind { get; set; } = QuizKind.Set;
    /// <summary>For an exam, the study sets it covers.</summary>
    public List<int> SourceQuizIds { get; set; } = [];
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public string? Prompt { get; set; }
    public int NumQuestions { get; set; } = 10;
    public string GenerationStatus { get; set; } = Data.GenerationStatus.NeverGenerated;
    /// <summary>Place in the generation queue while queued (1 = next).</summary>
    public int? QueueNumber { get; set; }
    public decimal? LastScore { get; set; }
    /// <summary>A short study guide of the material, written with the questions.</summary>
    public string? Summary { get; set; }
    /// <summary>A condensed, printable one-page version of the material, written with the questions.</summary>
    public string? CheatSheet { get; set; }
    /// <summary>How much room the cheat sheet has (see <see cref="Data.CheatSheetSize"/>).</summary>
    public string CheatSheetSize { get; set; } = Data.CheatSheetSize.Full;
    /// <summary>The student copies the cheat sheet out by hand, so it has to be shorter and quick to write.</summary>
    public bool CheatSheetHandwritten { get; set; }
    /// <summary>The order its sections are shown and printed in (see <see cref="Data.CheatSheetOrder"/>).</summary>
    public string CheatSheetOrder { get; set; } = Data.CheatSheetOrder.Forward;
    /// <summary>
    /// For a custom order, the section titles in the student's order; sections not listed (e.g. new after a rewrite)
    /// follow in their written order.
    /// </summary>
    public List<string> CheatSheetSections { get; set; } = [];
    /// <summary>
    /// While queued or generating, the parts to write (see <see cref="QuizPart"/>); empty for all of them. Kept so a
    /// restart picks up the same work.
    /// </summary>
    public List<string> QueuedParts { get; set; } = [];
    public DateTimeOffset CreatedAt { get; set; }

    public List<QuizQuestion> Questions { get; set; } = [];
    /// <summary>Key terms of the material, for flashcards and matching.</summary>
    public List<QuizTerm> Terms { get; set; } = [];
    /// <summary>True-or-false statements, written for that format.</summary>
    public List<QuizStatement> Statements { get; set; } = [];
    /// <summary>Questions with short answers to type.</summary>
    public List<QuizShortAnswer> ShortAnswers { get; set; } = [];
    /// <summary>Open questions answered in sentences or code, which the AI marks.</summary>
    public List<QuizWrittenAnswer> WrittenAnswers { get; set; } = [];
}

public class QuizQuestion
{
    public int Id { get; set; }
    public int QuizId { get; set; }
    public string Question { get; set; } = "";
    public List<string> Options { get; set; } = [];
    /// <summary>The text of the right option.</summary>
    public string CorrectAnswer { get; set; } = "";
    /// <summary>Why the right option is right, shown after answering.</summary>
    public string Explanation { get; set; } = "";
}

public class QuizTerm
{
    public int Id { get; set; }
    public int QuizId { get; set; }
    public string Term { get; set; } = "";
    public string Definition { get; set; } = "";
}

/// <summary>A claim that's plainly true or false, for true-or-false practice.</summary>
public class QuizStatement
{
    public int Id { get; set; }
    public int QuizId { get; set; }
    public string Statement { get; set; } = "";
    public bool IsTrue { get; set; }
    /// <summary>Why it's true, or what's actually right when it's false.</summary>
    public string Explanation { get; set; } = "";
}

/// <summary>A question whose answer is a few words a student can type.</summary>
public class QuizShortAnswer
{
    public int Id { get; set; }
    public int QuizId { get; set; }
    public string Question { get; set; } = "";
    public string Answer { get; set; } = "";
    /// <summary>Other answers that count as right (synonyms, abbreviations, other notations).</summary>
    public List<string> Alternatives { get; set; } = [];
    public string Explanation { get; set; } = "";
}

/// <summary>An exam-style open question ("Explain…", "Write a function that…"), answered at length and marked by the AI.</summary>
public class QuizWrittenAnswer
{
    public int Id { get; set; }
    public int QuizId { get; set; }
    public string Question { get; set; } = "";
    /// <summary>"explain" for answers in words, "code" for answers that are code.</summary>
    public string Kind { get; set; } = WrittenAnswerKind.Explain;
    /// <summary>A full-marks answer, shown after marking.</summary>
    public string ModelAnswer { get; set; } = "";
    /// <summary>What a full-marks answer must contain; the marking checks each.</summary>
    public List<string> KeyPoints { get; set; } = [];
}

public static class WrittenAnswerKind
{
    public const string Explain = "explain";
    public const string Code = "code";
}

/// <summary>A file a quiz is generated from.</summary>
public class QuizFile
{
    public int Id { get; set; }
    public int QuizId { get; set; }
    public int FileId { get; set; }
    public DateTimeOffset LinkedAt { get; set; }
}

/// <summary>A setting admins change while the server runs (see Admin/ServerSettings.cs).</summary>
public class ServerSetting
{
    public string Key { get; set; } = "";
    public string Value { get; set; } = "";
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>
/// One answer given while studying (in the app or on the website), so what came up and how it went follows the user
/// between devices. Its id is made where it was answered, so an answer sent twice (the app retrying after a lost
/// connection) is kept once.
/// </summary>
public class StudyAnswer
{
    public Guid Id { get; set; }
    public string UserId { get; set; } = "";
    public int QuizId { get; set; }
    /// <summary>Which question, as the study modes key them: q{id}, s{id} or a{id}.</summary>
    public string Key { get; set; } = "";
    public bool Correct { get; set; }
    public DateTimeOffset AnsweredAt { get; set; }
}

/// <summary>A personal best in a timed mode, e.g. "match.12" (a time in ms, lower is better) or "tf.12" (points).</summary>
public class StudyBest
{
    public string UserId { get; set; } = "";
    public string Key { get; set; } = "";
    public double Value { get; set; }
    public bool LowerIsBetter { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
