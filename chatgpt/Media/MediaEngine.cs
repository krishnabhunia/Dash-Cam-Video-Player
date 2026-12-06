using System.Diagnostics;
using System.Globalization;

namespace Qubo;

/// <summary>Renders a single, clocked video/audio presentation from aligned camera intervals.</summary>
public sealed class MediaEngine(string ffmpegPath)
{
    private const int FrameMs = 40;
    private const int SamplesPerMs = 48;
    private const int ExportSliceMs = 8_000;
    private const int MaxFragmentMs = 12_000;

    private readonly record struct Source(int Index, long LeadMs, bool Audio);

    public async Task<byte[]> FragmentAsync(SpanPart part, string layout, CancellationToken token)
    {
        var length = part.EndMs - part.StartMs;
        if (!part.Has(layout) || length is <= 0 or > MaxFragmentMs)
            throw new ArgumentException("Choose a recorded interval of up to twelve seconds.");

        using var scratch = new ScratchFolder();
        var file = Path.Combine(scratch.Path, "preview.mp4");
        var frameCount = (length + FrameMs - 1) / FrameMs;
        var args = RenderInputs(part, layout, scratch.Path, frameCount, large: false);
        args.AddRange(["-map", "[video]", "-map", "[audio]"]);
        AddEncoder(args, preview: true);
        // The last frame can be shorter than one frame period. The *next* fragment's
        // first frame starts on that exact boundary, on the same MSE clock as audio.
        long lastTicks = (length - (frameCount - 1) * FrameMs) * 90;
        args.AddRange(["-enc_time_base:v", "1:90000", "-fps_mode:v", "passthrough",
            "-bsf:v", $"setts=duration='if(eq(N,{frameCount - 1}),{lastTicks},DURATION)'",
            // FLAC has no encoder priming. Resetting an AAC encoder for every MSE
            // fragment would attenuate the first samples even with exact timestamps.
            "-c:a", "flac", "-sample_fmt:a", "s16", "-compression_level:a", "0", "-strict", "-2",
            "-movflags", "+frag_keyframe+delay_moov+default_base_moof", "-video_track_timescale", "90000",
            "-f", "mp4", file]);
        await RenderCheckedAsync(args, scratch.Path, frameCount, length, token).ConfigureAwait(false);
        long bytes = new FileInfo(file).Length;
        if (bytes is < 1024 or > 32 * 1024 * 1024)
            throw new InvalidDataException("The camera interval did not produce a playable fragment.");
        return await File.ReadAllBytesAsync(file, token).ConfigureAwait(false);
    }

