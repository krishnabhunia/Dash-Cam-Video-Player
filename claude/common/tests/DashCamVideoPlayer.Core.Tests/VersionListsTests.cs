using DashCamVideoPlayer.Core;
using Xunit;

namespace DashCamVideoPlayer.Core.Tests;

public class VersionListsTests
{
    private static AppVersion V(string s) { Assert.True(AppVersion.TryParse(s, out var v), s); return v; }

    private static string Release(string version, bool portable = true, bool setup = true, bool sums = true, string published = "2026-11-10T16:14:55Z")
    {
        var assets = new List<string>();
        string Asset(string name) => $$"""{"name":"{{name}}","browser_download_url":"https://github.com/x/y/releases/download/v{{version}}/{{name}}"}""";
        if (portable) assets.Add(Asset($"DashCamVideoPlayer_{version}_portable.exe"));
        if (setup) assets.Add(Asset($"DashCamVideoPlayer_{version}_setup.exe"));
        if (sums) assets.Add(Asset("SHA256SUMS.txt"));
        var beta = version.Contains("-beta") ? "true" : "false";
        return $$"""{"tag_name":"v{{version}}","prerelease":{{beta}},"draft":false,"body":"notes","published_at":"{{published}}","assets":[{{string.Join(",", assets)}}]}""";
    }

    // The real tags of this repository on 2 Dec 2026, in the order GitHub lists them.
    private static readonly string[] Tags =
    {
        "1.4.0", "1.4.0-beta002", "1.4.0-beta001", "1.3.0", "1.3.0-beta002", "1.3.0-beta001", "1.2.0", "1.2.0-beta001",
        "1.1.0", "1.1.0-beta003", "1.1.0-beta002", "1.0.0", "1.0.0-beta002", "1.0.0-beta001",
    };

    private static IReadOnlyList<ReleaseInfo> Feed() => UpdateFeed.Parse("[" + string.Join(",", Tags.Select(t => Release(t))) + "]");

    private static string[] Versions(IEnumerable<VersionChoice> list) => list.Select(c => c.Release.Version.ToString()).ToArray();

    private static VersionSides Sides(string current, bool installedCopy = false) => VersionLists.Sides(Feed(), V(current), installedCopy);

    [Fact]
    public void The_filters_have_exactly_the_approved_names_and_order()
    {
        // Krishna, 12 Dec 2026: one window, three filters.
        Assert.Equal(new[] { "All", "Release", "Beta" }, VersionLists.Filters.Select(VersionLists.Label).ToArray());
    }

    [Fact]
    public void One_window_lists_newer_versions_first_and_older_versions_below_the_current_one()
    {
        var sides = Sides("1.3.0");
        Assert.Equal(new[] { "1.4.0", "1.4.0-beta002", "1.4.0-beta001" }, Versions(sides.Newer));
        Assert.Equal("1.3.0-beta002", Versions(sides.Older)[0]);
        Assert.Equal(10, sides.Older.Count);
        Assert.All(sides.Newer, c => Assert.False(c.Older));
        Assert.All(sides.Older, c => Assert.True(c.Older));
        // The current version is known (for its date and its page) but is never a choice.
        Assert.Equal("1.3.0", sides.Current!.Version.ToString());
        Assert.DoesNotContain("1.3.0", Versions(sides.Newer.Concat(sides.Older)));
        // A build GitHub does not list: everything is newer, nothing is the current release.
        var local = Sides("0.0.0");
        Assert.Null(local.Current);
        Assert.Equal(Tags.Length, local.Newer.Count);
        Assert.Empty(local.Older);
    }

    [Fact]
    public void The_update_list_holds_only_newer_versions_newest_first()
    {
        var list = VersionLists.ForUpdate(Feed(), V("1.3.0"), installedCopy: false);
        Assert.Equal(new[] { "1.4.0", "1.4.0-beta002", "1.4.0-beta001" }, Versions(list));
        Assert.All(list, c => Assert.True(c.Release.Version.CompareTo(V("1.3.0")) > 0));
    }

