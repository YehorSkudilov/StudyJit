using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StudyJit.Models;
using StudyJit.Services;
using StudyJit.Services.Offline;

namespace StudyJit.ViewModels;

/// <summary>The Courses tab: every course as a card; adding one by hand or from a pasted course list.</summary>
public partial class CoursesViewModel(StudyData data, AuthSession session) : BaseViewModel
{
    bool _loaded;

    public ObservableCollection<CourseItem> Courses { get; } = [];

    [ObservableProperty]
    public partial bool IsEmpty { get; set; }

    protected override async Task OnAppearingAsync()
    {
        if (!session.IsSignedIn)
            return;
        await LoadAsync(data.CachedCourses, data.CoursesAsync, Show, !_loaded);
    }

    public override Task ShowSavedAsync() => ShowSavedAsync(data.CachedCourses, Show);

    public override void Forget()
    {
        base.Forget();
        _loaded = IsEmpty = false;
        Courses.Clear();
    }

    void Show(List<Course> courses)
    {
        _loaded = true;
        Courses.Show(courses.Select(course => new CourseItem(course, new AsyncRelayCommand(() => GoTo($"{Routes.Course}?id={course.Id}")))).ToList(),
            c => c.Course.Id, (old, now) => old.Update(now));
        IsEmpty = Courses.Count == 0;
    }

    [RelayCommand]
    Task Add() => GoTo(Routes.NewCourse);
}
