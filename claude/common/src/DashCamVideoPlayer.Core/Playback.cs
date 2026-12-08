namespace DashCamVideoPlayer.Core;

/// <summary>What plays one file. The app's engine is VLC; tests use a stand-in.</summary>
public interface IPlayerEngine : IDisposable
{
    /// <summary>Starts a file at a number of seconds into it.</summary>
    void Open(string path, double startSeconds);
    void Play();
    void Pause();
    void Stop();
    /// <summary>Seconds into the open file.</summary>
    double Position { get; }
    void Seek(double seconds);
    double Rate { get; set; }
    /// <summary>The open file played to its end.</summary>
    event Action? Ended;
    /// <summary>The open file could not be played.</summary>
    event Action<string>? Failed;
}

public enum PlayerNote { None, NoRear, ClipSkipped, EndOfDay, EndOfTrip }

/// <summary>
/// Plays a day as one continuous recording: it starts the next clip when one ends, keeps the place when the
/// camera is switched, and turns "13:47" into a clip and a number of seconds into it.
/// </summary>
public sealed class PlayerController
{
    public static readonly IReadOnlyList<double> Rates = new[] { 1.0, 2.0, 4.0, 8.0 };

    private readonly IPlayerEngine _engine;
    private bool _open;
    private int _failedInARow;

    public PlayerController(IPlayerEngine engine)
    {
        _engine = engine;
        engine.Ended += OnEnded;
        engine.Failed += OnFailed;
    }

    public DayTimeline? Day { get; private set; }
    public int MomentIndex { get; private set; } = -1;
    public Camera Camera { get; private set; } = Camera.Front;
    public StreamKind Picture { get; private set; } = StreamKind.Full;
    public bool IsPlaying { get; private set; }
    public bool ContinueToNextTrip { get; set; } = true;
    public PlayerNote Note { get; private set; }
    /// <summary>The start of the clip the last "skipped" note is about.</summary>
    public long NoteUnix { get; private set; }
    public double Rate { get; private set; } = 1;

    /// <summary>Raised after anything the window shows has changed (clip, camera, note, playing).</summary>
    public event Action? Changed;

    public Moment? Current => Day is { } day && MomentIndex >= 0 && MomentIndex < day.Moments.Count ? day.Moments[MomentIndex] : null;

    /// <summary>The time of the drive that is on screen, as Unix seconds.</summary>
    public double NowUnix
    {
        get
        {
            if (Current is not { } moment) return 0;
            var offset = _open ? Math.Clamp(_engine.Position, 0, moment.Seconds) : 0;
            return moment.StartUnix + offset;
        }
    }

    public void Load(DayTimeline day, Camera camera, StreamKind picture, bool play)
    {
        Day = day;
        Camera = camera;
        Picture = picture;
        Note = PlayerNote.None;
        _failedInARow = 0;
        if (day.IsEmpty)
        {
            MomentIndex = -1;
            StopEngine();
            Changed?.Invoke();
            return;
        }
        Start(0, 0, play);
    }

    public void Unload()
    {
        Day = null;
        MomentIndex = -1;
        StopEngine();
        Changed?.Invoke();
    }

    public void GoTo(long unix, bool? play = null)
    {
        if (Day is not { IsEmpty: false } day) return;
        var (moment, offset) = day.Locate(unix);
        Note = PlayerNote.None;
        Start(moment, offset, play ?? IsPlaying);
    }

    public void GoToMoment(int moment, bool? play = null)
    {
        if (Day is not { IsEmpty: false } day) return;
        Note = PlayerNote.None;
        Start(Math.Clamp(moment, 0, day.Moments.Count - 1), 0, play ?? IsPlaying);
    }

    public void Skip(double seconds) => GoTo((long)Math.Round(NowUnix + seconds));

    public void TogglePlay()
    {
        if (Current is null) return;
        if (IsPlaying) { _engine.Pause(); IsPlaying = false; }
        else if (!_open) { Note = PlayerNote.None; Start(MomentIndex, 0, true); return; }
        else { _engine.Play(); IsPlaying = true; }
        Changed?.Invoke();
    }

    public void SetRate(double rate)
    {
        Rate = Rates.Contains(rate) ? rate : 1;
        _engine.Rate = Rate;
        Changed?.Invoke();
    }

