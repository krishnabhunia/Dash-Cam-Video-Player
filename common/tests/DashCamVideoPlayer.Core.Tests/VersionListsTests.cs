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

    [Fact]
    public void The_filters_have_exactly_the_approved_names_and_order()
    {
        Assert.Equal(new[] { "All", "New Release", "Beta Updates" }, VersionLists.UpdateFilters.Select(VersionLists.Label).ToArray());
        Assert.Equal(new[] { "All Older Version", "Old Beta Version", "Old Release Version" },
            VersionLists.DowngradeFilters.Select(VersionLists.Label).ToArray());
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
    public void Update_filters_split_releases_and_betas()
    {
        var list = VersionLists.ForUpdate(Feed(), V("1.2.0"), false);
        Assert.Equal(6, VersionLists.Apply(list, UpdateFilter.All).Count);
        Assert.Equal(new[] { "1.4.0", "1.3.0" }, Versions(VersionLists.Apply(list, UpdateFilter.NewRelease)));
        Assert.Equal(new[] { "1.4.0-beta002", "1.4.0-beta001", "1.3.0-beta002", "1.3.0-beta001" },
            Versions(VersionLists.Apply(list, UpdateFilter.BetaUpdates)));
    }

    [Fact]
    public void Downgrade_filters_split_releases_and_betas()
    {
        var list = VersionLists.ForDowngrade(Feed(), V("1.2.0"), false);
        Assert.Equal(7, VersionLists.Apply(list, DowngradeFilter.AllOlderVersion).Count);
        Assert.Equal(new[] { "1.1.0", "1.0.0" }, Versions(VersionLists.Apply(list, DowngradeFilter.OldReleaseVersion)));
        Assert.Equal(new[] { "1.2.0-beta001", "1.1.0-beta003", "1.1.0-beta002", "1.0.0-beta002", "1.0.0-beta001" },
            Versions(VersionLists.Apply(list, DowngradeFilter.OldBetaVersion)));
    }

    [Fact]
    public void Only_the_newest_full_release_is_marked_latest_and_only_in_the_update_list()
    {
        var update = VersionLists.ForUpdate(Feed(), V("1.2.0"), false);
        Assert.Equal(new[] { "1.4.0" }, Versions(update.Where(c => c.Latest)));
        Assert.DoesNotContain(VersionLists.ForDowngrade(Feed(), V("1.4.0"), false), c => c.Latest);
    }

    [Fact]
    public void The_newest_full_release_is_selected_first()
    {
        var update = VersionLists.ForUpdate(Feed(), V("1.2.0"), false);
        Assert.Equal("1.4.0", VersionLists.Preselect(update)!.Release.Version.ToString());
        var down = VersionLists.ForDowngrade(Feed(), V("1.3.0"), false);
        Assert.Equal("1.2.0", VersionLists.Preselect(down)!.Release.Version.ToString());
        // Only betas shown: the newest of them.
        Assert.Equal("1.3.0-beta002", VersionLists.Preselect(VersionLists.Apply(down, DowngradeFilter.OldBetaVersion))!.Release.Version.ToString());
        Assert.Null(VersionLists.Preselect(Array.Empty<VersionChoice>()));
    }

    [Fact]
    public void A_selection_is_kept_while_it_is_still_shown()
    {
        var down = VersionLists.ForDowngrade(Feed(), V("1.3.0"), false);
        Assert.Equal("1.1.0", VersionLists.Preselect(down, V("1.1.0"))!.Release.Version.ToString());
        var betas = VersionLists.Apply(down, DowngradeFilter.OldBetaVersion);
        Assert.Equal("1.3.0-beta002", VersionLists.Preselect(betas, V("1.1.0"))!.Release.Version.ToString());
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
        // A line that cannot be installed is never selected.
        Assert.Equal("1.2.0", VersionLists.Preselect(portable, V("1.0.1"))!.Release.Version.ToString());
        Assert.Null(VersionLists.Preselect(portable.Where(c => !c.CanInstall).ToList()));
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
    public void Texts_of_the_two_windows()
    {
        var update = VersionLists.ForUpdate(Feed(), V("1.3.0"), false);
        Assert.Equal("Update to v1.4.0", VersionLists.UpdateAction(VersionLists.Preselect(update)));
        Assert.Equal("Choose a version", VersionLists.UpdateAction(null));
        Assert.StartsWith("3 newer versions listed.", VersionLists.UpdateStatus(update));
        Assert.StartsWith("1 newer version listed.", VersionLists.UpdateStatus(update.Take(1).ToList()));
        Assert.Equal("", VersionLists.UpdateStatus(Array.Empty<VersionChoice>()));
        Assert.Equal("", VersionLists.DowngradeStatus(Array.Empty<VersionChoice>()));
        Assert.Contains("up to date", VersionLists.UpdateEmpty(UpdateFilter.All));
        Assert.Equal("There is no newer beta version.", VersionLists.UpdateEmpty(UpdateFilter.BetaUpdates));

        var feed = UpdateFeed.Parse("[" + Release("1.2.0") + "," + Release("1.1.0", portable: false) + "]");
        var down = VersionLists.ForDowngrade(feed, V("1.3.0"), false);
        Assert.Equal("Downgrade to v1.2.0", VersionLists.DowngradeAction(VersionLists.Preselect(down)));
        Assert.Equal("2 older versions listed, 1 not available for this copy. Your settings are backed up first.", VersionLists.DowngradeStatus(down));
        Assert.Equal("There is no older release to go back to.", VersionLists.DowngradeEmpty(DowngradeFilter.OldReleaseVersion));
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
