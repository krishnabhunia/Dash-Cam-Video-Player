using System.Buffers.Binary;
using System.Text;
using DashCamVideoPlayer.Core;
using Xunit;

namespace DashCamVideoPlayer.Core.Tests;

/// <summary>A small card on disk, laid out like the Qubo dashcam's folder.</summary>
internal sealed class SampleCard : IDisposable
{
    public static readonly TimeZoneInfo India = TimeZoneInfo.CreateCustomTimeZone("IST", TimeSpan.FromMinutes(330), "IST", "IST");
    public string Root { get; } = Path.Combine(Path.GetTempPath(), "dcvp-tests-" + Guid.NewGuid().ToString("N"));

    /// <summary>Unix seconds for a time on 4 Dec 2026 in India.</summary>
    public static long At(int hour, int minute, int second = 0, int day = 4, int month = 12, int year = 2026) =>
        new DateTimeOffset(year, month, day, hour, minute, second, India.BaseUtcOffset).ToUnixTimeSeconds();

    public string Add(Camera camera, ClipKind kind, StreamKind stream, long start, int bytes = 10)
    {
        var local = TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeSeconds(start), India);
        var letter = camera == Camera.Rear ? "L" : stream == StreamKind.Preview ? ".M" : "H";
        var folder = kind == ClipKind.Emergency
            ? Path.Combine(Root, "Emergency", camera.ToString())
            : Path.Combine(Root, "Rec", camera.ToString(), local.ToString("dd-MMM-yyyy", System.Globalization.CultureInfo.InvariantCulture));
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, $"{letter}{local:HHmm}_{start}.mp4");
        File.WriteAllBytes(path, new byte[bytes]);
        return path;
    }

    /// <summary>Front (full and preview) and rear clips for one minute.</summary>
    public void Minute(long start, ClipKind kind = ClipKind.Normal, bool rear = true)
    {
        Add(Camera.Front, kind, StreamKind.Full, start, 30);
        Add(Camera.Front, kind, StreamKind.Preview, start, 10);
        if (rear) Add(Camera.Rear, kind, StreamKind.Full, start, 20);
    }

    /// <summary>
    /// A day like the real card: a drive 11:05–11:10 with an emergency minute at 11:07, a 14-minute break,
    /// and a second drive 11:24–11:26 whose last minute has no rear clip.
    /// </summary>
    public static SampleCard Typical()
    {
        var card = new SampleCard();
        card.Minute(At(11, 5));
        card.Minute(At(11, 6));
        card.Minute(At(11, 7, 2), ClipKind.Emergency);
        card.Minute(At(11, 8, 5));
        card.Minute(At(11, 9, 6));
        card.Minute(At(11, 24));
        card.Minute(At(11, 25), rear: false);
        return card;
    }

    public CardIndex Index(int tripBreakMinutes = 3) => new(CardScanner.Scan(Root), India, tripBreakMinutes);
    public DayTimeline Day() => Index().Day(new DateOnly(2026, 12, 4));

    public void Dispose()
    {
        try { Directory.Delete(Root, recursive: true); } catch (IOException) { }
    }
}

internal sealed class FakeEngine : IPlayerEngine
{
    public List<string> Opened { get; } = new();
    public string? Path { get; private set; }
    public bool Playing { get; private set; }
    public bool Stopped { get; private set; }
    public double Position { get; set; }
    public double Rate { get; set; } = 1;
    public event Action? Ended;
    public event Action<string>? Failed;

    public void Open(string path, double startSeconds) { Path = path; Opened.Add(path); Position = startSeconds; Playing = true; Stopped = false; }
    public void Play() => Playing = true;
    public void Pause() => Playing = false;
    public void Stop() { Playing = false; Stopped = true; }
    public void Seek(double seconds) => Position = seconds;
    public void End() => Ended?.Invoke();
    public void Fail() => Failed?.Invoke("damaged");
    public void Dispose() { }
}

