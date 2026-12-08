using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Qubo;

public record RecordingInfo(long DurationMs, bool HasAudio);
public record FileStamp(long Bytes, long WriteTicks, RecordingInfo Info);
public record LibraryResult(Clip[] Clips, int Unreadable, int SkippedFolders);
public static class Library
{
    public static async Task<LibraryResult> ScanAsync(string root, string cacheDirectory, string ffprobe,
        IProgress<string>? progress, CancellationToken token)
    {
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException("The recording folder is unavailable.");
        root = Path.GetFullPath(root);
        var cacheFile = Path.Combine(cacheDirectory, "library-v1.json");
        var cache = new Dictionary<string, FileStamp>(StringComparer.OrdinalIgnoreCase);
        try {
            using var f = File.OpenRead(cacheFile);
            cache = new(await JsonSerializer.DeserializeAsync<Dictionary<string, FileStamp>>(f, cancellationToken:token) ?? new(), StringComparer.OrdinalIgnoreCase);
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        var fresh = new ConcurrentDictionary<string, FileStamp>(StringComparer.OrdinalIgnoreCase);
        var clips = new ConcurrentBag<Clip>();
        int unreadable = 0, skipped = 0, count = 0;
        var candidates = new List<string>();
        var queue = new Stack<string>(); queue.Push(root);
        while (queue.TryPop(out var dir)) {
            token.ThrowIfCancellationRequested();
            try {
                foreach (var child in Directory.EnumerateDirectories(dir)) {
                    if ((File.GetAttributes(child) & FileAttributes.ReparsePoint) == 0) queue.Push(child);
                }
                candidates.AddRange(Directory.EnumerateFiles(dir, "*.mp4").Where(p => Timeline.Identify(p) != null));
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { skipped++; }
        }
        await Parallel.ForEachAsync(candidates, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = token }, async (path, ct) => {
            try {
                var (camera, start) = Timeline.Identify(path)!.Value;
                var f = new FileInfo(path);
                var length = f.Length; var ticks = f.LastWriteTimeUtc.Ticks;
                if (!cache.TryGetValue(path, out var entry) || entry?.Info == null || entry.Bytes != length || entry.WriteTicks != ticks || entry.Info.DurationMs is <= 0 or > 86400000) {
                    RecordingInfo info;
                    try { info = ReadHeader(path); }
                    catch (Exception e) when (e is IOException or InvalidDataException or OverflowException) {
                        info = await ProbeAsync(ffprobe, path, ct);
                    }
                    entry = new(length, ticks, info);
                }
                clips.Add(new(path, camera, start, checked(start + entry.Info.DurationMs), entry.Info.HasAudio));
                fresh[path] = entry;
            } catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
                       or OverflowException or JsonException or InvalidOperationException or System.ComponentModel.Win32Exception) { Interlocked.Increment(ref unreadable); }
            int done = Interlocked.Increment(ref count);
            if (done % 50 == 0) progress?.Report($"Reading recordings {done:N0} / {candidates.Count:N0}…");
        });
        try {
            Directory.CreateDirectory(cacheDirectory);
            var temp = cacheFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try {
                await using (var f = File.Create(temp)) await JsonSerializer.SerializeAsync(f, fresh, cancellationToken:token);
                File.Move(temp, cacheFile, true);
            } finally { File.Delete(temp); }
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return new(clips.OrderBy(c => c.StartMs).ToArray(), unreadable, skipped);
    }

    // Inspect MP4 tracks without reading the video payload. The video track defines visual coverage.
    public static RecordingInfo ReadHeader(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        double duration = 0; bool audio = false;
        foreach (var moov in Boxes(stream, 0, stream.Length).Where(b => b.Type == "moov"))
        foreach (var track in Boxes(stream, moov.Start, moov.End).Where(b => b.Type == "trak"))
        foreach (var media in Boxes(stream, track.Start, track.End).Where(b => b.Type == "mdia")) {
            double seconds = 0; string? type = null;
            foreach (var b in Boxes(stream, media.Start, media.End)) {
                stream.Position = b.Start;
                var data = new byte[(int)Math.Min(32, b.End - b.Start)];
                if (b.Type is not ("hdlr" or "mdhd")) continue;
                stream.ReadExactly(data);
                if (b.Type == "hdlr" && data.Length >= 12) type = Encoding.ASCII.GetString(data, 8, 4);
                if (b.Type != "mdhd" || data.Length < 20) continue;
                int offset = data[0] == 0 ? 12 : data[0] == 1 && data.Length >= 32 ? 20 : -1;
                if (offset < 0) continue;
                uint scale = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset));
                ulong ticks = offset == 12 ? BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(16)) : BinaryPrimitives.ReadUInt64BigEndian(data.AsSpan(24));
                if (scale != 0) seconds = ticks / (double)scale;
            }
            if (type == "soun") audio = true;
            if (type == "vide") duration = Math.Max(duration, seconds);
        }
        return Info(duration, audio);
    }

    private static IEnumerable<(string Type, long Start, long End)> Boxes(Stream s, long pos, long end)
    {
        var bytes = new byte[8];
        while (pos <= end - 8) {
            s.Position = pos; s.ReadExactly(bytes);
            var type = Encoding.ASCII.GetString(bytes, 4, 4);
            long size = BinaryPrimitives.ReadUInt32BigEndian(bytes); int header = 8;
            if (size == 1) {
                if (pos > end - 16) yield break;
                s.ReadExactly(bytes); size = checked((long)BinaryPrimitives.ReadUInt64BigEndian(bytes)); header = 16;
            } else if (size == 0) size = end - pos;
            if (size < header || size > end - pos) yield break;
            yield return (type, pos + header, pos + size);
            pos += size;
        }
    }

    private static RecordingInfo Info(double seconds, bool audio) =>
        double.IsFinite(seconds) && seconds > 0 && seconds <= 86400
        ? new((long)Math.Ceiling(seconds * 1000), audio) : throw new InvalidDataException("Missing video duration.");

    private static async Task<RecordingInfo> ProbeAsync(string tool, string path, CancellationToken token)
    {
        var p = new ProcessStartInfo(tool) { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in new[] {"-v","error","-show_entries","stream=codec_type,duration:format=duration","-of","json",path}) p.ArgumentList.Add(arg);
        using var process = Process.Start(p) ?? throw new IOException("Could not start FFprobe.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        using var registration = timeout.Token.Register(() => { try { process.Kill(true); } catch (InvalidOperationException) { } });
        var stdout = process.StandardOutput.ReadToEndAsync(); var stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync(); await stderr; token.ThrowIfCancellationRequested();
        if (process.ExitCode != 0) throw new InvalidDataException("Unreadable recording.");
        using var json = JsonDocument.Parse(await stdout);
        var streams = json.RootElement.GetProperty("streams").EnumerateArray().ToArray();
        var video = streams.FirstOrDefault(s => s.GetProperty("codec_type").GetString() == "video");
        if (video.ValueKind == JsonValueKind.Undefined) throw new InvalidDataException("Missing video track.");
        if (!video.TryGetProperty("duration", out var d) && (!json.RootElement.TryGetProperty("format", out var format) || !format.TryGetProperty("duration", out d))) throw new InvalidDataException("Missing duration.");
        double.TryParse(d.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var sec);
        return Info(sec, streams.Any(s => s.GetProperty("codec_type").GetString() == "audio"));
    }
}
