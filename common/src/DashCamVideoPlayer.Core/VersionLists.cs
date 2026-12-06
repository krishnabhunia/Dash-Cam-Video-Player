using System.Globalization;

namespace DashCamVideoPlayer.Core;

/// <summary>The filters of the Update window, in the order they are shown.</summary>
public enum UpdateFilter { All, NewRelease, BetaUpdates }

/// <summary>The filters of the Downgrade window, in the order they are shown.</summary>
public enum DowngradeFilter { AllOlderVersion, OldBetaVersion, OldReleaseVersion }

/// <summary>One line of the Update or the Downgrade window.</summary>
/// <param name="Latest">The newest full release (Update window only).</param>
/// <param name="Blocked">Why this copy of the app cannot install it, or null when it can.</param>
/// <param name="Warning">Something to know before choosing it, or null.</param>
public sealed record VersionChoice(ReleaseInfo Release, bool Latest, string? Blocked, string? Warning = null)
{
    public bool CanInstall => Blocked is null;
    public bool IsBeta => Release.Prerelease;
}

/// <summary>
/// Updating and downgrading are two separate pipelines (Krishna, 2 Dec 2026). The Update window lists only
/// newer versions, the Downgrade window only older ones, and each has its own three filters.
/// </summary>
public static class VersionLists
{
    public static readonly IReadOnlyList<UpdateFilter> UpdateFilters =
        new[] { UpdateFilter.All, UpdateFilter.NewRelease, UpdateFilter.BetaUpdates };

    public static readonly IReadOnlyList<DowngradeFilter> DowngradeFilters =
        new[] { DowngradeFilter.AllOlderVersion, DowngradeFilter.OldBetaVersion, DowngradeFilter.OldReleaseVersion };

    public static string Label(UpdateFilter filter) => filter switch
    {
        UpdateFilter.NewRelease => "New Release",
        UpdateFilter.BetaUpdates => "Beta Updates",
        _ => "All",
    };

    public static string Label(DowngradeFilter filter) => filter switch
    {
        DowngradeFilter.OldBetaVersion => "Old Beta Version",
        DowngradeFilter.OldReleaseVersion => "Old Release Version",
        _ => "All Older Version",
    };

    /// <summary>Every version newer than <paramref name="current"/>, newest first.</summary>
    public static IReadOnlyList<VersionChoice> ForUpdate(IEnumerable<ReleaseInfo> releases, AppVersion current, bool installedCopy)
    {
        var newer = Distinct(releases).Where(r => r.Version.CompareTo(current) > 0).ToList();
        var latest = newer.FirstOrDefault(r => !r.Prerelease);
        return newer.Select(r => new VersionChoice(r, ReferenceEquals(r, latest), WhyBlocked(r, installedCopy))).ToList();
    }

    /// <summary>Every version older than <paramref name="current"/>, newest first.</summary>
    public static IReadOnlyList<VersionChoice> ForDowngrade(IEnumerable<ReleaseInfo> releases, AppVersion current, bool installedCopy) =>
        Distinct(releases).Where(r => r.Version.CompareTo(current) < 0)
            .Select(r => new VersionChoice(r, false, WhyBlocked(r, installedCopy), KeepsPause(r.Version) ? null : NoPauseWarning)).ToList();

    /// <summary>The first version that knows the pause after a downgrade.</summary>
    public static readonly AppVersion PauseSince = new(1, 5, 0);

    public const string NoPauseWarning = "Made before 1.5.0: it cannot pause updates, so it shows the Update button again";

    /// <summary>
    /// True when the version keeps the pause after a downgrade. Versions before 1.5.0 do not know it: they offer
    /// the newer version again (automatic install stays off) and drop the pause when they save their settings.
    /// Betas of 1.5.0 are counted as not knowing it, because not every one of them does.
    /// </summary>
    public static bool KeepsPause(AppVersion version) => version.CompareTo(PauseSince) >= 0;

    public static IReadOnlyList<VersionChoice> Apply(IReadOnlyList<VersionChoice> list, UpdateFilter filter) => filter switch
    {
        UpdateFilter.NewRelease => list.Where(c => !c.IsBeta).ToList(),
        UpdateFilter.BetaUpdates => list.Where(c => c.IsBeta).ToList(),
        _ => list,
    };

    public static IReadOnlyList<VersionChoice> Apply(IReadOnlyList<VersionChoice> list, DowngradeFilter filter) => filter switch
    {
        DowngradeFilter.OldReleaseVersion => list.Where(c => !c.IsBeta).ToList(),
        DowngradeFilter.OldBetaVersion => list.Where(c => c.IsBeta).ToList(),
        _ => list,
    };

    /// <summary>
    /// The line that is selected when a list is shown: <paramref name="keep"/> when it is still there and can be
    /// installed, otherwise the newest full release that can be installed, otherwise the newest line that can.
    /// </summary>
    public static VersionChoice? Preselect(IReadOnlyList<VersionChoice> shown, AppVersion? keep = null)
    {
        var usable = shown.Where(c => c.CanInstall).ToList();
        if (keep is { } wanted && usable.FirstOrDefault(c => c.Release.Version == wanted) is { } kept) return kept;
        return usable.FirstOrDefault(c => !c.IsBeta) ?? usable.FirstOrDefault();
    }

    /// <summary>Null when this copy can install the release; otherwise the reason shown on its line.</summary>
    public static string? WhyBlocked(ReleaseInfo release, bool installedCopy)
    {
        var name = installedCopy ? UpdateFeed.SetupAssetName(release.Version) : UpdateFeed.PortableAssetName(release.Version);
        if (release.Asset(name) is null)
            return installedCopy
                ? "This release has no set-up program, so the installed app cannot use it"
                : "This release has no portable file, so the portable app cannot use it";
        return release.Asset(UpdateFeed.ChecksumsAssetName) is null
            ? "This release has no SHA-256 list, so it cannot be checked"
            : null;
    }

