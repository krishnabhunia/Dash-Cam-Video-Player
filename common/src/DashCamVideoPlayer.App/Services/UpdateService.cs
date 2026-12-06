using System.Diagnostics;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using DashCamVideoPlayer.Core;

namespace DashCamVideoPlayer.App.Services;

public sealed record UpdateCheck(ReleaseInfo? Update, string? Error);

/// <summary>The whole release history, for the Update and the Downgrade window.</summary>
public sealed record ReleaseList(IReadOnlyList<ReleaseInfo> Releases, string? Error);

/// <summary>Where an update or a downgrade is, for the steps shown while it runs.</summary>
public enum InstallStep { Backup, Download, Verify, Install, Restart }

/// <summary>
/// Finds new versions on GitHub Releases, downloads them with a SHA-256 check and swaps them in.
/// Portable: the running file is replaced in place. Installed: the set-up program runs silently.
/// </summary>
public sealed class UpdateService
{
    private static readonly HttpClient Http = CreateClient();
    private string? _readyFile;
    private ReleaseInfo? _readyRelease;
    private Task? _download;
    private string? _downloadTag;

    public ReleaseInfo? Found { get; private set; }
    public bool Ready => _readyFile is not null && File.Exists(_readyFile);

    private static HttpClient CreateClient()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("DashCamVideoPlayer", BuildInfo.Version.ToString()));
        http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return http;
    }

    public async Task<UpdateCheck> CheckAsync(bool includeBeta, CancellationToken ct = default)
    {
        if (BuildInfo.IsLocalBuild) return new UpdateCheck(null, "This is a local build, so it does not check for updates.");
        if (!OperatingSystem.IsWindows()) return new UpdateCheck(null, "Updates inside the app are for Windows only.");
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(20));
            var releases = new List<ReleaseInfo>(UpdateFeed.Parse(await Http.GetStringAsync(UpdateFeed.ReleasesApi, cts.Token)));
            // Asked for separately, so a run of beta releases can never push the full release off the list.
            using (var latest = await Http.GetAsync(UpdateFeed.LatestApi, cts.Token))
                if (latest.IsSuccessStatusCode) // 404 simply means no full release exists yet
                    releases.AddRange(UpdateFeed.Parse(await latest.Content.ReadAsStringAsync(cts.Token)));
            Found = UpdateFeed.Pick(releases, BuildInfo.Version, includeBeta);
            DropUnless(Found);
            return new UpdateCheck(Found, null);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            AppState.Log("Update check failed: " + e.Message);
            return new UpdateCheck(null, "Could not reach GitHub. Check the internet connection and try again.");
        }
    }

    /// <summary>
    /// Every published release, newest first, read page by page. Nothing is chosen or downloaded here:
    /// the Update window keeps the newer ones, the Downgrade window the older ones.
    /// </summary>
    public async Task<ReleaseList> ListAsync(CancellationToken ct = default)
    {
        if (BuildInfo.IsLocalBuild) return new ReleaseList(Array.Empty<ReleaseInfo>(), "This is a local build, so it does not look for other versions.");
        if (!OperatingSystem.IsWindows()) return new ReleaseList(Array.Empty<ReleaseInfo>(), "Changing the version inside the app is for Windows only.");
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(40));
            var releases = new List<ReleaseInfo>();
            for (var page = 1; page <= MaxPages; page++)
            {
                releases.AddRange(UpdateFeed.Parse(await Http.GetStringAsync(UpdateFeed.ReleasesApiPage(page), cts.Token), out var entries));
                if (entries < UpdateFeed.PageSize) return new ReleaseList(releases, null);
            }
            return new ReleaseList(releases, null);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            AppState.Log("Reading the release list failed: " + e.Message);
            return new ReleaseList(Array.Empty<ReleaseInfo>(), "Could not reach GitHub. Check the internet connection and try again.");
        }
    }

    // 20 pages are 2,000 releases; the list stops there rather than read for ever.
    private const int MaxPages = 20;

    /// <summary>The downloaded release waiting to be installed, if any.</summary>
    public ReleaseInfo? Staged => Ready ? _readyRelease : null;

    /// <summary>
    /// Downloads the right file for this copy of the app and checks its SHA-256.
    /// A second request for the same release joins the download already running.
    /// </summary>
    public Task DownloadAsync(ReleaseInfo release, CancellationToken ct = default)
    {
        if (Ready && _readyRelease?.Tag == release.Tag) return Task.CompletedTask;
        if (_download is { IsCompleted: false } && _downloadTag == release.Tag) return _download;
        _downloadTag = release.Tag;
        return _download = DownloadCoreAsync(release, ct);
    }

    /// <summary>Forgets a downloaded update unless it is the given release.</summary>
    public void DropUnless(ReleaseInfo? keep)
    {
        if (_readyRelease is null || _readyRelease.Tag == keep?.Tag) return;
        try { if (_readyFile is not null && File.Exists(_readyFile)) File.Delete(_readyFile); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* removed by CleanUp later */ }
        _readyFile = null;
        _readyRelease = null;
    }

    /// <summary>Call when "Also offer beta versions" changes: a beta found or downloaded earlier no longer counts.</summary>
    public void ApplyChannel(bool includeBeta)
    {
        if (Found is not null && !UpdateFeed.Allowed(Found, includeBeta)) Found = null;
        if (_readyRelease is not null && !UpdateFeed.Allowed(_readyRelease, includeBeta)) DropUnless(null);
    }

    private async Task DownloadCoreAsync(ReleaseInfo release, CancellationToken ct)
    {
        var target = await FetchAsync(release, null, ct);
        if (Found?.Tag != release.Tag) return; // replaced or ruled out while it was downloading
        _readyFile = target;
        _readyRelease = release;
    }

    /// <summary>
    /// The file of the version the user chose in the Update or the Downgrade window. A background download that is
    /// still running is waited for first, so two downloads never write at the same time; when it was the same
    /// release, its checked file is used instead of downloading again.
    /// </summary>
    public async Task<string> FetchChosenAsync(ReleaseInfo release, IProgress<InstallStep>? progress, CancellationToken ct = default)
    {
        if (_download is { IsCompleted: false } running)
        {
            progress?.Report(InstallStep.Download);
            try { await running.WaitAsync(ct); }
            catch (Exception e) when (e is not OperationCanceledException) { AppState.Log("Background download failed: " + e.Message); }
        }
        if (Ready && _readyRelease?.Tag == release.Tag)
        {
            var file = _readyFile!;
            // It goes in through the chosen pipeline now, not again when the app closes.
            _readyFile = null;
            _readyRelease = null;
            progress?.Report(InstallStep.Verify);
            return file;
        }
        return await FetchAsync(release, progress, ct);
    }

    /// <summary>
    /// Downloads the file of one chosen release for this copy of the app, checks it against the release's
    /// SHA-256 and returns where it is. Used by the Update and the Downgrade pipeline for the version the user picked.
    /// </summary>
    public async Task<string> FetchAsync(ReleaseInfo release, IProgress<InstallStep>? progress, CancellationToken ct = default)
    {
        var name = BuildInfo.IsInstalled ? UpdateFeed.SetupAssetName(release.Version) : UpdateFeed.PortableAssetName(release.Version);
        var asset = release.Asset(name) ?? throw new InvalidOperationException($"The release {release.Tag} has no file named {name}.");
        var sums = release.Asset(UpdateFeed.ChecksumsAssetName) ?? throw new InvalidOperationException($"The release {release.Tag} has no checksum list.");

        progress?.Report(InstallStep.Download);
        var expected = UpdateFeed.FindChecksum(await Http.GetStringAsync(sums.Url, ct), name)
                       ?? throw new InvalidOperationException($"The checksum list has no entry for {name}.");

        Directory.CreateDirectory(AppState.UpdatesDir);
        var target = Path.Combine(AppState.UpdatesDir, name);
        // A name of its own, so a second download can never write into this one's file.
        var temp = target + "." + Guid.NewGuid().ToString("N")[..8] + ".download";
        try
        {
            await using (var source = await Http.GetStreamAsync(asset.Url, ct))
            await using (var file = File.Create(temp))
                await source.CopyToAsync(file, ct);

            progress?.Report(InstallStep.Verify);
            string actual;
            await using (var file = File.OpenRead(temp))
                actual = Convert.ToHexString(await SHA256.HashDataAsync(file, ct)).ToLowerInvariant();
            if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The downloaded file did not match its checksum, so it was not installed.");
            File.Move(temp, target, overwrite: true);
        }
        finally
        {
            // Left behind by a failed check or a cancelled download.
            try { if (File.Exists(temp)) File.Delete(temp); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* removed by CleanUp later */ }
        }
        return target;
    }

    /// <summary>Puts the downloaded version in place. Call just before the app closes.</summary>
    public void Apply(bool relaunch)
    {
        if (!Ready) throw new InvalidOperationException("No update has been downloaded.");
        ApplyFile(_readyFile!, relaunch);
        _readyFile = null;
    }

    /// <summary>
    /// Puts a checked file from <see cref="FetchAsync"/> in place: a newer one or an older one, the steps are the same.
    /// Call just before the app closes.
    /// </summary>
    public static void ApplyFile(string file, bool relaunch)
    {
        if (BuildInfo.IsInstalled)
        {
            var args = "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART" + (relaunch ? " /relaunch=1" : "");
            Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = true });
        }
        else
        {
            var exe = BuildInfo.ExePath;
            var old = exe + ".old";
            // Windows lets a running program be renamed, which frees its name for the new file.
            File.Move(exe, old, overwrite: true);
            try
            {
                File.Move(file, exe);
            }
            catch (Exception)
            {
                File.Move(old, exe, overwrite: true);
                throw;
            }
            if (relaunch) Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true });
        }
    }

    /// <summary>Removes what a previous update left behind.</summary>
    public static void CleanUp()
    {
        try
        {
            var old = BuildInfo.ExePath + ".old";
            if (old.Length > 4 && File.Exists(old)) File.Delete(old);
            if (Directory.Exists(AppState.UpdatesDir))
                foreach (var f in Directory.GetFiles(AppState.UpdatesDir))
                    if (File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-2)) File.Delete(f);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Still in use; it will be removed at the next start.
        }
    }
}
