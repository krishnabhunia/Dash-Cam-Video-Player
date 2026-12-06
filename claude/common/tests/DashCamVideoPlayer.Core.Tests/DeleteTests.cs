using System.Globalization;
using DashCamVideoPlayer.Core;
using Xunit;

namespace DashCamVideoPlayer.Core.Tests;

/// <summary>Pictures, parking clips and the camera's own files, added to a <see cref="SampleCard"/>.</summary>
internal static class SampleCardExtras
{
    private static string DayFolder(long unix) =>
        TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeSeconds(unix), SampleCard.India).ToString("dd-MMM-yyyy", CultureInfo.InvariantCulture);

    private static string Write(string path, int bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[bytes]);
        return path;
    }

    public static string Event(this SampleCard card, Camera camera, long unix, int number = 1, int bytes = 5) =>
        Write(Path.Combine(card.Root, "Event", camera.ToString(), DayFolder(unix), $"EVENT_{number:00}_{unix * 1000 + 345}.jpeg"), bytes);

    public static string Timelapse(this SampleCard card, Camera camera, long unix, int bytes = 4) =>
        Write(Path.Combine(card.Root, "Timelapse", camera.ToString(), DayFolder(unix), "DRIVE_MODE", "1", $"timelapse_{unix * 1000 + 933}.jpeg"), bytes);

    public static string Parking(this SampleCard card, Camera camera, long unix, int bytes = 7)
    {
        var local = TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeSeconds(unix), SampleCard.India);
        return Write(Path.Combine(card.Root, "Parking", camera.ToString(), DayFolder(unix), $"{(camera == Camera.Rear ? "L" : "H")}{local:HHmm}_{unix}.mp4"), bytes);
    }

    /// <summary>Files the camera keeps for itself. None of them may ever be deleted.</summary>
    public static IReadOnlyList<string> CameraFiles(this SampleCard card, long unix) => new[]
    {
        Write(Path.Combine(card.Root, "rootTableMain.bin"), 3),
        Write(Path.Combine(card.Root, "Event", "Rear", "odd.bin"), 3),
        Write(Path.Combine(card.Root, "Event", "Front", DayFolder(unix), DayFolder(unix) + "_EVENT.bin"), 3),
        Write(Path.Combine(card.Root, "Rec", "Front", DayFolder(unix), "04-Dec-2026_DB.bin"), 3),
        Write(Path.Combine(card.Root, "Rec", "Front", DayFolder(unix), "folderTable.bin"), 3),
        Write(Path.Combine(card.Root, "GPS", "G_1796277404.gps"), 3),
    };

    /// <summary>
    /// The typical day (4 Dec 2026: two trips, one emergency minute) plus 3 Dec, 1 Nov and an odd date in 2024,
    /// with pictures, a parking clip and the camera's own files.
    /// </summary>
    public static SampleCard Full()
    {
        var card = SampleCard.Typical();
        card.Minute(SampleCard.At(17, 25, day: 3));
        card.Minute(SampleCard.At(9, 0, day: 1, month: 11));
        card.Minute(SampleCard.At(9, 1, day: 1, month: 11));
        card.Minute(SampleCard.At(21, 17, day: 3, month: 4, year: 2024));
        card.Event(Camera.Front, SampleCard.At(11, 6));
        card.Event(Camera.Rear, SampleCard.At(11, 6));
        card.Timelapse(Camera.Front, SampleCard.At(11, 8));
        card.Parking(Camera.Front, SampleCard.At(2, 0));
        card.Timelapse(Camera.Rear, SampleCard.At(8, 0, day: 20, month: 8, year: 2024));
        card.CameraFiles(SampleCard.At(11, 5));
        return card;
    }

    public static DeleteList List(this SampleCard card) => new(CardScanner.Scan(card.Root), CardExtras.Scan(card.Root), SampleCard.India);

    public static int FileCount(this SampleCard card) => Directory.GetFiles(card.Root, "*", SearchOption.AllDirectories).Length;
}

public class CardExtrasTests
{
    [Fact]
    public void Reads_the_time_from_picture_names()
    {
        Assert.True(CardExtras.IsEventPicture("EVENT_02_1793352276522.jpeg", out var e));
        Assert.Equal(1793352276, e);
        Assert.True(CardExtras.IsTimelapsePicture("timelapse_1796436403933.jpeg", out var t));
        Assert.Equal(1796436403, t);
    }