public class ClipNameTests
{
    [Theory]
    [InlineData("H1126_1796277404.mp4", Camera.Front, StreamKind.Full, 1796277404)]
    [InlineData(".M1126_1796277404.mp4", Camera.Front, StreamKind.Preview, 1796277404)]
    [InlineData("L0736_1796436386.MP4", Camera.Rear, StreamKind.Full, 1796436386)]
    public void Reads_camera_stream_and_start(string name, Camera camera, StreamKind stream, long start)
    {
        Assert.True(ClipName.TryParse(name, out var c, out var s, out var t));
        Assert.Equal((camera, stream, start), (c, s, t));
    }

    [Theory]
    [InlineData("._H1226_1791097012.mp4")]
    [InlineData("H1126_1796277404.bin")]
    [InlineData("X1126_1796277404.mp4")]
    [InlineData("H126_1796277404.mp4")]
    [InlineData("H1126-1796277404.mp4")]
    [InlineData("H1126_17962.mp4")]
    [InlineData("03-Dec-2026_DB.bin")]
    public void Refuses_other_files(string name) => Assert.False(ClipName.TryParse(name, out _, out _, out _));
}

public class CardScannerTests
{
    [Fact]
    public void Finds_every_clip_and_ignores_the_rest()
    {
        using var sample = SampleCard.Typical();
        var front = Path.Combine(sample.Root, "Rec", "Front", "04-Dec-2026");
        File.WriteAllBytes(Path.Combine(front, "04-Dec-2026_DB.bin"), new byte[4]);
        File.WriteAllBytes(Path.Combine(front, "._H1105_1.mp4"), new byte[4]);
        File.WriteAllBytes(Path.Combine(front, "L1105_1796362500.mp4"), new byte[4]); // a rear name in the front folder
        File.WriteAllBytes(Path.Combine(front, "H1111_1796362700.mp4"), Array.Empty<byte>()); // empty file
        File.WriteAllBytes(Path.Combine(sample.Root, "Rec", "Rear", "03-Oct-2026"), new byte[4]); // a file where a folder belongs
        Directory.CreateDirectory(Path.Combine(sample.Root, "Rec", "Front", "04-Dec-2026", "GPS"));

        var card = CardScanner.Scan(sample.Root);

        Assert.Equal(7 * 2 + 6, card.Clips.Count);
        Assert.Equal(1, card.EmergencyCount);
        Assert.True(card.HasRear);
    }

    [Fact]
    public void Resolves_the_folder_from_one_or_two_levels_above()
    {
        using var sample = SampleCard.Typical();
        var drive = Path.Combine(Path.GetTempPath(), "dcvp-drive-" + Guid.NewGuid().ToString("N"));
        try
        {
            var card = Path.Combine(drive, "QUBO", "90FA22");
            Directory.CreateDirectory(Path.Combine(card, "Rec", "Front"));
            Assert.Equal(card, CardScanner.Resolve(card));
            Assert.Equal(card, CardScanner.Resolve(Path.Combine(drive, "QUBO")));
            Assert.Equal(card, CardScanner.Resolve(drive));
            Assert.Null(CardScanner.Resolve(Path.Combine(drive, "missing")));
            Assert.Null(CardScanner.Resolve(Path.Combine(card, "Rec")));
            Assert.Null(CardScanner.Resolve("  "));
        }
        finally
        {
            Directory.Delete(drive, recursive: true);
        }
    }
}

public class TimelineTests
{
    [Fact]
    public void Emergency_minutes_sit_in_their_place_in_the_drive()
    {
        using var sample = SampleCard.Typical();
        var day = sample.Day();

        Assert.Equal(7, day.Moments.Count);
        Assert.Equal(new[] { false, false, true, false, false, false, false }, day.Moments.Select(m => m.IsEmergency));
        Assert.All(day.Moments.Take(6), m => Assert.NotNull(m.Rear));
        Assert.Null(day.Moments[6].Rear);
        Assert.Equal(60, day.Moments[0].Seconds);
        Assert.Equal(62, day.Moments[1].Seconds); // up to the start of the emergency clip
        Assert.Equal(60, day.Moments[4].Seconds); // nothing follows within 90 seconds
    }