    [Fact]
    public void The_downgrade_list_holds_only_older_versions_newest_first()
    {
        var list = VersionLists.ForDowngrade(Feed(), V("1.3.0"), installedCopy: false);
        Assert.Equal(new[]
        {
            "1.3.0-beta002", "1.3.0-beta001", "1.2.0", "1.2.0-beta001", "1.1.0", "1.1.0-beta003", "1.1.0-beta002",
            "1.0.0", "1.0.0-beta002", "1.0.0-beta001",
        }, Versions(list));
        Assert.All(list, c => Assert.True(c.Release.Version.CompareTo(V("1.3.0")) < 0));
    }

    [Fact]
    public void The_installed_version_is_in_neither_list()
    {
        Assert.DoesNotContain("1.3.0", Versions(VersionLists.ForUpdate(Feed(), V("1.3.0"), false)));
        Assert.DoesNotContain("1.3.0", Versions(VersionLists.ForDowngrade(Feed(), V("1.3.0"), false)));
    }

    [Fact]
    public void A_beta_user_sees_the_full_version_as_an_update_and_earlier_betas_as_a_downgrade()
    {
        Assert.Equal(new[] { "1.4.0" }, Versions(VersionLists.ForUpdate(Feed(), V("1.4.0-beta002"), false)));
        Assert.Equal("1.4.0-beta001", Versions(VersionLists.ForDowngrade(Feed(), V("1.4.0-beta002"), false))[0]);
    }

    [Fact]
    public void The_three_filters_work_on_both_parts_and_never_on_the_current_version()
    {
        var sides = Sides("1.2.0");
        var all = VersionLists.Apply(sides, VersionFilter.All);
        Assert.Equal(6, all.Newer.Count);
        Assert.Equal(7, all.Older.Count);
        var releases = VersionLists.Apply(sides, VersionFilter.Release);
        Assert.Equal(new[] { "1.4.0", "1.3.0" }, Versions(releases.Newer));
        Assert.Equal(new[] { "1.1.0", "1.0.0" }, Versions(releases.Older));
        var betas = VersionLists.Apply(sides, VersionFilter.Beta);
        Assert.Equal(new[] { "1.4.0-beta002", "1.4.0-beta001", "1.3.0-beta002", "1.3.0-beta001" }, Versions(betas.Newer));
        Assert.Equal(new[] { "1.2.0-beta001", "1.1.0-beta003", "1.1.0-beta002", "1.0.0-beta002", "1.0.0-beta001" }, Versions(betas.Older));
        // The current version (a release) stays known under Beta.
        Assert.Equal("1.2.0", betas.Current!.Version.ToString());
        // The number on each filter counts both parts.
        Assert.Equal(new[] { 13, 4, 9 }, VersionLists.Filters.Select(f => VersionLists.Count(sides, f)).ToArray());
    }

    [Fact]
    public void Only_the_newest_full_release_is_marked_latest_and_only_in_the_update_list()
    {
        var update = VersionLists.ForUpdate(Feed(), V("1.2.0"), false);
        Assert.Equal(new[] { "1.4.0" }, Versions(update.Where(c => c.Latest)));
        Assert.DoesNotContain(VersionLists.ForDowngrade(Feed(), V("1.4.0"), false), c => c.Latest);
    }

    [Fact]
    public void The_newest_full_release_above_the_current_version_is_selected_first()
    {
        Assert.Equal("1.4.0", VersionLists.Preselect(Sides("1.2.0"))!.Release.Version.ToString());
        // Only betas shown: the newest newer one.
        Assert.Equal("1.4.0-beta002", VersionLists.Preselect(VersionLists.Apply(Sides("1.3.0"), VersionFilter.Beta))!.Release.Version.ToString());
        // Nothing newer: an older version is never selected for the user.
        Assert.Null(VersionLists.Preselect(Sides("1.4.0")));
        Assert.Null(VersionLists.Preselect(VersionSides.None));
    }