    [Theory]
    [InlineData("01-Nov-2026_EVENT.bin")]
    [InlineData("BK_01-Nov-2026_EVENT.bin")]
    [InlineData("TI09F3~4.JPE")]
    [InlineData("EVENT_02_.jpeg")]
    [InlineData("EVENT_02_1793352276522.jpeg.bak")]
    [InlineData("timelapse_abc.jpeg")]
    public void Refuses_other_names(string name)
    {
        Assert.False(CardExtras.IsEventPicture(name, out _));
        Assert.False(CardExtras.IsTimelapsePicture(name, out _));
    }

    [Fact]
    public void Finds_pictures_and_parking_clips_and_skips_the_cameras_own_files()
    {
        using var card = SampleCardExtras.Full();
        var extras = CardExtras.Scan(card.Root);
        Assert.Equal(2, extras.Count(e => e.Thing == CardThing.Event));
        Assert.Equal(2, extras.Count(e => e.Thing == CardThing.Timelapse));
        Assert.Single(extras, e => e.Thing == CardThing.Parking);
        Assert.DoesNotContain(extras, e => e.Path.EndsWith(".bin", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(extras, e => e is { Thing: CardThing.Event, Camera: Camera.Rear });
    }
}

public class CardGuardTests
{
    [Fact]
    public void Allows_only_clips_and_pictures_in_the_recording_folders()
    {
        using var card = SampleCardExtras.Full();
        foreach (var clip in CardScanner.Scan(card.Root).Clips) Assert.True(CardGuard.MayDelete(card.Root, clip.Path), clip.Path);
        foreach (var extra in CardExtras.Scan(card.Root)) Assert.True(CardGuard.MayDelete(card.Root, extra.Path), extra.Path);
    }

    [Fact]
    public void Refuses_the_cameras_own_files_and_everything_else()
    {
        using var card = SampleCardExtras.Full();
        foreach (var own in card.CameraFiles(SampleCard.At(11, 5))) Assert.False(CardGuard.MayDelete(card.Root, own), own);
        var day = Path.Combine(card.Root, "Rec", "Front", "04-Dec-2026");
        Assert.False(CardGuard.MayDelete(card.Root, day)); // a folder
        Assert.False(CardGuard.MayDelete(card.Root, Path.Combine(day, "notes.txt")));
        Assert.False(CardGuard.MayDelete(card.Root, Path.Combine(card.Root, "Rec", "H1126_1796277404.mp4"))); // not under Front or Rear
        Assert.False(CardGuard.MayDelete(card.Root, Path.Combine(card.Root, "Other", "Front", "H1126_1796277404.mp4")));
        Assert.False(CardGuard.MayDelete(card.Root, Path.Combine(card.Root, "Event", "Front", "x", "H1126_1796277404.mp4"))); // a clip name in the picture folder
        Assert.False(CardGuard.MayDelete(card.Root, Path.Combine(day, "._H1126_1796277404.mp4")));
    }

    [Fact]
    public void Refuses_paths_outside_the_card()
    {
        using var card = SampleCardExtras.Full();
        var outside = Path.Combine(Path.GetDirectoryName(card.Root)!, "Rec", "Front", "x", "H1126_1796277404.mp4");
        Assert.False(CardGuard.MayDelete(card.Root, outside));
        Assert.False(CardGuard.MayDelete(card.Root, Path.Combine(card.Root, "Rec", "Front", "..", "..", "..", "Rec", "Front", "x", "H1126_1796277404.mp4")));
    }

    [Fact]
    public void Knows_when_a_folder_is_on_the_card()
    {
        using var card = SampleCardExtras.Full();
        Assert.True(CardGuard.IsOnCard(card.Root, card.Root));
        Assert.True(CardGuard.IsOnCard(card.Root, Path.Combine(card.Root, "Backup")));
        Assert.False(CardGuard.IsOnCard(card.Root, Path.Combine(Path.GetDirectoryName(card.Root)!, "Backup")));
    }
}

public class DeleteListTests
{
    private static readonly DateOnly Dec4 = new(2026, 12, 4);
    private static readonly DateOnly Dec3 = new(2026, 12, 3);
    private static readonly DateOnly Nov1 = new(2026, 11, 1);

    [Fact]
    public void Lists_every_day_newest_first_with_odd_dates()
    {
        using var card = SampleCardExtras.Full();
        var list = card.List();
        Assert.Equal(new[] { Dec4, Dec3, Nov1, new DateOnly(2024, 8, 20), new DateOnly(2024, 4, 3) }, list.Days.Select(d => d.Date));
        Assert.Equal(new[] { false, false, false, true, true }, list.Days.Select(d => d.OddDate));
        var day = list.Day(Dec4)!;
        Assert.Equal(6, day.NormalClips);
        Assert.Equal(1, day.EmergencyClips);
        Assert.Equal(3, day.Pictures);
        Assert.Equal(1, day.ParkingClips);
        // A day that has only a picture is listed too.
        Assert.True(list.Day(new DateOnly(2024, 8, 20))!.Timeline.IsEmpty);
    }

    [Fact]
    public void Nothing_ticked_gives_an_empty_plan()
    {
        using var card = SampleCardExtras.Full();
        Assert.True(card.List().Plan(new DeleteOptions()).IsEmpty);
    }

    [Fact]
    public void A_ticked_day_takes_its_normal_clips_and_keeps_the_emergency_clips()
    {
        using var card = SampleCardExtras.Full();
        var list = card.List();
        list.TickDay(Dec4, true);
        var plan = list.Plan(new DeleteOptions());
        Assert.Equal(6, plan.Clips);
        Assert.Equal(0, plan.Pictures);
        Assert.Equal(1, plan.KeptEmergencyClips);
        // Six minutes with front and preview, five of them with rear.
        Assert.Equal(6 + 6 + 5, plan.Items.Count);
        Assert.All(plan.Items, i => Assert.Equal(CardThing.Normal, i.Thing));
        Assert.DoesNotContain(plan.Items, i => i.Path.Contains("Emergency"));
        Assert.Equal(6 * 30 + 6 * 10 + 5 * 20, plan.Bytes);
        var line = Assert.Single(plan.Lines);
        Assert.Equal((Dec4, "whole day", 6), (line.Date, line.What, line.Clips));
    }

    [Fact]
    public void Emergency_clips_go_only_when_they_are_ticked()
    {
        using var card = SampleCardExtras.Full();
        var list = card.List();
        list.TickDay(Dec4, true);
        var plan = list.Plan(new DeleteOptions(Emergency: true));
        Assert.Equal(7, plan.Clips);
        Assert.Equal(0, plan.KeptEmergencyClips);
        Assert.Equal(3, plan.Items.Count(i => i.Thing == CardThing.Emergency));
        // Emergency clips alone: the normal ones stay.
        var only = list.Plan(new DeleteOptions(Normal: false, Emergency: true));
        Assert.Equal(1, only.Clips);
        Assert.All(only.Items, i => Assert.Equal(CardThing.Emergency, i.Thing));
    }

    [Fact]
    public void Cameras_and_previews_can_be_left_out()
    {
        using var card = SampleCardExtras.Full();
        var list = card.List();
        list.TickDay(Dec4, true);
        var rearOnly = list.Plan(new DeleteOptions(Front: false, Previews: false));
        Assert.Equal(5, rearOnly.Items.Count);
        Assert.All(rearOnly.Items, i => Assert.Equal(Camera.Rear, i.Camera));
        Assert.Equal(5, rearOnly.Clips); // the minute without a rear clip is not counted
        var previews = list.Plan(new DeleteOptions(Front: false, Rear: false));
        Assert.Equal(6, previews.Items.Count);
        Assert.All(previews.Items, i => Assert.True(i.Preview));
        Assert.True(list.Plan(new DeleteOptions(Front: false, Rear: false, Previews: false)).IsEmpty);
    }

    [Fact]
    public void Pictures_and_parking_clips_go_with_a_whole_day_when_their_kind_is_ticked()
    {
        using var card = SampleCardExtras.Full();
        var list = card.List();
        list.TickDay(Dec4, true);
        var plan = list.Plan(new DeleteOptions(Events: true, Timelapse: true, Parking: true));
        Assert.Equal(3, plan.Pictures);
        Assert.Equal(7, plan.Clips); // six normal clips and the parking clip
        Assert.Equal(2, plan.Items.Count(i => i.Thing == CardThing.Event));
        var events = list.Plan(new DeleteOptions(Normal: false, Events: true, Rear: false));
        var item = Assert.Single(events.Items);
        Assert.Equal((CardThing.Event, Camera.Front), (item.Thing, item.Camera));
    }

    [Fact]
    public void A_ticked_trip_takes_only_its_own_minutes()
    {
        using var card = SampleCardExtras.Full();
        var list = card.List();
        list.TickTrip(Dec4, 2, true);
        Assert.True(list.IsTripTicked(Dec4, 2));
        Assert.False(list.IsTripTicked(Dec4, 1));
        Assert.True(list.IsDayPartlyTicked(Dec4));
        var plan = list.Plan(new DeleteOptions(Events: true, Timelapse: true, Parking: true));
        Assert.Equal(2, plan.Clips);
        Assert.Equal(0, plan.Pictures); // pictures belong to the whole day
        Assert.Equal(2 + 2 + 1, plan.Items.Count);
        Assert.Equal("Trip 2", Assert.Single(plan.Lines).What);
        // The first trip holds the emergency minute: it is kept, and counted as kept.
        list.Clear();
        list.TickTrip(Dec4, 1, true);
        var first = list.Plan(new DeleteOptions());
        Assert.Equal((4, 1), (first.Clips, first.KeptEmergencyClips));
    }

    [Fact]
    public void Unticking_a_trip_of_a_ticked_day_leaves_the_other_trips_ticked()
    {
        using var card = SampleCardExtras.Full();
        var list = card.List();
        list.TickDay(Dec4, true);
        list.TickTrip(Dec4, 1, false);
        Assert.False(list.IsDayTicked(Dec4));
        Assert.False(list.IsTripTicked(Dec4, 1));
        Assert.True(list.IsTripTicked(Dec4, 2));
        list.TickDay(Dec4, false);
        Assert.False(list.AnyTicks);
        // Ticks for a day or trip that does not exist are ignored.
        list.TickDay(new DateOnly(2030, 1, 1), true);
        list.TickTrip(Dec4, 9, true);
        Assert.False(list.AnyTicks);
    }

    [Fact]
    public void Older_than_ticks_old_days_but_not_odd_dates()
    {
        using var card = SampleCardExtras.Full();
        var list = card.List();
        Assert.Equal(1, list.PickOlderThan(30, new DateOnly(2026, 12, 6)));
        Assert.True(list.IsDayTicked(Nov1));
        Assert.False(list.IsDayTicked(Dec3));
        Assert.False(list.IsDayTicked(new DateOnly(2024, 4, 3)));
        // A second press adds nothing.
        Assert.Equal(0, list.PickOlderThan(30, new DateOnly(2026, 12, 6)));
        Assert.Equal(2, list.PickOlderThan(0, new DateOnly(2026, 12, 6)));
    }

    [Fact]
    public void Keep_newest_ticks_the_rest()
    {
        using var card = SampleCardExtras.Full();
        var list = card.List();
        Assert.Equal(2, list.PickKeepNewest(1));
        Assert.False(list.IsDayTicked(Dec4));
        Assert.True(list.IsDayTicked(Dec3) && list.IsDayTicked(Nov1));
        Assert.False(list.IsDayTicked(new DateOnly(2024, 4, 3)));
    }

    [Fact]
    public void Odd_dates_tick_only_the_odd_days()
    {
        using var card = SampleCardExtras.Full();
        var list = card.List();
        Assert.Equal(2, list.PickOddDates());
        Assert.True(list.IsDayTicked(new DateOnly(2024, 4, 3)) && list.IsDayTicked(new DateOnly(2024, 8, 20)));
        Assert.False(list.IsDayTicked(Nov1));
        // The day with only a timelapse picture adds nothing unless that kind is ticked.
        Assert.Single(list.Plan(new DeleteOptions()).Lines);
        Assert.Equal(2, list.Plan(new DeleteOptions(Timelapse: true)).Lines.Count);
    }

    [Fact]
    public void Free_up_ticks_the_oldest_days_until_enough_is_ticked()
    {
        using var card = SampleCardExtras.Full();
        var list = card.List();
        // 1 Nov holds two minutes: 2 × (30 + 10 + 20) = 120 bytes; 3 Dec holds one: 60 bytes.
        Assert.Equal(1, list.PickFreeUp(100 / 1e9, new DeleteOptions()));
        Assert.True(list.IsDayTicked(Nov1));
        Assert.False(list.IsDayTicked(Dec3));
        Assert.Equal(1, list.PickFreeUp(150 / 1e9, new DeleteOptions()));
        Assert.True(list.IsDayTicked(Dec3));
        Assert.False(list.IsDayTicked(Dec4));
        // Asking for more than the card holds ticks every normal day and stops.
        Assert.Equal(1, list.PickFreeUp(1, new DeleteOptions()));
        Assert.False(list.IsDayTicked(new DateOnly(2024, 4, 3)));
    }

    [Fact]
    public void Saved_ticks_the_trips_the_save_folder_holds_for_every_camera()
    {
        using var card = SampleCardExtras.Full();
        var list = card.List();
        var day = list.Day(Dec4)!.Timeline;
        string Name(Trip trip, string camera) => $"2026-12-04_Trip{trip.Number}_{day.Local(trip.StartUnix):HHmm}-{day.Local(trip.EndUnix):HHmm}_{camera}.mp4";
        var saved = new[] { Name(day.Trips[0], "Front"), Name(day.Trips[1], "Front"), Name(day.Trips[1], "Rear") }
            .Select(SavedVideos.Parse).OfType<SavedVideo>().ToList();
        // The first trip has rear clips but only its Front video is saved: it is not ticked.
        Assert.Equal(1, list.PickSaved(saved));
        Assert.True(list.IsTripTicked(Dec4, 2));
        Assert.False(list.IsTripTicked(Dec4, 1));
        Assert.False(list.IsDayTicked(Dec4));
    }
}

public class SavedVideosTests
{
    [Theory]
    [InlineData("2026-12-04_Front.mp4", null, null, Camera.Front, false, false)]
    [InlineData("2026-12-04_Rear (2).mp4", null, null, Camera.Rear, false, false)]
    [InlineData("2026-12-04_Trip2_1345-1558_Rear.mp4", "13:45", "15:58", Camera.Rear, false, false)]
    [InlineData("2026-12-04_1345-1430_Front_Compact.mp4", "13:45", "14:30", Camera.Front, false, false)]
    [InlineData("2026-12-04_Front_Emergency.mp4", null, null, Camera.Front, true, false)]
    [InlineData("2026-12-04_Front_Preview.mp4", null, null, Camera.Front, false, true)]
    public void Reads_the_names_the_save_window_gives(string name, string? from, string? to, Camera camera, bool emergency, bool preview)
    {
        var video = SavedVideos.Parse(name);
        Assert.NotNull(video);
        Assert.Equal(new DateOnly(2026, 12, 4), video.Date);
        Assert.Equal(from is null ? null : TimeOnly.Parse(from, CultureInfo.InvariantCulture), video.From);
        Assert.Equal(to is null ? null : TimeOnly.Parse(to, CultureInfo.InvariantCulture), video.To);
        Assert.Equal((camera, emergency, preview), (video.Camera, video.EmergencyOnly, video.Preview));
    }

    [Theory]
    [InlineData("2026-12-04_report.txt")]
    [InlineData("~saving-2026-12-04_Front.mp4")]
    [InlineData("2026-12-04_1345-2560_Front.mp4")]
    [InlineData("holiday.mp4")]
    [InlineData("2026-12-04 110501 Front.png")]
    public void Ignores_other_files(string name) => Assert.Null(SavedVideos.Parse(name));

    [Fact]
    public void A_trip_is_saved_only_by_full_size_videos_that_cover_it()
    {
        using var card = SampleCard.Typical();
        var day = card.Day();
        var second = day.Trips[1]; // 11:24 to 11:26, front only in its last minute
        IReadOnlyList<SavedVideo> Videos(params string[] names) => names.Select(SavedVideos.Parse).OfType<SavedVideo>().ToList();

        Assert.True(SavedVideos.Covers(Videos("2026-12-04_Front.mp4", "2026-12-04_Rear.mp4"), day, second));
        Assert.True(SavedVideos.Covers(Videos("2026-12-04_1100-1200_Front.mp4", "2026-12-04_1120-1130_Rear_Compact.mp4"), day, second));
        Assert.False(SavedVideos.Covers(Videos("2026-12-04_Front.mp4"), day, second)); // the rear clips are not saved
        Assert.False(SavedVideos.Covers(Videos("2026-12-04_1125-1200_Front.mp4", "2026-12-04_Rear.mp4"), day, second)); // starts too late
        Assert.False(SavedVideos.Covers(Videos("2026-12-04_Front_Preview.mp4", "2026-12-04_Rear.mp4"), day, second));
        Assert.False(SavedVideos.Covers(Videos("2026-12-04_Front_Emergency.mp4", "2026-12-04_Rear_Emergency.mp4"), day, second));
        Assert.False(SavedVideos.Covers(Videos("2026-12-03_Front.mp4", "2026-12-03_Rear.mp4"), day, second));
    }
}

public class CardDeleterTests
{
    private static readonly DateOnly Dec4 = new(2026, 12, 4);
    private static readonly DateTime Now = new(2026, 12, 6, 19, 11, 0);

    private static string Temp() => Path.Combine(Path.GetTempPath(), "dcvp-tests-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void Deletes_exactly_the_plan_and_leaves_everything_else()
    {
        using var card = SampleCardExtras.Full();
        var lists = Temp();
        try
        {
            var list = card.List();
            list.TickDay(Dec4, true);
            var plan = list.Plan(new DeleteOptions());
            var before = card.FileCount();
            var folders = Directory.GetDirectories(card.Root, "*", SearchOption.AllDirectories).Length;
            var seen = new List<DeleteProgress>();
            var result = CardDeleter.Run(new DeleteRequest(card.Root, plan.Items, null, lists), new Inline(seen.Add), CancellationToken.None, Now);

            Assert.True(result.Complete);
            Assert.Equal(17, result.Deleted.Count);
            Assert.Equal(plan.Bytes, result.Bytes);
            Assert.Empty(result.Failures);
            Assert.False(result.Stopped || result.CardGone || result.Locked);
            Assert.Equal(before - 17, card.FileCount());
            Assert.All(plan.Items, i => Assert.False(File.Exists(i.Path)));
            Assert.Equal(17, seen.Count);
            Assert.Equal((17, 17), (seen[^1].Number, seen[^1].Total));
            // Folders stay, and so do the emergency clips, the pictures and the camera's own files.
            Assert.Equal(folders, Directory.GetDirectories(card.Root, "*", SearchOption.AllDirectories).Length);
            Assert.Equal(3, Directory.GetFiles(Path.Combine(card.Root, "Emergency"), "*.mp4", SearchOption.AllDirectories).Length);
            Assert.Equal(2, Directory.GetFiles(Path.Combine(card.Root, "Event"), "*.jpeg", SearchOption.AllDirectories).Length);
            Assert.All(card.CameraFiles(SampleCard.At(11, 5)), own => Assert.True(File.Exists(own)));
            // The other days are untouched.
            var after = card.List();
            Assert.Equal(0, after.Day(Dec4)!.NormalClips);
            Assert.Equal(1, after.Day(Dec4)!.EmergencyClips);
            Assert.Equal(2, after.Day(new DateOnly(2026, 11, 1))!.NormalClips);

            Assert.Equal(Path.Combine(lists, "Deleted 2026-12-06 1911.txt"), result.ListFile);
            var text = File.ReadAllText(result.ListFile!);
            Assert.Contains("Deleted: 17 of 17 files", text);
            Assert.Contains(Path.Combine("Rec", "Front", "04-Dec-2026"), text);
            Assert.DoesNotContain("Not deleted", text);
        }
        finally
        {
            if (Directory.Exists(lists)) Directory.Delete(lists, true);
        }
    }

    [Fact]
    public void Copies_first_when_asked_and_keeps_the_cards_folders_in_the_copy()
    {
        using var card = SampleCardExtras.Full();
        var copy = Temp();
        try
        {
            var list = card.List();
            list.TickTrip(Dec4, 2, true);
            var plan = list.Plan(new DeleteOptions());
            var sizes = plan.Items.ToDictionary(i => i.Path, i => i.Size);
            var result = CardDeleter.Run(new DeleteRequest(card.Root, plan.Items, copy, null), null, CancellationToken.None, Now);
            Assert.True(result.Complete);
            Assert.Equal(5, result.Copied);
            Assert.Null(result.ListFile);
            foreach (var item in plan.Items)
            {
                var target = CardDeleter.CopyPath(card.Root, item.Path, copy);
                Assert.True(File.Exists(target), target);
                Assert.Equal(sizes[item.Path], new FileInfo(target).Length);
                Assert.False(File.Exists(item.Path));
            }
            Assert.Empty(Directory.GetFiles(copy, "*.copying", SearchOption.AllDirectories));
            Assert.True(Directory.Exists(Path.Combine(copy, "Rec", "Front", "04-Dec-2026")));
        }
        finally
        {
            if (Directory.Exists(copy)) Directory.Delete(copy, true);
        }
    }

    [Fact]
    public void A_copy_folder_on_the_card_is_refused_before_anything_is_deleted()
    {
        using var card = SampleCardExtras.Full();
        var list = card.List();
        list.TickDay(Dec4, true);
        var plan = list.Plan(new DeleteOptions());
        var before = card.FileCount();
        Assert.Throws<ArgumentException>(() => CardDeleter.Run(new DeleteRequest(card.Root, plan.Items, Path.Combine(card.Root, "Backup"), null), null, CancellationToken.None, Now));
        Assert.Equal(before, card.FileCount());
    }

    [Fact]
    public void A_file_that_cannot_be_copied_is_not_deleted()
    {
        using var card = SampleCardExtras.Full();
        var copy = Temp();
        try
        {
            var list = card.List();
            list.TickTrip(Dec4, 2, true);
            var plan = list.Plan(new DeleteOptions());
            // A folder sits where the first file's copy should go.
            Directory.CreateDirectory(CardDeleter.CopyPath(card.Root, plan.Items[0].Path, copy) + ".copying");
            var result = CardDeleter.Run(new DeleteRequest(card.Root, plan.Items, copy, null), null, CancellationToken.None, Now);
            var failure = Assert.Single(result.Failures);
            Assert.Equal(plan.Items[0].Path, failure.Item.Path);
            Assert.Contains("not deleted", failure.Reason);
            Assert.True(File.Exists(plan.Items[0].Path));
            Assert.Equal(plan.Items.Count - 1, result.Deleted.Count);
        }
        finally
        {
            if (Directory.Exists(copy)) Directory.Delete(copy, true);
        }
    }

    [Fact]
    public void Stop_leaves_the_files_not_yet_reached()
    {
        using var card = SampleCardExtras.Full();
        var lists = Temp();
        try
        {
            var list = card.List();
            list.TickDay(Dec4, true);
            var plan = list.Plan(new DeleteOptions());
            using var stop = new CancellationTokenSource();
            var progress = new Inline(p => { if (p.Number == 4) stop.Cancel(); });
            var result = CardDeleter.Run(new DeleteRequest(card.Root, plan.Items, null, lists), progress, stop.Token, Now);
            Assert.True(result.Stopped);
            Assert.Equal(4, result.Deleted.Count);
            Assert.Equal(13, result.NotReached);
            Assert.False(result.Complete);
            Assert.Equal(13, plan.Items.Count(i => File.Exists(i.Path)));
            var text = File.ReadAllText(result.ListFile!);
            Assert.Contains("Not reached: 13 files", text);
            Assert.Contains("stopped with the Stop button", text);
        }
        finally
        {
            if (Directory.Exists(lists)) Directory.Delete(lists, true);
        }
    }

    [Fact]
    public void Anything_that_is_not_a_recording_is_refused_even_inside_a_plan()
    {
        using var card = SampleCardExtras.Full();
        var outside = Temp();
        Directory.CreateDirectory(outside);
        var stranger = Path.Combine(outside, "H1126_1796277404.mp4");
        File.WriteAllBytes(stranger, new byte[3]);
        try
        {
            var own = card.CameraFiles(SampleCard.At(11, 5));
            var items = own.Append(stranger).Append(Path.Combine(card.Root, "Rec", "Front", "04-Dec-2026"))
                .Select(p => new DeleteItem(p, 3, CardThing.Normal, Camera.Front, false, Dec4, 0)).ToList();
            var before = card.FileCount();
            var result = CardDeleter.Run(new DeleteRequest(card.Root, items, null, null), null, CancellationToken.None, Now);
            Assert.Empty(result.Deleted);
            Assert.Equal(items.Count, result.Failures.Count);
            Assert.All(result.Failures, f => Assert.Equal(CardDeleter.NotARecording, f.Reason));
            Assert.Equal(before, card.FileCount());
            Assert.True(File.Exists(stranger));
        }
        finally
        {
            Directory.Delete(outside, true);
        }
    }

    [Fact]
    public void A_file_that_is_already_gone_is_reported_and_the_rest_is_deleted()
    {
        using var card = SampleCardExtras.Full();
        var list = card.List();
        list.TickTrip(Dec4, 2, true);
        var plan = list.Plan(new DeleteOptions());
        File.Delete(plan.Items[1].Path);
        var result = CardDeleter.Run(new DeleteRequest(card.Root, plan.Items, null, null), null, CancellationToken.None, Now);
        Assert.Equal(CardDeleter.AlreadyGone, Assert.Single(result.Failures).Reason);
        Assert.Equal(plan.Items.Count - 1, result.Deleted.Count);
        Assert.False(result.Locked);
    }

    [Fact]
    public void A_read_only_file_is_deleted_too()
    {
        using var card = SampleCardExtras.Full();
        var list = card.List();
        list.TickTrip(Dec4, 2, true);
        var plan = list.Plan(new DeleteOptions());
        File.SetAttributes(plan.Items[0].Path, File.GetAttributes(plan.Items[0].Path) | FileAttributes.ReadOnly);
        var result = CardDeleter.Run(new DeleteRequest(card.Root, plan.Items, null, null), null, CancellationToken.None, Now);
        Assert.True(result.Complete);
    }

    [Fact]
    public void A_card_that_is_taken_out_stops_the_deleting()
    {
        var card = SampleCardExtras.Full();
        var list = card.List();
        list.TickDay(Dec4, true);
        var plan = list.Plan(new DeleteOptions());
        var moved = card.Root + "-out";
        var progress = new Inline(p => { if (p.Number == 3) Directory.Move(card.Root, moved); });
        try
        {
            var result = CardDeleter.Run(new DeleteRequest(card.Root, plan.Items, null, null), progress, CancellationToken.None, Now);
            Assert.True(result.CardGone);
            Assert.False(result.Complete);
            Assert.True(result.Deleted.Count <= 3);
        }
        finally
        {
            if (Directory.Exists(moved)) Directory.Delete(moved, true);
            card.Dispose();
        }
    }

    [Fact]
    public void A_second_list_in_the_same_minute_gets_its_own_name()
    {
        using var card = SampleCardExtras.Full();
        var lists = Temp();
        try
        {
            var list = card.List();
            list.TickTrip(Dec4, 1, true);
            var first = CardDeleter.Run(new DeleteRequest(card.Root, list.Plan(new DeleteOptions()).Items, null, lists), null, CancellationToken.None, Now);
            list = card.List();
            list.TickDay(Dec4, true);
            var second = CardDeleter.Run(new DeleteRequest(card.Root, list.Plan(new DeleteOptions()).Items, null, lists), null, CancellationToken.None, Now);
            Assert.Equal("Deleted 2026-12-06 1911.txt", Path.GetFileName(first.ListFile));
            Assert.Equal("Deleted 2026-12-06 1911 (2).txt", Path.GetFileName(second.ListFile));
        }
        finally
        {
            if (Directory.Exists(lists)) Directory.Delete(lists, true);
        }
    }

    [Theory]
    [InlineData(4_900_000_000, "4.9 GB")]
    [InlineData(64_200_000, "64 MB")]
    [InlineData(39_866, "40 KB")]
    [InlineData(768, "768 bytes")]
    public void Sizes_read_well(long bytes, string text) => Assert.Equal(text, Sizes.Text(bytes));

    /// <summary>Progress reported on the calling thread, so a test can act at an exact file.</summary>
    private sealed class Inline(Action<DeleteProgress> action) : IProgress<DeleteProgress>
    {
        public void Report(DeleteProgress value) => action(value);
    }
}

public class DeleteSettingsTests
{
    [Fact]
    public void Delete_settings_have_safe_defaults_and_limits()
    {
        var settings = new AppSettings();
        Assert.Equal((30, 7, 20, false), (settings.DeleteOlderThanDays, settings.DeleteKeepNewestDays, settings.DeleteFreeGigabytes, settings.DeleteCopyFirst));
        var odd = (settings with { DeleteOlderThanDays = -5, DeleteKeepNewestDays = 99999, DeleteFreeGigabytes = 0, DeleteCopyFolder = "  " }).Normalized();
        Assert.Equal((0, 3650, 1, null), (odd.DeleteOlderThanDays, odd.DeleteKeepNewestDays, odd.DeleteFreeGigabytes, odd.DeleteCopyFolder));
    }
}
