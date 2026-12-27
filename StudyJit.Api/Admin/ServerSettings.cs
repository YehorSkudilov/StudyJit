using System.Globalization;
using System.Text.RegularExpressions;
using AppSkeleton.Server.Accounts;
using Microsoft.EntityFrameworkCore;
using StudyJit.Api.Data;

namespace StudyJit.Api.Admin;

/// <summary>One setting on the web admin's Settings screen (the kit's ConfigSetting; GET api/admin/config).</summary>
public record ConfigSetting(string Key, string Group, string Label, string Description, string Kind, string Value, string Default, string[]? Options);

/// <summary>StudyJit Pro's settings, as the API uses them.</summary>
/// <param name="Enabled">Off: there's no Pro at all. Everything is free and the app says nothing about it.</param>
/// <param name="Required">Off: Pro is free for everyone, but the plans still show so people can subscribe.</param>
/// <param name="FreeGenerations">AI generations a month a user without Pro gets, while Pro is required.</param>
public record ProSettings(bool Enabled, bool Required, int FreeGenerations);

/// <summary>The ads in the phone apps (see <see cref="Contracts.AdsResponse"/>), as set in the web admin.</summary>
public record AdSettings(bool Enabled, int GraceDays, int FeedEvery, int InterstitialsPerDay, int RewardedPerDay, int RewardGenerations,
    TimeSpan CreditWindow, IReadOnlyDictionary<string, string> Units)
{
    /// <summary>An ad unit id: <paramref name="platform"/> android or ios, <paramref name="format"/> native, rewarded or interstitial.</summary>
    public string Unit(string platform, string format) => Units.TryGetValue($"{platform}.{format}", out var u) ? u : "";
}

/// <summary>
/// Settings admins change from the web admin (Settings) while the server runs, kept in the Settings table. A setting
/// nobody has changed has its default. Subscriptions start off: StudyJit is free, and nothing about Pro shows anywhere
/// until an admin turns them on. Ads are on, but no ad shows until its AdMob unit id is set here.
/// </summary>
public class ServerSettings(ApiDbContext db, TimeProvider time)
{
    const string On = "on", Off = "off";
    const string Accounts = "Accounts", Pro = "StudyJit Pro", Ads = "Ads";

    public const string SignUpKey = "signup.enabled";
    public const string EnabledKey = "subscriptions.enabled";
    public const string RequiredKey = "pro.required";
    public const string FreeGenerationsKey = "pro.free_generations";

    record Definition(string Key, string Group, string Label, string Description, string Kind, string Default, string[]? Options, Func<string, string?> Check);

    static readonly string[] UnitKeys = ["android.native", "android.rewarded", "android.interstitial", "ios.native", "ios.rewarded", "ios.interstitial"];

    static readonly Definition[] Definitions = Build();

    static Definition[] Build()
    {
        List<Definition> list =
        [
            new(SignUpKey, Accounts, "Sign-up open", "On: anyone may make an account in the app or on the website. Off: only admins make accounts (Users).",
                "choice", On, [On, Off], Switch),
            new(InactiveAccounts.SettingKey, Accounts, InactiveAccounts.SettingLabel, InactiveAccounts.SettingDescription, "number",
                InactiveAccounts.DefaultDays.ToString(CultureInfo.InvariantCulture), null, InactiveDays),

            new(EnabledKey, Pro, "Subscriptions enabled",
                "On: the app has a StudyJit Pro page with the plans, and the free limits below apply. Off: there's no Pro at all, " +
                "everything is free, and the app doesn't mention it (anyone already subscribed keeps their store subscription, " +
                "which they cancel in the store).", "choice", Off, [On, Off], Switch),
            new(RequiredKey, Pro, "Pro required for AI",
                "On: without Pro, AI generations (study sets, exams, regenerating) are limited to the free ones below and those " +
                "rewarded ads give. Off: they're free for everyone for now, but the plans still show, so people can subscribe " +
                "and App Review can find the purchases. Only matters while subscriptions are enabled.", "choice", On, [On, Off], Switch),
            new(FreeGenerationsKey, Pro, "Free AI generations a month",
                "How many AI generations a user without Pro gets in any 30 days, while Pro is required (0: none).",
                "number", "3", null, Number(0, 1000)),

            new("ads.enabled", Ads, "Show ads", "Ads in the Android and iPhone apps, for users without Pro. Each kind shows once its ad unit is set below.",
                "choice", On, [On, Off], Switch),
            new("ads.grace_days", Ads, "Days without ads", "No ads in an account's first days.", "number", "0", null, Number(0, 365)),
            new("ads.feed_every", Ads, "Lists: an ad every", "One ad card every this many rows in the app's lists.", "number", "8", null, Number(3, 100)),
            new("ads.interstitials_per_day", Ads, "Full-screen ads a day", "After a finished study session, never during one (0: none).",
                "number", "1", null, Number(0, 10)),
            new("ads.rewarded_per_day", Ads, "Rewarded ads a day", "How many ads a user without Pro may watch a day for AI generations.",
                "number", "5", null, Number(0, 50)),
            new("ads.reward_generations", Ads, "AI generations per rewarded ad",
                "How many AI generations one watched ad gives (0: rewarded ads aren't offered; Pro is the only way).", "number", "1", null, Number(0, 20)),
            new("ads.credit_hours", Ads, "Generations from ads last (hours)", "How long the generations a rewarded ad gives can be used.",
                "number", "24", null, Number(1, 24 * 30)),
        ];
        (string Key, string Label)[] units =
        [
            ("android.native", "Android native ad unit"), ("android.rewarded", "Android rewarded ad unit"),
            ("android.interstitial", "Android full-screen ad unit"), ("ios.native", "iPhone native ad unit"),
            ("ios.rewarded", "iPhone rewarded ad unit"), ("ios.interstitial", "iPhone full-screen ad unit"),
        ];
        // StudyJit's ad units in AdMob (Apps › StudyJit › Ad units): empty until they're made. For testing on a device,
        // Google's test units (ca-app-pub-3940256099942544/…) can be set here instead.
        foreach (var (key, label) in units)
            list.Add(new($"ads.unit.{key}", Ads, label, "An AdMob ad unit id (ca-app-pub-…/…). Empty: this kind isn't shown.", "text", "", null, Unit));
        return [.. list];
    }