    [Fact]
    public void A_selection_is_kept_while_it_is_still_shown_newer_or_older()
    {
        var sides = Sides("1.3.0");
        Assert.Equal("1.1.0", VersionLists.Preselect(sides, V("1.1.0"))!.Release.Version.ToString());
        Assert.True(VersionLists.Preselect(sides, V("1.1.0"))!.Older);
        Assert.Equal("1.4.0-beta001", VersionLists.Preselect(sides, V("1.4.0-beta001"))!.Release.Version.ToString());
        // Filtered away: back to the newest newer line that is shown.
        var betas = VersionLists.Apply(sides, VersionFilter.Beta);
        Assert.Equal("1.4.0-beta002", VersionLists.Preselect(betas, V("1.1.0"))!.Release.Version.ToString());
    }

    [Fact]
    public void A_release_without_the_file_for_this_copy_is_listed_but_cannot_be_chosen()
    {
        var feed = UpdateFeed.Parse("[" + string.Join(",",
            Release("1.2.0"), Release("1.1.0", setup: false), Release("1.0.1", portable: false), Release("1.0.0", sums: false)) + "]");
        var installed = VersionLists.ForDowngrade(feed, V("1.3.0"), installedCopy: true);
        Assert.Equal(new[] { true, false, true, false }, installed.Select(c => c.CanInstall).ToArray());
        Assert.Contains("set-up program", installed[1].Blocked);
        Assert.Contains("SHA-256", installed[3].Blocked);
        var portable = VersionLists.ForDowngrade(feed, V("1.3.0"), installedCopy: false);
        Assert.Equal(new[] { true, true, false, false }, portable.Select(c => c.CanInstall).ToArray());
        Assert.Contains("portable file", portable[2].Blocked);
        // A line that cannot be installed is never selected, also when it was asked for.
        var sides = new VersionSides(Array.Empty<VersionChoice>(), portable, null);
        Assert.Null(VersionLists.Preselect(sides, V("1.0.1")));
        Assert.Equal("1.1.0", VersionLists.Preselect(sides, V("1.1.0"))!.Release.Version.ToString());
        var newer = VersionLists.ForUpdate(feed, V("0.9.0"), installedCopy: true);
        Assert.Equal("1.2.0", VersionLists.Preselect(new VersionSides(newer.Where(c => c.Release.Version != V("1.2.0")).ToList(), portable, null), V("1.2.0"))!.Release.Version.ToString());
        Assert.Equal("1.0.1", VersionLists.Preselect(new VersionSides(newer.Skip(1).ToList(), Array.Empty<VersionChoice>(), null))!.Release.Version.ToString());
    }

    [Fact]
    public void Downgrade_lines_from_before_the_pause_say_so_and_can_still_be_chosen()
    {
        var feed = UpdateFeed.Parse("[" + string.Join(",", Release("1.5.1"), Release("1.5.0"), Release("1.5.0-beta002"), Release("1.4.0")) + "]");
        var list = VersionLists.ForDowngrade(feed, V("1.6.0"), false);
        Assert.Equal(new string?[] { null, null, VersionLists.NoPauseWarning, VersionLists.NoPauseWarning }, list.Select(c => c.Warning).ToArray());
        Assert.All(list, c => Assert.True(c.CanInstall));
        Assert.True(VersionLists.KeepsPause(V("1.5.0")));
        Assert.False(VersionLists.KeepsPause(V("1.5.0-beta009")));
        Assert.DoesNotContain(VersionLists.ForUpdate(feed, V("1.0.0"), false), c => c.Warning is not null);
    }

    [Fact]
    public void A_version_that_arrives_twice_is_listed_once()
    {
        var twice = Feed().Concat(UpdateFeed.Parse(Release("1.4.0"))).ToList();
        Assert.Equal(new[] { "1.4.0", "1.4.0-beta002", "1.4.0-beta001" }, Versions(VersionLists.ForUpdate(twice, V("1.3.0"), false)));
    }

