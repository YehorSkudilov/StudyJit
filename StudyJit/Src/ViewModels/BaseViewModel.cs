using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace StudyJit.ViewModels;

public abstract partial class BaseViewModel : ObservableObject
{
    /// <summary>True while the page fetches what it shows for the first time (later loads keep what's on screen).</summary>
    [ObservableProperty]
    public partial bool IsLoading { get; set; }

    /// <summary>Why the page couldn't load (offline, the API refused), shown in place of its content; null when it did.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? Error { get; set; }

    public bool HasError => Error != null;

    /// <summary>The page is on screen (so there's something to keep up to date).</summary>
    protected bool IsOnScreen { get; private set; }

    /// <summary>The app is in the background: nothing is polled until it's back.</summary>
    public static bool IsInBackground { get; set; }

    /// <summary>The page appeared.</summary>
    public Task AppearAsync()
    {
        IsOnScreen = true;
        return OnAppearingAsync();
    }

    /// <summary>The page is no longer on screen.</summary>
    public void Disappear()
    {
        IsOnScreen = false;
        _polling = null;
    }

    /// <summary>Called every time the page appears; reload state here.</summary>
    protected virtual Task OnAppearingAsync() => Task.CompletedTask;

    /// <summary>Pulling the tab down: fetches everything again.</summary>
    public virtual Task RefreshAsync() => OnAppearingAsync();

    /// <summary>Everything was just downloaded (a sync): shows that, rather than fetching it once more.</summary>
    public virtual Task ShowSavedAsync() => OnAppearingAsync();

    /// <summary>Another account, or none: nothing of the last one stays, nor of a load still under way.</summary>
    public virtual void Forget()
    {
        _shown = ++_started;
        _polling = null;
        IsLoading = false;
        Error = null;
    }

    /// <summary>"Try again" under an error.</summary>
    [RelayCommand]
    Task Retry() => OnAppearingAsync();

    // ---------- Going to other pages ----------

    static long _goingSince;
    static bool _going;

    /// <summary>One at a time: a second tap while a page slides in would open it twice.</summary>
    protected static async Task GoTo(string route)
    {
        if (_going && Environment.TickCount64 - _goingSince < 1500)
            return;
        (_going, _goingSince) = (true, Environment.TickCount64);
        try
        {
            await Shell.Current.GoToAsync(route);
        }
        finally
        {
            _going = false;
        }
    }

    protected static Task GoBack() => Shell.Current.GoToAsync("..");

    // ---------- Keeping up with a generation ----------

    object? _polling;

    /// <summary>
    /// While <paramref name="running"/> (and the page is on screen), runs <paramref name="poll"/> again and again, each
    /// time <paramref name="every"/> after the last one is done, so slow answers never pile up.
    /// </summary>
    protected void PollWhile(bool running, TimeSpan every, Func<Task> poll)
    {
        if (!running || !IsOnScreen)
            _polling = null;
        else if (_polling == null)
            _ = PollAsync(_polling = new(), every, poll);
    }

    async Task PollAsync(object polling, TimeSpan every, Func<Task> poll)
    {
        while (true)
        {
            await Task.Delay(every);
            if (_polling != polling)
                return;
            if (!IsInBackground)
                await poll();
        }
    }

    // ---------- Loading ----------

    // Loads are numbered as they start: an answer that comes after a later load's is old news, and isn't shown.
    int _started, _shown;

    /// <summary>
    /// The first time, shows what's saved on the device at once (<paramref name="cached"/>, when there is anything), then
    /// what the server says (or the saved copy again, offline: see StudyData). The spinner and error only show while
    /// there's nothing at all to show.
    /// </summary>
    protected async Task LoadAsync<T>(Func<T?> cached, Func<Task<T>> fetch, Action<T> show, bool firstTime) where T : class
    {
        var mine = ++_started;
        var hasContent = !firstTime;
        try
        {
            // Off the UI thread: reading the saved copy takes a moment, just as the page slides in.
            if (!hasContent && await Task.Run(cached) is { } saved)
            {
                Show(saved);
                hasContent = true;
            }
            if (!hasContent && mine == _started)
                IsLoading = true;
            Show(await fetch());
        }
        catch (Exception e)
        {
            if (!hasContent && mine > _shown)
                Error = e is Services.ApiException ? e.Message : "Couldn't load this. Please try again.";
        }
        finally
        {
            if (mine == _started)
                IsLoading = false;
        }

        void Show(T value)
        {
            if (mine < _shown)
                return;
            _shown = mine;
            show(value);
            Error = null;
        }
    }

    /// <summary>Shows what's saved on the device, if anything is, and nothing newer has been shown.</summary>
    protected async Task ShowSavedAsync<T>(Func<T?> cached, Action<T> show) where T : class
    {
        var mine = ++_started;
        if (await Task.Run(cached) is not { } saved || mine < _shown)
            return;
        _shown = mine;
        show(saved);
        (IsLoading, Error) = (false, null);
    }
}
