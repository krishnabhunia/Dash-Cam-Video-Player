using System.Globalization;
using System.Text;

namespace DashCamVideoPlayer.Core;

public enum SaveQuality { Full, Compact, Preview }

/// <summary>What happens to emergency clips in a saved video.</summary>
public enum EmergencyMode { InPlace, Separate, Only }

/// <summary>A jump point in a saved video.</summary>
public sealed record Chapter(string Title, int FirstClip);

/// <summary>One video file to make: its name, the clips that go into it in order, and its chapters.</summary>
public sealed record SaveJob(string FileName, Camera Camera, string What, IReadOnlyList<Clip> Clips,
    IReadOnlyList<Moment> Moments, IReadOnlyList<Chapter> Chapters)
{
    public long Bytes => Clips.Sum(c => c.Size);
}

public sealed record SaveOptions(bool Front, bool Rear, EmergencyMode Emergency, SaveQuality Quality, bool Chapters);

public static class SavePlanner
{
    /// <summary>Jobs for one trip of a day.</summary>
    public static IReadOnlyList<SaveJob> ForTrip(DayTimeline day, Trip trip, SaveOptions options) =>
        Plan(day, trip.First, trip.Last, $"Trip{trip.Number}_{Clock(day, trip.StartUnix)}-{Clock(day, trip.EndUnix)}", options);

    /// <summary>Jobs for a whole day.</summary>
    public static IReadOnlyList<SaveJob> ForDay(DayTimeline day, SaveOptions options) =>
        day.IsEmpty ? Array.Empty<SaveJob>() : Plan(day, 0, day.Moments.Count - 1, "", options);

    /// <summary>Jobs for a stretch of time. Whole clips are used, so the video may start and end up to a minute outside it.</summary>
    public static IReadOnlyList<SaveJob> ForRange(DayTimeline day, TimeOnly from, TimeOnly to, SaveOptions options)
    {
        var start = day.Unix(from);
        var end = day.Unix(to);
        if (end <= start || day.IsEmpty) return Array.Empty<SaveJob>();
        var first = -1;
        var last = -1;
        for (var i = 0; i < day.Moments.Count; i++)
        {
            var m = day.Moments[i];
            if (m.StartUnix + m.Seconds <= start || m.StartUnix >= end) continue;
            if (first < 0) first = i;
            last = i;
        }
        return first < 0 ? Array.Empty<SaveJob>() : Plan(day, first, last, $"{from:HHmm}-{to:HHmm}", options);
    }

    private static string Clock(DayTimeline day, long unix) => day.Local(unix).ToString("HHmm", CultureInfo.InvariantCulture);