    [Fact]
    public void Every_line_has_two_tags_and_the_current_line_only_shows_its_notes()
    {
        // Krishna, 12 Dec 2026 (UD2 revision 4, option B): one list, tags New / Current / Old and Release / Beta.
        Assert.Equal(new[] { "New", "Current", "Old" }, new[] { VersionLists.NewTag, VersionLists.CurrentTag, VersionLists.OldTag });
        var sides = Sides("1.3.0");
        Assert.All(sides.Newer, c => Assert.Equal("New", VersionLists.Tag(c)));
        Assert.All(sides.Older, c => Assert.Equal("Old", VersionLists.Tag(c)));
        Assert.Equal("Release", VersionLists.ChannelTag(false));
        Assert.Equal("Beta", VersionLists.ChannelTag(true));

        // The current version's line can be selected (for "What's changed"), but the main button does nothing there.
        Assert.Equal("Current version", VersionLists.Action(null, currentSelected: true));
        Assert.StartsWith("This is the version you have now.", VersionLists.Status(sides, null, currentSelected: true));

        // A line this copy cannot install can be selected for its notes too; the main button says why it is off.
        var feed = UpdateFeed.Parse("[" + Release("1.6.0") + "," + Release("1.5.0", portable: false) + "]");
        var blocked = VersionLists.Sides(feed, V("1.7.0"), false).Older[1];
        Assert.False(blocked.CanInstall);
        Assert.Equal("Not available", VersionLists.Action(blocked));
        Assert.Equal("This release has no portable file, so the portable app cannot use it.", VersionLists.Status(sides, blocked));
        // It is still never selected for the user.
        Assert.Null(VersionLists.Preselect(VersionLists.Sides(feed, V("1.7.0"), false)));
    }

    [Fact]
    public void Texts_of_the_window()
    {
        var sides = Sides("1.3.0");
        var update = VersionLists.Preselect(sides);
        Assert.Equal("Update to v1.4.0", VersionLists.Action(update));
        Assert.Equal("Choose a version", VersionLists.Action(null));
        Assert.Equal("Downgrade to v1.2.0", VersionLists.Action(sides.Older.First(c => c.Release.Version == V("1.2.0"))));
        Assert.Equal("Newest first. The tag on each line says new, current or old.", VersionLists.Lead);
        Assert.Equal("What's changed", VersionLists.ChangesLink);

        // The line under the lists says what the selected version does.
        Assert.StartsWith("A release installs without a question.", VersionLists.Status(sides, update));
        Assert.StartsWith("A beta asks one question", VersionLists.Status(sides, sides.Newer[1]));
        Assert.StartsWith("A downgrade always asks first.", VersionLists.Status(sides, sides.Older[0]));
        Assert.Equal("3 newer and 10 older listed. Choose a version.", VersionLists.Status(sides, null));
        Assert.Equal("", VersionLists.Status(VersionSides.None, null));
        Assert.Contains("up to date", VersionLists.NewerEmpty(VersionFilter.All));
        Assert.Equal("There is no newer beta version.", VersionLists.NewerEmpty(VersionFilter.Beta));
        Assert.Equal("There is no older release to go back to.", VersionLists.OlderEmpty(VersionFilter.Release));

        var feed = UpdateFeed.Parse("[" + Release("1.6.0") + "," + Release("1.5.0", portable: false) + "," + Release("1.2.0") + "]");
        var down = VersionLists.Sides(feed, V("1.7.0"), false);
        Assert.Equal("0 newer and 3 older listed, 1 not available for this copy. Choose a version.", VersionLists.Status(down, null));
        // Before 1.5.0 the pause does not exist, and the line says so.
        Assert.Contains("updates pause until you resume them", VersionLists.Status(down, down.Older[0]));
        Assert.Contains("v1.2.0 cannot pause updates", VersionLists.Status(down, down.Older[2]));
    }