    [Fact]
    public void A_break_of_three_minutes_starts_a_new_trip()
    {
        using var sample = SampleCard.Typical();
        var day = sample.Day();

        Assert.Equal(2, day.Trips.Count);
        Assert.Equal((0, 4), (day.Trips[0].First, day.Trips[0].Last));
        Assert.Equal((5, 6), (day.Trips[1].First, day.Trips[1].Last));
        Assert.Equal(SampleCard.At(11, 5), day.Trips[0].StartUnix);
        Assert.Equal(SampleCard.At(11, 10, 6), day.Trips[0].EndUnix);
        Assert.Equal(2, day.TripOf(5)!.Number);
        // With a 20-minute break setting the whole day is one trip.
        Assert.Single(sample.Index(20).Day(new DateOnly(2026, 12, 4)).Trips);
    }

    [Fact]
    public void Emergency_clips_recorded_back_to_back_are_one_event()
    {
        using var sample = new SampleCard();
        sample.Minute(SampleCard.At(11, 52, 24));
        sample.Minute(SampleCard.At(11, 53, 22), ClipKind.Emergency);
        sample.Minute(SampleCard.At(11, 54, 25), ClipKind.Emergency);
        sample.Minute(SampleCard.At(11, 55, 28));
        sample.Minute(SampleCard.At(11, 56, 30), ClipKind.Emergency);
        var day = sample.Day();

        Assert.Equal(2, day.Emergencies.Count);
        Assert.Equal((1, 2), (day.Emergencies[0].First, day.Emergencies[0].Last));
        Assert.Equal((4, 4), (day.Emergencies[1].First, day.Emergencies[1].Last));
        Assert.Equal(3, day.EmergencyClipCount);
        Assert.Single(day.Trips);
    }

    [Fact]
    public void A_time_becomes_a_clip_and_seconds_into_it()
    {
        using var sample = SampleCard.Typical();
        var day = sample.Day();

        Assert.Equal((0, 0d), day.Locate(SampleCard.At(9, 0)));
        Assert.Equal((1, 30d), day.Locate(SampleCard.At(11, 6, 30)));
        Assert.Equal((2, 0d), day.Locate(SampleCard.At(11, 7, 2)));
        Assert.Equal((5, 0d), day.Locate(SampleCard.At(11, 15))); // in the break: the next clip
        Assert.Equal((6, 0d), day.Locate(SampleCard.At(23, 0)));
        Assert.Equal(new DateTime(2026, 12, 4, 11, 5, 0), day.Local(day.StartUnix));
        Assert.Equal(SampleCard.At(13, 47), day.Unix(new TimeOnly(13, 47)));
    }

    [Fact]
    public void A_rear_clip_pairs_with_the_front_clip_that_started_with_it()
    {
        using var sample = new SampleCard();
        var start = SampleCard.At(8, 0);
        sample.Add(Camera.Front, ClipKind.Normal, StreamKind.Full, start);
        sample.Add(Camera.Rear, ClipKind.Normal, StreamKind.Full, start + 2);
        sample.Add(Camera.Rear, ClipKind.Normal, StreamKind.Full, start + 200); // a rear clip on its own
        var day = sample.Day();

        Assert.Equal(2, day.Moments.Count);
        Assert.NotNull(day.Moments[0].Front);
        Assert.NotNull(day.Moments[0].Rear);
        Assert.Null(day.Moments[1].Front);
        Assert.NotNull(day.Moments[1].ClipFor(Camera.Rear, StreamKind.Full));
        Assert.Null(day.Moments[1].ClipFor(Camera.Front, StreamKind.Full));
    }

    [Fact]
    public void Preview_is_used_only_when_asked_or_when_the_full_clip_is_missing()
    {
        using var sample = new SampleCard();
        sample.Minute(SampleCard.At(8, 0));
        sample.Add(Camera.Front, ClipKind.Normal, StreamKind.Preview, SampleCard.At(8, 1));
        var day = sample.Day();

        Assert.EndsWith("H0800_" + SampleCard.At(8, 0) + ".mp4", day.Moments[0].ClipFor(Camera.Front, StreamKind.Full)!.Path);
        Assert.Contains(".M0800_", day.Moments[0].ClipFor(Camera.Front, StreamKind.Preview)!.Path);
        Assert.Contains(".M0801_", day.Moments[1].ClipFor(Camera.Front, StreamKind.Full)!.Path);
    }

