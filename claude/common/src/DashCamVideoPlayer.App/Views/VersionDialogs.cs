using Avalonia.Controls;
using DashCamVideoPlayer.Core;

namespace DashCamVideoPlayer.App.Views;

/// <summary>The questions and messages of the Update and the Downgrade window.</summary>
public static class VersionDialogs
{
    public static ConfirmWindow BetaQuestion(AppVersion target) => new(
        "Dash Cam Video Player · Update",
        $"Install test version v{target}?",
        new[]
        {
            "Beta versions are test builds from an open pull request and can hold unfinished work.",
            "A release version installs without this question.",
        },
        "Install beta", isDowngrade: false);

    public static ConfirmWindow DowngradeQuestion(AppVersion from, AppVersion target) => new(
        "Dash Cam Video Player · Downgrade",
        $"Downgrade Dash Cam Video Player from v{from} to v{target}?",
        new[]
        {
            "A backup of your settings is saved first.",
            "Settings made only in newer versions may not carry back.",
            VersionLists.KeepsPause(target)
                ? "Automatic updates pause, so Dash Cam Video Player does not update straight back."
                : $"v{target} was made before updates could be paused. Automatic install is switched off, but it shows the Update button again; ignore it until you want to go forward.",
        },
        "Downgrade to v" + target, isDowngrade: true);

    /// <summary>Shown once by the older version after it has started.</summary>
    public static ConfirmWindow AfterDowngrade(string runningVersion, string from) => new(
        "Dash Cam Video Player · Downgrade",
        $"Dash Cam Video Player {runningVersion} is running",
        new[]
        {
            $"You went back from v{from}. Updates are paused, and the main window shows \"Updates paused\" next to the version.",
            "The Update window in Settings still lists every newer version.",
        },
        "Resume updates", isDowngrade: false, cancelText: "Close");

    public static Task<bool> ConfirmBetaAsync(Window owner, AppVersion target) => BetaQuestion(target).ShowDialog<bool>(owner);

    public static Task<bool> ConfirmDowngradeAsync(Window owner, AppVersion from, AppVersion target) =>
        DowngradeQuestion(from, target).ShowDialog<bool>(owner);

    public static void ShowNotes(Window owner, VersionChoice choice)
    {
        var notes = choice.Release.Notes.Replace("\r", "").Replace("**", "").Replace("`", "").Trim();
        new MessageWindow("What's new in v" + choice.Release.Version, notes.Length == 0 ? "This release has no notes." : notes).ShowDialog(owner);
    }

    public static Task ShowFailureAsync(Window owner, string title, string what, Exception e) =>
        new MessageWindow(title, what + "\n\n" + e.Message + "\n\nYou can download it from the Releases page instead:\n" + UpdateFeed.ReleasesPage)
            .ShowDialog(owner);
}
