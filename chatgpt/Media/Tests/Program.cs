using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Qubo;

var ffmpeg = args.ElementAtOrDefault(0) ?? "ffmpeg";
var ffprobe = args.ElementAtOrDefault(1) ?? "ffprobe";
var engine = new MediaEngine(ffmpeg);
var scratch = Directory.CreateTempSubdirectory("qubo-media-tests-").FullName;
using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
var token = timeout.Token;
try
{
    var red = await MakeClip("front A", "red", true);
    var blue = await MakeClip("front B", "blue", true);
    var green = await MakeClip("rear A", "lime", false);
    var date = new DateOnly(2026, 7, 2);
    var start = Timeline.Midnight(date);
    Clip ClipAt(string path, string cam, int millis, bool audio) =>
        new(path, cam, start + millis, start + millis + 2000, audio);
    // The first clip crosses local midnight. The second overlaps by 1ms.
    // Delay the rear camera by 1ms and leave a real gap before the final clip.
    var clips = new[] { ClipAt(red, "front", -499, true), ClipAt(blue, "front", 1500, true),
        ClipAt(green, "rear", 1, false), ClipAt(green, "rear", 9000, false) };
    var parts = Timeline.Day(clips, date);
    var before = clips.Select(c => FileHash(c.Path)).ToArray();

    var tiny = parts.First();
    Require(tiny.EndMs - tiny.StartMs == 1, "fixture must start with a one-millisecond part");
    var fragment = Path.Combine(scratch, "fragment.mp4");
    await File.WriteAllBytesAsync(fragment, await engine.FragmentAsync(tiny, "both", token), token);
    await CheckTracks(fragment, 0.001, 0.0011, "flac");
    var pair = parts.Single(p => p.StartMs == start + 1);
    await File.WriteAllBytesAsync(fragment, await engine.FragmentAsync(pair, "both", token), token);
    await CheckTracks(fragment, (pair.EndMs - pair.StartMs) / 1000.0, 0.0011, "flac");
    var pixels = await Colors(fragment, 0.5);
    Require(Red(pixels, 0) && Green(pixels, 3), "front/red must be left, rear/green right");
    Console.WriteLine("PASS fragmented MP4 has matching audio/video timestamps, layout, and subframe duration");

    // Decode both playback fragments through one decoder so a timestamp-correct
    // sequence with a repeated AAC startup dip would still fail.
    var cut = pair.StartMs + 813;
    await File.WriteAllBytesAsync(Path.Combine(scratch, "left.mp4"),
        await engine.FragmentAsync(pair with { EndMs = cut }, "both", token), token);
    await File.WriteAllBytesAsync(Path.Combine(scratch, "right.mp4"),
        await engine.FragmentAsync(pair with { StartMs = cut }, "both", token), token);
    var list = Path.Combine(scratch, "fragments.ffconcat");
    await File.WriteAllTextAsync(list, "ffconcat version 1.0\nfile left.mp4\nfile right.mp4\n", token);
    var joinedPcm = await ReadBytes(ffmpeg, ["-v", "error", "-f", "concat", "-i", Path.GetFileName(list), "-map", "0:a:0",
        "-ac", "1", "-ar", "48000", "-f", "s16le", "pipe:1"]);
    CheckToneAround(joinedPcm, 813 * 48);
    Console.WriteLine("PASS recorded audio remains audible in each 2ms window across a live playback fragment boundary");

    var output = Path.Combine(scratch, "day's combined result.mp4");
    foreach (var mode in new[] { "both", "front", "rear" })
    {
        var elapsed = parts.Where(p => p.Has(mode)).Sum(p => p.EndMs - p.StartMs);
        await engine.ExportAsync(parts, mode, output, null, token);
        await CheckTracks(output, elapsed / 1000.0, 0.041);
        if (mode == "both")
        {
            var first = await Colors(output, .5);
            var second = await Colors(output, 1.7);
            var rearAlone = await Colors(output, 4.0);
            Require(Red(first, 0) && Green(first, 3), "paired initial colors");
            Require(Blue(second, 0) && Green(second, 3), "front source changes while rear keeps time");
            Require(Green(rearAlone, 3) && !Green(rearAlone, 0), "rear-only interval with missing front slate");
            var pcm = await ReadBytes(ffmpeg, ["-v", "error", "-i", output, "-map", "0:a:0", "-ac", "1",
                "-ar", "48000", "-f", "s16le", "pipe:1"]);
            // An AAC encoder restarted at this clip boundary leaves a silent window.
            CheckToneAround(pcm, 72_000);
        }
        Console.WriteLine($"PASS {mode} day export includes each recorded interval once and skips real gaps");
    }

    byte[] preserved = FileHash(output);
    using var stop = new CancellationTokenSource();
    var cancelAfterFirst = new CallbackProgress(_ => stop.Cancel());
    try { await engine.ExportAsync(parts, "both", output, cancelAfterFirst, stop.Token); throw new Exception("Expected cancellation"); }
    catch (OperationCanceledException) { }
    Require(FileHash(output).SequenceEqual(preserved), "cancel must preserve existing destination");
    Require(!Directory.GetFiles(scratch, "*.partial.mp4").Any(), "cancel must remove partial output");
    try { await engine.ExportAsync(parts, "front", red, null, token); throw new Exception("Expected source collision rejection"); }
    catch (IOException) { }
    Require(clips.Select((c, i) => FileHash(c.Path).SequenceEqual(before[i])).All(same => same),
        "originals must remain byte-identical");
    Console.WriteLine("PASS cancellation preserves existing output and every original");

    var damaged = Path.Combine(scratch, "damaged.mp4");
    await ReadBytes(ffmpeg, ["-v", "error", "-f", "lavfi", "-i", "testsrc2=s=160x90:r=25", "-t", "2",
        "-c:v", "libx264", "-bf", "0", "-movflags", "+faststart", damaged]);
    using (var partial = File.OpenWrite(damaged)) partial.SetLength(partial.Length - 300);
    var damagedClip = ClipAt(damaged, "front", 0, false);
    var damagedPart = new SpanPart(start, start + 2000, damagedClip, null);
    await engine.ExportAsync([damagedPart], "front", output, null, token);
    await CheckTracks(output, 2.0, .0011);
    await File.WriteAllBytesAsync(damaged, [0, 1, 2], token);
    var previousOutput = FileHash(output);
    try { await engine.ExportAsync([damagedPart], "front", output, null, token); throw new Exception("Expected invalid input"); }
    catch (InvalidDataException) { }
    Require(FileHash(output).SequenceEqual(previousOutput), "unrecoverable input must preserve existing output");
    Console.WriteLine("PASS recoverable packet damage retains planned duration; unreadable input preserves prior output");
}
finally { Directory.Delete(scratch, recursive: true); }