    [Fact]
    public void Days_follow_the_local_date_and_old_single_days_are_odd_dates()
    {
        using var sample = SampleCard.Typical();
        // 5 Dec 2026 00:30 in India is still 4 Dec in UTC.
        sample.Minute(SampleCard.At(0, 30, day: 5));
        sample.Minute(SampleCard.At(10, 0, day: 30, month: 8));
        sample.Minute(SampleCard.At(21, 17, day: 3, month: 4, year: 2024));
        sample.Minute(SampleCard.At(9, 0, day: 16, month: 7, year: 2025), ClipKind.Emergency);
        var index = sample.Index();

        Assert.Equal(new[] { "2026-12-05", "2026-12-04", "2026-08-30", "2025-07-16", "2024-04-03" },
            index.Days.Select(d => d.Date.ToString("yyyy-MM-dd")));
        Assert.Equal(new[] { false, false, false, true, true }, index.Days.Select(d => d.OddDate));
        Assert.Equal(new DateOnly(2026, 12, 5), index.LatestDay);
        Assert.Equal(7, index.Days[1].Clips);
        Assert.Equal(1, index.Days[1].EmergencyClips);
        Assert.True(index.Has(new DateOnly(2025, 7, 16)));
        Assert.True(index.Day(new DateOnly(2000, 1, 1)).IsEmpty);
    }
}

public class PlayerControllerTests
{
    private static (PlayerController Player, FakeEngine Engine, DayTimeline Day) Loaded(SampleCard sample, bool play = true)
    {
        var engine = new FakeEngine();
        var player = new PlayerController(engine);
        var day = sample.Day();
        player.Load(day, Camera.Front, StreamKind.Full, play);
        return (player, engine, day);
    }

    [Fact]
    public void Plays_the_next_clip_when_one_ends_including_emergency_clips()
    {
        using var sample = SampleCard.Typical();
        var (player, engine, day) = Loaded(sample);

        Assert.Equal(day.Moments[0].Front!.Path, engine.Path);
        Assert.True(player.IsPlaying);
        engine.End();
        engine.End();
        Assert.Equal(2, player.MomentIndex);
        Assert.Contains(Path.Combine("Emergency", "Front"), engine.Path);
        Assert.True(player.Current!.IsEmergency);
    }

    [Fact]
    public void Switching_camera_keeps_the_same_moment_of_the_drive()
    {
        using var sample = SampleCard.Typical();
        var (player, engine, day) = Loaded(sample);
        engine.End();
        engine.Position = 23.5;

        player.SetCamera(Camera.Rear);

        Assert.Equal(day.Moments[1].Rear!.Path, engine.Path);
        Assert.Equal(23.5, engine.Position);
        Assert.Equal(day.Moments[1].StartUnix + 23.5, player.NowUnix);
        player.SetCamera(Camera.Front);
        Assert.Equal(day.Moments[1].Front!.Path, engine.Path);
        Assert.Equal(23.5, engine.Position);
    }

    [Fact]
    public void A_minute_without_a_rear_clip_says_so_and_keeps_the_place()
    {
        using var sample = SampleCard.Typical();
        var (player, engine, day) = Loaded(sample);
        player.GoTo(SampleCard.At(11, 25, 10));
        Assert.Equal(6, player.MomentIndex);

        player.SetCamera(Camera.Rear);

        Assert.Equal(PlayerNote.NoRear, player.Note);
        Assert.True(engine.Stopped);
        Assert.False(player.IsPlaying);
        player.SetCamera(Camera.Front);
        Assert.Equal(PlayerNote.None, player.Note);
        Assert.Equal(day.Moments[6].Front!.Path, engine.Path);
    }

    [Fact]
    public void Go_to_time_opens_the_right_clip_at_the_right_second()
    {
        using var sample = SampleCard.Typical();
        var (player, engine, day) = Loaded(sample, play: false);

        Assert.False(engine.Playing);
        player.GoTo(SampleCard.At(11, 8, 45));
        Assert.Equal(day.Moments[3].Front!.Path, engine.Path);
        Assert.Equal(40, engine.Position);
        Assert.False(engine.Playing); // stays paused
        player.Skip(10);
        Assert.Equal(50, engine.Position);
        player.Skip(20); // into the next clip
        Assert.Equal(4, player.MomentIndex);
        Assert.Equal(9, engine.Position);
        player.TogglePlay();
        Assert.True(engine.Playing);
    }

