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

/// <summary>What the video area shows: one camera, or the front and the rear camera together.</summary>
public enum PlayerView { Front, Rear, Both }

/// <summary>How the two pictures of <see cref="PlayerView.Both"/> are placed: side by side, or one large with the other small in a corner.</summary>
public enum BothLayout { Halves, LargeSmall }

/// <summary>What stays on the picture in full screen while the mouse is still.</summary>
public enum FullScreenIdle { ClockAndLine, Nothing }

/// <summary>Why the second picture of <see cref="PlayerView.Both"/> is empty.</summary>
public enum SecondNote { None, NoRecording, NotPlayable }

/// <summary>
/// Plays a day as one continuous recording: it starts the next clip when one ends, keeps the place when the
/// camera is switched, and turns "13:47" into a clip and a number of seconds into it.
/// </summary>
public sealed class PlayerController
{
    public static readonly IReadOnlyList<double> Rates = new[] { 1.0, 2.0, 4.0, 8.0 };

    /// <summary>After the rear picture was pulled back in step, it is left alone for this many checks.</summary>
    public const int StepPause = 10;

    private readonly IPlayerEngine _engine;
    private readonly Func<IPlayerEngine?>? _makeSecond;
    private IPlayerEngine? _second;
    private bool _secondTried;
    private bool _secondOpen;
    private bool _secondEnded;
    private int _stepWait;
    private bool _open;
    private int _failedInARow;

    /// <param name="engine">Plays the camera that leads.</param>
    /// <param name="second">Makes the engine for the second picture the first time Both is asked for; null when there is none.</param>
    public PlayerController(IPlayerEngine engine, Func<IPlayerEngine?>? second = null)
    {
        _engine = engine;
        _makeSecond = second;
        engine.Ended += OnEnded;
        engine.Failed += OnFailed;
    }

    public DayTimeline? Day { get; private set; }
    public int MomentIndex { get; private set; } = -1;
    public PlayerView View { get; private set; } = PlayerView.Front;
    /// <summary>The camera that leads: its clip sets the clock and starts the next clip. With Both it is the front camera.</summary>
    public Camera Camera => View == PlayerView.Rear ? Camera.Rear : Camera.Front;
    /// <summary>With Both: why the rear picture is empty, if it is.</summary>
    public SecondNote Second { get; private set; }
    /// <summary>True while the second engine has a clip open.</summary>
    public bool SecondOpen => _secondOpen;
    /// <summary>False when no second picture can be shown (no second engine, or it could not be started).</summary>
    public bool CanShowBoth => _makeSecond is not null && !(_secondTried && _second is null);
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

    public void Load(DayTimeline day, Camera camera, StreamKind picture, bool play) =>
        Load(day, camera == Camera.Rear ? PlayerView.Rear : PlayerView.Front, picture, play);

    /// <summary>Shows a day from its first clip. Both falls back to Front for a day without rear clips.</summary>
    public void Load(DayTimeline day, PlayerView view, StreamKind picture, bool play)
    {
        Day = day;
        View = view == PlayerView.Both && (!day.HasRear || SecondEngine() is null) ? PlayerView.Front : view;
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
        if (IsPlaying)
        {
            _engine.Pause();
            if (_secondOpen) _second!.Pause();
            IsPlaying = false;
        }
        else if (!_open) { Note = PlayerNote.None; Start(MomentIndex, 0, true); return; }
        else
        {
            _engine.Play();
            if (_secondOpen && !_secondEnded) _second!.Play();
            IsPlaying = true;
        }
        Changed?.Invoke();
    }

    public void SetRate(double rate)
    {
        Rate = Rates.Contains(rate) ? rate : 1;
        _engine.Rate = Rate;
        if (_second is not null) _second.Rate = Rate;
        Changed?.Invoke();
    }

    /// <summary>Front or Rear, at the same moment of the drive.</summary>
    public void SetCamera(Camera camera) => SetView(camera == Camera.Rear ? PlayerView.Rear : PlayerView.Front);

    /// <summary>
    /// Front, Rear or Both, at the same moment of the drive. Both is refused for a day without rear clips and when
    /// there is no second engine. Returns true when the view is the one asked for.
    /// </summary>
    public bool SetView(PlayerView view)
    {
        if (view == View) return true;
        if (view == PlayerView.Both && (Day?.HasRear != true || SecondEngine() is null)) return false;
        var lead = Camera;
        var now = NowUnix;
        View = view;
        if (Camera != lead || !_open || Current is not { } moment)
        {
            Reopen(now);
            return true;
        }
        // The camera that leads goes on undisturbed; only the second picture comes or goes.
        OpenSecond(moment, Math.Clamp(_engine.Position, 0, Math.Max(0, moment.Seconds - 1)), IsPlaying);
        Changed?.Invoke();
        return true;
    }

    /// <summary>Opens the clips on screen again at the same moment, for example after the sound was moved to the other camera.</summary>
    public void Reopen() => Reopen(NowUnix);

    /// <summary>
    /// Call a few times a second while Both plays. When the rear picture has drifted away from the front one it
    /// is put back at the front clip's place. Returns true when it was moved.
    /// </summary>
    public bool KeepInStep()
    {
        if (!_open || !_secondOpen || _secondEnded || !IsPlaying || _second is null) return false;
        if (_stepWait > 0)
        {
            _stepWait--;
            return false;
        }
        var lead = _engine.Position;
        if (Math.Abs(_second.Position - lead) <= StepSeconds(Rate)) return false;
        _second.Seek(lead);
        _stepWait = StepPause;
        return true;
    }

    /// <summary>How far apart the two pictures may be before the rear one is moved. Faster playing reports its place more coarsely.</summary>
    public static double StepSeconds(double rate) => 0.5 + 0.35 * Math.Max(1, rate);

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
            Note = View == PlayerView.Rear ? PlayerNote.NoRear : PlayerNote.ClipSkipped;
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
        OpenSecond(moment, start, play);
        Changed?.Invoke();
    }

    /// <summary>The engine for the second picture; it is made the first time it is needed.</summary>
    private IPlayerEngine? SecondEngine()
    {
        if (_second is not null || _secondTried || _makeSecond is null) return _second;
        _secondTried = true;
        _second = _makeSecond();
        if (_second is null) return null;
        _second.Ended += () => _secondEnded = true; // its last picture stays until the front clip ends too
        _second.Failed += _ =>
        {
            if (!_secondOpen) return;
            _secondOpen = false;
            Second = SecondNote.NotPlayable;
            Changed?.Invoke();
        };
        return _second;
    }

    /// <summary>With Both, starts the rear clip of a moment at the same place as the front clip; otherwise stops the second engine.</summary>
    private void OpenSecond(Moment moment, double start, bool play)
    {
        if (View != PlayerView.Both || SecondEngine() is not { } second)
        {
            StopSecond();
            return;
        }
        if (moment.Rear is not { } rear)
        {
            // No rear recording for this minute: the front goes on alone and the rear picture says so.
            StopSecond();
            Second = SecondNote.NoRecording;
            return;
        }
        second.Open(rear.Path, start);
        second.Rate = Rate;
        if (!play) second.Pause();
        _secondOpen = true;
        _secondEnded = false;
        _stepWait = StepPause;
        Second = SecondNote.None;
    }

    private void StopSecond()
    {
        if (_secondOpen) _second!.Stop();
        _secondOpen = false;
        _secondEnded = false;
        Second = SecondNote.None;
    }

    private void StopEngine()
    {
        if (_open) _engine.Stop();
        _open = false;
        IsPlaying = false;
        StopSecond();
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
