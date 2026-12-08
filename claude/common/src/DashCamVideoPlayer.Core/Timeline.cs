namespace DashCamVideoPlayer.Core;

/// <summary>
/// One recorded minute of a drive: the front clip (full and preview) and the rear clip that started together.
/// The camera stores emergency minutes in another folder; here they sit in their place in the drive.
/// </summary>
public sealed record Moment(long StartUnix, double Seconds, ClipKind Kind, Clip? Front, Clip? FrontPreview, Clip? Rear)
{
    public long EndUnix => StartUnix + (long)Math.Ceiling(Seconds);
    public bool IsEmergency => Kind == ClipKind.Emergency;

    /// <summary>The file to play for a camera and picture choice, or null when the card has none for this minute.</summary>
    public Clip? ClipFor(Camera camera, StreamKind picture) => camera == Camera.Rear
        ? Rear
        : picture == StreamKind.Preview ? FrontPreview ?? Front : Front ?? FrontPreview;
}

/// <summary>A drive: moments that follow each other without a long break.</summary>
public sealed record Trip(int Number, int First, int Last, long StartUnix, long EndUnix);

/// <summary>Emergency moments recorded back to back count as one event.</summary>
public sealed record EmergencyEvent(int First, int Last, long StartUnix);

public sealed class DayTimeline
{
    /// <summary>A clip is taken to be this long when nothing follows it.</summary>
    public const double DefaultClipSeconds = 60;
    /// <summary>Clips never run longer than this, so a later start means a break in recording.</summary>
    public const double LongestClipSeconds = 90;
    /// <summary>Front and rear clips of one moment may start this many seconds apart.</summary>
    public const int PairSeconds = 3;

    public DateOnly Date { get; }
    public TimeZoneInfo Zone { get; }
    public IReadOnlyList<Moment> Moments { get; }
    public IReadOnlyList<Trip> Trips { get; }
    public IReadOnlyList<EmergencyEvent> Emergencies { get; }

    public DayTimeline(DateOnly date, TimeZoneInfo zone, IEnumerable<Clip> clips, int tripBreakMinutes)
    {
        Date = date;
        Zone = zone;
        Moments = BuildMoments(clips);
        Trips = BuildTrips(Moments, Math.Max(1, tripBreakMinutes) * 60);
        Emergencies = BuildEmergencies(Moments);
    }

    public bool IsEmpty => Moments.Count == 0;
    public long StartUnix => Moments.Count == 0 ? 0 : Moments[0].StartUnix;
    public long EndUnix => Moments.Count == 0 ? 0 : Moments[^1].EndUnix;
    public int EmergencyClipCount => Moments.Count(m => m.IsEmergency);
    public long FullBytes => Moments.Sum(m => m.Front?.Size ?? 0);
    public bool HasRear => Moments.Any(m => m.Rear is not null);