    /// <summary>Front or Rear, at the same moment of the drive.</summary>
    public void SetCamera(Camera camera)
    {
        if (camera == Camera) return;
        var now = NowUnix;
        Camera = camera;
        Reopen(now);
    }

    public void SetPicture(StreamKind picture)
    {
        if (picture == Picture) return;
        var now = NowUnix;
        Picture = picture;
        if (Camera == Camera.Front) Reopen(now);
        else Changed?.Invoke();
    }

    public void NextTrip() => JumpTrip(+1);
    public void PreviousTrip() => JumpTrip(-1);

    public void NextEmergency()
    {
        if (Day is not { } day) return;
        var next = day.Emergencies.FirstOrDefault(e => e.First > MomentIndex);
        if (next is not null) GoToMoment(next.First);
    }

    private void JumpTrip(int step)
    {
        if (Day is not { } day || day.TripOf(MomentIndex) is not { } trip) return;
        // "Previous" first goes back to the start of this trip, then to the trip before.
        if (step < 0 && (MomentIndex > trip.First || (_open && _engine.Position > 3)))
        {
            GoToMoment(trip.First);
            return;
        }
        var target = trip.Number - 1 + step;
        if (target >= 0 && target < day.Trips.Count) GoToMoment(day.Trips[target].First);
    }

    private void Reopen(double nowUnix)
    {
        if (Current is not { } moment)
        {
            Changed?.Invoke();
            return;
        }
        Note = PlayerNote.None;
        Start(MomentIndex, Math.Clamp(nowUnix - moment.StartUnix, 0, moment.Seconds), IsPlaying);
    }

    private void Start(int index, double offset, bool play)
    {
        var day = Day!;
        MomentIndex = index;
        var moment = day.Moments[index];
        var clip = moment.ClipFor(Camera, Picture);
        if (clip is null)
        {
            // No recording from this camera for this minute: the place is kept so the other camera can take over.
            StopEngine();
            IsPlaying = false;
            Note = Camera == Camera.Rear ? PlayerNote.NoRear : PlayerNote.ClipSkipped;
            NoteUnix = moment.StartUnix;
            Changed?.Invoke();
            return;
        }
        // The last second of a clip is left to the next clip, so a seek never lands on a file's end.
        var start = Math.Clamp(offset, 0, Math.Max(0, moment.Seconds - 1));
        _engine.Open(clip.Path, start);
        _engine.Rate = Rate;
        _open = true;
        if (!play) _engine.Pause();
        IsPlaying = play;
        Changed?.Invoke();
    }

    private void StopEngine()
    {
        if (_open) _engine.Stop();
        _open = false;
        IsPlaying = false;
    }

    private void OnEnded()
    {
        _failedInARow = 0;
        Advance(skipped: false);
    }

    private void OnFailed(string reason)
    {
        // A damaged clip is skipped; after several in a row the card is probably gone, so playing stops.
        if (++_failedInARow >= 3)
        {
            StopEngine();
            Note = PlayerNote.ClipSkipped;
            NoteUnix = Current?.StartUnix ?? 0;
            Changed?.Invoke();
            return;
        }
        Advance(skipped: true);
    }

    private void Advance(bool skipped)
    {
        if (Day is not { } day || MomentIndex < 0) return;
        var skippedAt = day.Moments[MomentIndex].StartUnix;
        var next = MomentIndex + 1;
        if (next >= day.Moments.Count)
        {
            StopEngine();
            Note = PlayerNote.EndOfDay;
            Changed?.Invoke();
            return;
        }
        var newTrip = day.TripOf(next)?.First == next;
        if (newTrip && !ContinueToNextTrip)
        {
            MomentIndex = next;
            StopEngine();
            Note = PlayerNote.EndOfTrip;
            Changed?.Invoke();
            return;
        }
        Note = skipped ? PlayerNote.ClipSkipped : PlayerNote.None;
        if (skipped) NoteUnix = skippedAt;
        var note = Note;
        var noteUnix = NoteUnix;
        Start(next, 0, true);
        if (note == PlayerNote.ClipSkipped && Note == PlayerNote.None)
        {
            Note = note;
            NoteUnix = noteUnix;
            Changed?.Invoke();
        }
    }
}
