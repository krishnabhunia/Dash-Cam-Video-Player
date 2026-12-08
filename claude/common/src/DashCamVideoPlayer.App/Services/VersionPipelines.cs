using DashCamVideoPlayer.Core;

namespace DashCamVideoPlayer.App.Services;

/// <summary>
/// The Update pipeline: download the chosen newer version, check its SHA-256, put it in place, start it.
/// Updating and downgrading are deliberately two pipelines (Krishna, 2 Dec 2026): this one never backs up
/// and never pauses anything.
/// </summary>
public sealed class UpdatePipeline(UpdateService updates)
{
    public static readonly IReadOnlyList<InstallStep> Steps =
        new[] { InstallStep.Download, InstallStep.Verify, InstallStep.Install, InstallStep.Restart };

    public async Task RunAsync(ReleaseInfo release, IProgress<InstallStep> progress, CancellationToken ct = default)
    {
        if (release.Version.CompareTo(BuildInfo.Version) <= 0)
            throw new InvalidOperationException($"Version {release.Version} is not newer than the installed one. Use the Downgrade window for older versions.");
        var file = await updates.FetchChosenAsync(release, progress, ct);
        ct.ThrowIfCancellationRequested();
        progress.Report(InstallStep.Install);
        AppState.Save();
        UpdateService.ApplyFile(file, relaunch: true);
        progress.Report(InstallStep.Restart);
    }
}

/// <summary>
/// The Downgrade pipeline: save a copy of the settings, download the chosen older version, check its SHA-256,
/// pause updates (otherwise the app would update straight back), put the older version in place, start it.
/// </summary>
public sealed class DowngradePipeline(UpdateService updates)
{
    public static readonly IReadOnlyList<InstallStep> Steps =
        new[] { InstallStep.Backup, InstallStep.Download, InstallStep.Verify, InstallStep.Install, InstallStep.Restart };

    /// <summary>The settings copy made by the last run, or null when there was no settings file.</summary>
    public string? BackupFile { get; private set; }

    public async Task RunAsync(ReleaseInfo release, IProgress<InstallStep> progress, CancellationToken ct = default)
    {
        if (release.Version.CompareTo(BuildInfo.Version) >= 0)
            throw new InvalidOperationException($"Version {release.Version} is not older than the installed one. Use the Update window for newer versions.");

        progress.Report(InstallStep.Backup);
        AppState.Save();
        BackupFile = SettingsBackup.Save(AppState.SettingsPath, AppState.BackupsDir, BuildInfo.Version, DateTime.UtcNow);

        var file = await updates.FetchChosenAsync(release, progress, ct);
        ct.ThrowIfCancellationRequested();

        progress.Report(InstallStep.Install);
        var before = AppState.Settings;
        AppState.Settings = UpdatePause.ForDowngrade(before, BuildInfo.Version);
        AppState.Save();
        try
        {
            // A downloaded update must not go in as the app closes.
            updates.DropUnless(null);
            UpdateService.ApplyFile(file, relaunch: true);
        }
        catch
        {
            // Nothing was replaced, so nothing is paused either.
            AppState.Settings = before;
            AppState.Save();
            throw;
        }
        progress.Report(InstallStep.Restart);
    }
}