    private static IReadOnlyList<SaveJob> Plan(DayTimeline day, int first, int last, string part, SaveOptions options)
    {
        var jobs = new List<SaveJob>();
        var moments = Enumerable.Range(first, last - first + 1).Select(i => (Index: i, Moment: day.Moments[i])).ToList();
        var cameras = new List<Camera>();
        if (options.Front) cameras.Add(Camera.Front);
        // The camera keeps a small preview of the front picture only.
        if (options.Rear && options.Quality != SaveQuality.Preview) cameras.Add(Camera.Rear);
        var prefix = day.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + (part.Length > 0 ? "_" + part : "");
        var quality = options.Quality switch { SaveQuality.Compact => "_Compact", SaveQuality.Preview => "_Preview", _ => "" };
        var picture = options.Quality == SaveQuality.Preview ? StreamKind.Preview : StreamKind.Full;

        foreach (var camera in cameras)
        {
            void Add(string suffix, string what, Func<Moment, bool> take)
            {
                var chosen = moments.Where(x => take(x.Moment) && x.Moment.ClipFor(camera, picture) is not null).ToList();
                if (chosen.Count == 0) return;
                var chapters = new List<Chapter>();
                if (options.Chapters)
                {
                    Trip? trip = null;
                    for (var i = 0; i < chosen.Count; i++)
                    {
                        var (index, moment) = chosen[i];
                        var time = day.Local(moment.StartUnix).ToString("HH:mm", CultureInfo.InvariantCulture);
                        var itsTrip = day.TripOf(index);
                        var newTrip = itsTrip != trip;
                        trip = itsTrip;
                        var startsEmergency = moment.IsEmergency && (i == 0 || !chosen[i - 1].Moment.IsEmergency);
                        var endsEmergency = !moment.IsEmergency && i > 0 && chosen[i - 1].Moment.IsEmergency;
                        if (startsEmergency) chapters.Add(new Chapter($"Emergency {time}", i));
                        else if (newTrip) chapters.Add(new Chapter($"Trip {itsTrip?.Number} · {time}", i));
                        else if (endsEmergency) chapters.Add(new Chapter($"Trip {itsTrip?.Number} · {time}", i));
                    }
                }
                jobs.Add(new SaveJob($"{prefix}_{camera}{suffix}{quality}.mp4", camera, what,
                    chosen.Select(x => x.Moment.ClipFor(camera, picture)!).ToList(), chosen.Select(x => x.Moment).ToList(), chapters));
            }

            switch (options.Emergency)
            {
                case EmergencyMode.InPlace: Add("", $"{camera} camera", _ => true); break;
                case EmergencyMode.Only: Add("_Emergency", $"{camera} camera · emergency clips", m => m.IsEmergency); break;
                default:
                    Add("", $"{camera} camera · normal clips", m => !m.IsEmergency);
                    Add("_Emergency", $"{camera} camera · emergency clips", m => m.IsEmergency);
                    break;
            }
        }
        return jobs;
    }
}

/// <summary>The text files and arguments FFmpeg needs to join clips.</summary>
public static class FfmpegFiles
{
    /// <summary>The list for FFmpeg's concat reader: one "file '…'" line per clip.</summary>
    public static string ConcatList(IEnumerable<string> paths)
    {
        var text = new StringBuilder("ffconcat version 1.0\n");
        foreach (var path in paths) text.Append("file '").Append(path.Replace("\\", "/").Replace("'", "'\\''")).Append("'\n");
        return text.ToString();
    }

    /// <summary>Chapter marks in FFmpeg's metadata format. <paramref name="clipSeconds"/> is the real length of every clip in order.</summary>
    public static string Metadata(string title, IReadOnlyList<Chapter> chapters, IReadOnlyList<double> clipSeconds)
    {
        var text = new StringBuilder(";FFMETADATA1\n");
        text.Append("title=").Append(Escape(title)).Append('\n');
        var starts = new double[clipSeconds.Count + 1];
        for (var i = 0; i < clipSeconds.Count; i++) starts[i + 1] = starts[i] + clipSeconds[i];
        for (var i = 0; i < chapters.Count; i++)
        {
            var from = starts[Math.Min(chapters[i].FirstClip, clipSeconds.Count)];
            var to = i + 1 < chapters.Count ? starts[Math.Min(chapters[i + 1].FirstClip, clipSeconds.Count)] : starts[^1];
            if (to <= from) continue;
            text.Append("[CHAPTER]\nTIMEBASE=1/1000\n");
            text.Append("START=").Append(((long)(from * 1000)).ToString(CultureInfo.InvariantCulture)).Append('\n');
            text.Append("END=").Append(((long)(to * 1000)).ToString(CultureInfo.InvariantCulture)).Append('\n');
            text.Append("title=").Append(Escape(chapters[i].Title)).Append('\n');
        }
        return text.ToString();
    }

    private static string Escape(string value)
    {
        var text = new StringBuilder(value.Length);
        foreach (var c in value)
        {
            if (c is '=' or ';' or '#' or '\\' or '\n') text.Append('\\');
            text.Append(c);
        }
        return text.ToString();
    }

