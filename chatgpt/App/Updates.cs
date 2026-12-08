using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Qubo;

public sealed record AvailableUpdate(string Version, Uri Package, string Sha256);

public static class Updates
{
    private const string Repository = "krishnabhunia/dash_cam_video_player";
    private const string TagPrefix = "qubo-v";
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromMinutes(5) };
    private static readonly Regex SemVer = new(@"^(\d+)\.(\d+)\.(\d+)(?:-beta\.(\d+))?$", RegexOptions.CultureInvariant);
    public static string InstalledVersion =>
        (typeof(Updates).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "1.0.0").Split('+')[0];

    // Stable sorts after all betas for the same x.y.z, regardless of publication order.
    private static (Version Core, long Beta)? Parse(string version)
    {
        var match = SemVer.Match(version);
        if (!match.Success || !Version.TryParse(string.Join(".", match.Groups[1].Value, match.Groups[2].Value, match.Groups[3].Value), out var core))
            return null;
        if (!match.Groups[4].Success) return (core, long.MaxValue);
        return long.TryParse(match.Groups[4].Value, out long beta) && beta < long.MaxValue ? (core, beta) : null;
    }

    public static async Task<AvailableUpdate?> CheckAsync(bool includeBeta, CancellationToken ct = default)
    {
        PruneOldPackages();
        var newest = Parse(InstalledVersion) ?? throw new InvalidDataException("The installed version is invalid.");
        AvailableUpdate? result = null;
        for (var page = 1; ; page++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{Repository}/releases?per_page=100&page={page}");
            request.Headers.UserAgent.ParseAdd("Qubo-Player/" + InstalledVersion);
            using var response = await Client.SendAsync(request, ct).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false), cancellationToken: ct).ConfigureAwait(false);
            foreach (var release in json.RootElement.EnumerateArray())
            {
                var tag = release.GetProperty("tag_name").GetString() ?? "";
                if (!tag.StartsWith(TagPrefix, StringComparison.Ordinal) || release.GetProperty("draft").GetBoolean()) continue;
                var version = tag[TagPrefix.Length..];
                var parsed = Parse(version);
                if (parsed is null || parsed.Value.CompareTo(newest) <= 0) continue;
                if (!includeBeta && (parsed.Value.Beta != long.MaxValue || release.GetProperty("prerelease").GetBoolean())) continue;
                var url = PackageUri(version);
                foreach (var asset in release.GetProperty("assets").EnumerateArray())
                {
                    if (asset.GetProperty("browser_download_url").GetString() != url.AbsoluteUri ||
                        !asset.TryGetProperty("digest", out var digest)) continue;
                    var value = digest.GetString() ?? "";
                    if (!Regex.IsMatch(value, "^sha256:[a-fA-F0-9]{64}$", RegexOptions.CultureInvariant)) continue;
                    result = new(version, url, value[7..]);
                    newest = parsed.Value;
                    break;
                }
            }
            if (json.RootElement.GetArrayLength() < 100) return result;
        }
    }

    private static Uri PackageUri(string version) =>
        new($"https://github.com/{Repository}/releases/download/{TagPrefix}{version}/Qubo_Player_{version}.zip");

    public static async Task InstallAsync(AvailableUpdate update, CancellationToken ct = default)
    {
        if (Parse(update.Version) is not { } candidate || Parse(InstalledVersion) is not { } current ||
            candidate.CompareTo(current) <= 0 || update.Package != PackageUri(update.Version))
            throw new InvalidDataException("The update does not match this application.");
        // Only versioned app bundles published to this repository are eligible for launch.
        var cache = Directory.CreateDirectory(CachePath);
        var temp = cache.CreateSubdirectory(Guid.NewGuid().ToString("N"));
        bool launched = false;
        try
        {
            var zipPath = Path.Combine(temp.FullName, "update.zip");
            using (var response = await Client.GetAsync(update.Package, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                await using var file = File.Create(zipPath);
                await response.Content.CopyToAsync(file, ct).ConfigureAwait(false);
            }
            await using (var file = File.OpenRead(zipPath))
            {
                var digest = Convert.ToHexString(await SHA256.HashDataAsync(file, ct).ConfigureAwait(false));
                if (!string.Equals(digest, update.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("The downloaded update failed verification.");
            }
            using var archive = ZipFile.OpenRead(zipPath);
            var filename = $"Qubo_Player_{update.Version}.exe";
            if (File.Exists(Path.Combine(AppContext.BaseDirectory, "installed.flag")))
            {
                var exe = Path.Combine(temp.FullName, "windows-x64", filename);
                ExtractPortable(archive, temp.CreateSubdirectory("portable").FullName, filename, ct);
                var setup = archive.GetEntry("windows-x64/" + filename) ?? throw new InvalidDataException("Installer is missing.");
                Directory.CreateDirectory(Path.GetDirectoryName(exe)!);
                setup.ExtractToFile(exe);
                archive.Dispose();
                File.Delete(zipPath);
                Start(exe, "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/RESTARTAPPLICATIONS", "/QuboRestart=1");
                launched = true; // Preserve the payload until the installer has finished.
            }
            else
            {
                // Preserve portability. Extract next to the old portable application, which remains usable.
                var baseFolder = Directory.GetParent(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory))?.FullName
                    ?? throw new IOException("Choose a writable parent directory for the portable update.");
                var target = Path.Combine(baseFolder, "Qubo_Player_" + update.Version);
                if (Directory.Exists(target) || File.Exists(target))
                    target += "-" + Guid.NewGuid().ToString("N")[..8];
                var staging = Directory.CreateDirectory(Path.Combine(baseFolder, ".qubo-" + Guid.NewGuid().ToString("N")));
                try
                {
                    ExtractPortable(archive, staging.FullName, filename, ct);
                    Directory.Move(staging.FullName, target);
                    Start(Path.Combine(target, filename));
                }
                finally { if (staging.Exists && Directory.Exists(staging.FullName)) staging.Delete(true); }
            }
        }
        finally { if (!launched) temp.Delete(true); }
    }

    private static string CachePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "QuboPlayer", "UpdatePackages");

    private static void PruneOldPackages()
    {
        try
        {
            if (!Directory.Exists(CachePath)) return;
            foreach (var old in new DirectoryInfo(CachePath).EnumerateDirectories())
            {
                if (Guid.TryParseExact(old.Name, "N", out _) && !old.Attributes.HasFlag(FileAttributes.ReparsePoint) &&
                    old.CreationTimeUtc < DateTime.UtcNow.AddDays(-1))
                    old.Delete(true);
            }
        }
        catch (IOException) { /* an installer may be using its files */ }
        catch (UnauthorizedAccessException) { /* an unavailable cache should not prevent checking the feed */ }
    }

    private static void ExtractPortable(ZipArchive archive, string folder, string filename, CancellationToken ct)
    {
        foreach (var entry in archive.Entries.Where(e => e.FullName.StartsWith("portable/", StringComparison.Ordinal)))
        {
            ct.ThrowIfCancellationRequested();
            var suffix = entry.FullName["portable/".Length..];
            if (suffix.Length == 0) continue;
            var dest = Path.GetFullPath(Path.Combine(folder, suffix));
            if (!dest.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Invalid path in the update.");
            if (entry.Name.Length == 0) Directory.CreateDirectory(dest);
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                entry.ExtractToFile(dest);
            }
        }
        if (!File.Exists(Path.Combine(folder, filename))) throw new InvalidDataException("Portable player is missing.");
    }
    private static void Start(string exe, params string[] args)
    {
        var start = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe)! };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new IOException("The update could not start.");
    }
}
