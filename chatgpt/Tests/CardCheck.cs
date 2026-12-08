using System.Diagnostics;
using Qubo;

internal static class CardCheck
{
    // Optional local-only acceptance check. Write test derivatives to a new temporary
    // folder and discard them after decoding. Never writes to the recording card.
    internal static async Task Run(string root, DateOnly date, string ffmpeg, string ffprobe, bool fullDay = false)
    {
        var scratch = Directory.CreateTempSubdirectory("qubo-card-check-");
        try {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(20));
            var token = timeout.Token;
            var library = await Library.ScanAsync(root, scratch.FullName, ffprobe, null, token);
            var day = Timeline.Day(library.Clips, date);
            List<SpanPart> selection = day;
            if (!fullDay) {
                var boundary = Enumerable.Range(1, Math.Max(0, day.Count - 1)).First(i =>
                    day[i-1].EndMs == day[i].StartMs && day[i-1].Front != null && day[i-1].Rear != null &&
                    day[i].Front != null && day[i].Rear != null && (day[i-1].Front != day[i].Front || day[i-1].Rear != day[i].Rear) &&
                    day[i-1].EndMs-day[i-1].StartMs >= 1200 && day[i].EndMs-day[i].StartMs >= 1200);
                var tail = day[boundary-1] with {StartMs = day[boundary-1].EndMs - 1200};
                var head = day[boundary] with {EndMs = day[boundary].StartMs + 1200};
                selection = [tail, head];
            }
            var engine = new MediaEngine(ffmpeg);
            foreach (var p in selection.Take(2)) {
                var fragment = await engine.FragmentAsync(p with { EndMs = Math.Min(p.EndMs, p.StartMs + 1200) }, "both", token);
                if (fragment.Length < 1000) throw new InvalidDataException("Empty playback fragment.");
            }
            var output = Path.Combine(scratch.FullName, "test.mp4");
            await engine.ExportAsync(selection, "both", output, null, token);
            var psi = new ProcessStartInfo(ffmpeg) { CreateNoWindow=true, UseShellExecute=false };
            foreach (var arg in new[]{"-v","error","-xerror","-i",output,"-f","null","-"}) psi.ArgumentList.Add(arg);
            using var decode = Process.Start(psi)!; await decode.WaitForExitAsync(token);
            if (decode.ExitCode != 0) throw new InvalidDataException("MP4 decode failed.");
            var info = Library.ReadHeader(output);
            var expected = selection.Sum(p => p.EndMs - p.StartMs);
            if (!info.HasAudio || Math.Abs(info.DurationMs - expected) > 45) throw new InvalidDataException("Unexpected streams or duration.");
            Console.WriteLine($"Actual-card check passed: {library.Clips.Length} indexed recordings, {selection.Count} tested intervals and a decoded {info.DurationMs} ms MP4. Full day: {fullDay}.");
        } finally { scratch.Delete(recursive:true); }
    }
}
