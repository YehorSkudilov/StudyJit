using AppSkeleton.Server.Deployments;

namespace StudyJit.Api.Admin;

/// <summary>
/// The parts StudyJit publishes on their own, for the admin web's Deployments screen (AppSkeleton.Server: which commits
/// each part ships, and what it still has to): the API, the website and the admin web, and the app on each platform
/// (PublishApp.yml's build jobs).
/// </summary>
public static class StudyJitReleaseTargets
{
    // Every platform ships the app's folder and the app workflow; each leaves out the others' own folders.
    private static readonly string[] AppFiles = ["StudyJit/", ".github/workflows/PublishApp.yml"];
    private static readonly string[] Platforms = ["Android", "Windows", "iOS", "MacCatalyst"];

    private static ReleaseTarget App(string id, string name, string job, string platformFolder) =>
        new(id, name, "App", job, AppFiles,
            [.. Platforms.Where(p => p != platformFolder).Select(p => $"StudyJit/Platforms/{p}/")], Before: "version");

    public static readonly ReleaseTarget[] All =
    [
        .. ReleaseTarget.Servers("StudyJit.Api", "StudyJit.Web", "StudyJit.AdminWeb"),
        App("android", "Android", "build-android", "Android"),
        App("windows", "Windows", "build-windows", "Windows"),
        App("ios", "iOS", "build-ios", "iOS"),
        App("macos", "macOS", "build-macos", "MacCatalyst"),
    ];
}
