using System.Globalization;

namespace DashCamVideoPlayer.Core;

/// <summary>The three filters of the Update or downgrade window, in the order they are shown.</summary>
public enum VersionFilter { All, Release, Beta }

/// <summary>One line of the Update or downgrade window.</summary>
/// <param name="Latest">The newest full release (newer versions only).</param>
/// <param name="Blocked">Why this copy of the app cannot install it, or null when it can.</param>
/// <param name="Warning">Something to know before choosing it, or null.</param>
/// <param name="Older">True for a version below the current one: choosing it is a downgrade.</param>
public sealed record VersionChoice(ReleaseInfo Release, bool Latest, string? Blocked, string? Warning = null, bool Older = false)
{
    public bool CanInstall => Blocked is null;
    public bool IsBeta => Release.Prerelease;
}

/// <summary>What the window lists: the newer versions on top, the older ones below, and between them the current one (its release, when GitHub knows it).</summary>
public sealed record VersionSides(IReadOnlyList<VersionChoice> Newer, IReadOnlyList<VersionChoice> Older, ReleaseInfo? Current)
{
    public static readonly VersionSides None = new(Array.Empty<VersionChoice>(), Array.Empty<VersionChoice>(), null);
}

/// <summary>
/// Updating and downgrading share one window with ONE list (Krishna, 12 Dec 2026, design UD2 revision 4, option B):
/// newest first, so the new versions are on top, the current version is in its place and the old versions are below.
/// Nothing folds and there are no headings: two tags on every line say what it is, New / Current / Old and
/// Release / Beta. One set of three filters works on the whole list. The two pipelines behind the button stay separate.
/// </summary>
public static class VersionLists
{
    public static readonly IReadOnlyList<VersionFilter> Filters =
        new[] { VersionFilter.All, VersionFilter.Release, VersionFilter.Beta };

    public static string Label(VersionFilter filter) => filter switch
    {
        VersionFilter.Release => "Release",
        VersionFilter.Beta => "Beta",
        _ => "All",
    };

    /// <summary>The first tag of a line. Keep these three words exactly.</summary>
    public const string NewTag = "New";
    public const string CurrentTag = "Current";
    public const string OldTag = "Old";
    /// <summary>The one button at the bottom left: it opens the release notes of the selected line.</summary>
    public const string ChangesLink = "What's changed";
    /// <summary>The main button while the current version's own line is selected.</summary>
    public const string CurrentAction = "Current version";
    /// <summary>The main button while a line this copy cannot install is selected.</summary>
    public const string BlockedAction = "Not available";
    /// <summary>The line above the filters.</summary>
    public const string Lead = "Newest first. The tag on each line says new, current or old.";

    /// <summary>The first tag of a newer or an older version's line: New or Old.</summary>
    public static string Tag(VersionChoice choice) => choice.Older ? OldTag : NewTag;

    /// <summary>The second tag of every line: Release or Beta.</summary>
    public static string ChannelTag(bool beta) => beta ? "Beta" : "Release";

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
            .Select(r => new VersionChoice(r, false, WhyBlocked(r, installedCopy), KeepsPause(r.Version) ? null : NoPauseWarning, Older: true)).ToList();

    /// <summary>Both sides of the current version, and the current version's own release when the list has it.</summary>
    public static VersionSides Sides(IEnumerable<ReleaseInfo> releases, AppVersion current, bool installedCopy)
    {
        var all = releases as IReadOnlyCollection<ReleaseInfo> ?? releases.ToList();
        return new VersionSides(ForUpdate(all, current, installedCopy), ForDowngrade(all, current, installedCopy),
            all.FirstOrDefault(r => r.Version == current));
    }

    /// <summary>The first version that knows the pause after a downgrade.</summary>
    public static readonly AppVersion PauseSince = new(1, 5, 0);

    /// <summary>One short line on the version's own line; the line under the lists and the question say the rest.</summary>
    public const string NoPauseWarning = "Made before 1.5.0: it cannot pause updates";

    /// <summary>
    /// True when the version keeps the pause after a downgrade. Versions before 1.5.0 do not know it: they offer
    /// the newer version again (automatic install stays off) and drop the pause when they save their settings.
    /// Betas of 1.5.0 are counted as not knowing it, because not every one of them does.
    /// </summary>
    public static bool KeepsPause(AppVersion version) => version.CompareTo(PauseSince) >= 0;