    public async Task ExportAsync(IReadOnlyList<SpanPart> parts, string layout, string destination,
        IProgress<double>? progress, CancellationToken token)
    {

        var intervals = parts.Where(p => p.Has(layout) && p.EndMs > p.StartMs).ToArray();
        long total = intervals.Sum(p => p.EndMs - p.StartMs);
        if (total == 0) throw new ArgumentException("This camera has no footage on the selected date.");
        destination = Path.GetFullPath(destination);
        if (!Path.GetExtension(destination).Equals(".mp4", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Choose an MP4 output filename.");
        if (parts.SelectMany(p => new[] { p.Front, p.Rear }).OfType<Clip>()
            .Any(c => string.Equals(Path.GetFullPath(c.Path), destination, StringComparison.OrdinalIgnoreCase)))
            throw new IOException("Choose an output file distinct from the camera recordings.");
        token.ThrowIfCancellationRequested();

        using var scratch = new ScratchFolder();
        var output = Path.Combine(Path.GetDirectoryName(destination)!, $".qubo-{Guid.NewGuid():N}.partial.mp4");
        try
        {
            // Each normalized batch has absolute presentation timestamps. Concatenated
            // MPEG-TS is streamable; the single final AAC encoder never restarts.
            string[] mux = ["-f", "mpegts", "-i", "pipe:0", "-map", "0:v", "-map", "0:a",
                "-c:v", "copy", "-af", "asetpts=N/SR/TB", "-c:a", "aac", "-b:a", "160k",
                "-video_track_timescale", "90000", "-movflags", "+faststart", "-f", "mp4", output];
            await RunAsync(mux, token, stdin => FeedExportAsync(intervals, layout, scratch.Path, stdin,
                total, progress, token)).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            File.Move(output, destination, overwrite: true);
            progress?.Report(1);
        }
        finally { File.Delete(output); }
    }

    private async Task FeedExportAsync(IEnumerable<SpanPart> intervals, string layout, string scratch,
        Stream sink, long total, IProgress<double>? progress, CancellationToken token)
    {
        var batch = Path.Combine(scratch, "batch.ts");
        long elapsed = 0;
        foreach (var part in intervals)
        {
            for (var time = part.StartMs; time < part.EndMs; time += ExportSliceMs)
            {
                token.ThrowIfCancellationRequested();
                long end = Math.Min(part.EndMs, time + ExportSliceMs);
                long duration = end - time;
                // Round only the cumulative video clock. Sub-frame boundaries in
                // hundreds of files cannot accumulate into drift against the audio.
                long firstFrame = (elapsed + FrameMs - 1) / FrameMs;
                long frames = (elapsed + duration + FrameMs - 1) / FrameMs - firstFrame;
                var slice = part with { StartMs = time, EndMs = end };
                var args = RenderInputs(slice, layout, scratch, Math.Max(1, frames), large: true);
                args.AddRange(["-map", "[video]", "-map", "[audio]"]);
                AddEncoder(args, preview: false);
                long phase = (firstFrame * FrameMs - elapsed) * 90;
                var videoTimes = frames == 0 ? "noise=drop=1" : $"setts=pts=PTS+{phase}:dts=DTS+{phase}";
                args.AddRange(["-enc_time_base:v", "1:90000", "-fps_mode:v", "passthrough", "-bsf:v", videoTimes,
                    "-c:a", "s302m", "-sample_fmt:a", "s16", "-strict", "-2",
                    "-mpegts_flags", "+initial_discontinuity+resend_headers", "-mpegts_copyts", "1",
                    "-muxdelay", "0", "-muxpreload", "0", "-output_ts_offset", Seconds(elapsed), "-f", "mpegts", batch]);
                await RenderCheckedAsync(args, scratch, Math.Max(1, frames), duration, token).ConfigureAwait(false);
                using var input = File.OpenRead(batch);
                if (input.Length == 0) throw new InvalidDataException("A camera interval produced no media.");
                await input.CopyToAsync(sink, 64 * 1024, token).ConfigureAwait(false);
                elapsed += duration;
                progress?.Report(0.98 * elapsed / total);
            }
        }
    }

    private static List<string> RenderInputs(SpanPart part, string layout, string scratch, long frames, bool large)
    {
        bool paired = layout == "both";
        var cameras = paired ? new[] { "front", "rear" } : [layout];
        var width = large ? (paired ? 960 : 1920) : (paired ? 640 : 960);
        var height = width * 9 / 16;
        var duration = part.EndMs - part.StartMs;
        var args = new List<string>();
        var filters = new List<string>();
        var sources = new List<Source>();
        foreach (var camera in cameras)
        {
            var clip = camera == "front" ? part.Front : part.Rear;
            int index = sources.Count;
            long lead = 0;
            if (clip is null)
            {
                var slate = ExtractSlate(camera, scratch);
                args.AddRange(["-loop", "1", "-framerate", "25", "-i", slate]);
            }
            else
            {
                var offset = part.StartMs - clip.StartMs;
                if (offset < 0 || part.EndMs > clip.EndMs)
                    throw new InvalidDataException("The camera interval lies outside the original clip.");
                // Decode a little before the seek to retain the image covering a
                // fractional-frame cut, even near the last frame in the file.
                lead = Math.Min(offset, 400);
                args.AddRange(["-protocol_whitelist", "file,pipe", "-ss", Seconds(offset - lead),
                    "-t", Seconds(duration + lead + 160), "-threads", "2", "-i", Path.GetFullPath(clip.Path)]);
            }
            sources.Add(new Source(index, lead, clip?.HasAudio == true));
            long startFrame = lead / FrameMs;
            filters.Add($"[{index}:v:0]fps=25:start_time=0,tpad=stop_mode=clone:stop_duration=1," +
                $"trim=start_frame={startFrame}:end_frame={startFrame + frames},setpts=N/(25*TB)," +
                $"scale={width}:{height}:force_original_aspect_ratio=decrease:force_divisible_by=2," +
                $"pad={width}:{height}:(ow-iw)/2:(oh-ih)/2,setsar=1,format=yuv420p[v{index}]");
        }
        filters.Add(paired ? "[v0][v1]hstack=inputs=2[video]" : "[v0]null[video]");
        var source = sources.Where(s => s.Audio).Select(s => (Source?)s).FirstOrDefault();
        long samples = duration * SamplesPerMs;
        if (source is { } audio)
            filters.Add($"[{audio.Index}:a:0]aresample=48000:first_pts=0,aformat=channel_layouts=stereo," +
                $"atrim=start_sample={audio.LeadMs * SamplesPerMs},asetpts=PTS-STARTPTS,apad," +
                $"atrim=end_sample={samples},asetpts=N/SR/TB[audio]");
        else
            filters.Add($"anullsrc=r=48000:cl=stereo,atrim=end_sample={samples},asetpts=N/SR/TB[audio]");
        args.AddRange(["-filter_complex_threads", "2", "-filter_complex", string.Join(';', filters)]);
        return args;
    }

    private static void AddEncoder(List<string> args, bool preview)
    {
        args.AddRange(["-c:v", "libx264", "-threads:v", "3", "-pix_fmt", "yuv420p", "-bf", "0",
            "-preset", preview ? "ultrafast" : "veryfast", "-tune", "zerolatency",
            "-crf", preview ? "22" : "18", "-g", "50", "-profile:v", preview ? "baseline" : "high",
            "-level:v", preview ? "3.1" : "4.1"]);
    }

    private async Task RenderCheckedAsync(List<string> args, string scratch, long frames, long durationMs, CancellationToken token)
    {
        string audio = Path.Combine(scratch, "audio-count.txt");
        string video = Path.Combine(scratch, "video-count.txt");
        args.InsertRange(args.Count - 1, ["-stats_enc_pre:a:0", audio, "-stats_enc_pre_fmt:a:0", "{sn} {samp}",
            "-stats_enc_pre:v:0", video, "-stats_enc_pre_fmt:v:0", "{n}"]);
        // A dashcam may write a damaged packet inside a usable file. Let the decoder
        // conceal it, then verify the frames and PCM samples that reached the encoders.
        await RunAsync(args, token, allowPacketRecovery: true).ConfigureAwait(false);
        var samples = File.ReadLines(audio).LastOrDefault()?.Split(' ');
        if (samples?.Length != 2 || !long.TryParse(samples[0], out var before) || !long.TryParse(samples[1], out var last)
            || before + last != durationMs * SamplesPerMs
            || !long.TryParse(File.ReadLines(video).LastOrDefault(), out var frame) || frame + 1 != frames)
            throw new InvalidDataException("The camera interval could not supply the expected video frames and audio samples.");
    }

    private static string Seconds(long milliseconds) =>
        (milliseconds / 1000m).ToString("0.000", CultureInfo.InvariantCulture);

    private static string ExtractSlate(string camera, string folder)
    {
        string file = Path.Combine(folder, $"{camera}-unavailable.png");
        if (!File.Exists(file))
        {
            using var resource = typeof(MediaEngine).Assembly.GetManifestResourceStream($"Qubo.Media.Assets.{camera}-unavailable.png")
                ?? throw new InvalidDataException("The camera-unavailable image is missing.");
            using var output = File.Create(file);
            resource.CopyTo(output);
        }
        return file;
    }

    private async Task RunAsync(IEnumerable<string> args, CancellationToken token, Func<Stream, Task>? feed = null,
        bool allowPacketRecovery = false)
    {
        token.ThrowIfCancellationRequested();
        var info = new ProcessStartInfo(ffmpegPath)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardInput = feed != null
        };
        foreach (var arg in new[] { "-nostdin", "-hide_banner", "-loglevel", "error", "-y" })
            info.ArgumentList.Add(arg);
        if (!allowPacketRecovery) info.ArgumentList.Add("-xerror");
        foreach (var arg in args)
            info.ArgumentList.Add(arg);
        using var process = Process.Start(info) ?? throw new IOException("FFmpeg could not start.");
        using var registration = token.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { /* process exited concurrently */ }
        });
        var errors = process.StandardError.ReadToEndAsync();
        if (feed is not null)
        {
            try
            {
                await feed(process.StandardInput.BaseStream).ConfigureAwait(false);
                process.StandardInput.Close();
            }
            catch
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                await process.WaitForExitAsync().ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                throw;
            }
        }
        await process.WaitForExitAsync().ConfigureAwait(false);
        var message = (await errors.ConfigureAwait(false)).Trim();
        token.ThrowIfCancellationRequested();
        if (process.ExitCode != 0)
            throw new InvalidDataException(message.Length == 0 ? $"FFmpeg stopped ({process.ExitCode})." : message[..Math.Min(1500, message.Length)]);
    }

    private sealed class ScratchFolder : IDisposable
    {
        internal string Path { get; } = Directory.CreateTempSubdirectory("qubo-media-").FullName;
        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
