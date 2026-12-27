using StudyJit.Services.Ads;

namespace StudyJit.Services.Pro;

/// <summary>
/// What a free user sees when the AI refuses for want of Pro (the API's 402: the month's free generations are used up):
/// watch an ad for another generation, or get StudyJit Pro. When no ad can be offered or shown right now, it says ads
/// aren't available and offers Pro instead, so nobody is left with a bare error. Shown by <see cref="DialogService.Error"/>.
/// </summary>
public static class ProPrompt
{
    public static async Task ShowAsync(DialogService dialogs)
    {
        var services = IPlatformApplication.Current?.Services;
        var ads = services?.GetService<AdsService>();
        var pro = services?.GetService<ProService>();
        if (ads != null)
            await ads.RefreshAsync();
        var reward = ads?.Reward ?? 0;
        var title = "You've used your free AI generations";
        var message = $"Get {Models.ProProducts.Name} for unlimited AI study sets and exams, and no ads.";
        const string seePro = "See StudyJit Pro";

        if (reward > 0)
        {
            var watch = reward == 1 ? "Watch an ad for 1 more" : $"Watch an ad for {reward} more";
            var choice = await dialogs.ActionSheet(title + ". " + message, null, watch, seePro);
            if (choice == seePro)
                await OpenProAsync();
            else if (choice == watch)
            {
                var outcome = await ads!.EarnAsync();
                if (outcome == AdOutcome.Granted)
                    await dialogs.Alert("Thanks for watching", "You have another AI generation. Try again now.");
                else if (outcome == AdOutcome.OnItsWay)
                    await dialogs.Alert("Thanks for watching", "Your AI generation is on its way. Try again in a minute.");
                else if (await dialogs.Confirm("Ads aren't available right now",
                             $"No ad was watched to the end. Try again later, or get {Models.ProProducts.Name} to skip the ads.", seePro, "Not now"))
                    await OpenProAsync();
            }
            return;
        }

        // No ad to offer (ads off or not on this device, today's ads used, or no ad unit yet): Pro only.
        var why = ads?.IsSupported == true ? "Ads aren't available right now, so there's no ad to watch for another one. " : "";
        if (pro?.IsEnabled == false)
        {
            await dialogs.Alert(title, "Please try again later.");
            return;
        }
        if (await dialogs.Confirm(title, why + message, seePro, "Not now"))
            await OpenProAsync();
    }

    public static Task OpenProAsync() => MainThread.InvokeOnMainThreadAsync(() => Shell.Current.GoToAsync(Routes.Pro));
}
