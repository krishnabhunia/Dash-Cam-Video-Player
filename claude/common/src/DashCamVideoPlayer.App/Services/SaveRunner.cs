using System.Diagnostics;
using System.Globalization;
using System.Text;
using DashCamVideoPlayer.Core;

namespace DashCamVideoPlayer.App.Services;

/// <summary>What the Save window hands to the main window.</summary>
public sealed record SaveRequest(DayTimeline Day, IReadOnlyList<SaveJob> Jobs, SaveQuality Quality, string Folder, bool Report, string Title);

public sealed record SaveProgress(int Job, int Jobs, string What, int Clip, int Clips, double Fraction);

public sealed record SaveResult(IReadOnlyList<string> Files, string? ReportFile, string? Error, bool Cancelled)
{
    public bool Ok => Error is null && !Cancelled;
}

/// <summary>Finds FFmpeg: the copy that travels with the app, else one on the system's PATH.</summary>
public static class FfmpegLocator
{
    public static string? Find()
    {
        var name = OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg";
        var own = Path.Combine(AppContext.BaseDirectory, name);
        if (File.Exists(own)) return own;
        foreach (var folder in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(folder.Trim(), name);
                if (File.Exists(candidate)) return candidate;
            }
            catch (ArgumentException) { }
        }
        return null;
    }
}

/// <summary>Joins clips into video files with FFmpeg, one job after another. The clips on the card are only read.</summary>
public sealed class SaveRunner
{
    public const string MissingFfmpeg = "FFmpeg, the part of the app that joins clips, was not found next to the program.";

