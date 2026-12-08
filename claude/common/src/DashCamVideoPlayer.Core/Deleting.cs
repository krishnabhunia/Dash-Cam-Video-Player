using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace DashCamVideoPlayer.Core;

/// <summary>The kinds of recording the Delete window can remove from the card.</summary>
public enum CardThing { Normal, Emergency, Event, Parking, Timelapse }

/// <summary>
/// A file outside the Rec and Emergency folders: an event picture, a timelapse picture or a parking clip.
/// (Normal and emergency clips are <see cref="Clip"/>s.)
/// </summary>
public sealed record ExtraFile(CardThing Thing, Camera Camera, bool Preview, long Unix, string Path, long Size);

/// <summary>
/// Reads the card's Event, Timelapse and Parking folders.
/// Event\Front\04-Dec-2026\EVENT_01_1796385112345.jpeg · Timelapse\Rear\05-Dec-2026\DRIVE_MODE\1\timelapse_1796436403933.jpeg ·
/// Parking\Front\…\H1126_1796277404.mp4. The number in a picture's name is its time in Unix milliseconds.
/// The camera's own files in those folders (*.bin) are never listed.
/// </summary>
public static partial class CardExtras
{
    [GeneratedRegex(@"^EVENT_\d+_(\d{12,14})\.jpe?g$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EventName();

    [GeneratedRegex(@"^timelapse_(\d{12,14})\.jpe?g$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TimelapseName();

    public static bool IsEventPicture(string fileName, out long unix) => Picture(EventName(), fileName, out unix);

    public static bool IsTimelapsePicture(string fileName, out long unix) => Picture(TimelapseName(), fileName, out unix);

    private static bool Picture(Regex pattern, string fileName, out long unix)
    {
        unix = 0;
        var match = pattern.Match(fileName);
        if (!match.Success || !long.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var ms)) return false;
        unix = ms / 1000;
        return unix > 0;
    }

    public static IReadOnlyList<ExtraFile> Scan(string root)
    {
        var files = new List<ExtraFile>();
        foreach (var camera in new[] { Camera.Front, Camera.Rear })
        {
            Walk(files, Path.Combine(root, "Event", camera.ToString()), CardThing.Event, camera, depth: 2);
            Walk(files, Path.Combine(root, "Timelapse", camera.ToString()), CardThing.Timelapse, camera, depth: 4);
            Walk(files, Path.Combine(root, "Parking", camera.ToString()), CardThing.Parking, camera, depth: 2);
        }
        return files;
    }

    private static void Walk(List<ExtraFile> files, string folder, CardThing thing, Camera folderCamera, int depth)
    {
        FileInfo[] here;
        string[] below;
        try
        {
            if (!Directory.Exists(folder)) return;
            here = new DirectoryInfo(folder).GetFiles();
            below = depth > 0 ? Directory.GetDirectories(folder) : Array.Empty<string>();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return;
        }
        foreach (var file in here)
        {
            if (file.Name.StartsWith("._", StringComparison.Ordinal)) continue;
            long unix;
            var preview = false;
            switch (thing)
            {
                case CardThing.Event when IsEventPicture(file.Name, out unix): break;
                case CardThing.Timelapse when IsTimelapsePicture(file.Name, out unix): break;
                case CardThing.Parking when ClipName.TryParse(file.Name, out var camera, out var stream, out unix) && camera == folderCamera:
                    preview = stream == StreamKind.Preview;
                    break;
                default: continue;
            }
            long size;
            try { size = file.Length; }
            catch (IOException) { continue; }
            files.Add(new ExtraFile(thing, folderCamera, preview, unix, file.FullName, size));
        }
        foreach (var child in below) Walk(files, child, thing, folderCamera, depth - 1);
    }
}

/// <summary>
/// The one rule about what may ever be deleted: a file inside one of the card's five recording folders, under
/// Front or Rear, whose name is one the camera gives to a clip or a picture. The camera's own files (*.bin, GPS
/// logs), folders, and anything unknown never pass.
/// </summary>
public static class CardGuard
{
    public static bool MayDelete(string root, string path)
    {
        try
        {
            var fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
            var relative = Path.GetRelativePath(fullRoot, Path.GetFullPath(path));
            if (Path.IsPathRooted(relative)) return false;
            var parts = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (parts.Length < 3 || parts.Any(p => p is ".." or "." or "")) return false;
            if (!parts[1].Equals("Front", StringComparison.OrdinalIgnoreCase) && !parts[1].Equals("Rear", StringComparison.OrdinalIgnoreCase)) return false;
            var name = parts[^1];
            if (name.StartsWith("._", StringComparison.Ordinal)) return false;
            return parts[0].ToUpperInvariant() switch
            {
                "REC" or "EMERGENCY" or "PARKING" => ClipName.TryParse(name, out _, out _, out _),
                "EVENT" => CardExtras.IsEventPicture(name, out _),
                "TIMELAPSE" => CardExtras.IsTimelapsePicture(name, out _),
                _ => false,
            };
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    /// <summary>True when a folder is the card itself or inside it; a copy must never be made there.</summary>
    public static bool IsOnCard(string root, string folder)
    {
        try
        {
            var relative = Path.GetRelativePath(Path.GetFullPath(root), Path.GetFullPath(folder));
            return relative == "." || (!Path.IsPathRooted(relative) && !relative.StartsWith("..", StringComparison.Ordinal));
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return true;
        }
    }
}

/// <summary>What may be deleted, as ticked on the left of the Delete window.</summary>
public sealed record DeleteOptions(bool Normal = true, bool Emergency = false, bool Events = false, bool Parking = false,
    bool Timelapse = false, bool Front = true, bool Rear = true, bool Previews = true)
{
    public bool Allows(CardThing thing) => thing switch
    {
        CardThing.Normal => Normal,
        CardThing.Emergency => Emergency,
        CardThing.Event => Events,
        CardThing.Parking => Parking,
        _ => Timelapse,
    };

    public bool Allows(Camera camera, bool preview) => preview ? Previews : camera == Camera.Rear ? Rear : Front;
}

/// <summary>One file that will be deleted.</summary>
public sealed record DeleteItem(string Path, long Size, CardThing Thing, Camera Camera, bool Preview, DateOnly Date, long Unix);

/// <summary>What one day adds to a plan, for the check step.</summary>
public sealed record DeletePlanLine(DateOnly Date, bool OddDate, string What, int Clips, int Pictures, long Bytes);

/// <summary>Everything a press of "Delete" would remove, worked out before anything is touched.</summary>
public sealed record DeletePlan(IReadOnlyList<DeleteItem> Items, IReadOnlyList<DeletePlanLine> Lines, int Clips, int Pictures,
    int KeptEmergencyClips, long Bytes)
{
    public static readonly DeletePlan Empty = new(Array.Empty<DeleteItem>(), Array.Empty<DeletePlanLine>(), 0, 0, 0, 0);
    public bool IsEmpty => Items.Count == 0;
}

/// <summary>A day on the card as the Delete window lists it.</summary>
public sealed class DeleteDay
{
    public DeleteDay(DateOnly date, bool oddDate, DayTimeline timeline, IReadOnlyList<ExtraFile> extras)
    {
        Date = date;
        OddDate = oddDate;
        Timeline = timeline;
        Extras = extras;
    }

    public DateOnly Date { get; }
    public bool OddDate { get; }
    public DayTimeline Timeline { get; }
    public IReadOnlyList<ExtraFile> Extras { get; }

    public int NormalClips => Timeline.Moments.Count(m => !m.IsEmergency);
    public int EmergencyClips => Timeline.EmergencyClipCount;
    public int Pictures => Extras.Count(e => e.Thing is CardThing.Event or CardThing.Timelapse);
    public int ParkingClips => Extras.Where(e => e.Thing == CardThing.Parking).Select(e => e.Unix).Distinct().Count();
    /// <summary>Front and rear clips at full size, emergency clips included.</summary>
    public long FullBytes => Timeline.Moments.Sum(m => (m.Front?.Size ?? 0) + (m.Rear?.Size ?? 0));
    public long PreviewBytes => Timeline.Moments.Sum(m => m.FrontPreview?.Size ?? 0);
    public long ExtraBytes => Extras.Sum(e => e.Size);
}

/// <summary>
/// The Delete window's list: every day on the card, what is ticked, the quick picks, and the plan that follows
/// from the ticks. It only reads the card; <see cref="CardDeleter"/> is the one place that deletes.
/// </summary>
public sealed class DeleteList
{
    private readonly HashSet<DateOnly> _days = new();
    private readonly HashSet<(DateOnly Date, int Trip)> _trips = new();

    public string Root { get; }
    public TimeZoneInfo Zone { get; }
    /// <summary>Newest first; odd dates come last because they are the oldest.</summary>
    public IReadOnlyList<DeleteDay> Days { get; }

    public DeleteList(Card card, IReadOnlyList<ExtraFile> extras, TimeZoneInfo zone, int tripBreakMinutes = 3)
    {
        Root = card.Root;
        Zone = zone;
        var index = new CardIndex(card, zone, tripBreakMinutes);
        DateOnly DateOf(long unix) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeSeconds(unix), zone).DateTime);
        var extraByDay = extras.GroupBy(e => DateOf(e.Unix)).ToDictionary(g => g.Key, g => (IReadOnlyList<ExtraFile>)g.OrderBy(e => e.Unix).ToList());
        var dates = index.Days.Select(d => d.Date).Union(extraByDay.Keys).OrderByDescending(d => d).ToList();
        var days = new List<DeleteDay>(dates.Count);
        var odd = false;
        for (var i = 0; i < dates.Count; i++)
        {
            // The same rule as the calendar: far older than the next newer day means the clock was not set.
            if (i > 0 && dates[i - 1].DayNumber - dates[i].DayNumber > CardIndex.OddGapDays) odd = true;
            days.Add(new DeleteDay(dates[i], odd, index.Day(dates[i]), extraByDay.GetValueOrDefault(dates[i]) ?? Array.Empty<ExtraFile>()));
        }
        Days = days;
    }

    public DeleteDay? Day(DateOnly date) => Days.FirstOrDefault(d => d.Date == date);

    // ---------------------------------------------------------------- ticks

    public bool IsDayTicked(DateOnly date) => _days.Contains(date);

    /// <summary>A trip counts as ticked when it is ticked itself or its whole day is.</summary>
    public bool IsTripTicked(DateOnly date, int trip) => _days.Contains(date) || _trips.Contains((date, trip));

    /// <summary>True when the day is not ticked as a whole but some of its trips are.</summary>
    public bool IsDayPartlyTicked(DateOnly date) => !_days.Contains(date) && _trips.Any(t => t.Date == date);

    public bool AnyTicks => _days.Count > 0 || _trips.Count > 0;

    /// <summary>Ticks or unticks a whole day: its clips, and its pictures and parking clips.</summary>
    public void TickDay(DateOnly date, bool on)
    {
        if (Day(date) is null) return;
        _trips.RemoveWhere(t => t.Date == date);
        if (on) _days.Add(date);
        else _days.Remove(date);
    }

    /// <summary>Ticks or unticks one trip. Unticking a trip of a ticked day leaves the day's other trips ticked.</summary>
    public void TickTrip(DateOnly date, int trip, bool on)
    {
        if (Day(date) is not { } day || day.Timeline.Trips.All(t => t.Number != trip)) return;
        if (_days.Remove(date))
            foreach (var other in day.Timeline.Trips) _trips.Add((date, other.Number));
        if (on) _trips.Add((date, trip));
        else _trips.Remove((date, trip));
    }

    public void Clear()
    {
        _days.Clear();
        _trips.Clear();
    }

    // ---------------------------------------------------------------- quick picks (each one adds ticks)

    /// <summary>Ticks every day older than a number of days. Odd dates are left to their own quick pick. Returns the days ticked.</summary>
    public int PickOlderThan(int days, DateOnly today)
    {
        var limit = today.AddDays(-Math.Max(0, days));
        return TickAll(Days.Where(d => !d.OddDate && d.Date < limit));
    }

    /// <summary>Ticks every day except the newest ones. Odd dates are left to their own quick pick.</summary>
    public int PickKeepNewest(int days) => TickAll(Days.Where(d => !d.OddDate).Skip(Math.Max(0, days)));

    /// <summary>Ticks days, oldest first, until the plan frees at least this much. Odd dates are left to their own quick pick.</summary>
    public int PickFreeUp(double gigabytes, DeleteOptions options)
    {
        var target = (long)(Math.Max(0, gigabytes) * 1_000_000_000);
        var ticked = 0;
        foreach (var day in Days.Where(d => !d.OddDate).Reverse())
        {
            if (Plan(options).Bytes >= target) break;
            if (_days.Contains(day.Date)) continue;
            TickDay(day.Date, true);
            ticked++;
        }
        return ticked;
    }

    public int PickOddDates() => TickAll(Days.Where(d => d.OddDate));

    /// <summary>Ticks every trip that the save folder already holds as one video. Returns the trips ticked.</summary>
    public int PickSaved(IReadOnlyList<SavedVideo> saved)
    {
        var ticked = 0;
        foreach (var day in Days)
        foreach (var trip in day.Timeline.Trips)
        {
            if (IsTripTicked(day.Date, trip.Number) || !SavedVideos.Covers(saved, day.Timeline, trip)) continue;
            TickTrip(day.Date, trip.Number, true);
            ticked++;
        }
        return ticked;
    }

    private int TickAll(IEnumerable<DeleteDay> days)
    {
        var ticked = 0;
        foreach (var day in days.ToList())
        {
            if (_days.Contains(day.Date)) continue;
            TickDay(day.Date, true);
            ticked++;
        }
        return ticked;
    }

    // ---------------------------------------------------------------- the plan

    /// <summary>What the ticks and the "what may be deleted" choices add up to. Nothing is touched.</summary>
    public DeletePlan Plan(DeleteOptions options)
    {
        var items = new List<DeleteItem>();
        var lines = new List<DeletePlanLine>();
        var clips = 0;
        var pictures = 0;
        var kept = 0;
        foreach (var day in Days)
        {
            var whole = _days.Contains(day.Date);
            var trips = day.Timeline.Trips.Where(t => whole || _trips.Contains((day.Date, t.Number))).ToList();
            if (!whole && trips.Count == 0) continue;
            var before = items.Count;
            var dayClips = 0;
            var dayPictures = 0;

            // A whole day takes every clip of it; ticked trips take the clips between their first and last minute.
            var moments = whole
                ? day.Timeline.Moments
                : trips.SelectMany(t => Enumerable.Range(t.First, t.Last - t.First + 1).Select(i => day.Timeline.Moments[i])).ToList();
            foreach (var moment in moments)
            {
                var thing = moment.IsEmergency ? CardThing.Emergency : CardThing.Normal;
                if (!options.Allows(thing))
                {
                    if (moment.IsEmergency) kept++;
                    continue;
                }
                var any = false;
                foreach (var clip in new[] { moment.Front, moment.FrontPreview, moment.Rear })
                {
                    if (clip is null || !options.Allows(clip.Camera, clip.Stream == StreamKind.Preview)) continue;
                    items.Add(new DeleteItem(clip.Path, clip.Size, thing, clip.Camera, clip.Stream == StreamKind.Preview, day.Date, clip.StartUnix));
                    any = true;
                }
                if (any) dayClips++;
            }

            // Pictures and parking clips belong to the day as a whole.
            if (whole)
            {
                var parking = new HashSet<long>();
                foreach (var extra in day.Extras)
                {
                    if (!options.Allows(extra.Thing) || !options.Allows(extra.Camera, extra.Preview)) continue;
                    items.Add(new DeleteItem(extra.Path, extra.Size, extra.Thing, extra.Camera, extra.Preview, day.Date, extra.Unix));
                    if (extra.Thing == CardThing.Parking) parking.Add(extra.Unix);
                    else dayPictures++;
                }
                dayClips += parking.Count;
            }

            if (items.Count == before) continue;
            var what = whole ? "whole day" : string.Join(", ", trips.Select(t => "Trip " + t.Number.ToString(CultureInfo.InvariantCulture)));
            lines.Add(new DeletePlanLine(day.Date, day.OddDate, what, dayClips, dayPictures, items.Skip(before).Sum(i => i.Size)));
            clips += dayClips;
            pictures += dayPictures;
        }
        return new DeletePlan(items, lines, clips, pictures, kept, items.Sum(i => i.Size));
    }
}

/// <summary>A video in the save folder, as its name describes it.</summary>
public sealed record SavedVideo(DateOnly Date, TimeOnly? From, TimeOnly? To, Camera Camera, bool EmergencyOnly, bool Preview);

/// <summary>
/// Reads the names the Save window gives its videos: 2026-12-04_Front.mp4 (a whole day),
/// 2026-12-04_Trip2_1345-1558_Rear.mp4 (a trip), 2026-12-04_1345-1430_Front_Compact.mp4 (a stretch of time).
/// </summary>
public static partial class SavedVideos
{
    [GeneratedRegex(@"^(\d{4}-\d{2}-\d{2})(?:_Trip\d+)?(?:_(\d{4})-(\d{4}))?_(Front|Rear)(_Emergency)?(_Compact|_Preview)?(?: \(\d+\))?\.mp4$", RegexOptions.CultureInvariant)]
    private static partial Regex Name();

    public static SavedVideo? Parse(string fileName)
    {
        var m = Name().Match(fileName);
        if (!m.Success) return null;
        if (!DateOnly.TryParseExact(m.Groups[1].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) return null;
        TimeOnly? from = null;
        TimeOnly? to = null;
        if (m.Groups[2].Success)
        {
            if (!TimeOnly.TryParseExact(m.Groups[2].Value, "HHmm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var a)) return null;
            if (!TimeOnly.TryParseExact(m.Groups[3].Value, "HHmm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var b)) return null;
            from = a;
            to = b;
        }
        return new SavedVideo(date, from, to, m.Groups[4].Value == "Rear" ? Camera.Rear : Camera.Front, m.Groups[5].Success, m.Groups[6].Value == "_Preview");
    }

    /// <summary>The videos in a folder; none when the folder cannot be read.</summary>
    public static IReadOnlyList<SavedVideo> InFolder(string folder)
    {
        try
        {
            if (!Directory.Exists(folder)) return Array.Empty<SavedVideo>();
            return Directory.EnumerateFiles(folder, "*.mp4").Select(f => Parse(Path.GetFileName(f))).OfType<SavedVideo>().ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Array.Empty<SavedVideo>();
        }
    }

    /// <summary>
    /// True when a trip is saved in full: for every camera that recorded in it there is a video of that day,
    /// at full size, that is the whole day or runs from the trip's first minute to its last. A video of
    /// emergency clips only, or made from the small previews, does not count.
    /// </summary>
    public static bool Covers(IReadOnlyList<SavedVideo> saved, DayTimeline day, Trip trip)
    {
        var moments = Enumerable.Range(trip.First, trip.Last - trip.First + 1).Select(i => day.Moments[i]).ToList();
        var start = Minute(day.Local(trip.StartUnix));
        var end = Minute(day.Local(trip.EndUnix));
        bool Has(Camera camera) => saved.Any(s => s.Date == day.Date && s.Camera == camera && !s.EmergencyOnly && !s.Preview
            && (s.From is null || (s.From <= start && s.To >= end)));
        var front = moments.Any(m => m.Front is not null);
        var rear = moments.Any(m => m.Rear is not null);
        return (front || rear) && (!front || Has(Camera.Front)) && (!rear || Has(Camera.Rear));
    }

    private static TimeOnly Minute(DateTime local) => new(local.Hour, local.Minute);
}

public sealed record DeleteRequest(string Root, IReadOnlyList<DeleteItem> Items, string? CopyTo, string? ListFolder);

public sealed record DeleteProgress(int Number, int Total, DeleteItem Item, bool Copying);

public sealed record DeleteFailure(DeleteItem Item, string Reason);

/// <summary>How a deletion ended.</summary>
public sealed record DeleteResult(int Total, IReadOnlyList<DeleteItem> Deleted, IReadOnlyList<DeleteFailure> Failures, int Copied,
    bool Stopped, bool CardGone, bool Locked, string? ListFile)
{
    public long Bytes => Deleted.Sum(d => d.Size);
    /// <summary>Files never reached because deleting stopped early.</summary>
    public int NotReached => Total - Deleted.Count - Failures.Count;
    public bool Complete => Deleted.Count == Total;
}

/// <summary>
/// The only code in the app that deletes from the card. It deletes exactly the files of a plan, one by one, and
/// checks each against <see cref="CardGuard"/> first. Folders are left in place, as are the camera's own files.
/// </summary>
public static class CardDeleter
{
    private const int WriteProtected = unchecked((int)0x80070013);
    public const string NotARecording = "It is not a recording of the camera, so it was left alone.";
    public const string AlreadyGone = "It was no longer on the card.";

    public static DeleteResult Run(DeleteRequest request, IProgress<DeleteProgress>? progress, CancellationToken stop, DateTime now)
    {
        var deleted = new List<DeleteItem>();
        var failures = new List<DeleteFailure>();
        var copied = 0;
        var stopped = false;
        var gone = false;
        var locked = false;
        var refusals = 0;
        var copyTo = string.IsNullOrWhiteSpace(request.CopyTo) ? null : request.CopyTo;
        if (copyTo is not null && CardGuard.IsOnCard(request.Root, copyTo))
            throw new ArgumentException("The folder for the copy must not be on the card.", nameof(request));

        for (var i = 0; i < request.Items.Count; i++)
        {
            if (stop.IsCancellationRequested) { stopped = true; break; }
            if (!Directory.Exists(request.Root)) { gone = true; break; }
            var item = request.Items[i];
            if (!CardGuard.MayDelete(request.Root, item.Path))
            {
                failures.Add(new DeleteFailure(item, NotARecording));
                continue;
            }
            try
            {
                if (!File.Exists(item.Path))
                {
                    failures.Add(new DeleteFailure(item, Directory.Exists(request.Root) ? AlreadyGone : "The card was taken out."));
                    continue;
                }
                if (copyTo is not null)
                {
                    progress?.Report(new DeleteProgress(i + 1, request.Items.Count, item, Copying: true));
                    try
                    {
                        Copy(request.Root, item, copyTo);
                        copied++;
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
                    {
                        failures.Add(new DeleteFailure(item, "It could not be copied first, so it was not deleted. " + e.Message));
                        continue;
                    }
                }
                progress?.Report(new DeleteProgress(i + 1, request.Items.Count, item, Copying: false));
                var attributes = File.GetAttributes(item.Path);
                if (attributes.HasFlag(FileAttributes.ReadOnly)) File.SetAttributes(item.Path, attributes & ~FileAttributes.ReadOnly);
                File.Delete(item.Path);
                deleted.Add(item);
                refusals = 0;
            }
            catch (UnauthorizedAccessException e)
            {
                failures.Add(new DeleteFailure(item, e.Message));
                refusals++;
            }
            catch (IOException e)
            {
                failures.Add(new DeleteFailure(item, e.Message));
                if (e.HResult == WriteProtected) refusals++;
            }
            // The card's lock switch refuses every file the same way: no point in trying them all.
            if (refusals >= 3 && deleted.Count == 0) { locked = true; break; }
        }
        if (!gone && !Directory.Exists(request.Root)) gone = true;

        var result = new DeleteResult(request.Items.Count, deleted, failures, copied, stopped, gone, locked, null);
        return result with { ListFile = WriteList(request, result, copyTo, now) };
    }

    /// <summary>The path a file gets inside the copy folder: the same folders as on the card.</summary>
    public static string CopyPath(string root, string path, string copyTo) =>
        Path.Combine(copyTo, Path.GetRelativePath(Path.GetFullPath(root), Path.GetFullPath(path)));

    private static void Copy(string root, DeleteItem item, string copyTo)
    {
        var target = CopyPath(root, item.Path, copyTo);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var source = new FileInfo(item.Path);
        // A copy from an earlier, interrupted run is kept when it is complete.
        if (File.Exists(target) && new FileInfo(target).Length == source.Length) return;
        var partial = target + ".copying";
        File.Copy(item.Path, partial, overwrite: true);
        if (new FileInfo(partial).Length != source.Length)
        {
            File.Delete(partial);
            throw new IOException("The copy is not the same size as the file on the card.");
        }
        // Previews are hidden files on the card; the copy should be visible and not read-only.
        File.SetAttributes(partial, FileAttributes.Normal);
        File.Move(partial, target, overwrite: true);
    }

    /// <summary>"Deleted 2026-12-06 1911.txt": every file that was deleted, and every one that was not, with the reason.</summary>
    private static string? WriteList(DeleteRequest request, DeleteResult result, string? copyTo, DateTime now)
    {
        if (string.IsNullOrWhiteSpace(request.ListFolder) || request.Items.Count == 0) return null;
        try
        {
            Directory.CreateDirectory(request.ListFolder);
            var path = Path.Combine(request.ListFolder, $"Deleted {now:yyyy-MM-dd HHmm}.txt");
            for (var n = 2; File.Exists(path); n++) path = Path.Combine(request.ListFolder, $"Deleted {now:yyyy-MM-dd HHmm} ({n}).txt");
            File.WriteAllText(path, ListText(request, result, copyTo, now));
            return path;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }

    public static string ListText(DeleteRequest request, DeleteResult result, string? copyTo, DateTime now)
    {
        var english = CultureInfo.GetCultureInfo("en-GB");
        string Relative(string path) => Path.GetRelativePath(request.Root, path);
        var text = new StringBuilder();
        text.AppendLine("Dash Cam Video Player · deleted from the card");
        text.AppendLine(request.Root);
        text.AppendLine(now.ToString("dddd dd MMMM yyyy, HH:mm", english));
        text.AppendLine();
        text.AppendLine($"Deleted: {result.Deleted.Count} of {result.Total} files, {Sizes.Text(result.Bytes)}");
        if (copyTo is not null) text.AppendLine($"Copied first to: {copyTo} ({result.Copied} files)");
        if (result.Failures.Count > 0) text.AppendLine($"Not deleted: {result.Failures.Count} files");
        if (result.NotReached > 0) text.AppendLine($"Not reached: {result.NotReached} files");
        if (result.Locked) text.AppendLine("Deleting stopped because the card refused every file. Its lock switch may be on.");
        if (result.CardGone) text.AppendLine("Deleting stopped because the card was taken out.");
        if (result.Stopped) text.AppendLine("Deleting was stopped with the Stop button.");

        if (result.Deleted.Count > 0)
        {
            text.AppendLine().AppendLine("Deleted");
            foreach (var item in result.Deleted) text.AppendLine($"  {Relative(item.Path)}   {Sizes.Text(item.Size)}");
        }
        if (result.Failures.Count > 0)
        {
            text.AppendLine().AppendLine("Not deleted");
            foreach (var failure in result.Failures) text.AppendLine($"  {Relative(failure.Item.Path)}   {failure.Reason}");
        }
        if (result.NotReached > 0)
        {
            text.AppendLine().AppendLine("Not reached, still on the card");
            var handled = result.Deleted.Select(d => d.Path).Concat(result.Failures.Select(f => f.Item.Path)).ToHashSet();
            foreach (var item in request.Items.Where(i => !handled.Contains(i.Path))) text.AppendLine($"  {Relative(item.Path)}");
        }
        return text.ToString();
    }
}

/// <summary>File sizes as text: "4.9 GB", "64 MB", "12 KB".</summary>
public static class Sizes
{
    public static string Text(long bytes)
    {
        var english = CultureInfo.GetCultureInfo("en-GB");
        if (bytes >= 1_000_000_000) return (bytes / 1e9).ToString("0.0", english) + " GB";
        if (bytes >= 1_000_000) return (bytes / 1e6).ToString("0", english) + " MB";
        if (bytes >= 1_000) return (bytes / 1e3).ToString("0", english) + " KB";
        return bytes.ToString(english) + " bytes";
    }
}
