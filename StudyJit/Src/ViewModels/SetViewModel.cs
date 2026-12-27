using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StudyJit.Models;
using StudyJit.Services;
using StudyJit.Services.Offline;

namespace StudyJit.ViewModels;

/// <summary>
/// A study set or exam (?id=): what's in it, the last score, and the ways to study it; or, while the AI writes it, how
/// far it has got.
/// </summary>
public partial class SetViewModel(ApiClient api, StudyData data, DialogService dialogs) : BaseViewModel, IQueryAttributable
{
    int _id;
    bool _loaded;
    string _status = "", _shownModes = "";

    public ObservableCollection<ModeItem> Modes { get; } = [];

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        if (query.TryGetValue("id", out var id) && int.TryParse(id.ToString(), out var value) && value != _id)
        {
            _id = value;
            _loaded = false;
        }
    }

    [ObservableProperty]
    public partial string Name { get; set; } = "";

    [ObservableProperty]
    public partial string Description { get; set; } = "";

    [ObservableProperty]
    public partial string Kind { get; set; } = "";

    [ObservableProperty]
    public partial string Contents { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasScore))]
    public partial string? Score { get; set; }

    public bool HasScore => Score != null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotReady))]
    public partial bool IsReady { get; set; }

    /// <summary>There's a set to show (or to regenerate or delete): it isn't still loading, or gone.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotReady))]
    public partial bool IsLoaded { get; set; }

    public bool IsNotReady => IsLoaded && !IsReady;

    [ObservableProperty]
    public partial bool IsRunning { get; set; }

    [ObservableProperty]
    public partial string StatusTitle { get; set; } = "";

    [ObservableProperty]
    public partial string StatusText { get; set; } = "";

    [ObservableProperty]
    public partial double Progress { get; set; }

    protected override async Task OnAppearingAsync()
    {
        if (_id == 0)
            return;
        await LoadCoreAsync();
    }

    Task LoadCoreAsync() => LoadAsync(() => data.CachedQuiz(_id), () => data.QuizAsync(_id), Show, !_loaded);

    // While it's written: just how far it has got; the whole set (its content) only once that's changed.
    async Task PollAsync()
    {
        if (await data.QuizStatusAsync(_id) is { } now && now.GenerationStatus == _status)
            ShowStatus(now.GenerationStatus, now.QueueNumber, now.Progress);
        else
            await LoadCoreAsync();
    }

    void Show(StudyQuiz quiz)
    {
        _loaded = IsLoaded = true;
        Name = quiz.Name;
        Description = quiz.Description ?? "";
        Kind = quiz.Kind == "exam" ? "EXAM" : "STUDY SET";
        Score = quiz.LastScore is { } s ? $"{s:0}%" : null;
        IsReady = quiz.GenerationStatus == GenerationStatus.Success;
        IsRunning = GenerationStatus.IsRunning(quiz.GenerationStatus);
        Contents = string.Join(" · ", new[]
        {
            Count(quiz.Questions.Count, "question"), Count(quiz.Terms.Count, "key term"), Count(quiz.Statements.Count, "true or false"),
            Count(quiz.ShortAnswers.Count, "short answer"), Count(quiz.WrittenAnswers.Count, "exam question"),
        }.Where(p => p != null));

        ShowStatus(quiz.GenerationStatus, quiz.QueueNumber, quiz.Progress);

        // Only when there's something else to choose from: the tiles aren't made again each time the page is back.
        var modes = IsReady ? StudyModes.All.Select(m => (Mode: m, Unavailable: m.Unavailable(quiz))).ToList() : [];
        var shown = string.Join('|', modes.Select(m => $"{m.Mode.Mode}:{m.Unavailable}"));
        if (shown != _shownModes)
        {
            _shownModes = shown;
            Modes.Clear();
            foreach (var (mode, unavailable) in modes)
                Modes.Add(new(mode, unavailable, new AsyncRelayCommand(() => OpenModeAsync(mode, unavailable))));
        }

        PollWhile(IsRunning, TimeSpan.FromSeconds(3), PollAsync);
    }

    void ShowStatus(string status, int? queueNumber, GenerationProgressInfo? progress)
    {
        _status = status;
        (StatusTitle, StatusText) = status switch
        {
            GenerationStatus.Queued => ("Waiting its turn", queueNumber is > 0 and var n ? $"Number {n} in the queue. It starts on its own." : "It starts on its own."),
            GenerationStatus.Pending => ("The AI is writing it", StageText(progress)),
            GenerationStatus.Failed => ("Generation failed", "Something went wrong writing this set. Try regenerating it."),
            GenerationStatus.Success => ("", ""),
            _ => ("Not generated yet", "Add files to its folder, or regenerate it."),
        };
        Progress = (progress?.Percent ?? 0) / 100.0;
    }

    static string? Count(int n, string what) => n == 0 ? null : n == 1 ? $"1 {what}" : $"{n} {what}s";

    static string StageText(GenerationProgressInfo? p) => p?.Stage switch
    {
        null => "This takes a few minutes. You can leave this page.",
        "reading" => p.FilesTotal > 0 ? $"Reading your files ({p.FilesDone} of {p.FilesTotal})" : "Reading your files",
        "indexing" => "Making your files searchable",
        "thinking" => "Working out what matters",
        "questions" => $"Writing questions ({p.Questions} so far)",
        "true_false" => "Writing true-or-false statements",
        "short_answers" => "Writing short-answer questions",
        "written_answers" => "Writing exam-style questions",
        "summary" => "Writing the study guide",
        "terms" => $"Picking out key terms ({p.Terms} so far)",
        "cheat_sheet" => "Writing the cheat sheet",
        "saving" => "Saving",
        _ => "This takes a few minutes. You can leave this page.",
    };

    async Task OpenModeAsync(ModeInfo mode, string? unavailable)
    {
        if (unavailable != null)
        {
            await dialogs.Alert(mode.Title, $"{unavailable}: this set was made before it had them.");
            return;
        }
        await GoTo($"{Routes.Study}?id={_id}&mode={mode.Mode}");
    }

    [RelayCommand]
    async Task Regenerate()
    {
        if (!await dialogs.Confirm("Regenerate?", "The AI writes this set again from its files, with fresh questions. It takes a few minutes.", "Regenerate"))
            return;
        try
        {
            await api.RegenerateAsync([_id]);
        }
        catch (Exception e)
        {
            await dialogs.Error(e, "Couldn't start regenerating");
        }
        await LoadCoreAsync();
    }

    [RelayCommand]
    async Task Delete()
    {
        if (!await dialogs.Confirm($"Delete {Name}?", "A folder's study set is made again when its files change.", "Delete"))
            return;
        try
        {
            await api.DeleteQuizzesAsync([_id]);
            await GoBack();
        }
        catch (Exception e)
        {
            await dialogs.Error(e, "Couldn't delete it");
        }
    }
}