async Task<string> MakeClip(string name, string color, bool audio)
{
    var path = Path.Combine(scratch, name + ".mp4");
    var args = new List<string> { "-v", "error", "-f", "lavfi", "-i", $"color=c={color}:s=160x90:r=25" };
    if (audio) args.AddRange(["-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000"]);
    args.AddRange(["-t", "2", "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac", path]);
    await ReadBytes(ffmpeg, args);
    return path;
}

async Task CheckTracks(string path, double expected, double tolerance, string audioCodec = "aac")
{
    var result = await ReadBytes(ffprobe, ["-v", "error", "-show_entries", "stream=codec_name,start_time,duration",
        "-of", "json", path]);
    using var json = JsonDocument.Parse(result);
    var streams = json.RootElement.GetProperty("streams").EnumerateArray().ToArray();
    Require(streams.Length == 2 && streams[0].GetProperty("codec_name").GetString() == "h264" &&
        streams[1].GetProperty("codec_name").GetString() == audioCodec, $"expected H.264 + {audioCodec}");
    foreach (var stream in streams)
    {
        var duration = double.Parse(stream.GetProperty("duration").GetString()!, CultureInfo.InvariantCulture);
        var start = double.Parse(stream.GetProperty("start_time").GetString()!, CultureInfo.InvariantCulture);
        Require(Math.Abs(start) < 0.001 && Math.Abs(duration - expected) < tolerance,
            $"expected track [0,{expected:F3}], observed start {start:F3}, duration {duration:F3}");
    }
}

Task<byte[]> Colors(string path, double seconds) => ReadBytes(ffmpeg, ["-v", "error", "-ss",
    seconds.ToString(CultureInfo.InvariantCulture), "-i", path, "-frames:v", "1", "-vf", "format=rgb24,scale=2:1:flags=area",
    "-pix_fmt", "rgb24", "-f", "rawvideo", "pipe:1"]);
bool Red(byte[] p, int i) => p[i] > 120 && p[i] > p[i + 1] * 2 && p[i] > p[i + 2] * 2;
bool Green(byte[] p, int i) => p[i + 1] > 120 && p[i + 1] > p[i] * 2 && p[i + 1] > p[i + 2] * 2;
bool Blue(byte[] p, int i) => p[i + 2] > 120 && p[i + 2] > p[i] * 2 && p[i + 2] > p[i + 1] * 2;
byte[] FileHash(string file) => SHA256.HashData(File.ReadAllBytes(file));
void Require(bool condition, string message) { if (!condition) throw new InvalidDataException(message); }
void CheckToneAround(byte[] pcm, int boundarySample)
{
    for (int sample = boundarySample - 480; sample < boundarySample + 480; sample += 96)
    {
        long energy = 0;
        for (int i = sample; i < sample + 96; i++)
            energy += Math.Abs((int)BitConverter.ToInt16(pcm, i * 2));
        Require(energy / 96 > 450, "recorded audio must continue across the source change");
    }
}

async Task<byte[]> ReadBytes(string program, IEnumerable<string> arguments)
{
    var info = new ProcessStartInfo(program) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = scratch,
        RedirectStandardOutput = true, RedirectStandardError = true };
    foreach (var argument in arguments) info.ArgumentList.Add(argument);
    using var p = Process.Start(info)!;
    using var registration = token.Register(() => { try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } });
    using var bytes = new MemoryStream();
    var read = p.StandardOutput.BaseStream.CopyToAsync(bytes, token);
    var errors = p.StandardError.ReadToEndAsync();
    await Task.WhenAll(p.WaitForExitAsync(token), read);
    if (p.ExitCode != 0) throw new InvalidDataException(await errors);
    return bytes.ToArray();
}

sealed class CallbackProgress(Action<double> callback) : IProgress<double>
{
    public void Report(double value) => callback(value);
}
