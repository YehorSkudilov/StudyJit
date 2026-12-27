using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StudyJit.Models;
using StudyJit.Services;
using StudyJit.Services.Offline;

namespace StudyJit.ViewModels;

/// <summary>
/// A course (?id=): its study sets (one per folder of files, made automatically), its exams, and its files by folder,
/// with uploading, YouTube videos, the AI's folder sorting, and editing or deleting the course.
/// </summary>
public partial class CourseViewModel(ApiClient api, StudyData data, DialogService dialogs) : BaseViewModel, IQueryAttributable
{
    int _id;
    bool _loaded;
    Course? _course;
    string? _color;
    Snapshot? _shown;
    List<CourseFolder> _folders = [];

    public ObservableCollection<QuizItem> Sets { get; } = [];
    public ObservableCollection<QuizItem> Exams { get; } = [];
    public ObservableCollection<FolderGroup> Folders { get; } = [];

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        if (query.TryGetValue("id", out var id) && int.TryParse(id.ToString(), out var value) && value != _id)
        {
            _id = value;
            _loaded = false;
        }
    }

    [ObservableProperty]
    public partial string Title { get; set; } = "";

    [ObservableProperty]
    public partial string Code { get; set; } = "";

    [ObservableProperty]
    public partial string Term { get; set; } = "";

    [ObservableProperty]
    public partial Brush? Gradient { get; set; }

    [ObservableProperty]
    public partial string Summary { get; set; } = "";

    /// <summary>0 study sets, 1 exams, 2 files.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSetsTab), nameof(IsExamsTab), nameof(IsFilesTab))]
    public partial int Section { get; set; }

    public bool IsSetsTab => Section == 0;
    public bool IsExamsTab => Section == 1;
    public bool IsFilesTab => Section == 2;

    [ObservableProperty]
    public partial bool NoSets { get; set; }

    [ObservableProperty]
    public partial bool NoExams { get; set; }

    [ObservableProperty]
    public partial bool NoFiles { get; set; }

    /// <summary>What's being uploaded ("Lecture 3.pdf · 40%"), shown over the Files tab while it runs.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsUploading))]
    public partial string? Upload { get; set; }

    public bool IsUploading => Upload != null;

    [ObservableProperty]
    public partial double UploadProgress { get; set; }

    [ObservableProperty]
    public partial bool IsWorking { get; set; }

    [RelayCommand]
    void ShowSection(string section) => Section = int.Parse(section);

    // The files' rows are made when they're first looked at: a course can have hundreds.
    partial void OnSectionChanged(int value) => _ = ShowFilesAsync();

    protected override Task OnAppearingAsync() => _id == 0 ? Task.CompletedTask : LoadCoreAsync();

    record Snapshot(Course Course, List<QuizSummary> Quizzes, List<CourseFile> Files, List<CourseFolder> Folders);

    Snapshot? Cached() => data.CachedCourse(_id) is { } course
        ? new(course, data.CachedQuizzes(_id) ?? [], data.CachedFiles(_id) ?? [], data.CachedFolders(_id) ?? [])
        : null;

    async Task<Snapshot> FetchAsync()
    {
        var courseTask = data.CourseAsync(_id);
        var quizzesTask = data.QuizzesAsync(_id);
        var filesTask = data.FilesAsync(_id);
        var foldersTask = data.FoldersAsync(_id);
        return new(await courseTask, await quizzesTask, await filesTask, await foldersTask);
    }

    Task LoadCoreAsync() => LoadAsync(Cached, FetchAsync, Show, !_loaded);

    // While something is generated: just the study sets, and the rest once one is done.
    async Task PollAsync()
    {
        try
        {
            var before = _shown!;
            var quizzes = await data.QuizzesAsync(_id);
            // Loaded again meanwhile: that's newer.
            if (_shown != before)
                return;
            if (Running(quizzes) == Running(before.Quizzes))
                Show(before with { Quizzes = quizzes });
            else
                await LoadCoreAsync();
        }
        catch (Exception)
        {
            // The next one tries again.
        }
    }

    static int Running(List<QuizSummary> quizzes) => quizzes.Count(q => GenerationStatus.IsRunning(q.GenerationStatus));

    void Show(Snapshot snapshot)
    {
        var (course, quizzes, files, folders) = snapshot;
        var hasNewFiles = _shown == null || _shown.Files != files || _shown.Folders != folders;
        _shown = snapshot;
        _folders = folders;
        _course = course;
        _loaded = true;

        Title = course.Name;
        Code = course.Code.Length > 0 ? course.Code : "Course";
        Term = course.Term;
        if (_color != course.Color || Gradient == null)
            Gradient = CourseColors.Gradient(_color = course.Color);
        Summary = string.Join(" · ", new[]
        {
            course.Term,
            course.ReadyCount == 1 ? "1 set ready" : $"{course.ReadyCount} sets ready",
            course.AverageScore is { } s ? $"{s:0}% average" : "",
        }.Where(p => p.Length > 0));

        QuizItem Item(QuizSummary q) => new(q, null, course.Color, new AsyncRelayCommand(() => GoTo($"{Routes.Set}?id={q.Id}")));
        Sets.Show(quizzes.Where(q => !q.IsExam).OrderBy(q => q.Name, StringComparer.CurrentCultureIgnoreCase).Select(Item).ToList(),
            i => i.Quiz.Id, (old, now) => old.Update(now));
        Exams.Show(quizzes.Where(q => q.IsExam).Select(Item).ToList(), i => i.Quiz.Id, (old, now) => old.Update(now));
        NoSets = Sets.Count == 0;
        NoExams = Exams.Count == 0;
        NoFiles = files.Count == 0;
        if (hasNewFiles)
            _ = ShowFilesAsync();

        PollWhile(Running(quizzes) > 0, TimeSpan.FromSeconds(4), PollAsync);
    }

    /// <summary>File rows made in one go: about a screenful, so the page doesn't stand still while a long list comes up.</summary>
    const int RowsAtOnce = 12;

    Snapshot? _filesOf;

    async Task ShowFilesAsync()
    {
        if (!IsFilesTab || _shown is not { } snapshot || _filesOf == snapshot)
            return;
        _filesOf = snapshot;
        var files = snapshot.Files;
        FileItem Row(CourseFile f) => new(f, new AsyncRelayCommand(() => FileMenuAsync(f.Id)));
        var groups = _folders.Select(folder => new FolderGroup(folder.Name, folder.Id, files.Where(f => f.FolderId == folder.Id).Select(Row).ToList(),
            new AsyncRelayCommand(() => FolderMenuAsync(folder.Id)))).ToList();
        var loose = files.Where(f => f.FolderId == null || _folders.All(x => x.Id != f.FolderId)).Select(Row).ToList();
        if (loose.Count > 0)
            groups.Add(new(_folders.Count > 0 ? "Not in a folder" : "Files", null, loose, null));
        Folders.Show(groups, g => g.FolderId ?? 0, (old, now) => old.Update(now));

        var made = 0;
        foreach (var group in Folders.ToList())
            do
            {
                made += group.Fill(RowsAtOnce - made);
                if (made < RowsAtOnce)
                    continue;
                made = 0;
                await Task.Delay(15);
                // Files changed meanwhile, or the page has gone: these rows are for nobody.
                if (_filesOf != snapshot)
                    return;
            }
            while (!group.IsFilled);
    }

    /// <summary>Something is still under way (an upload, the AI): says so, rather than dropping what was just asked for.</summary>
    async Task<bool> IsBusyAsync()
    {
        if (IsWorking)
            await dialogs.Alert("One moment", IsUploading ? "Your files are still uploading. Try again when that's done." : "The last change is still being saved. Try again in a moment.");
        return IsWorking;
    }

    async Task RunAsync(Func<Task> work, string errorTitle)
    {
        if (IsWorking)
            return;
        IsWorking = true;
        try
        {
            await work();
        }
        catch (Exception e)
        {
            await dialogs.Error(e, errorTitle);
        }
        finally
        {
            IsWorking = false;
        }
        await LoadCoreAsync();
    }

    // ---------- The course ----------

    [RelayCommand]
    async Task Menu()
    {
        if (_course == null || await IsBusyAsync())
            return;
        const string edit = "Edit name, code and term", color = "Change colour", regenerate = "Regenerate every study set";
        switch (await dialogs.ActionSheet(_course.Title, "Delete course", edit, color, regenerate))
        {
            case edit:
                await EditAsync();
                break;
            case color:
                await ColorAsync();
                break;
            case regenerate:
                if (Sets.Count == 0)
                    await dialogs.Alert("No study sets yet", "Upload files first: each folder of files becomes a study set.");
                else if (await dialogs.Confirm("Regenerate every study set?", "The AI writes each one again from its files. It takes a few minutes.", "Regenerate"))
                    await RunAsync(() => api.RegenerateAsync(Sets.Select(s => s.Quiz.Id)), "Couldn't start regenerating");
                break;
            case "Delete course":
                if (await dialogs.Confirm($"Delete {_course.Title}?", "Its study sets, exams and files go too. This can't be undone.", "Delete"))
                {
                    try
                    {
                        await api.DeleteCourseAsync(_id);
                        await GoBack();
                    }
                    catch (Exception e)
                    {
                        await dialogs.Error(e, "Couldn't delete the course");
                    }
                }
                break;
        }
    }

    async Task EditAsync()
    {
        if (_course == null)
            return;
        var name = await dialogs.Prompt("Course name", "What's the course called?", "Next", _course.Name);
        if (string.IsNullOrWhiteSpace(name))
            return;
        var code = await dialogs.Prompt("Course code", "Optional, e.g. CS 101.", "Next", _course.Code);
        if (code == null)
            return;
        var term = await dialogs.Prompt("Term", "Optional, e.g. Fall 2026.", "Save", _course.Term);
        if (term == null)
            return;
        await RunAsync(() => api.UpdateCourseAsync(_id, new(code.Trim(), name.Trim(), term.Trim())), "Couldn't save the course");
    }

    async Task ColorAsync()
    {
        var names = CourseColors.Names.Select(n => char.ToUpperInvariant(n[0]) + n[1..]).ToArray();
        if (await dialogs.ActionSheet("Course colour", null, names) is not { } picked)
            return;
        await RunAsync(() => api.UpdateCourseAsync(_id, new(null, null, null, picked.ToLowerInvariant())), "Couldn't change the colour");
    }

    // ---------- Exams ----------

    [RelayCommand]
    async Task NewExam()
    {
        if (Sets.All(s => !s.IsReady))
        {
            await dialogs.Alert("No study sets ready yet", "An exam is written from the course's study sets, so it needs at least one that's ready.");
            return;
        }
        await GoTo($"{Routes.NewExam}?course={_id}");
    }

    // ---------- Files ----------

    [RelayCommand]
    async Task UploadFiles()
    {
        if (await IsBusyAsync())
            return;
        IEnumerable<FileResult?> picked;
        try
        {
            picked = await FilePicker.Default.PickMultipleAsync(new PickOptions { PickerTitle = "Course files" }) ?? [];
        }
        catch (Exception)
        {
            await dialogs.Alert("Couldn't open your files", "Please try again.");
            return;
        }
        var files = picked.OfType<FileResult>().ToList();
        if (files.Count == 0)
            return;
        var folderId = await PickFolderAsync("Put them in a folder?");
        if (folderId == -1)
            return;
        // Where its progress shows.
        Section = 2;
        await RunAsync(async () =>
        {
            try
            {
                for (var i = 0; i < files.Count; i++)
                {
                    var file = files[i];
                    var label = files.Count > 1 ? $"{file.FileName} ({i + 1} of {files.Count})" : file.FileName;
                    Upload = label;
                    UploadProgress = 0;
                    await using var stream = await file.OpenReadAsync();
                    var size = stream.CanSeek ? stream.Length : await Task.Run(() => CopyLengthAsync(file));
                    var progress = new Progress<double>(p => UploadProgress = p);
                    await api.UploadFileAsync(stream, size, file.FileName, _id, folderId, progress);
                }
            }
            finally
            {
                Upload = null;
            }
        }, "Upload failed");
    }

    // A stream that can't tell its length (some Android providers): read it once to count.
    static async Task<long> CopyLengthAsync(FileResult file)
    {
        await using var stream = await file.OpenReadAsync();
        var buffer = new byte[81920];
        long total = 0;
        int n;
        while ((n = await stream.ReadAsync(buffer)) > 0)
            total += n;
        return total;
    }

    [RelayCommand]
    async Task AddVideo()
    {
        if (await IsBusyAsync())
            return;
        var url = await dialogs.Prompt("YouTube video", "Paste the video's link: StudyJit downloads it and studies what's said.", "Add",
            placeholder: "https://youtube.com/watch?v=…", keyboard: Keyboard.Url);
        if (string.IsNullOrWhiteSpace(url))
            return;
        var folderId = await PickFolderAsync("Put it in a folder?");
        if (folderId == -1)
            return;
        Section = 2;
        await RunAsync(async () =>
        {
            try
            {
                Upload = "Downloading the video";
                UploadProgress = 0;
                await api.UploadYouTubeAsync(url, _id, folderId, new Progress<double>(p => UploadProgress = p));
            }
            finally
            {
                Upload = null;
            }
        }, "Couldn't add the video");
    }

    /// <summary>A folder for new files: its id, null for none, or -1 when cancelled.</summary>
    async Task<int?> PickFolderAsync(string title)
    {
        const string none = "No folder", create = "New folder…";
        var choice = await dialogs.ActionSheet(title, null, [.. _folders.Select(f => f.Name), create, none]);
        switch (choice)
        {
            case null:
                return -1;
            case none:
                return null;
            case create:
                var name = await dialogs.Prompt("New folder", "E.g. Week 3, or Midterm topics.", "Create");
                if (string.IsNullOrWhiteSpace(name))
                    return -1;
                try
                {
                    var folder = await api.CreateFolderAsync(_id, name.Trim());
                    _folders.Add(folder);
                    return folder.Id;
                }
                catch (Exception e)
                {
                    await dialogs.Error(e, "Couldn't create the folder");
                    return -1;
                }
            default:
                return _folders.First(f => f.Name == choice).Id;
        }
    }

    [RelayCommand]
    async Task NewFolder()
    {
        if (await IsBusyAsync())
            return;
        var name = await dialogs.Prompt("New folder", "Each folder of files gets its own study set. E.g. Week 3.", "Create");
        if (!string.IsNullOrWhiteSpace(name))
            await RunAsync(() => api.CreateFolderAsync(_id, name.Trim()), "Couldn't create the folder");
    }

    /// <summary>The AI suggests folders (e.g. one per week) from what's in the files; they're shown before anything moves.</summary>
    [RelayCommand]
    async Task Organize()
    {
        if (await IsBusyAsync())
            return;
        if (NoFiles)
        {
            await dialogs.Alert("No files yet", "Upload some files first.");
            return;
        }
        List<FolderPlan>? plan = null;
        await RunAsync(async () => plan = await api.OrganizeFilesAsync(_id), "The AI couldn't sort the files");
        if (plan is not { Count: > 0 })
            return;
        var names = (_shown?.Files ?? []).ToDictionary(f => f.Id, f => f.Name);
        var summary = string.Join("\n\n", plan.Select(p =>
            $"{p.Name}\n" + string.Join("\n", p.FileIds.Select(id => "  • " + names.GetValueOrDefault(id, "a file")))));
        if (await dialogs.Confirm("Sort into these folders?", summary, "Sort files", "Keep as they are"))
            await RunAsync(() => api.ApplyFoldersAsync(_id, plan), "Couldn't sort the files");
    }

    async Task FileMenuAsync(int id)
    {
        if (await IsBusyAsync() || _shown?.Files.FirstOrDefault(f => f.Id == id) is not { } file)
            return;
        const string move = "Move to a folder";
        switch (await dialogs.ActionSheet(file.Name, "Delete file", move))
        {
            case move:
                var folderId = await PickFolderAsync("Move to");
                if (folderId != -1)
                    await RunAsync(() => api.MoveFilesAsync(_id, [file.Id], folderId), "Couldn't move the file");
                break;
            case "Delete file":
                if (await dialogs.Confirm($"Delete {file.Name}?", "Its folder's study set is made again without it.", "Delete"))
                    await RunAsync(() => api.DeleteFilesAsync([file.Id]), "Couldn't delete the file");
                break;
        }
    }

    async Task FolderMenuAsync(int id)
    {
        if (await IsBusyAsync() || _folders.FirstOrDefault(f => f.Id == id) is not { } folder)
            return;
        const string rename = "Rename";
        switch (await dialogs.ActionSheet(folder.Name, "Delete folder", rename))
        {
            case rename:
                var name = await dialogs.Prompt("Rename folder", "", "Save", folder.Name);
                if (!string.IsNullOrWhiteSpace(name))
                    await RunAsync(() => api.RenameFolderAsync(_id, folder.Id, name.Trim()), "Couldn't rename the folder");
                break;
            case "Delete folder":
                if (await dialogs.Confirm($"Delete {folder.Name}?", "Its files stay in the course, out of any folder.", "Delete"))
                    await RunAsync(() => api.DeleteFolderAsync(_id, folder.Id), "Couldn't delete the folder");
                break;
        }
    }
}