    public DateTime Local(long unix) => TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeSeconds(unix), Zone).DateTime;

    public long Unix(TimeOnly time) =>
        new DateTimeOffset(Date.ToDateTime(time), Zone.GetUtcOffset(Date.ToDateTime(time))).ToUnixTimeSeconds();

    public Trip? TripOf(int moment) => Trips.FirstOrDefault(t => moment >= t.First && moment <= t.Last);

    /// <summary>
    /// The moment that holds a time and the seconds into it. A time in a break gives the start of the next
    /// moment; a time after the last moment gives the start of the last one.
    /// </summary>
    public (int Moment, double Offset) Locate(long unix)
    {
        if (Moments.Count == 0) return (-1, 0);
        for (var i = 0; i < Moments.Count; i++)
        {
            var m = Moments[i];
            if (unix < m.StartUnix) return (i, 0);
            if (unix < m.StartUnix + m.Seconds) return (i, unix - m.StartUnix);
        }
        return (Moments.Count - 1, 0);
    }

    private static List<Moment> BuildMoments(IEnumerable<Clip> clips)
    {
        var all = clips.OrderBy(c => c.StartUnix).ToList();
        // Front clips lead; a rear clip joins the front clip that started with it.
        var fronts = all.Where(c => c.Camera == Camera.Front).GroupBy(c => c.StartUnix).OrderBy(g => g.Key).ToList();
        var rears = all.Where(c => c.Camera == Camera.Rear).ToList();
        var usedRear = new HashSet<Clip>();
        var raw = new List<(long Start, ClipKind Kind, Clip? Front, Clip? Preview, Clip? Rear)>();
        foreach (var group in fronts)
        {
            var full = group.FirstOrDefault(c => c.Stream == StreamKind.Full);
            var preview = group.FirstOrDefault(c => c.Stream == StreamKind.Preview);
            var rear = rears.Where(r => !usedRear.Contains(r) && Math.Abs(r.StartUnix - group.Key) <= PairSeconds)
                .OrderBy(r => Math.Abs(r.StartUnix - group.Key)).FirstOrDefault();
            if (rear is not null) usedRear.Add(rear);
            raw.Add((group.Key, (full ?? preview)!.Kind, full, preview, rear));
        }
        // Rear clips with no front clip still belong to the day.
        foreach (var rear in rears.Where(r => !usedRear.Contains(r))) raw.Add((rear.StartUnix, rear.Kind, null, null, rear));
        raw.Sort((a, b) => a.Start.CompareTo(b.Start));

        var moments = new List<Moment>(raw.Count);
        for (var i = 0; i < raw.Count; i++)
        {
            var gap = i + 1 < raw.Count ? raw[i + 1].Start - raw[i].Start : double.MaxValue;
            var seconds = gap <= LongestClipSeconds ? Math.Max(1, gap) : DefaultClipSeconds;
            moments.Add(new Moment(raw[i].Start, seconds, raw[i].Kind, raw[i].Front, raw[i].Preview, raw[i].Rear));
        }
        return moments;
    }

    private static List<Trip> BuildTrips(IReadOnlyList<Moment> moments, int breakSeconds)
    {
        var trips = new List<Trip>();
        var first = 0;
        for (var i = 0; i < moments.Count; i++)
        {
            var last = i + 1 == moments.Count || moments[i + 1].StartUnix - moments[i].EndUnix >= breakSeconds;
            if (!last) continue;
            trips.Add(new Trip(trips.Count + 1, first, i, moments[first].StartUnix, moments[i].EndUnix));
            first = i + 1;
        }
        return trips;
    }

    private static List<EmergencyEvent> BuildEmergencies(IReadOnlyList<Moment> moments)
    {
        var events = new List<EmergencyEvent>();
        for (var i = 0; i < moments.Count; i++)
        {
            if (!moments[i].IsEmergency) continue;
            var first = i;
            while (i + 1 < moments.Count && moments[i + 1].IsEmergency && moments[i + 1].StartUnix - moments[i].EndUnix < LongestClipSeconds) i++;
            events.Add(new EmergencyEvent(first, i, moments[first].StartUnix));
        }
        return events;
    }
}

/// <summary>A day on the card, as the calendar shows it.</summary>
public sealed record DayEntry(DateOnly Date, int Clips, int EmergencyClips, bool OddDate);

/// <summary>The card sorted into days by the local date of each clip's start.</summary>
public sealed class CardIndex
{
    /// <summary>
    /// The camera keeps recent footage only. A day more than this many days older than the next newer day was
    /// recorded before the camera's clock was set, so it is an "odd date".
    /// </summary>
    public const int OddGapDays = 120;

    private readonly Dictionary<DateOnly, List<Clip>> _byDay = new();

    public Card Card { get; }
    public TimeZoneInfo Zone { get; }
    public int TripBreakMinutes { get; }
    public IReadOnlyList<DayEntry> Days { get; }

    public CardIndex(Card card, TimeZoneInfo zone, int tripBreakMinutes = 3)
    {
        Card = card;
        Zone = zone;
        TripBreakMinutes = tripBreakMinutes;
        foreach (var clip in card.Clips)
        {
            var date = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeSeconds(clip.StartUnix), zone).DateTime);
            if (!_byDay.TryGetValue(date, out var list)) _byDay[date] = list = new List<Clip>();
            list.Add(clip);
        }
        var dates = _byDay.Keys.OrderByDescending(d => d).ToList();
        var days = new List<DayEntry>(dates.Count);
        var odd = false;
        for (var i = 0; i < dates.Count; i++)
        {
            if (i > 0 && dates[i - 1].DayNumber - dates[i].DayNumber > OddGapDays) odd = true;
            var clips = _byDay[dates[i]];
            // Counted as moments: one per front clip, plus rear clips that have no front clip.
            var fronts = clips.Where(c => c.Camera == Camera.Front).Select(c => c.StartUnix).Distinct().Count();
            var count = fronts > 0 ? fronts : clips.Select(c => c.StartUnix).Distinct().Count();
            var emergency = clips.Where(c => c.Kind == ClipKind.Emergency).Select(c => c.StartUnix).Distinct().Count();
            days.Add(new DayEntry(dates[i], count, emergency, odd));
        }
        Days = days;
    }

    /// <summary>The newest day that is not an odd date; the newest of all when every day is odd.</summary>
    public DateOnly? LatestDay => Days.FirstOrDefault(d => !d.OddDate)?.Date ?? Days.FirstOrDefault()?.Date;

    public bool Has(DateOnly date) => _byDay.ContainsKey(date);

    public DayTimeline Day(DateOnly date) =>
        new(date, Zone, _byDay.TryGetValue(date, out var clips) ? clips : Enumerable.Empty<Clip>(), TripBreakMinutes);
}