    [Fact]
    public void Trips_and_emergencies_can_be_jumped_to()
    {
        using var sample = SampleCard.Typical();
        var (player, engine, _) = Loaded(sample);

        player.NextEmergency();
        Assert.Equal(2, player.MomentIndex);
        player.NextEmergency(); // there is no other one
        Assert.Equal(2, player.MomentIndex);
        player.NextTrip();
        Assert.Equal(5, player.MomentIndex);
        player.NextTrip(); // already the last trip
        Assert.Equal(5, player.MomentIndex);
        engine.End();
        Assert.Equal(6, player.MomentIndex);
        player.PreviousTrip(); // first back to the start of this trip
        Assert.Equal(5, player.MomentIndex);
        engine.Position = 0;
        player.PreviousTrip();
        Assert.Equal(0, player.MomentIndex);
    }

    [Fact]
    public void The_end_of_a_trip_stops_only_when_asked_and_the_day_ends_with_a_note()
    {
        using var sample = SampleCard.Typical();
        var (player, engine, _) = Loaded(sample);
        player.GoToMoment(4);
        player.ContinueToNextTrip = false;
        engine.End();
        Assert.Equal(PlayerNote.EndOfTrip, player.Note);
        Assert.Equal(5, player.MomentIndex);
        Assert.False(player.IsPlaying);

        player.TogglePlay();
        Assert.True(player.IsPlaying);
        Assert.Equal(PlayerNote.None, player.Note);
        player.ContinueToNextTrip = true;
        engine.End();
        engine.End();
        Assert.Equal(PlayerNote.EndOfDay, player.Note);
        Assert.False(player.IsPlaying);
    }

    [Fact]
    public void A_damaged_clip_is_skipped_and_three_in_a_row_stop_playing()
    {
        using var sample = SampleCard.Typical();
        var (player, engine, day) = Loaded(sample);

        engine.Fail();
        Assert.Equal(1, player.MomentIndex);
        Assert.Equal(PlayerNote.ClipSkipped, player.Note);
        Assert.Equal(day.Moments[0].StartUnix, player.NoteUnix);
        Assert.True(player.IsPlaying);
        engine.End(); // a good clip in between
        engine.Fail();
        engine.Fail();
        Assert.True(player.IsPlaying);
        engine.Fail();
        Assert.False(player.IsPlaying);
        Assert.True(engine.Stopped);
    }

    [Fact]
    public void Speed_and_picture_are_applied()
    {
        using var sample = SampleCard.Typical();
        var (player, engine, day) = Loaded(sample);

        player.SetRate(4);
        Assert.Equal(4, engine.Rate);
        engine.End();
        Assert.Equal(4, engine.Rate); // kept for the next clip
        player.SetRate(3); // not offered
        Assert.Equal(1, engine.Rate);
        engine.Position = 12;
        player.SetPicture(StreamKind.Preview);
        Assert.Equal(day.Moments[1].FrontPreview!.Path, engine.Path);
        Assert.Equal(12, engine.Position);
    }
}

public class SavePlannerTests
{
    private static readonly SaveOptions InPlace = new(Front: true, Rear: true, EmergencyMode.InPlace, SaveQuality.Full, Chapters: true);

    [Fact]
    public void A_day_keeps_emergency_clips_in_their_place_with_chapters()
    {
        using var sample = SampleCard.Typical();
        var day = sample.Day();

        var jobs = SavePlanner.ForDay(day, InPlace);

        Assert.Equal(new[] { "2026-12-04_Front.mp4", "2026-12-04_Rear.mp4" }, jobs.Select(j => j.FileName));
        Assert.Equal(7, jobs[0].Clips.Count);
        Assert.Equal(6, jobs[1].Clips.Count); // one minute has no rear clip
        Assert.Equal(7 * 30, jobs[0].Bytes);
        Assert.Equal(new[] { "Trip 1 · 11:05", "Emergency 11:07", "Trip 1 · 11:08", "Trip 2 · 11:24" }, jobs[0].Chapters.Select(c => c.Title));
        Assert.Equal(new[] { 0, 2, 3, 5 }, jobs[0].Chapters.Select(c => c.FirstClip));
    }