    [Fact]
    public void Every_version_has_a_page_with_its_notes_on_github()
    {
        // GitHub's own address wins; without one the page is built from the tag.
        var listed = UpdateFeed.Parse("""{"tag_name":"v1.7.0","html_url":"https://github.com/krishnabhunia/Password-Generator/releases/tag/v1.7.0","assets":[]}""").Single();
        Assert.Equal("https://github.com/krishnabhunia/Password-Generator/releases/tag/v1.7.0", VersionLists.ReleasePage(listed));
        var built = Feed().First(r => r.Version == V("1.4.0-beta002"));
        Assert.Null(built.Page);
        Assert.Equal(UpdateFeed.ReleasesPage + "/tag/v1.4.0-beta002", VersionLists.ReleasePage(built));
        // An address that is not on github.com is never used.
        var odd = UpdateFeed.Parse("""{"tag_name":"v1.7.0","html_url":"https://example.com/x","assets":[]}""").Single();
        Assert.Null(odd.Page);
        Assert.StartsWith("https://github.com/", VersionLists.ReleasePage(odd));
    }

    [Fact]
    public void The_date_is_read_and_shown_in_the_local_day()
    {
        var late = UpdateFeed.Parse(Release("1.3.0-beta002", published: "2026-11-24T19:15:25Z")).Single();
        Assert.Equal(new DateTimeOffset(2026, 11, 24, 19, 15, 25, TimeSpan.Zero), late.Published);
        var india = TimeZoneInfo.CreateCustomTimeZone("IST", TimeSpan.FromMinutes(330), "IST", "IST");
        Assert.Equal("25 Nov 2026", VersionLists.DateText(late, india));
        Assert.Equal("24 Nov 2026", VersionLists.DateText(late, TimeZoneInfo.Utc));
        Assert.Equal("", VersionLists.DateText(UpdateFeed.Parse("""{"tag_name":"v1.0.0","assets":[]}""").Single()));
    }

    [Fact]
    public void A_page_tells_how_many_entries_github_sent()
    {
        // Drafts and unknown tags are skipped, but they still count towards a full page.
        UpdateFeed.Parse("""[{"tag_name":"v1.0.0","assets":[]},{"tag_name":"nightly","assets":[]},{"tag_name":"v2.0.0","draft":true,"assets":[]}]""", out var entries);
        Assert.Equal(3, entries);
        Assert.EndsWith("per_page=100&page=3", UpdateFeed.ReleasesApiPage(3));
        Assert.EndsWith("&page=1", UpdateFeed.ReleasesApiPage(0));
    }
}

public class UpdatePauseTests
{
    private static AppVersion V(string s) { AppVersion.TryParse(s, out var v); return v; }

    [Fact]
    public void A_downgrade_pauses_updates_and_switches_automatic_install_off()
    {
        var s = UpdatePause.ForDowngrade(new AppSettings { AutoUpdate = true, IncludeBeta = true }, V("1.5.0"));
        Assert.True(s.UpdatesPaused);
        Assert.False(s.AutoUpdate);
        Assert.True(s.AutoUpdateBeforePause);
        Assert.Equal("1.5.0", s.DowngradedFrom);
        Assert.True(s.IncludeBeta);
    }

    [Fact]
    public void Resume_puts_automatic_install_back_as_it_was()
    {
        var on = UpdatePause.Resume(UpdatePause.ForDowngrade(new AppSettings { AutoUpdate = true }, V("1.5.0")));
        Assert.Equal(new AppSettings { AutoUpdate = true }, on);
        var off = UpdatePause.Resume(UpdatePause.ForDowngrade(new AppSettings(), V("1.5.0")));
        Assert.Equal(new AppSettings(), off);
    }

    [Fact]
    public void A_second_downgrade_keeps_the_first_answer_about_automatic_install()
    {
        var first = UpdatePause.ForDowngrade(new AppSettings { AutoUpdate = true }, V("1.6.0"));
        var second = UpdatePause.ForDowngrade(first, V("1.5.0"));
        Assert.True(second.AutoUpdateBeforePause);
        Assert.Equal("1.5.0", second.DowngradedFrom);
        Assert.True(UpdatePause.Resume(second).AutoUpdate);
    }