    static string? Switch(string v) => v is On or Off ? null : "on or off";

    static Func<string, string?> Number(int min, int max) => v =>
        int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) && n >= min && n <= max ? null : $"a whole number from {min} to {max}";

    static string? InactiveDays(string v) => InactiveAccounts.Validate(v) == null
        ? null
        : $"a whole number of days from {InactiveAccounts.MinDays} to {InactiveAccounts.MaxDays}, or 0 to turn it off";

    static string? Unit(string v) => v.Length == 0 || Regex.IsMatch(v, @"^ca-app-pub-[0-9]{10,20}/[0-9]{5,15}$")
        ? null
        : "an id like ca-app-pub-1234567890123456/1234567890, or empty";

    async Task<Dictionary<string, string>> StoredAsync(CancellationToken ct)
    {
        var keys = Definitions.Select(d => d.Key).ToArray();
        var stored = await db.Settings.Where(s => keys.Contains(s.Key)).ToDictionaryAsync(s => s.Key, s => s.Value, ct);
        // Sign-up was kept as true/false before the settings moved to the web admin kit.
        if (stored.TryGetValue(SignUpKey, out var signUp) && signUp is "true" or "false")
            stored[SignUpKey] = signUp == "true" ? On : Off;
        // One that's no longer valid (the rules changed): its default.
        foreach (var d in Definitions)
            if (stored.TryGetValue(d.Key, out var v) && d.Check(v) != null)
                stored.Remove(d.Key);
        return stored;
    }

    static string Get(Dictionary<string, string> stored, string key) => stored.GetValueOrDefault(key) ?? Definitions.First(d => d.Key == key).Default;

    /// <summary>Every setting with its value, for the web admin's Settings screen.</summary>
    public async Task<List<ConfigSetting>> ListAsync(CancellationToken ct)
    {
        var stored = await StoredAsync(ct);
        return [.. Definitions.Select(d => new ConfigSetting(d.Key, d.Group, d.Label, d.Description, d.Kind, Get(stored, d.Key), d.Default, d.Options))];
    }

    /// <summary>Anyone may register in the app or on the website. Off: only admins make accounts.</summary>
    public async Task<bool> SignUpEnabledAsync(CancellationToken ct) => Get(await StoredAsync(ct), SignUpKey) == On;

    /// <summary>The days without use after which an account is deactivated (Auth/AccountActivity.cs); 0: never.</summary>
    public async Task<int> InactiveDaysAsync(CancellationToken ct) =>
        int.Parse(Get(await StoredAsync(ct), InactiveAccounts.SettingKey), CultureInfo.InvariantCulture);

    public async Task<ProSettings> ProAsync(CancellationToken ct)
    {
        var s = await StoredAsync(ct);
        return new ProSettings(Get(s, EnabledKey) == On, Get(s, RequiredKey) == On, int.Parse(Get(s, FreeGenerationsKey), CultureInfo.InvariantCulture));
    }

    public async Task<AdSettings> AdsAsync(CancellationToken ct)
    {
        var s = await StoredAsync(ct);
        int N(string key) => int.Parse(Get(s, key), CultureInfo.InvariantCulture);
        return new AdSettings(Get(s, "ads.enabled") == On, N("ads.grace_days"), N("ads.feed_every"), N("ads.interstitials_per_day"),
            N("ads.rewarded_per_day"), N("ads.reward_generations"), TimeSpan.FromHours(N("ads.credit_hours")),
            UnitKeys.ToDictionary(k => k, k => Get(s, $"ads.unit.{k}")));
    }

    /// <summary>Changes the given settings, all or none: the first value that isn't allowed is the error.</summary>
    public async Task<string?> SetAsync(IReadOnlyDictionary<string, string> values, CancellationToken ct)
    {
        var cleaned = new Dictionary<string, string>();
        foreach (var (key, raw) in values)
        {
            if (Definitions.FirstOrDefault(d => d.Key == key) is not { } definition)
                return $"There's no setting {key}.";
            var value = (raw ?? "").Trim();
            if (definition.Check(value) is { } wanted)
                return $"{definition.Label}: {wanted}.";
            cleaned[key] = value;
        }
        foreach (var (key, value) in cleaned)
        {
            var row = await db.Settings.FirstOrDefaultAsync(s => s.Key == key, ct);
            if (row == null)
                db.Settings.Add(row = new ServerSetting { Key = key });
            row.Value = value;
            row.UpdatedAt = time.GetUtcNow();
        }
        await db.SaveChangesAsync(ct);
        return null;
    }

    /// <summary>Back to their defaults: the given settings, or all of them.</summary>
    public async Task ResetAsync(IReadOnlyCollection<string>? keys, CancellationToken ct)
    {
        var all = Definitions.Select(d => d.Key).ToArray();
        var reset = keys is { Count: > 0 } ? all.Intersect(keys).ToArray() : all;
        await db.Settings.Where(s => reset.Contains(s.Key)).ExecuteDeleteAsync(ct);
    }
}
