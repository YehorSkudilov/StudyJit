using StudyJit.Models;
using StudyJit.Services;
using StudyJit.Services.Offline;

namespace StudyJit.Views.Study;

/// <summary>
/// What every study mode sits in (the website's StudyShell): a close button, the mode and set's names, a stat on the
/// right (mastered, time, combo), a progress bar, and the mode's own screen under them.
/// </summary>
public abstract class ModeView : ContentView
{
    protected StudyPage Host { get; private set; } = null!;
    protected StudyQuiz Quiz => Host.Quiz;
    protected ApiClient Api => Host.Api;
    /// <summary>Answers, bests and scores: saved on the device, sent when online.</summary>
    protected StudyProgress Progress => Host.Progress;
    protected DialogService Dialogs => Host.Dialogs;

    internal void Attach(StudyPage host)
    {
        Host = host;
        Start();
    }

    /// <summary>Builds the first screen.</summary>
    protected abstract void Start();

    /// <summary>Stops the timers: a round is over, or the page has been closed.</summary>
    public virtual void Stop()
    {
    }

    /// <summary>The page was closed: nothing runs on, and nothing more is recorded.</summary>
    protected bool IsClosed { get; private set; }

    internal void Close()
    {
        IsClosed = true;
        Stop();
    }

    /// <summary>Puts <paramref name="view"/> on screen in place of what was there, eased in.</summary>
    protected void Show(View view)
    {
        view.Opacity = 0;
        view.TranslationY = 18;
        Content = view;
        _ = Task.WhenAll(view.FadeToAsync(1, 220, Easing.CubicOut), view.TranslateToAsync(0, 0, 260, Easing.CubicOut));
        Host.ScrollToTop();
    }
}

public class StudyPage : ContentPage, IQueryAttributable
{
    readonly Label _mode, _title, _stat;
    readonly ProgressBar _progress;
    readonly ScrollView _scroll;
    readonly ContentView _body;
    int _id;
    StudyMode _which;
    ModeView? _view;
    bool _closed, _leaving;

    public StudyPage(ApiClient api, StudyData data, StudyProgress progress, DialogService dialogs)
    {
        Api = api;
        Data = data;
        Progress = progress;
        Dialogs = dialogs;
        Shell.SetNavBarIsVisible(this, false);
        BackgroundColor = Ui.Color("Bg");

        var close = new ImageButton
        {
            Source = (ImageSource)Application.Current!.Resources["IconClose"],
            WidthRequest = 40, HeightRequest = 40, Padding = 9, CornerRadius = 20,
            BackgroundColor = Ui.Color("Surface2"),
        };
        SemanticProperties.SetDescription(close, "Close");
        close.Clicked += async (_, _) => await ExitAsync();
        _mode = new Label { Style = Ui.Style("Overline") };
        _title = new Label { FontFamily = "OpenSansSemibold", FontSize = 16, LineBreakMode = LineBreakMode.TailTruncation };
        _stat = new Label { FontFamily = "OpenSansSemibold", FontSize = 14, TextColor = Ui.Color("Accent2"), VerticalOptions = LayoutOptions.Center };
        var header = new Grid { ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto)], ColumnSpacing = 12 };
        header.Add(close, 0);
        var names = new VerticalStackLayout { VerticalOptions = LayoutOptions.Center, Children = { _mode, _title } };
        header.Add(names, 1);
        header.Add(_stat, 2);
        _progress = new ProgressBar { Margin = new(0, 12, 0, 0), ProgressColor = Ui.Color("Accent") };

        _body = new ContentView();
        _scroll = new ScrollView { Content = new ContentView { Padding = new(14, 16, 14, 32), Content = _body } };
        var root = new Grid { RowDefinitions = [new(GridLength.Auto), new(GridLength.Star)], Padding = new(0, 10, 0, 0) };
        root.Add(new VerticalStackLayout { Padding = new(14, 6, 14, 0), Children = { header, _progress } }, 0, 0);
        root.Add(_scroll, 0, 1);
        Content = root;
        Unloaded += (_, _) => CloseIfGone();
    }

    internal ApiClient Api { get; }
    internal StudyData Data { get; }
    internal StudyProgress Progress { get; }
    internal DialogService Dialogs { get; }
    internal StudyQuiz Quiz { get; private set; } = new();

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        if (query.TryGetValue("id", out var id))
            int.TryParse(id.ToString(), out _id);
        if (query.TryGetValue("mode", out var mode))
            Enum.TryParse(mode.ToString(), out _which);
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (_view != null)
            return;
        var info = StudyModes.Of(_which);
        _mode.Text = info.Title.ToUpperInvariant();
        _body.Content = new ActivityIndicator { IsRunning = true, Margin = new(0, 60) };
        try
        {
            // The saved copy: the set's page has just fetched it, so the mode opens at once, and works without a connection
            // (but Exam answers' AI marking).
            Quiz = await Task.Run(() => Data.CachedQuiz(_id)) is { GenerationStatus: GenerationStatus.Success } saved ? saved : await Data.QuizAsync(_id);
        }
        catch (Exception e)
        {
            _body.Content = Ui.Caption(e is ApiException ? e.Message : "Couldn't load this study set.", TextAlignment.Center);
            return;
        }
        if (_closed || _view != null)
            return;
        _title.Text = Quiz.Name;
        _view = _which switch
        {
            StudyMode.Learn => new LearnMode(),
            StudyMode.Flashcards => new FlashcardsMode(),
            StudyMode.Practice => new PracticeMode(),
            StudyMode.Test => new TestMode(),
            StudyMode.Match => new MatchMode(),
            StudyMode.TrueFalse => new TrueFalseMode(),
            StudyMode.Write => new WriteMode(),
            StudyMode.Answers => new AnswersMode(),
            StudyMode.Guide => new ReadMode(guide: true),
            _ => new ReadMode(guide: false),
        };
        _body.Content = _view;
        _view.Attach(this);
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        // Shell takes a closed page off its stack only after this, so whether it was closed or just covered is seen a moment later.
        Dispatcher.Dispatch(CloseIfGone);
    }

    // Closed, not covered: nothing comes back to this one, so its timers stop.
    void CloseIfGone()
    {
        if (_closed || Shell.Current?.Navigation.NavigationStack.Contains(this) == true)
            return;
        _closed = true;
        _view?.Close();
    }

    /// <summary>How far through the mode is, 0 to 1; hidden for modes without one.</summary>
    public void SetProgress(double? progress)
    {
        _progress.IsVisible = progress != null;
        _ = _progress.ProgressTo(Math.Clamp(progress ?? 0, 0, 1), 250, Easing.CubicOut);
    }

    public void SetStat(string text) => _stat.Text = text;

    /// <summary>The height a mode's screen has without scrolling.</summary>
    public double BodyHeight => Math.Max(0, _scroll.Height - 48);

    public void ScrollToTop() => _ = _scroll.ScrollToAsync(0, 0, false);

    public async Task ExitAsync()
    {
        // A second tap while the page slides away would close the one under it too.
        if (_leaving)
            return;
        _leaving = true;
        try
        {
            await Shell.Current.GoToAsync("..");
        }
        finally
        {
            _leaving = false;
        }
    }
}