    [Fact]
    public void The_note_is_shown_once_and_the_pause_stays()
    {
        var seen = UpdatePause.Seen(UpdatePause.ForDowngrade(new AppSettings(), V("1.5.0")));
        Assert.Null(seen.DowngradedFrom);
        Assert.True(seen.UpdatesPaused);
    }

    [Fact]
    public void A_downgrade_that_never_got_installed_is_noticed()
    {
        var s = UpdatePause.ForDowngrade(new AppSettings(), V("1.5.0"));
        Assert.True(UpdatePause.Happened(s, V("1.4.0")));
        Assert.True(UpdatePause.Happened(s, V("1.5.0-beta003")));
        Assert.False(UpdatePause.Happened(s, V("1.5.0")));
        Assert.False(UpdatePause.Happened(new AppSettings(), V("1.0.0")));
    }

    [Fact]
    public void The_pause_survives_saving_and_loading()
    {
        var path = Path.Combine(Path.GetTempPath(), "dcven-tests-" + Guid.NewGuid().ToString("N"), "settings.json");
        var paused = UpdatePause.ForDowngrade(new AppSettings { AutoUpdate = true }, V("1.5.0"));
        Assert.True(SettingsStore.Save(path, paused));
        Assert.Equal(paused, SettingsStore.Load(path));
        Directory.Delete(Path.GetDirectoryName(path)!, true);
    }
}

public class SettingsBackupTests
{
    private static AppVersion V(string s) { AppVersion.TryParse(s, out var v); return v; }

    [Fact]
    public void The_settings_file_is_copied_and_only_the_newest_copies_are_kept()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dcven-tests-" + Guid.NewGuid().ToString("N"));
        var settings = Path.Combine(dir, "settings.json");
        var backups = Path.Combine(dir, "backups");
        Assert.Null(SettingsBackup.Save(settings, backups, V("1.5.0"), DateTime.UtcNow));
        Assert.False(Directory.Exists(backups));

        SettingsStore.Save(settings, new AppSettings { Theme = "Dark" });
        var start = new DateTime(2026, 12, 2, 10, 0, 0, DateTimeKind.Utc);
        string? last = null;
        for (var i = 0; i < SettingsBackup.Keep + 3; i++) last = SettingsBackup.Save(settings, backups, V("1.5.0"), start.AddMinutes(i));
        Assert.Equal("settings-before-downgrade-20261202-100700-v1.5.0.json", Path.GetFileName(last));
        Assert.Equal(File.ReadAllText(settings), File.ReadAllText(last!));
        var kept = Directory.GetFiles(backups).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        Assert.Equal(SettingsBackup.Keep, kept.Length);
        Assert.Equal("settings-before-downgrade-20261202-100300-v1.5.0.json", kept[0]);
        Directory.Delete(dir, true);
    }

    [Fact]
    public void A_new_copy_from_a_lower_version_is_never_the_one_removed()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dcven-tests-" + Guid.NewGuid().ToString("N"));
        var settings = Path.Combine(dir, "settings.json");
        var backups = Path.Combine(dir, "backups");
        SettingsStore.Save(settings, new AppSettings());
        var start = new DateTime(2026, 12, 2, 10, 0, 0, DateTimeKind.Utc);
        for (var i = 0; i < SettingsBackup.Keep; i++) SettingsBackup.Save(settings, backups, V("1.6.0"), start.AddMinutes(i));
        var newest = SettingsBackup.Save(settings, backups, V("1.5.0"), start.AddHours(1));
        Assert.True(File.Exists(newest));
        var kept = Directory.GetFiles(backups).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        Assert.Equal(SettingsBackup.Keep, kept.Length);
        Assert.Equal("settings-before-downgrade-20261202-100100-v1.6.0.json", kept[0]);
        Assert.Equal(Path.GetFileName(newest), kept[^1]);
        Directory.Delete(dir, true);
    }
}