    [Fact]
    public void Separate_files_and_emergency_only()
    {
        using var sample = SampleCard.Typical();
        var day = sample.Day();

        var separate = SavePlanner.ForDay(day, InPlace with { Emergency = EmergencyMode.Separate, Rear = false });
        Assert.Equal(new[] { "2026-12-04_Front.mp4", "2026-12-04_Front_Emergency.mp4" }, separate.Select(j => j.FileName));
        Assert.Equal(new[] { 6, 1 }, separate.Select(j => j.Clips.Count));

        var only = SavePlanner.ForDay(day, InPlace with { Emergency = EmergencyMode.Only });
        Assert.Equal(new[] { "2026-12-04_Front_Emergency.mp4", "2026-12-04_Rear_Emergency.mp4" }, only.Select(j => j.FileName));
    }

    [Fact]
    public void A_trip_a_stretch_of_time_and_the_other_qualities()
    {
        using var sample = SampleCard.Typical();
        var day = sample.Day();

        var trip = SavePlanner.ForTrip(day, day.Trips[1], InPlace with { Chapters = false });
        Assert.Equal(new[] { "2026-12-04_Trip2_1124-1126_Front.mp4", "2026-12-04_Trip2_1124-1126_Rear.mp4" }, trip.Select(j => j.FileName));
        Assert.Empty(trip[0].Chapters);
        Assert.Single(trip[1].Clips);

        var range = SavePlanner.ForRange(day, new TimeOnly(11, 6, 30), new TimeOnly(11, 8, 10), InPlace with { Rear = false });
        Assert.Equal("2026-12-04_1106-1108_Front.mp4", Assert.Single(range).FileName);
        Assert.Equal(3, range[0].Clips.Count); // whole clips: 11:06, the emergency minute and 11:08
        Assert.Empty(SavePlanner.ForRange(day, new TimeOnly(12, 0), new TimeOnly(13, 0), InPlace));
        Assert.Empty(SavePlanner.ForRange(day, new TimeOnly(11, 8), new TimeOnly(11, 6), InPlace));

        var preview = SavePlanner.ForDay(day, InPlace with { Quality = SaveQuality.Preview });
        Assert.Equal("2026-12-04_Front_Preview.mp4", Assert.Single(preview).FileName); // the preview exists for the front only
        Assert.All(preview[0].Clips, c => Assert.Equal(StreamKind.Preview, c.Stream));
        Assert.Equal("2026-12-04_Rear_Compact.mp4", SavePlanner.ForDay(day, InPlace with { Quality = SaveQuality.Compact })[1].FileName);
        Assert.Empty(SavePlanner.ForDay(day, InPlace with { Front = false, Rear = false }));
    }
}

public class FfmpegFilesTests
{
    [Fact]
    public void The_list_quotes_paths_safely()
    {
        var list = FfmpegFiles.ConcatList(new[] { @"E:\QUBO\90FA22\Rec\Front\04-Dec-2026\H1105_1.mp4", "/media/Krishna's card/L1105_1.mp4" });
        Assert.Equal("ffconcat version 1.0\nfile 'E:/QUBO/90FA22/Rec/Front/04-Dec-2026/H1105_1.mp4'\nfile '/media/Krishna'\\''s card/L1105_1.mp4'\n", list);
    }

    [Fact]
    public void Chapters_use_the_real_length_of_every_clip()
    {
        var text = FfmpegFiles.Metadata("04 Dec 2026 · Front", new[] { new Chapter("Trip 1 · 11:05", 0), new Chapter("Emergency 11:07", 2), new Chapter("Empty", 3) },
            new[] { 60.0, 62.5, 30.0 });
        Assert.Equal(";FFMETADATA1\ntitle=04 Dec 2026 · Front\n" +
            "[CHAPTER]\nTIMEBASE=1/1000\nSTART=0\nEND=122500\ntitle=Trip 1 · 11:05\n" +
            "[CHAPTER]\nTIMEBASE=1/1000\nSTART=122500\nEND=152500\ntitle=Emergency 11:07\n", text);
        Assert.Contains("title=a\\=b\\;c", FfmpegFiles.Metadata("a=b;c", Array.Empty<Chapter>(), Array.Empty<double>()));
    }

