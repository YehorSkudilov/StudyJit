using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StudyJit.Models;
using StudyJit.Services;
using StudyJit.Services.Offline;

namespace StudyJit.ViewModels;

/// <summary>The Library tab: every study set and exam across the courses, searchable, newest first.</summary>
public partial class LibraryViewModel(StudyData data, AuthSession session) : BaseViewModel
{
    bool _loaded;
    List<QuizItem> _all = [];

    /// <summary>What's shown: a new list when other sets match (the list starts at its top again), else the same rows brought up to date.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<QuizItem> Items { get; set; } = [];

    [ObservableProperty]
    public partial string Search { get; set; } = "";

    /// <summary>0 everything, 1 study sets, 2 exams.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAll), nameof(IsSets), nameof(IsExams))]
    public partial int Filter { get; set; }

    public bool IsAll => Filter == 0;
    public bool IsSets => Filter == 1;
    public bool IsExams => Filter == 2;

    [ObservableProperty]
    public partial bool IsEmpty { get; set; }

    [ObservableProperty]
    public partial string EmptyText { get; set; } = "";

    CancellationTokenSource? _typing;

    // Once the typing pauses, not on each letter: the rows change under the keyboard.
    async partial void OnSearchChanged(string value)
    {
        _typing?.Cancel();
        var typing = _typing = new();
        await Task.Delay(200);
        if (!typing.IsCancellationRequested)
            Apply();
    }

    partial void OnFilterChanged(int value) => Apply();

    [RelayCommand]
    void SetFilter(string filter) => Filter = int.Parse(filter);

    protected override async Task OnAppearingAsync()
    {
        if (!session.IsSignedIn)
            return;
        await LoadAsync(() => CoursesAndSets.Cached(data), () => CoursesAndSets.FetchAsync(data), Show, !_loaded);
    }

    public override Task ShowSavedAsync() => ShowSavedAsync(() => CoursesAndSets.Cached(data), Show);

    public override void Forget()
    {
        base.Forget();
        _loaded = IsEmpty = false;
        (_all, Items, Search) = ([], [], "");
    }

    void Show(CoursesAndSets snapshot)
    {
        var (courseList, quizzes) = snapshot;
        var courses = courseList.ToDictionary(c => c.Id);
        _loaded = true;
        var known = _all.ToDictionary(i => i.Quiz.Id);
        _all = quizzes.Select(q =>
        {
            var course = q.CourseId is { } id ? courses.GetValueOrDefault(id) : null;
            var item = new QuizItem(q, course?.Title, course?.Color, new AsyncRelayCommand(() => GoTo($"{Routes.Set}?id={q.Id}")));
            if (!known.TryGetValue(q.Id, out var row))
                return item;
            row.Update(item);
            return row;
        }).ToList();
        Apply();
    }

    void Apply()
    {
        // Nothing has come yet (or it's been forgotten): not "no study sets".
        if (!_loaded)
            return;
        var words = Search.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var shown = _all.Where(i => Filter switch { 1 => !i.Quiz.IsExam, 2 => i.Quiz.IsExam, _ => true })
            .Where(i => words.All(w => i.Name.Contains(w, StringComparison.OrdinalIgnoreCase)
                                       || (i.CourseTitle?.Contains(w, StringComparison.OrdinalIgnoreCase) ?? false)))
            .ToList();
        if (!shown.SequenceEqual(Items))
            Items = shown;
        IsEmpty = shown.Count == 0;
        EmptyText = _all.Count == 0
            ? "No study sets yet. Add files to a course and StudyJit makes a study set for each folder."
            : "Nothing matches.";
    }
}