    public static string DefaultFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos) is { Length: > 0 } videos
            ? videos : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Dash Cam Video Player");

    public static string FolderFor(AppSettings settings) => settings.SaveFolder ?? DefaultFolder;

    /// <summary>A name that does not replace a file that is already there: "name (2).mp4".</summary>
    public static string FreeName(string folder, string fileName)
    {
        var path = Path.Combine(folder, fileName);
        for (var n = 2; File.Exists(path); n++)
            path = Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(fileName)} ({n}){Path.GetExtension(fileName)}");
        return path;
    }

    public async Task<SaveResult> RunAsync(SaveRequest request, IProgress<SaveProgress> progress, CancellationToken ct)
    {
        var files = new List<string>();
        string? reportFile = null;
        var work = Path.Combine(Path.GetTempPath(), "DashCamVideoPlayer-save-" + Guid.NewGuid().ToString("N"));
        string? partial = null;
        try
        {
            if (FfmpegLocator.Find() is not { } ffmpeg) return new SaveResult(files, null, MissingFfmpeg, false);
            Directory.CreateDirectory(request.Folder);
            Directory.CreateDirectory(work);
            var report = new StringBuilder();
            for (var j = 0; j < request.Jobs.Count; j++)
            {
                var job = request.Jobs[j];
                ct.ThrowIfCancellationRequested();
                progress.Report(new SaveProgress(j + 1, request.Jobs.Count, job.What, 0, job.Clips.Count, 0));

                // Each clip's own index gives its real length (for the chapters) and the frames the camera skipped (for the report).
                var infos = await Task.Run(() => job.Clips.Select(c => Mp4Reader.TryRead(c.Path)).ToList(), ct);
                var lengths = infos.Select((info, i) => info?.Seconds > 0 ? info.Seconds : job.Moments[i].Seconds).ToList();
                var total = Math.Max(1, lengths.Sum());

                var list = Path.Combine(work, $"list{j}.txt");
                await File.WriteAllTextAsync(list, FfmpegFiles.ConcatList(job.Clips.Select(c => c.Path)), new UTF8Encoding(false), ct);
                string? meta = null;
                if (job.Chapters.Count > 0)
                {
                    meta = Path.Combine(work, $"meta{j}.txt");
                    await File.WriteAllTextAsync(meta, FfmpegFiles.Metadata($"{request.Title} · {job.What}", job.Chapters, lengths), new UTF8Encoding(false), ct);
                }

                var final = FreeName(request.Folder, job.FileName);
                partial = Path.Combine(request.Folder, "~saving-" + Path.GetFileName(final));
                var error = await RunFfmpegAsync(ffmpeg, FfmpegFiles.Arguments(list, meta, partial, request.Quality), seconds =>
                {
                    var done = Math.Clamp(seconds / total, 0, 1);
                    // Which clip the join has reached, from the lengths so far.
                    var clip = 0;
                    for (double sum = 0; clip < lengths.Count && sum + lengths[clip] <= seconds; clip++) sum += lengths[clip];
                    progress.Report(new SaveProgress(j + 1, request.Jobs.Count, job.What, Math.Min(clip + 1, job.Clips.Count), job.Clips.Count, done));
                }, ct);
                if (error is not null)
                {
                    TryDelete(partial);
                    return new SaveResult(files, null, $"{job.FileName}: {error}", false);
                }
                File.Move(partial, final);
                partial = null;
                files.Add(final);

                if (request.Report)
                {
                    var picture = request.Quality == SaveQuality.Preview ? StreamKind.Preview : StreamKind.Full;
                    var byPath = job.Clips.Select((c, i) => (c.Path, Info: infos[i])).ToDictionary(x => x.Path, x => x.Info);
                    if (report.Length > 0) report.AppendLine().AppendLine(new string('-', 60)).AppendLine();
                    report.Append(FootageReport.Build($"{request.Title} · {Path.GetFileName(final)}", request.Day, job.Moments, job.Camera, picture,
                        clip => byPath.GetValueOrDefault(clip.Path)));
                }
            }
            if (request.Report && report.Length > 0 && files.Count > 0)
            {
                reportFile = FreeName(request.Folder, ReportName(request.Jobs[0].FileName));
                await File.WriteAllTextAsync(reportFile, report.ToString(), ct);
            }
            return new SaveResult(files, reportFile, null, false);
        }
        catch (OperationCanceledException)
        {
            if (partial is not null) TryDelete(partial);
            return new SaveResult(files, reportFile, null, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            if (partial is not null) TryDelete(partial);
            return new SaveResult(files, reportFile, e.Message, false);
        }
        finally
        {
            try { if (Directory.Exists(work)) Directory.Delete(work, recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>"2026-12-04_Trip2_1345-1558_Front.mp4" gives "2026-12-04_Trip2_1345-1558_report.txt".</summary>
    public static string ReportName(string firstFileName)
    {
        var name = Path.GetFileNameWithoutExtension(firstFileName);
        foreach (var camera in new[] { "_Front", "_Rear" })
        {
            var at = name.IndexOf(camera, StringComparison.Ordinal);
            if (at > 0) return name[..at] + "_report.txt";
        }
        return name + "_report.txt";
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Runs FFmpeg; returns null when it finished well, else the last lines it wrote.</summary>
    private static async Task<string?> RunFfmpegAsync(string ffmpeg, IReadOnlyList<string> arguments, Action<double> seconds, CancellationToken ct)
    {
        var info = new ProcessStartInfo(ffmpeg)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        using var process = new Process { StartInfo = info };
        var errors = new Queue<string>();
        process.ErrorDataReceived += (_, e) =>
        {
            if (string.IsNullOrWhiteSpace(e.Data)) return;
            lock (errors)
            {
                errors.Enqueue(e.Data);
                while (errors.Count > 6) errors.Dequeue();
            }
        };
        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is not null && FfmpegFiles.ProgressSeconds(e.Data) is { } done) seconds(done);
        };
        process.Start();
        process.BeginErrorReadLine();
        process.BeginOutputReadLine();
        try
        {
            await process.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            await process.WaitForExitAsync(CancellationToken.None);
            throw;
        }
        if (process.ExitCode == 0) return null;
        lock (errors) return errors.Count > 0 ? string.Join(" ", errors) : string.Create(CultureInfo.InvariantCulture, $"FFmpeg ended with code {process.ExitCode}.");
    }
}