    [Fact]
    public void Full_quality_copies_and_compact_makes_a_1080p_picture()
    {
        var full = FfmpegFiles.Arguments("list.txt", "meta.txt", "out.mp4", SaveQuality.Full);
        Assert.Equal("-hide_banner -nostdin -y -f concat -safe 0 -i list.txt -i meta.txt -map_metadata 1 -map_chapters 1 -map 0:v:0 -map 0:a:0? -c copy -movflags +faststart -progress pipe:1 -nostats out.mp4",
            string.Join(' ', full));
        var compact = FfmpegFiles.Arguments("list.txt", null, "out.mp4", SaveQuality.Compact);
        Assert.Contains("scale=-2:1080", compact);
        Assert.Contains("libx264", compact);
        Assert.DoesNotContain("copy", compact);
        Assert.DoesNotContain("-map_chapters", compact);
    }

    [Fact]
    public void Progress_lines_are_read()
    {
        Assert.Equal(12.5, FfmpegFiles.ProgressSeconds("out_time_us=12500000"));
        Assert.Null(FfmpegFiles.ProgressSeconds("out_time_us=N/A"));
        Assert.Null(FfmpegFiles.ProgressSeconds("frame=100"));
    }
}

public class Mp4ReaderTests
{
    private static byte[] Box(string type, params byte[][] parts)
    {
        var size = 8 + parts.Sum(p => p.Length);
        var box = new byte[size];
        BinaryPrimitives.WriteUInt32BigEndian(box, (uint)size);
        Encoding.ASCII.GetBytes(type).CopyTo(box, 4);
        var at = 8;
        foreach (var part in parts) { part.CopyTo(box, at); at += part.Length; }
        return box;
    }

    private static byte[] U32(params uint[] values)
    {
        var bytes = new byte[values.Length * 4];
        for (var i = 0; i < values.Length; i++) BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(i * 4), values[i]);
        return bytes;
    }

    private static byte[] Track(string handler, uint scale, params uint[] stts) => Box("trak",
        Box("tkhd", new byte[20]),
        Box("mdia",
            Box("mdhd", U32(0, 0, 0, scale, 0)),
            Box("hdlr", U32(0, 0), Encoding.ASCII.GetBytes(handler), new byte[12]),
            Box("minf", Box("stbl", Box("stts", U32(0, (uint)(stts.Length / 2)), U32(stts))))));

    /// <summary>A clip as the camera writes it: sound first, then video, and unused zeros at the end.</summary>
    private static MemoryStream Clip(params uint[] videoStts) => new(Box("ftyp", new byte[8])
        .Concat(Box("mdat", new byte[100]))
        .Concat(Box("moov", Box("mvhd", U32(0, 0, 0, 1000, 64000)), Track("soun", 16000, 100, 1024), Track("vide", 90000, videoStts)))
        .Concat(new byte[64]).ToArray());

    [Fact]
    public void A_clean_clip_has_no_gaps()
    {
        var info = Mp4Reader.Read(Clip(1800, 3000));
        Assert.Equal(1800, info.VideoFrames);
        Assert.Empty(info.Gaps);
        Assert.Equal(64, info.Seconds); // the longer of the movie's and the video's length
    }

    [Fact]
    public void Pauses_between_frames_longer_than_half_a_second_are_gaps()
    {
        // 300 frames, a 6-second pause, 30 frames, a 1-second pause, 60 frames and a long last frame.
        var info = Mp4Reader.Read(Clip(299, 3000, 1, 540000, 29, 3000, 1, 90000, 59, 3000, 1, 900000));
        Assert.Equal(390, info.VideoFrames);
        Assert.Equal(2, info.Gaps.Count);
        Assert.Equal(299 * 3000 / 90000.0, info.Gaps[0].AtSeconds, 3);
        Assert.Equal(6, info.Gaps[0].Seconds);
        Assert.Equal(1, info.Gaps[1].Seconds);
        Assert.Equal(7, info.MissingSeconds);
    }

    [Fact]
    public void A_sound_track_is_noticed()
    {
        Assert.True(Mp4Reader.Read(Clip(1800, 3000)).HasSound);
        var silent = new MemoryStream(Box("ftyp", new byte[8])
            .Concat(Box("moov", Box("mvhd", U32(0, 0, 0, 1000, 60000)), Track("vide", 90000, 1500, 3600))).ToArray());
        var info = Mp4Reader.Read(silent);
        Assert.False(info.HasSound);
        Assert.Equal(1500, info.VideoFrames);
    }

    [Fact]
    public void A_file_that_is_not_a_video_is_refused()
    {
        Assert.Throws<InvalidDataException>(() => Mp4Reader.Read(new MemoryStream(new byte[200])));
        Assert.Null(Mp4Reader.TryRead(Path.Combine(Path.GetTempPath(), "no-such-clip-" + Guid.NewGuid().ToString("N") + ".mp4")));
    }
}