    public static string UpdateEmpty(UpdateFilter filter) => filter switch
    {
        UpdateFilter.NewRelease => "There is no newer release.",
        UpdateFilter.BetaUpdates => "There is no newer beta version.",
        _ => "Dash Cam Video Player is up to date. There is no newer version.",
    };

    public static string DowngradeEmpty(DowngradeFilter filter) => filter switch
    {
        DowngradeFilter.OldReleaseVersion => "There is no older release to go back to.",
        DowngradeFilter.OldBetaVersion => "There is no older beta version to go back to.",
        _ => "There is no older version to go back to.",
    };

    /// <summary>The line under the list; nothing when the list is empty (the list's own text says why).</summary>
    public static string UpdateStatus(IReadOnlyList<VersionChoice> shown) => shown.Count == 0 ? "" :
        Count(shown.Count, "newer") + Unusable(shown) + ". Each download is checked against its SHA-256 before it is installed.";

    public static string DowngradeStatus(IReadOnlyList<VersionChoice> shown) => shown.Count == 0 ? "" :
        Count(shown.Count, "older") + Unusable(shown) + ". Your settings are backed up first.";

    public static string UpdateAction(VersionChoice? selected) =>
        selected is null ? "Choose a version" : "Update to v" + selected.Release.Version;

    public static string DowngradeAction(VersionChoice? selected) =>
        selected is null ? "Choose a version" : "Downgrade to v" + selected.Release.Version;

    /// <summary>"2 Dec 2026" in the user's own time zone, or nothing when the feed gave no date.</summary>
    public static string DateText(ReleaseInfo release, TimeZoneInfo? zone = null) =>
        release.Published is { } at
            ? TimeZoneInfo.ConvertTime(at, zone ?? TimeZoneInfo.Local).ToString("d MMM yyyy", CultureInfo.InvariantCulture)
            : "";

    private static string Count(int n, string kind) =>
        n.ToString(CultureInfo.InvariantCulture) + " " + kind + (n == 1 ? " version" : " versions") + " listed";

    private static string Unusable(IReadOnlyList<VersionChoice> shown)
    {
        var n = shown.Count(c => !c.CanInstall);
        return n == 0 ? "" : ", " + n.ToString(CultureInfo.InvariantCulture) + " not available for this copy";
    }

    // The start-up check reads the newest release twice (list and "latest"), so a version can arrive twice.
    private static List<ReleaseInfo> Distinct(IEnumerable<ReleaseInfo> releases) =>
        releases.GroupBy(r => r.Version).Select(g => g.First()).OrderByDescending(r => r.Version).ToList();
}

/// <summary>
/// After a downgrade no update is offered or installed until the user presses Resume updates; otherwise the
/// app would update straight back at its next start.
/// </summary>
public static class UpdatePause
{
    /// <summary>The settings to save just before an older version is put in place.</summary>
    /// <remarks>
    /// Automatic install is switched off as well: versions made before the pause existed do not know
    /// <see cref="AppSettings.UpdatesPaused"/>, but they all respect that switch.
    /// </remarks>
    public static AppSettings ForDowngrade(AppSettings settings, AppVersion from) => settings with
    {
        UpdatesPaused = true,
        DowngradedFrom = from.ToString(),
        AutoUpdateBeforePause = settings.UpdatesPaused ? settings.AutoUpdateBeforePause : settings.AutoUpdate,
        AutoUpdate = false,
    };

    public static AppSettings Resume(AppSettings settings) => settings.UpdatesPaused
        ? settings with { UpdatesPaused = false, DowngradedFrom = null, AutoUpdate = settings.AutoUpdateBeforePause, AutoUpdateBeforePause = false }
        : settings with { DowngradedFrom = null };

    /// <summary>The "you downgraded" note has been shown; the pause itself stays.</summary>
    public static AppSettings Seen(AppSettings settings) => settings with { DowngradedFrom = null };

    /// <summary>
    /// True when the running version really is older than the one the downgrade started from. When it is not
    /// (the older version never got installed), the pause must be lifted again.
    /// </summary>
    public static bool Happened(AppSettings settings, AppVersion running) =>
        AppVersion.TryParse(settings.DowngradedFrom, out var from) && running.CompareTo(from) < 0;
}

/// <summary>A copy of the settings file, saved before a downgrade.</summary>
public static class SettingsBackup
{
    public const int Keep = 5;
    private const string Prefix = "settings-before-downgrade-";

    /// <summary>The time comes first, so sorting the names sorts the copies by time whatever version they came from.</summary>
    public static string FileName(AppVersion from, DateTime utc) =>
        Prefix + utc.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-v" + from + ".json";

    /// <summary>
    /// Copies the settings file into <paramref name="backupDir"/> and keeps the newest <see cref="Keep"/> copies.
    /// Returns the copy's path, or null when there is no settings file yet.
    /// </summary>
    public static string? Save(string settingsPath, string backupDir, AppVersion from, DateTime utc)
    {
        if (!File.Exists(settingsPath)) return null;
        Directory.CreateDirectory(backupDir);
        var target = Path.Combine(backupDir, FileName(from, utc));
        File.Copy(settingsPath, target, overwrite: true);
        var older = Directory.GetFiles(backupDir, Prefix + "*.json")
            .Where(f => !string.Equals(f, target, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(Path.GetFileName, StringComparer.Ordinal)
            .Skip(Keep - 1);
        foreach (var old in older) File.Delete(old);
        return target;
    }
}