    public static IReadOnlyList<VersionChoice> Apply(IReadOnlyList<VersionChoice> list, VersionFilter filter) => filter switch
    {
        VersionFilter.Release => list.Where(c => !c.IsBeta).ToList(),
        VersionFilter.Beta => list.Where(c => c.IsBeta).ToList(),
        _ => list,
    };

    /// <summary>The same filter on both sides; the current version is never filtered away.</summary>
    public static VersionSides Apply(VersionSides sides, VersionFilter filter) =>
        sides with { Newer = Apply(sides.Newer, filter), Older = Apply(sides.Older, filter) };

    /// <summary>The number on a filter button: the newer and the older versions behind it together.</summary>
    public static int Count(VersionSides sides, VersionFilter filter) =>
        Apply(sides.Newer, filter).Count + Apply(sides.Older, filter).Count;

    /// <summary>
    /// The line that is selected when the list is shown: <paramref name="keep"/> when it is still there and can be
    /// installed (newer or older), otherwise the newest full release above the current version that can be installed,
    /// otherwise the newest newer line that can. An older version is never selected for the user: when this returns
    /// null the window selects the current version's own line.
    /// </summary>
    public static VersionChoice? Preselect(VersionSides shown, AppVersion? keep = null)
    {
        if (keep is { } wanted && shown.Newer.Concat(shown.Older).FirstOrDefault(c => c.CanInstall && c.Release.Version == wanted) is { } kept)
            return kept;
        var usable = shown.Newer.Where(c => c.CanInstall).ToList();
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

    public static string NewerEmpty(VersionFilter filter) => filter switch
    {
        VersionFilter.Release => "There is no newer release.",
        VersionFilter.Beta => "There is no newer beta version.",
        _ => "Dash Cam Video Player is up to date. There is no newer version.",
    };

    public static string OlderEmpty(VersionFilter filter) => filter switch
    {
        VersionFilter.Release => "There is no older release to go back to.",
        VersionFilter.Beta => "There is no older beta version to go back to.",
        _ => "There is no older version to go back to.",
    };

    /// <summary>The line under the list: what choosing the selected version does, or how many are listed.</summary>
    /// <param name="currentSelected">True while the current version's own line is the selected one.</param>
    public static string Status(VersionSides shown, VersionChoice? selected, bool currentSelected = false)
    {
        if (currentSelected) return "This is the version you have now. Choose a newer or an older version to change it.";
        if (selected is { Blocked: { } why }) return why + ".";
        if (selected is { Older: true })
            return KeepsPause(selected.Release.Version)
                ? "A downgrade always asks first. Your settings are backed up first, and updates pause until you resume them."
                : $"A downgrade always asks first. Your settings are backed up first. v{selected.Release.Version} cannot pause updates, so it shows the Update button again.";
        if (selected is { IsBeta: true })
            return "A beta asks one question before it installs. Each download is checked against its SHA-256 first.";
        if (selected is not null)
            return "A release installs without a question. Each download is checked against its SHA-256 first.";
        if (shown.Newer.Count + shown.Older.Count == 0) return "";
        return shown.Newer.Count.ToString(CultureInfo.InvariantCulture) + " newer and "
            + shown.Older.Count.ToString(CultureInfo.InvariantCulture) + " older listed" + Unusable(shown.Newer.Concat(shown.Older)) + ". Choose a version.";
    }

    /// <summary>The main button: it updates or downgrades, following the selected line. It is off for the current version and for a line that cannot be installed.</summary>
    public static string Action(VersionChoice? selected, bool currentSelected = false)
    {
        if (currentSelected) return CurrentAction;
        if (selected is null) return "Choose a version";
        if (!selected.CanInstall) return BlockedAction;
        return (selected.Older ? "Downgrade to v" : "Update to v") + selected.Release.Version;
    }

    /// <summary>The page on GitHub with the release's notes: the address GitHub gave, or the one built from the tag.</summary>
    public static string ReleasePage(ReleaseInfo release) => release.Page ?? UpdateFeed.ReleasePage(release.Tag);

    /// <summary>"2 Dec 2026" in the user's own time zone, or nothing when the feed gave no date.</summary>
    public static string DateText(ReleaseInfo release, TimeZoneInfo? zone = null) =>
        release.Published is { } at
            ? TimeZoneInfo.ConvertTime(at, zone ?? TimeZoneInfo.Local).ToString("d MMM yyyy", CultureInfo.InvariantCulture)
            : "";

    private static string Unusable(IEnumerable<VersionChoice> shown)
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