    /// <summary>The arguments for one job. Full and Preview copy the clips as they are; Compact makes a smaller 1080p picture.</summary>
    public static IReadOnlyList<string> Arguments(string listFile, string? metadataFile, string outputFile, SaveQuality quality)
    {
        var args = new List<string> { "-hide_banner", "-nostdin", "-y", "-f", "concat", "-safe", "0", "-i", listFile };
        if (metadataFile is not null) args.AddRange(new[] { "-i", metadataFile, "-map_metadata", "1", "-map_chapters", "1" });
        args.AddRange(new[] { "-map", "0:v:0", "-map", "0:a:0?" });
        if (quality == SaveQuality.Compact)
            args.AddRange(new[] { "-vf", "scale=-2:1080", "-c:v", "libx264", "-preset", "veryfast", "-crf", "23", "-pix_fmt", "yuv420p", "-c:a", "aac", "-b:a", "64k" });
        else
            args.AddRange(new[] { "-c", "copy" });
        args.AddRange(new[] { "-movflags", "+faststart", "-progress", "pipe:1", "-nostats", outputFile });
        return args;
    }

    /// <summary>Reads "out_time_us=1234567" from FFmpeg's progress lines; null for any other line.</summary>
    public static double? ProgressSeconds(string line)
    {
        const string key = "out_time_us=";
        if (!line.StartsWith(key, StringComparison.Ordinal)) return null;
        return long.TryParse(line.AsSpan(key.Length), NumberStyles.Integer, CultureInfo.InvariantCulture, out var us) && us >= 0 ? us / 1_000_000.0 : null;
    }
}

public static class FootageReport
{
    /// <summary>The text of the report saved next to the videos: every place where the camera recorded no picture.</summary>
    public static string Build(string title, DayTimeline day, IReadOnlyList<Moment> moments, Camera camera, StreamKind picture,
        Func<Clip, Mp4Info?> read)
    {
        var text = new StringBuilder();
        text.AppendLine("Dash Cam Video Player · footage report");
        text.AppendLine(title);
        text.AppendLine();
        var gaps = 0;
        double missing = 0;
        double total = 0;
        var unreadable = new List<string>();
        var lines = new List<string>();
        foreach (var moment in moments)
        {
            if (moment.ClipFor(camera, picture) is not { } clip) continue;
            var info = read(clip);
            if (info is null)
            {
                unreadable.Add($"{day.Local(moment.StartUnix):HH:mm:ss}  {Path.GetFileName(clip.Path)}");
                continue;
            }
            total += info.Seconds;
            foreach (var gap in info.Gaps)
            {
                gaps++;
                missing += gap.Seconds;
                var at = day.Local(moment.StartUnix).AddSeconds(gap.AtSeconds);
                lines.Add(string.Create(CultureInfo.InvariantCulture, $"{at:HH:mm:ss}  no picture for {gap.Seconds:0.0} s  ({Path.GetFileName(clip.Path)})"));
            }
        }
        text.AppendLine(string.Create(CultureInfo.InvariantCulture, $"Camera: {camera}"));
        text.AppendLine(string.Create(CultureInfo.InvariantCulture, $"Length checked: {TimeSpan.FromSeconds(Math.Round(total)):hh\\:mm\\:ss}"));
        text.AppendLine(string.Create(CultureInfo.InvariantCulture, $"Places where the camera skipped frames: {gaps}"));
        text.AppendLine(string.Create(CultureInfo.InvariantCulture, $"Picture missing in total: {TimeSpan.FromSeconds(Math.Round(missing)):hh\\:mm\\:ss}"));
        if (gaps == 0 && unreadable.Count == 0) text.AppendLine().AppendLine("No skipped frames were found.");
        if (lines.Count > 0)
        {
            text.AppendLine().AppendLine("Where (time of day, how long, clip):");
            foreach (var line in lines) text.AppendLine(line);
        }
        if (unreadable.Count > 0)
        {
            text.AppendLine().AppendLine("Clips that could not be read:");
            foreach (var line in unreadable) text.AppendLine(line);
        }
        return text.ToString();
    }
}