public class FootageReportTests
{
    [Fact]
    public void Lists_every_gap_with_its_time_of_day()
    {
        using var sample = SampleCard.Typical();
        var day = sample.Day();
        var report = FootageReport.Build("Fri 04 Dec 2026 · Trip 1", day, day.Moments.Take(3).ToList(), Camera.Front, StreamKind.Full, clip =>
            clip.Path.Contains("H1106_") ? new Mp4Info(60, 900, new[] { new FrameGap(8.9, 5.9) })
            : clip.Path.Contains("Emergency") ? null
            : new Mp4Info(60, 1800, Array.Empty<FrameGap>()));

        Assert.Contains("Places where the camera skipped frames: 1", report);
        Assert.Contains("Picture missing in total: 00:00:06", report);
        Assert.Contains("11:06:08  no picture for 5.9 s  (H1106_", report);
        Assert.Contains("Clips that could not be read:", report);
        Assert.Contains("11:07:02  H1107_", report);
        Assert.Contains("Length checked: 00:02:00", report);
    }

    [Fact]
    public void Says_so_when_nothing_is_missing()
    {
        using var sample = SampleCard.Typical();
        var day = sample.Day();
        var report = FootageReport.Build("Day", day, day.Moments, Camera.Rear, StreamKind.Full, _ => new Mp4Info(60, 1500, Array.Empty<FrameGap>()));
        Assert.Contains("No skipped frames were found.", report);
        Assert.Contains("Camera: Rear", report);
    }
}

public class SettingsTests
{
    [Fact]
    public void Odd_values_fall_back_to_the_defaults_and_settings_survive_a_save()
    {
        var settings = new AppSettings { Theme = "Pink", TextSize = "Huge", TripBreakMinutes = 0, CardFolder = "  ", SaveQuality = (SaveQuality)9 }.Normalized();
        Assert.Equal(("Light", "Normal", 1, null, SaveQuality.Full), (settings.Theme, settings.TextSize, settings.TripBreakMinutes, settings.CardFolder, settings.SaveQuality));
        Assert.Equal(1.3, new AppSettings { TextSize = "Larger" }.TextScale);

        var path = Path.Combine(Path.GetTempPath(), "dcvp-settings-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var saved = new AppSettings { CardFolder = @"E:\QUBO\90FA22", StartCamera = Camera.Rear, SaveEmergency = EmergencyMode.Separate, Theme = "Dark", ShowOddDates = true };
            Assert.True(SettingsStore.Save(path, saved));
            Assert.Contains("\"StartCamera\": \"Rear\"", File.ReadAllText(path));
            var loaded = SettingsStore.Load(path);
            Assert.Equal((saved.CardFolder, saved.StartCamera, saved.SaveEmergency, saved.Theme, saved.ShowOddDates),
                (loaded.CardFolder, loaded.StartCamera, loaded.SaveEmergency, loaded.Theme, loaded.ShowOddDates));
            File.WriteAllText(path, "{ not json");
            Assert.Equal(new AppSettings().Theme, SettingsStore.Load(path).Theme);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
