using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using DashCamVideoPlayer.App.Services;
using DashCamVideoPlayer.Core;

namespace DashCamVideoPlayer.App.Views;

public partial class MainWindow : Window
{
    public const double SmallestWidth = 1040;
    public const double SmallestHeight = 700;
    private static readonly CultureInfo English = CultureInfo.GetCultureInfo("en-GB");

    private readonly UpdateService _updates = new();
    private readonly WindowSizer _sizer;
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private readonly DispatcherTimer _hideBars = new();
    private readonly VlcEngine? _engine;
    private VlcEngine? _second; // the second picture of Both; made the first time Both is used
    private readonly PlayerController? _player;
    private readonly string? _engineProblem;
    private bool _closingForUpdate;
    private CardIndex? _index;
    private DateOnly _month;
    private Mp4Info? _clipInfo;
    private string? _clipInfoPath;
    private string? _status;
    private CancellationTokenSource? _saving;
    private DeleteWindow? _deleteWindow;
    private DateOnly? _dayBeforeDelete;
    private bool _fillingBoxes;
    private Mp4Info? _rearInfo;
    private string? _rearInfoPath;
    private bool _fullScreen;
    private bool _barsShown;
    private WindowState _stateBeforeFull = WindowState.Normal;
    private Point? _lastPointer;

    public MainWindow()
    {
        InitializeComponent();
        _sizer = new WindowSizer(this);
        // The first time, the window opens at a comfortable size; after that at the size it was left at.
        if (AppState.Settings.Windows?.ContainsKey("Main") != true)
            AppState.Settings = AppState.Settings with { Windows = WindowPlacements.With(AppState.Settings.Windows, "Main", new WindowPlacement { Width = 1240, Height = 860 }) };
        ApplyLook();
        VersionLabel.Text = BuildInfo.DisplayVersion;

        try
        {
            // The self-test runs on build machines without a sound card.
            _engine = new VlcEngine(sound: AppState.SmokeTestDir is null);
            _engine.Sound = AppState.Settings.Sound;
            _engine.Frame += bitmap => ShowPicture(VideoImage, bitmap);
            _player = new PlayerController(_engine, MakeSecondEngine) { ContinueToNextTrip = AppState.Settings.ContinueToNextTrip };
            _player.Changed += OnPlayerChanged;
        }
        catch (Exception e) when (e is DllNotFoundException or LibVLCSharp.Shared.VLCException or BadImageFormatException or TypeInitializationException)
        {
            _engineProblem = "VLC, the part of the app that plays video, could not be started. " + e.Message;
            AppState.Log(_engineProblem);
        }

        _fillingBoxes = true;
        SpeedBox.ItemsSource = PlayerController.Rates.Select(r => r.ToString("0", English) + "×").ToList();
        SpeedBox.SelectedIndex = 0;
        PictureBox.ItemsSource = new[] { "Full quality", "Preview (lighter)" };
        PictureBox.SelectedIndex = AppState.Settings.Picture == StreamKind.Preview ? 1 : 0;
        _fillingBoxes = false;
        SpeedBox.SelectionChanged += (_, _) =>
        {
            if (!_fillingBoxes && SpeedBox.SelectedIndex >= 0) _player?.SetRate(PlayerController.Rates[SpeedBox.SelectedIndex]);
        };
        PictureBox.SelectionChanged += (_, _) =>
        {
            if (_fillingBoxes) return;
            var picture = PictureBox.SelectedIndex == 1 ? StreamKind.Preview : StreamKind.Full;
            AppState.Settings = AppState.Settings with { Picture = picture };
            _player?.SetPicture(picture);
        };
        Timeline.Chosen += unix => _player?.GoTo(unix);
        FullTimeline.Chosen += unix => _player?.GoTo(unix);
        Panes.DoubleTapped += (_, e) =>
        {
            SetFullScreen(!_fullScreen);
            e.Handled = true;
        };
        VideoBox.SizeChanged += (_, _) => ApplyVideoLayout();
        FullBottom.SizeChanged += (_, _) => ApplyVideoLayout();
        FullTop.SizeChanged += (_, _) => ApplyVideoLayout();
        _hideBars.Tick += (_, _) =>
        {
            // The bars stay while the mouse rests on one of them.
            if (FullTop.IsPointerOver || FullBottom.IsPointerOver) return;
            ShowFullBars(false);
        };
        AddHandler(PointerMovedEvent, OnPointerOverWindow, RoutingStrategies.Tunnel);
        VideoBox.Focusable = true;
        GoToBox.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            GoToTime();
            e.Handled = true;
        };
        _tick.Tick += (_, _) => RefreshClock();
        _tick.Start();
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        RefreshPause();

        Opened += async (_, _) =>
        {
            OpenCard(AppState.Settings.CardFolder, firstRun: true);
            if (AppState.SmokeTestDir is not null) return;
            UpdateService.CleanUp();
            await SettleDowngradeAsync();
            await CheckForUpdateAsync(quiet: true);
        };
        Closing += (_, _) =>
        {
            _tick.Stop();
            _saving?.Cancel();
            _hideBars.Stop();
            _sizer.Save();
            AppState.Save();
            _engine?.Dispose();
            _second?.Dispose();
            // "Install updates automatically": a downloaded update goes in as the app closes.
            if (_closingForUpdate || AppState.Settings.UpdatesPaused || !AppState.Settings.AutoUpdate || _updates.Staged is not { } staged) return;
            if (!UpdateFeed.Allowed(staged, AppState.Settings.IncludeBeta)) return; // betas were switched off since
            try { _updates.Apply(relaunch: false); }
            catch (Exception e) { AppState.Log("Update on close failed: " + e.Message); }
        };
    }

    public UpdateService Updates => _updates;
    public WindowSizer Sizer => _sizer;
    public PlayerController? Player => _player;
    public VlcEngine? Engine => _engine;
    /// <summary>The engine of the second picture; null until Both was used.</summary>
    public VlcEngine? SecondEngine => _second;
    public bool IsFullScreen => _fullScreen;
    public bool FullBarsShown => _fullScreen && FullTop.IsVisible && FullBottom.IsVisible;
    public bool FullIdleShown => _fullScreen && FullClockBox.IsVisible && FullLine.IsVisible;
    public string FullClockShown => FullClock.Text ?? "";
    public bool BothShown => PaneB.IsVisible;
    public string SecondNoteShown => SecondText.IsVisible ? SecondText.Text ?? "" : "";
    public string SoundShown => FullSoundLabel.Text ?? "";
    public string StatusShown => StatusLabel.Text ?? "";
    /// <summary>Where the two pictures sit inside the video area; the self-test checks the layouts with it.</summary>
    public (Rect Front, Rect Rear) PaneBounds => (PaneA.Bounds, PaneB.Bounds);
    public CardIndex? Index => _index;
    public TimelineBar TimelineControl => Timeline;
    public bool StartShown => StartPanel.IsVisible;
    public string NoteShown => NoteBox.IsVisible ? NoteText.Text ?? "" : CenterBox.IsVisible ? CenterText.Text ?? "" : "";
    public string ClockShown => ClockLabel.Text ?? "";
    public bool SavingShown => SavingBar.IsVisible;
    public bool DeleteButtonsShown => DeleteButton.IsVisible && DeleteDayButton.IsVisible;
    public DeleteWindow? DeleteWindowOpen => _deleteWindow;

    /// <summary>True when the video sits above the timeline without covering it; the self-test checks it.</summary>
    public bool VideoFits
    {
        get
        {
            if (!PlayerPanel.IsVisible) return true;
            if (_fullScreen) return VideoBox.Bounds.Height >= 60;
            var video = VideoBox.TranslatePoint(new Point(0, VideoBox.Bounds.Height), this);
            var bar = Timeline.TranslatePoint(new Point(0, 0), this);
            return video is { } v && bar is { } t && v.Y <= t.Y + 1 && VideoBox.Bounds.Height >= 60;
        }
    }

    // ---------------------------------------------------------------- look

    /// <summary>Colours and text size from the settings.</summary>
    public void ApplyLook()
    {
        (Application.Current as App)?.ApplyTheme(AppState.Settings.Theme);
        var scale = AppState.Settings.TextScale;
        Scaler.LayoutTransform = Math.Abs(scale - 1) < 0.001 ? null : new ScaleTransform(scale, scale);
        // Larger text needs a larger smallest window, or the video would be squeezed out.
        _sizer.Use("Main", SmallestWidth * scale, SmallestHeight * scale);
        Timeline.InvalidateVisual();
        FullTimeline.InvalidateVisual();
        FullLine.InvalidateVisual();
        _deleteWindow?.SavedChanged();
        // Buttons made in code took their colours from the old palette.
        if (_player?.Day is { } day && PlayerPanel.IsVisible)
        {
            BuildDayPanel(day);
            BuildCalendar();
            OnPlayerChanged();
        }
    }

    // ---------------------------------------------------------------- the card

    /// <summary>Opens a dashcam folder. With no usable folder the start screen is shown.</summary>
    public void OpenCard(string? folder, bool firstRun = false)
    {
        var resolved = CardScanner.Resolve(folder);
        if (resolved is null && firstRun && string.IsNullOrWhiteSpace(folder)) resolved = CardScanner.Detect();
        Card? card = null;
        if (resolved is not null)
        {
            card = CardScanner.Scan(resolved);
            if (card.Clips.Count == 0) card = null;
        }
        if (card is null)
        {
            _index = null;
            _player?.Unload();
            ShowStart(folder, resolved, found: false);
            return;
        }
        _index = new CardIndex(card, TimeZoneInfo.Local, AppState.Settings.TripBreakMinutes);
        var known = string.Equals(AppState.Settings.CardFolder, resolved, StringComparison.OrdinalIgnoreCase);
        AppState.Settings = AppState.Settings with { CardFolder = resolved };
        AppState.Save();
        FolderLabel.Text = "Reading from " + resolved;
        if (!known && firstRun)
        {
            // First time with this folder: say what was found before going on.
            ShowStart(resolved, resolved, found: true);
            return;
        }
        ShowPlayer();
    }

    private void ShowStart(string? asked, string? resolved, bool found)
    {
        SetFullScreen(false);
        StartPanel.IsVisible = true;
        PlayerPanel.IsVisible = false;
        ChangeFolderButton.IsVisible = SavedButton.IsVisible = DeleteButton.IsVisible = false;
        FolderLabel.Text = "";
        FolderLabel.IsVisible = false;
        StartFolder.Text = resolved ?? asked ?? "";
        OpenPlayerButton.IsEnabled = found;
        StartFacts.Children.Clear();
        var good = found;
        StartStatusBox.Background = Brush(good ? "Pg.CardBg" : "Dc.EmergencyBg");
        StartStatusBox.BorderBrush = Brush(good ? "Dc.Good" : "Dc.Emergency");
        StartStatus.Foreground = Brush(good ? "Dc.Good" : "Dc.EmergencyText");
        if (found && _index is { } index)
        {
            StartStatus.Text = "Found a Qubo dashcam folder: " + resolved;
            var latest = index.LatestDay is { } day ? day.ToString("ddd dd MMM yyyy", English) : "none";
            void Fact(string name, string value) => StartFacts.Children.Add(new Border
            {
                Classes = { "card" }, Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(10),
                Child = new StackPanel { Children = { new TextBlock { Text = name, Classes = { "sub" } }, new TextBlock { Text = value, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap } } },
            });
            Fact("Cameras", index.Card.HasRear ? "Front and Rear" : "Front");
            Fact("Latest day", latest);
            Fact("Emergency clips", index.Card.EmergencyCount.ToString(English));
            Fact("Odd dates set aside", index.Days.Count(d => d.OddDate) + " days");
        }
        else if (string.IsNullOrWhiteSpace(asked))
            StartStatus.Text = "No dashcam folder was found on this computer. Put the card in, or choose the folder that holds the Rec and Emergency folders.";
        else if (resolved is null)
            StartStatus.Text = $"{asked} cannot be opened, or it holds no Qubo dashcam recordings. The card may have been taken out.";
        else
            StartStatus.Text = $"{resolved} looks like a dashcam folder, but it holds no clips.";
    }

    private void ShowPlayer()
    {
        if (_index is not { } index) return;
        StartPanel.IsVisible = false;
        PlayerPanel.IsVisible = true;
        ChangeFolderButton.IsVisible = SavedButton.IsVisible = DeleteButton.IsVisible = true;
        FolderLabel.Text = "Reading from " + index.Card.Root;
        FolderLabel.IsVisible = true;
        ToolTip.SetTip(FolderLabel, index.Card.Root);
        var day = index.LatestDay ?? DateOnly.FromDateTime(DateTime.Today);
        _month = new DateOnly(day.Year, day.Month, 1);
        ShowDay(day, play: false);
    }

    private IBrush Brush(string key) =>
        this.TryFindResource(key, ActualThemeVariant, out var value) && value is IBrush brush ? brush : Brushes.Gray;

    // ---------------------------------------------------------------- calendar and day

    private void BuildCalendar()
    {
        if (_index is not { } index) return;
        MonthLabel.Text = _month.ToString("MMMM yyyy", English);
        CalendarGrid.Children.Clear();
        foreach (var name in new[] { "Mo", "Tu", "We", "Th", "Fr", "Sa", "Su" })
            CalendarGrid.Children.Add(new TextBlock { Text = name, Classes = { "sub" }, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 2) });
        var lead = ((int)_month.DayOfWeek + 6) % 7;
        for (var i = 0; i < lead; i++) CalendarGrid.Children.Add(new Border());
        var saved = SavedDays();
        var shown = _player?.Day?.Date;
        for (var d = 1; d <= DateTime.DaysInMonth(_month.Year, _month.Month); d++)
        {
            var date = new DateOnly(_month.Year, _month.Month, d);
            var entry = index.Days.FirstOrDefault(e => e.Date == date);
            if (entry is null || (entry.OddDate && !AppState.Settings.ShowOddDates))
            {
                CalendarGrid.Children.Add(new TextBlock { Text = d.ToString(English), Classes = { "sub" }, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Height = 38, Padding = new Thickness(0, 9, 0, 0) });
                continue;
            }
            var label = d.ToString(English) + (saved.Contains(date) ? " •" : "");
            var button = new Button { Content = new TextBlock { Text = label, HorizontalAlignment = HorizontalAlignment.Center }, Classes = { "filter" }, Height = 38, Padding = new Thickness(0), Margin = new Thickness(1), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
            if (date == shown) button.Classes.Add("on");
            AutomationProperties.SetName(button, date.ToString("dddd d MMMM yyyy", English) + $", {entry.Clips} clips");
            ToolTip.SetTip(button, $"{entry.Clips} clips" + (entry.EmergencyClips > 0 ? $", {entry.EmergencyClips} emergency" : "") + (saved.Contains(date) ? ", a video is saved" : ""));
            button.Click += (_, _) => ShowDay(date, play: false);
            CalendarGrid.Children.Add(button);
        }

        var odd = index.Days.Where(e => e.OddDate).ToList();
        OddDays.IsVisible = AppState.Settings.ShowOddDates && odd.Count > 0;
        OddDayButtons.Children.Clear();
        foreach (var entry in odd)
        {
            var button = new Button { Content = new TextBlock { Text = entry.Date.ToString("dd MMM yyyy", English) }, Classes = { "secondary" }, Height = 34, Padding = new Thickness(10, 0), Margin = new Thickness(0, 0, 6, 6) };
            button.Click += (_, _) => ShowDay(entry.Date, play: false);
            OddDayButtons.Children.Add(button);
        }
    }

    /// <summary>Days for which the save folder already holds a video (their names start with the date).</summary>
    private static HashSet<DateOnly> SavedDays()
    {
        var days = new HashSet<DateOnly>();
        try
        {
            var folder = SaveRunner.FolderFor(AppState.Settings);
            if (!Directory.Exists(folder)) return days;
            foreach (var file in Directory.EnumerateFiles(folder, "*.mp4"))
            {
                var name = Path.GetFileName(file);
                if (name.Length >= 10 && DateOnly.TryParseExact(name[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) days.Add(date);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return days;
    }

    /// <summary>Shows a day in the player.</summary>
    public void ShowDay(DateOnly date, bool play)
    {
        if (_index is not { } index) return;
        var day = index.Day(date);
        _month = new DateOnly(date.Year, date.Month, 1);
        _status = null;
        if (_player is null)
        {
            BuildDayPanel(day);
            BuildCalendar();
            OnPlayerChanged();
            return;
        }
        var view = _player.Day is null ? AppState.Settings.FirstView : _player.View;
        if (view == PlayerView.Both && !day.HasRear) view = PlayerView.Front;
        if (_engine is not null) _engine.DecodeSound = LeadHasSound(view);
        _player.Load(day, view, AppState.Settings.Picture, play);
        SyncSound();
        BuildDayPanel(day);
        BuildCalendar();
        OnPlayerChanged();
    }

    private void BuildDayPanel(DayTimeline day)
    {
        DayLabel.Text = day.Date.ToString("ddd dd MMM yyyy", English);
        GoToProblem.IsVisible = false;
        TripsLabel.Text = $"Trips · {day.Trips.Count}";
        TripButtons.Children.Clear();
        foreach (var trip in day.Trips)
        {
            var text = $"Trip {trip.Number} · {day.Local(trip.StartUnix):HH:mm} to {day.Local(trip.EndUnix):HH:mm}";
            var button = new Button { Content = new TextBlock { Text = text }, Classes = { "filter" }, Height = 40, Padding = new Thickness(12, 0), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, Tag = trip.Number };
            button.Click += (_, _) => _player?.GoToMoment(trip.First, play: true);
            TripButtons.Children.Add(button);
        }
        var events = day.Emergencies;
        EmergencyLabel.IsVisible = EmergencyButtons.IsVisible = EmergencyHint.IsVisible = events.Count > 0;
        EmergencyLabel.Text = $"Emergency clips · {day.EmergencyClipCount}";
        EmergencyButtons.Children.Clear();
        foreach (var e in events)
        {
            var button = new Button { Content = new TextBlock { Text = day.Local(e.StartUnix).ToString("HH:mm", English), Foreground = Brush("Dc.EmergencyText") }, Classes = { "secondary" }, Height = 36, Padding = new Thickness(10, 0), Margin = new Thickness(0, 0, 6, 6), BorderBrush = Brush("Dc.Emergency") };
            AutomationProperties.SetName(button, "Emergency clip at " + day.Local(e.StartUnix).ToString("HH:mm", English));
            button.Click += (_, _) => _player?.GoToMoment(e.First, play: true);
            EmergencyButtons.Children.Add(button);
        }

        TimelineLabels.Children.Clear();
        if (!day.IsEmpty)
        {
            for (var i = 0; i < 6; i++)
            {
                var unix = day.StartUnix + (long)Math.Round((day.EndUnix - day.StartUnix) * (i / 5.0));
                var label = new TextBlock { Text = day.Local(unix).ToString("HH:mm", English), Classes = { "sub" }, FontSize = 12, HorizontalAlignment = i == 0 ? HorizontalAlignment.Left : i == 5 ? HorizontalAlignment.Right : HorizontalAlignment.Center };
                // Six labels over five equal stretches: the middle ones sit on the joins between columns.
                Grid.SetColumn(label, i == 5 ? 5 : i);
                if (i is > 0 and < 5) label.Margin = new Thickness(0, 0, 0, 0);
                TimelineLabels.Children.Add(label);
            }
        }
    }

    // ---------------------------------------------------------------- what the player shows

    private void OnPlayerChanged()
    {
        var player = _player;
        var day = player?.Day;
        var moment = player?.Current;
        var has = moment is not null;
        foreach (var button in new[] { PreviousTripButton, BackButton, PlayButton, ForwardButton, NextTripButton })
            button.IsEnabled = has;
        NextEmergencyButton.IsEnabled = has && day!.Emergencies.Any(e => e.First > player!.MomentIndex);
        SaveTripButton.IsEnabled = SaveDayButton.IsEnabled = has && _saving is null;
        PictureButton.IsEnabled = has && _engine is not null;
        foreach (var button in new[] { FullBackButton, FullPlayButton, FullForwardButton, FullNextTripButton }) button.IsEnabled = has;
        FullNextEmergencyButton.IsEnabled = NextEmergencyButton.IsEnabled;
        PlayLabel.Text = FullPlayLabel.Text = player?.IsPlaying == true ? "Pause" : "Play";
        var view = player?.View ?? PlayerView.Front;
        var hasRear = day?.HasRear == true;
        foreach (var button in new[] { FrontButton, FullFrontButton }) SetOn(button, view == PlayerView.Front);
        foreach (var button in new[] { RearButton, FullRearButton })
        {
            SetOn(button, view == PlayerView.Rear);
            button.IsEnabled = hasRear;
        }
        foreach (var button in new[] { BothButton, FullBothButton })
        {
            SetOn(button, view == PlayerView.Both);
            button.IsEnabled = hasRear && player?.CanShowBoth == true;
        }
        ToolTip.SetTip(BothButton, hasRear ? "Both cameras together (B)" : "This day has no rear recordings.");
        RefreshSoundButtons();
        ApplyVideoLayout();

        var trip = has ? day!.TripOf(player!.MomentIndex) : null;
        foreach (var button in TripButtons.Children.OfType<Button>()) SetOn(button, trip is not null && Equals(button.Tag, trip.Number));

        // With Both and the sound taken from the rear camera, the rear clip's index says whether it has sound at all.
        var rear = view == PlayerView.Both ? moment?.Rear : null;
        if (rear?.Path != _rearInfoPath)
        {
            _rearInfoPath = rear?.Path;
            _rearInfo = null;
            if (rear is not null)
            {
                var path = rear.Path;
                Task.Run(() => Mp4Reader.TryRead(path)).ContinueWith(t =>
                {
                    if (_rearInfoPath == path && t.Status == TaskStatus.RanToCompletion) _rearInfo = t.Result;
                }, TaskScheduler.FromCurrentSynchronizationContext());
            }
        }

        // The clip's own index says where the camera skipped frames; it is read once per clip, off the window's thread.
        var clip = moment?.ClipFor(player!.Camera, player.Picture);
        if (clip?.Path != _clipInfoPath)
        {
            _clipInfoPath = clip?.Path;
            _clipInfo = null;
            if (clip is not null)
            {
                var path = clip.Path;
                Task.Run(() => Mp4Reader.TryRead(path)).ContinueWith(t =>
                {
                    if (_clipInfoPath == path && t.Status == TaskStatus.RanToCompletion) _clipInfo = t.Result;
                }, TaskScheduler.FromCurrentSynchronizationContext());
            }
        }
        RefreshClock();
    }

    private static void SetOn(Button button, bool on)
    {
        if (on && !button.Classes.Contains("on")) button.Classes.Add("on");
        else if (!on) button.Classes.Remove("on");
    }

    private void RefreshClock()
    {
        var player = _player;
        var day = player?.Day;
        var moment = player?.Current;
        string? centre = null;
        string? note = null;
        var folderGone = false;
        // A few times a second: the rear picture of Both is kept at the front picture's place, and Mute is kept as set.
        player?.KeepInStep();
        _engine?.EnsureSound();
        _second?.EnsureSound();
        if (_engineProblem is not null) centre = _engineProblem;
        else if (day is null || moment is null)
        {
            ClockLabel.Text = FullTitle.Text = FullClock.Text = "";
            centre = day is { IsEmpty: true } ? "There are no recordings for this day." : null;
            Timeline.Show(day, 0, -1);
            FullTimeline.Show(day, 0, -1);
            FullLine.Show(day, 0, -1);
            StatusLabel.Text = "";
        }
        else
        {
            var now = player!.NowUnix;
            var trip = day.TripOf(player.MomentIndex);
            ClockLabel.Text = FullTitle.Text = $"{day.Date.ToString("ddd dd MMM yyyy", English)} · {day.Local((long)now):HH:mm:ss}" + (trip is null ? "" : $" · Trip {trip.Number}")
                + (moment.IsEmergency ? " · Emergency clip" : "");
            // The small clock of full screen: the time, and the word Emergency while an emergency clip plays.
            FullClock.Text = $"{day.Local((long)now):HH:mm:ss}" + (moment.IsEmergency ? " · Emergency" : "");
            Timeline.Show(day, now, trip?.Number ?? -1);
            FullTimeline.Show(day, now, trip?.Number ?? -1);
            FullLine.Show(day, now, trip?.Number ?? -1);
            StatusLabel.Text = _status ?? (RearIsSilent
                ? "The rear camera recorded no sound for this clip. Choose Front under Sound to hear the front camera."
                : $"Clip {player.MomentIndex + 1} of {day.Moments.Count} · read straight from the card, nothing is copied or joined");
            ToolTip.SetTip(StatusLabel, StatusLabel.Text);

            switch (player.Note)
            {
                case PlayerNote.NoRear: centre = "There is no Rear recording for this moment."; break;
                case PlayerNote.EndOfDay: note = "End of the day's recordings."; break;
                case PlayerNote.EndOfTrip: note = "End of the trip. Press Play for the next one."; break;
                case PlayerNote.ClipSkipped:
                    folderGone = _index is { } index && !Directory.Exists(index.Card.Root);
                    if (folderGone) centre = $"{_index!.Card.Root} cannot be opened. The card may have been taken out.";
                    else note = $"The clip from {day.Local(player.NoteUnix):HH:mm} could not be played and was skipped.";
                    break;
            }
            if (centre is null && note is null && _clipInfo is { } info)
            {
                var offset = now - moment.StartUnix;
                var gap = info.Gaps.FirstOrDefault(g => offset >= g.AtSeconds && offset < g.AtSeconds + g.Seconds);
                if (gap is not null) note = $"The camera recorded no picture for {gap.Seconds:0} seconds here.";
            }
        }
        CenterBox.IsVisible = centre is not null;
        CenterText.Text = centre;
        TryAgainButton.IsVisible = folderGone;
        VideoImage.IsVisible = centre is null;
        NoteBox.IsVisible = note is not null;
        NoteText.Text = note;
        // The rear picture of Both says why it is empty; the front picture goes on beside it.
        var second = player?.View == PlayerView.Both ? player.Second : SecondNote.None;
        SecondText.Text = second switch
        {
            SecondNote.NoRecording => "There is no Rear recording for this moment.",
            SecondNote.NotPlayable => "The Rear clip could not be played.",
            _ => "",
        };
        SecondText.IsVisible = second != SecondNote.None && centre is null;
        SecondImage.IsVisible = second == SecondNote.None && centre is null;
    }

    /// <summary>True when the sound is asked from the rear camera and its clip has no sound track.</summary>
    private bool RearIsSilent
    {
        get
        {
            if (_player is not { } player || !AppState.Settings.Sound) return false;
            return player.View switch
            {
                PlayerView.Rear => _clipInfo is { HasSound: false },
                PlayerView.Both => AppState.Settings.SoundFrom == Camera.Rear && _rearInfo is { HasSound: false },
                _ => false,
            };
        }
    }

    // ---------------------------------------------------------------- both cameras

    private static void ShowPicture(Image image, Avalonia.Media.Imaging.WriteableBitmap bitmap)
    {
        if (!ReferenceEquals(image.Source, bitmap)) image.Source = bitmap;
        image.InvalidateVisual();
    }

    /// <summary>The engine for the rear picture of Both. It is made the first time Both is used, so one camera alone costs nothing extra.</summary>
    private IPlayerEngine? MakeSecondEngine()
    {
        try
        {
            var second = new VlcEngine(sound: AppState.SmokeTestDir is null)
            {
                Sound = AppState.Settings.Sound,
                DecodeSound = AppState.Settings.SoundFrom == Camera.Rear,
            };
            second.Frame += bitmap =>
            {
                var first = SecondImage.Source is null;
                ShowPicture(SecondImage, bitmap);
                if (first) ApplyVideoLayout();
            };
            _second = second;
            return second;
        }
        catch (Exception e) when (e is DllNotFoundException or LibVLCSharp.Shared.VLCException or BadImageFormatException or TypeInitializationException)
        {
            AppState.Log("The second picture could not be started: " + e.Message);
            return null;
        }
    }

    /// <summary>Front, Rear or Both at the same moment. Returns false when Both cannot be shown (no rear recordings that day).</summary>
    public bool SetView(PlayerView view)
    {
        if (_player is not { } player || _engine is null) return false;
        if (view == PlayerView.Both && player.Day?.HasRear != true) return false;
        _engine.DecodeSound = LeadHasSound(view);
        var ok = player.SetView(view);
        SyncSound();
        return ok;
    }

    /// <summary>Two equal halves, or one large picture with the other small in a corner. Remembered in the settings.</summary>
    public void SetLayout(BothLayout layout)
    {
        AppState.Settings = AppState.Settings with { BothLayout = layout };
        OnPlayerChanged();
    }

    /// <summary>Swaps the two pictures: left and right, or large and small.</summary>
    public void SwapBoth()
    {
        AppState.Settings = AppState.Settings with { BothFirst = AppState.Settings.BothFirst == Camera.Front ? Camera.Rear : Camera.Front };
        OnPlayerChanged();
    }

    /// <summary>
    /// Places the pictures. PaneA holds the camera that leads (the front camera with Both), PaneB the rear camera
    /// of Both. The first camera of the settings is the left one, or the large one.
    /// </summary>
    private void ApplyVideoLayout()
    {
        var both = _player?.View == PlayerView.Both;
        var settings = AppState.Settings;
        PaneB.IsVisible = both;
        PaneALabel.IsVisible = both;
        LayoutButton.IsVisible = SwapButton.IsVisible = both;
        // Short names keep the whole row on one line; the tips say what each button does now.
        ToolTip.SetTip(LayoutButton, settings.BothLayout == BothLayout.Halves
            ? "Now two equal halves. Change to one large picture and one small (L)"
            : "Now one large picture and one small. Change to two equal halves (L)");
        ToolTip.SetTip(SwapButton, settings.BothLayout == BothLayout.Halves ? "Swap left and right (S)" : "Swap large and small (S)");

        static void Fill(Border pane, int column, int span, Thickness margin)
        {
            Grid.SetColumn(pane, column);
            Grid.SetColumnSpan(pane, span);
            pane.Width = pane.Height = double.NaN;
            pane.HorizontalAlignment = HorizontalAlignment.Stretch;
            pane.VerticalAlignment = VerticalAlignment.Stretch;
            pane.Margin = margin;
            pane.BorderThickness = default;
            pane.CornerRadius = default;
            pane.Background = null;
            pane.ZIndex = 0;
        }
        // A camera's name sits in the top left corner of its picture; under the top bar of full screen when that shows.
        var underBar = new Thickness(8, 8 + (_barsShown ? FullTop.Bounds.Height : 0), 8, 8);
        PaneALabel.Margin = PaneBLabel.Margin = underBar;
        if (!both)
        {
            Fill(PaneA, 0, 2, default);
            return;
        }
        var frontFirst = settings.BothFirst == Camera.Front;
        if (settings.BothLayout == BothLayout.Halves)
        {
            // A thin dark line between the two halves.
            Fill(frontFirst ? PaneA : PaneB, 0, 1, new Thickness(0, 0, 1, 0));
            Fill(frontFirst ? PaneB : PaneA, 1, 1, new Thickness(1, 0, 0, 0));
            return;
        }
        var large = frontFirst ? PaneA : PaneB;
        var small = frontFirst ? PaneB : PaneA;
        Fill(large, 0, 2, default);
        Fill(small, 0, 2, default);
        (ReferenceEquals(small, PaneA) ? PaneALabel : PaneBLabel).Margin = new Thickness(8);
        // The small picture takes about a third of the width and keeps its own shape (front 4:3, rear 16:9).
        var image = ReferenceEquals(small, PaneA) ? VideoImage : SecondImage;
        var shape = image.Source is { Size: { Width: > 0, Height: > 0 } size } ? size.Height / size.Width : ReferenceEquals(small, PaneA) ? 0.75 : 0.5625;
        var width = Math.Clamp(VideoBox.Bounds.Width * 0.3, 120, 560);
        // In full screen the small picture sits above the bar or the progress line.
        var below = !_fullScreen ? 0 : _barsShown ? FullBottom.Bounds.Height : FullLine.IsVisible ? TimelineBar.ThinHeight + 2 : 0;
        small.Width = width + 4;
        small.Height = Math.Round(width * shape) + 4;
        small.HorizontalAlignment = HorizontalAlignment.Right;
        small.VerticalAlignment = VerticalAlignment.Bottom;
        small.Margin = new Thickness(0, 0, 12, 12 + below);
        small.BorderBrush = Brushes.White;
        small.BorderThickness = new Thickness(2);
        small.CornerRadius = new CornerRadius(6);
        small.Background = Brush("Dc.VideoBg");
        small.ZIndex = 1;
    }

    // ---------------------------------------------------------------- sound

    /// <summary>True when the engine that leads should have the sound for a view: always, except with Both when the rear camera is heard.</summary>
    private static bool LeadHasSound(PlayerView view) => !(view == PlayerView.Both && AppState.Settings.SoundFrom == Camera.Rear);

    /// <summary>
    /// Gives the sound to one engine only. With Both, the engine that is not heard opens its clips without their
    /// sound track, so two sound tracks can never play together. A clip that is open with the wrong choice is
    /// opened again at the same moment.
    /// </summary>
    private void SyncSound()
    {
        if (_engine is null || _player is not { } player) return;
        var settings = AppState.Settings;
        _engine.Sound = settings.Sound;
        _engine.DecodeSound = LeadHasSound(player.View);
        if (_second is not null)
        {
            _second.Sound = settings.Sound;
            _second.DecodeSound = settings.SoundFrom == Camera.Rear;
        }
        if (player.Current is null) return;
        var wrong = _engine.OpenedWithSound != _engine.DecodeSound
            || (player.SecondOpen && _second is not null && _second.OpenedWithSound != _second.DecodeSound);
        if (wrong) player.Reopen();
    }

    /// <summary>Front sound or Rear sound: only one camera is heard. Choosing one also ends Mute.</summary>
    public void SetSound(Camera camera)
    {
        if (_player is not { } player) return;
        // With one camera on screen its own sound is the only one there is.
        if (player.View != PlayerView.Both && player.Camera != camera) return;
        AppState.Settings = AppState.Settings with { Sound = true, SoundFrom = player.View == PlayerView.Both ? camera : AppState.Settings.SoundFrom };
        SyncSound();
        OnPlayerChanged();
    }

    public void SetMute(bool mute)
    {
        AppState.Settings = AppState.Settings with { Sound = !mute };
        SyncSound();
        OnPlayerChanged();
    }

    /// <summary>The camera that is heard now, or null with Mute.</summary>
    public Camera? SoundCamera
    {
        get
        {
            if (!AppState.Settings.Sound || _player is not { } player) return null;
            return player.View == PlayerView.Both ? AppState.Settings.SoundFrom : player.Camera;
        }
    }

    private void RefreshSoundButtons()
    {
        var view = _player?.View ?? PlayerView.Front;
        var heard = SoundCamera;
        SetOn(SoundFrontButton, heard == Camera.Front);
        SetOn(SoundRearButton, heard == Camera.Rear);
        SetOn(MuteButton, !AppState.Settings.Sound);
        SoundFrontButton.IsEnabled = view != PlayerView.Rear;
        SoundRearButton.IsEnabled = view != PlayerView.Front;
        ToolTip.SetTip(SoundFrontButton, view == PlayerView.Rear ? "Only the rear camera is on screen. Choose Both to pick the sound." : "Hear the front camera (A switches front and rear)");
        ToolTip.SetTip(SoundRearButton, view == PlayerView.Front ? "Only the front camera is on screen. Choose Both to pick the sound." : "Hear the rear camera (A switches front and rear)");
        FullSoundLabel.Text = "Sound: " + (heard is { } camera ? camera.ToString() : "Mute");
        FullSpeedLabel.Text = "Speed " + (_player?.Rate ?? 1).ToString("0", English) + "×";
    }

    /// <summary>The one sound button of full screen: front, rear, mute and round again (with one camera: on, mute).</summary>
    public void NextSound()
    {
        if (_player is not { } player) return;
        if (!AppState.Settings.Sound) SetSound(player.View == PlayerView.Both ? Camera.Front : player.Camera);
        else if (player.View == PlayerView.Both && AppState.Settings.SoundFrom == Camera.Front) SetSound(Camera.Rear);
        else SetMute(true);
    }

    // ---------------------------------------------------------------- full screen

    /// <summary>
    /// Full screen: only the video is left. Moving the mouse brings a bar at the top and one at the bottom; they
    /// hide again after a few seconds. While the mouse is still, Settings decide between a small clock with a
    /// thin progress line, and nothing at all.
    /// </summary>
    public void SetFullScreen(bool on)
    {
        if (on == _fullScreen || (on && !PlayerPanel.IsVisible)) return;
        _fullScreen = on;
        if (on)
        {
            _stateBeforeFull = WindowState == WindowState.Maximized ? WindowState.Maximized : WindowState.Normal;
            _sizer.MaximizedBeforeFullScreen = _stateBeforeFull == WindowState.Maximized;
            WindowState = WindowState.FullScreen;
        }
        else if (WindowState == WindowState.FullScreen) WindowState = _stateBeforeFull;

        foreach (var part in new Control[] { TopBar, SidePanel, ViewRow, KeysLine, ActionsBox, Controls, TimelineBox }) part.IsVisible = !on;
        PlayerPanel.ColumnDefinitions[0].Width = new GridLength(on ? 0 : 320);
        PlayerPanel.ColumnSpacing = on ? 0 : 16;
        PlayerPanel.Margin = new Thickness(on ? 0 : 16);
        if (on)
        {
            VideoCard.Padding = new Thickness(0);
            VideoCard.BorderThickness = new Thickness(0);
            VideoCard.CornerRadius = new CornerRadius(0);
            VideoBox.CornerRadius = new CornerRadius(0);
        }
        else
        {
            VideoCard.ClearValue(Border.PaddingProperty);
            VideoCard.ClearValue(Border.BorderThicknessProperty);
            VideoCard.ClearValue(Border.CornerRadiusProperty);
            VideoBox.CornerRadius = new CornerRadius(8);
            _hideBars.Stop();
            _lastPointer = null;
        }
        ShowFullBars(on);
        // The Go to time box is hidden now; with the cursor left in it the keys would do nothing.
        if (on) VideoBox.Focus();
        OnPlayerChanged();
    }

    /// <summary>Shows the two bars of full screen, or hides them and leaves what Settings ask for while the mouse is still.</summary>
    public void ShowFullBars(bool show)
    {
        _barsShown = _fullScreen && show;
        FullTop.IsVisible = FullBottom.IsVisible = _barsShown;
        var idle = _fullScreen && !_barsShown && AppState.Settings.FullScreenIdle == FullScreenIdle.ClockAndLine;
        FullClockBox.IsVisible = FullLine.IsVisible = idle;
        // The mouse pointer hides with the bars.
        VideoBox.Cursor = _fullScreen && !_barsShown ? new Cursor(StandardCursorType.None) : Cursor.Default;
        _hideBars.Stop();
        if (_barsShown)
        {
            _hideBars.Interval = TimeSpan.FromSeconds(Math.Clamp(AppState.Settings.FullScreenHideSeconds, AppSettings.SmallestHideSeconds, AppSettings.LargestHideSeconds));
            _hideBars.Start();
        }
        ApplyVideoLayout();
    }

    private void OnPointerOverWindow(object? sender, PointerEventArgs e)
    {
        if (!_fullScreen) return;
        // Some systems report a "move" when only the picture under the mouse changed; a real move covers some distance.
        var at = e.GetPosition(this);
        if (_lastPointer is { } last && Math.Abs(at.X - last.X) < 3 && Math.Abs(at.Y - last.Y) < 3) return;
        var first = _lastPointer is null;
        _lastPointer = at;
        if (first) return;
        ShowFullBars(true);
    }

    private void StepSpeed(int step) =>
        SpeedBox.SelectedIndex = Math.Clamp(SpeedBox.SelectedIndex + step, 0, PlayerController.Rates.Count - 1);

    // ---------------------------------------------------------------- buttons and keys

    private void OnFront(object? sender, RoutedEventArgs e) => SetView(PlayerView.Front);
    private void OnRear(object? sender, RoutedEventArgs e) => SetView(PlayerView.Rear);
    private void OnBoth(object? sender, RoutedEventArgs e) => SetView(PlayerView.Both);
    private void OnLayout(object? sender, RoutedEventArgs e) => NextLayout();
    private void OnSwap(object? sender, RoutedEventArgs e) => SwapBoth();
    private void OnSoundFront(object? sender, RoutedEventArgs e) => SetSound(Camera.Front);
    private void OnSoundRear(object? sender, RoutedEventArgs e) => SetSound(Camera.Rear);
    private void OnMute(object? sender, RoutedEventArgs e) => SetMute(AppState.Settings.Sound);
    private void OnNextSound(object? sender, RoutedEventArgs e) => NextSound();
    private void OnFullScreen(object? sender, RoutedEventArgs e) => SetFullScreen(!_fullScreen);
    private void OnNextSpeed(object? sender, RoutedEventArgs e) =>
        SpeedBox.SelectedIndex = (SpeedBox.SelectedIndex + 1) % PlayerController.Rates.Count;

    private void NextLayout() =>
        SetLayout(AppState.Settings.BothLayout == BothLayout.Halves ? BothLayout.LargeSmall : BothLayout.Halves);
    private void OnPlayPause(object? sender, RoutedEventArgs e) => _player?.TogglePlay();
    private void OnBack(object? sender, RoutedEventArgs e) => _player?.Skip(-10);
    private void OnForward(object? sender, RoutedEventArgs e) => _player?.Skip(10);
    private void OnPreviousTrip(object? sender, RoutedEventArgs e) => _player?.PreviousTrip();
    private void OnNextTrip(object? sender, RoutedEventArgs e) => _player?.NextTrip();
    private void OnNextEmergency(object? sender, RoutedEventArgs e) => _player?.NextEmergency();
    private void OnGoToTime(object? sender, RoutedEventArgs e) => GoToTime();

    private void OnPreviousMonth(object? sender, RoutedEventArgs e) { _month = _month.AddMonths(-1); BuildCalendar(); }
    private void OnNextMonth(object? sender, RoutedEventArgs e) { _month = _month.AddMonths(1); BuildCalendar(); }

    /// <summary>"13:47", "1347", "13.47" or "13:47:05" in the box: jump there.</summary>
    public bool GoToTime(string? text = null)
    {
        if (text is not null) GoToBox.Text = text;
        if (_player?.Day is not { IsEmpty: false } day) return false;
        var raw = (GoToBox.Text ?? "").Trim().Replace('.', ':').Replace(' ', ':');
        if (raw.Length is 3 or 4 && raw.All(char.IsAsciiDigit)) raw = raw.PadLeft(4, '0').Insert(2, ":");
        var formats = new[] { "H:mm", "HH:mm", "H:mm:ss", "HH:mm:ss" };
        if (!TimeOnly.TryParseExact(raw, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
        {
            GoToProblem.Text = "Type a time such as 13:47.";
            GoToProblem.IsVisible = true;
            return false;
        }
        var unix = day.Unix(time);
        if (unix < day.StartUnix || unix >= day.EndUnix)
        {
            GoToProblem.Text = $"This day's recordings run from {day.Local(day.StartUnix):HH:mm} to {day.Local(day.EndUnix):HH:mm}.";
            GoToProblem.IsVisible = true;
            return false;
        }
        GoToProblem.IsVisible = false;
        _player.GoTo(unix, play: true);
        return true;
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.F1) { ShowInfo(); e.Handled = true; return; }
        // Full screen must always open and close, also while the cursor is in the Go to time box.
        if (e.KeyModifiers == KeyModifiers.None && ((e.Key == Key.F11 && PlayerPanel.IsVisible) || (e.Key == Key.Escape && _fullScreen)))
        {
            SetFullScreen(e.Key == Key.F11 && !_fullScreen);
            e.Handled = true;
            return;
        }
        if (_player is not { } player || !PlayerPanel.IsVisible) return;
        // Typing in a box (Go to time) must stay typing.
        if (e.Source is TextBox || FocusManager?.GetFocusedElement() is TextBox) return;
        if (e.KeyModifiers != KeyModifiers.None) return;
        if (PressKey(e.Key)) e.Handled = true;
    }

    /// <summary>What a key does in the player. Returns false for a key the player does not use.</summary>
    public bool PressKey(Key key)
    {
        if (_player is not { } player) return false;
        switch (key)
        {
            case Key.Space: player.TogglePlay(); break;
            case Key.Left: player.Skip(-10); break;
            case Key.Right: player.Skip(10); break;
            case Key.Up: StepSpeed(+1); break;
            case Key.Down: StepSpeed(-1); break;
            case Key.F: SetView(PlayerView.Front); break;
            case Key.R: if (player.Day?.HasRear == true) SetView(PlayerView.Rear); break;
            case Key.B: SetView(PlayerView.Both); break;
            case Key.L: if (player.View == PlayerView.Both) NextLayout(); break;
            case Key.S: if (player.View == PlayerView.Both) SwapBoth(); break;
            case Key.A:
                // Front sound or rear sound; with one camera on screen there is nothing to switch.
                if (player.View == PlayerView.Both) SetSound(SoundCamera == Camera.Front ? Camera.Rear : Camera.Front);
                break;
            case Key.M: SetMute(AppState.Settings.Sound); break;
            case Key.N: player.NextTrip(); break;
            case Key.E: player.NextEmergency(); break;
            case Key.F11: SetFullScreen(!_fullScreen); break;
            case Key.Escape when _fullScreen: SetFullScreen(false); break;
            default: return false;
        }
        return true;
    }

    private void OnSavePicture(object? sender, RoutedEventArgs e) => SavePicture();

    /// <summary>The rear picture that the last Save a picture wrote with Both on screen; null when it wrote none.</summary>
    public string? LastRearPicture { get; private set; }

    /// <summary>Saves the picture on screen as a PNG file in the save folder. Returns the file, or null.</summary>
    public string? SavePicture()
    {
        if (_engine is null || _player?.Current is null || _player.Day is not { } day) return null;
        LastRearPicture = null;
        try
        {
            var folder = SaveRunner.FolderFor(AppState.Settings);
            var stamp = $"{day.Local((long)_player.NowUnix):yyyy-MM-dd_HHmmss}";
            var path = SaveRunner.FreeName(folder, $"{stamp}_{_player.Camera}.png");
            if (!_engine.SavePicture(path)) return null;
            _status = "Picture saved: " + path;
            // With Both on screen the rear picture is saved too, as its own file.
            if (_player is { View: PlayerView.Both, SecondOpen: true } && _second is { HasPicture: true } second)
            {
                var rear = SaveRunner.FreeName(folder, $"{stamp}_Rear.png");
                if (second.SavePicture(rear))
                {
                    LastRearPicture = rear;
                    _status = $"Two pictures saved: {path} and {Path.GetFileName(rear)}";
                }
            }
            RefreshClock();
            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _status = "The picture could not be saved: " + ex.Message;
            RefreshClock();
            return null;
        }
    }

    private async void OnChangeFolder(object? sender, RoutedEventArgs e)
    {
        if (await PickFolderAsync("Choose the dashcam folder") is { } folder) OpenCard(folder);
    }

    private async void OnStartBrowse(object? sender, RoutedEventArgs e)
    {
        if (await PickFolderAsync("Choose the dashcam folder") is not { } folder) return;
        StartFolder.Text = folder;
        TryStartFolder();
    }

    private void OnScanAgain(object? sender, RoutedEventArgs e)
    {
        if (StartPanel.IsVisible) TryStartFolder();
        else OpenCard(AppState.Settings.CardFolder);
    }

    /// <summary>The start screen's folder box: look there and say what was found.</summary>
    public void TryStartFolder(string? folder = null)
    {
        if (folder is not null) StartFolder.Text = folder;
        var asked = string.IsNullOrWhiteSpace(StartFolder.Text) ? null : StartFolder.Text!.Trim();
        var resolved = CardScanner.Resolve(asked) ?? (asked is null ? CardScanner.Detect() : null);
        if (resolved is not null && CardScanner.Scan(resolved) is { Clips.Count: > 0 } card)
        {
            _index = new CardIndex(card, TimeZoneInfo.Local, AppState.Settings.TripBreakMinutes);
            AppState.Settings = AppState.Settings with { CardFolder = resolved };
            AppState.Save();
            ShowStart(asked, resolved, found: true);
        }
        else
        {
            _index = null;
            ShowStart(asked, resolved, found: false);
        }
    }

    private void OnOpenPlayer(object? sender, RoutedEventArgs e) => ShowPlayer();

    private async Task<string?> PickFolderAsync(string title)
    {
        var picked = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title, AllowMultiple = false });
        return picked.Count > 0 ? picked[0].TryGetLocalPath() : null;
    }

    private void OnSavedVideos(object? sender, RoutedEventArgs e) => OpenInSystem(SaveRunner.FolderFor(AppState.Settings), isFolder: true);

    /// <summary>Opens a file or folder with the system's own program for it.</summary>
    public static void OpenInSystem(string path, bool isFolder = false)
    {
        try
        {
            if (isFolder) Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            AppState.Log($"Could not open {path}: {e.Message}");
        }
    }

    // ---------------------------------------------------------------- saving

    private void OnSaveTrip(object? sender, RoutedEventArgs e) => _ = ShowSaveAsync(SaveScope.Trip);
    private void OnSaveDay(object? sender, RoutedEventArgs e) => _ = ShowSaveAsync(SaveScope.Day);

    private async Task ShowSaveAsync(SaveScope scope)
    {
        if (_index is not { } index || _player?.Day is not { } day || _saving is not null) return;
        var trip = day.TripOf(_player.MomentIndex) ?? day.Trips.FirstOrDefault();
        var window = new SaveWindow(index, day, trip, scope, day.Local((long)_player.NowUnix));
        var requests = await window.ShowDialog<IReadOnlyList<SaveRequest>?>(this);
        if (requests is { Count: > 0 }) await RunSaveAsync(requests);
    }

    /// <summary>Saves the requested videos while the player stays usable. Returns the result of the last request.</summary>
    public async Task<SaveResult> RunSaveAsync(IReadOnlyList<SaveRequest> requests, bool showDone = true)
    {
        _saving = new CancellationTokenSource();
        SavingBar.IsVisible = true;
        SavingProgress.Value = 0;
        OnPlayerChanged();
        // Deleting waits for saving: a clip that is being read must not disappear.
        _deleteWindow?.Refresh();
        var files = new List<string>();
        string? report = null;
        SaveResult result = new(files, null, null, false);
        try
        {
            var runner = new SaveRunner();
            for (var r = 0; r < requests.Count; r++)
            {
                var request = requests[r];
                var part = requests.Count > 1 ? $" ({r + 1} of {requests.Count})" : "";
                var progress = new Progress<SaveProgress>(p =>
                {
                    SavingTitle.Text = $"Saving {request.Title}{part} · {p.What}";
                    SavingProgress.Value = p.Fraction;
                    SavingDetail.Text = p.Clip > 0 ? $"Clip {p.Clip} of {p.Clips} · file {p.Job} of {p.Jobs}" : $"Reading {p.Clips} clips · file {p.Job} of {p.Jobs}";
                });
                result = await runner.RunAsync(request, progress, _saving.Token);
                files.AddRange(result.Files);
                report ??= result.ReportFile;
                if (!result.Ok) break;
            }
        }
        finally
        {
            _saving.Dispose();
            _saving = null;
            SavingBar.IsVisible = false;
            OnPlayerChanged();
            BuildCalendar();
            _deleteWindow?.SavedChanged();
        }
        var all = new SaveResult(files, report, result.Error, result.Cancelled);
        if (showDone) await new SaveDoneWindow(all, requests[0].Folder).ShowDialog(this);
        return all;
    }

    private void OnCancelSaving(object? sender, RoutedEventArgs e) => _saving?.Cancel();

    // ---------------------------------------------------------------- deleting from the card

    private void OnDeleteFromCard(object? sender, RoutedEventArgs e) => OpenDelete(null);
    private void OnDeleteFromDay(object? sender, RoutedEventArgs e) => OpenDelete(_player?.Day?.Date);

    /// <summary>
    /// Opens the Delete window, or brings it forward when it is open already. With a day, that day's trips are
    /// shown; nothing is ticked. The player stays usable beside it, so a day can be looked at before it is deleted.
    /// </summary>
    public DeleteWindow? OpenDelete(DateOnly? day)
    {
        if (_index is not { } index) return null;
        if (_deleteWindow is { } open)
        {
            if (day is { } date) open.OpenDay(date);
            open.Activate();
            return open;
        }
        var window = new DeleteWindow(this, index.Card.Root, day);
        window.Closed += (_, _) => _deleteWindow = null;
        _deleteWindow = window;
        window.Show(this);
        return window;
    }

    /// <summary>The Delete window is about to delete: the player lets go of its clip and waits.</summary>
    public void BeforeDelete()
    {
        _dayBeforeDelete = _player?.Day?.Date;
        _player?.Unload();
        VideoImage.Source = null;
        SecondImage.Source = null;
        PlayerPanel.IsEnabled = HeaderButtons.IsEnabled = false;
    }

    /// <summary>Deleting has ended: the card is read again and the day that was shown comes back, if it still has clips.</summary>
    public void AfterDelete()
    {
        PlayerPanel.IsEnabled = HeaderButtons.IsEnabled = true;
        OpenCard(AppState.Settings.CardFolder);
        if (_dayBeforeDelete is { } day && _index?.Has(day) == true && PlayerPanel.IsVisible) ShowDay(day, play: false);
        _dayBeforeDelete = null;
    }

    // ---------------------------------------------------------------- windows

    private void OnInfo(object? sender, RoutedEventArgs e) => ShowInfo();
    private void ShowInfo() => new InfoWindow().ShowDialog(this);
    private void OnSettings(object? sender, RoutedEventArgs e) => new SettingsWindow(this).ShowDialog(this);
    private void OnUpdate(object? sender, RoutedEventArgs e) => ShowUpdate();

    /// <summary>Settings were changed: the look, the trip break and the card are applied again.</summary>
    public void SettingsChanged(bool cardOrTrips)
    {
        ApplyLook();
        SyncSound();
        if (_player is not null) _player.ContinueToNextTrip = AppState.Settings.ContinueToNextTrip;
        // The layout of Both and what full screen shows may have been changed.
        if (_fullScreen) ShowFullBars(_barsShown);
        OnPlayerChanged();
        if (cardOrTrips) OpenCard(AppState.Settings.CardFolder);
        else if (_index is not null && PlayerPanel.IsVisible) BuildCalendar();
    }

    // ---------------------------------------------------------------- updates (the same in every app)

    private string? _updateText;

    /// <summary>The text of the Update button, for example "Update to v1.1.0"; null hides the button.</summary>
    public string? UpdateText
    {
        get => _updateText;
        set
        {
            _updateText = value;
            UpdateLabel.Text = value ?? "";
            UpdateButton.IsVisible = !string.IsNullOrEmpty(value);
        }
    }

    public bool UpdateVisible => UpdateButton.IsVisible;
    public string VersionText => VersionLabel.Text ?? "";

    /// <summary>"Also offer beta versions" was changed: a beta that was found or downloaded is dropped.</summary>
    public void ChannelChanged()
    {
        _updates.ApplyChannel(AppState.Settings.IncludeBeta);
        if (_updates.Found is null) UpdateText = null;
    }

    /// <summary>The version line and the Update button follow the pause that a downgrade sets.</summary>
    public void RefreshPause()
    {
        var paused = AppState.Settings.UpdatesPaused;
        VersionLabel.Text = BuildInfo.DisplayVersion + (paused ? " · Updates paused" : "");
        if (paused) UpdateText = null;
    }

    /// <summary>"Resume updates": the pause ends and the app looks for a newer version again.</summary>
    public void ResumeUpdates()
    {
        AppState.Settings = UpdatePause.Resume(AppState.Settings);
        AppState.Save();
        RefreshPause();
        if (AppState.SmokeTestDir is null) _ = CheckForUpdateAsync(quiet: true);
    }

    /// <summary>The first start after a downgrade: say once that updates are paused, and offer to resume them.</summary>
    private async Task SettleDowngradeAsync()
    {
        var settings = AppState.Settings;
        if (settings.DowngradedFrom is not { } from) return;
        if (!UpdatePause.Happened(settings, BuildInfo.Version))
        {
            // The older version never got installed, so there is nothing to pause.
            AppState.Settings = UpdatePause.Resume(settings);
            AppState.Save();
            RefreshPause();
            return;
        }
        AppState.Settings = UpdatePause.Seen(settings);
        AppState.Save();
        if (await VersionDialogs.AfterDowngrade(BuildInfo.DisplayVersion, from).ShowDialog<bool>(this)) ResumeUpdates();
    }

    /// <summary>
    /// Opens the Update or downgrade window. It lists every newer and every older version and selects the one the
    /// Update button named.
    /// </summary>
    public VersionsWindow ShowUpdate(Window? owner = null)
    {
        var window = new VersionsWindow(this);
        if (_updates.Found is { } found) window.ViewModel.Prefer(found.Version);
        window.ShowDialog(owner ?? this);
        return window;
    }

    /// <summary>
    /// The Update or the Downgrade pipeline has put another version in place and started it: this one closes,
    /// together with the windows that are still open on top of it.
    /// </summary>
    public void CloseForInstall()
    {
        _closingForUpdate = true;
        foreach (var owned in OwnedWindows.ToArray()) owned.Close();
        Close();
    }

    /// <summary>Looks for a newer version. Returns a line for the Settings window.</summary>
    public async Task<string> CheckForUpdateAsync(bool quiet)
    {
        if (AppState.Settings.UpdatesPaused)
        {
            UpdateText = null;
            return "Updates are paused after a downgrade. Press Resume updates in Settings to look for them again.";
        }
        var check = await _updates.CheckAsync(AppState.Settings.IncludeBeta);
        if (check.Error is not null) return check.Error;
        if (check.Update is null)
        {
            UpdateText = null;
            return $"You have the latest version ({BuildInfo.VersionText}).";
        }

        UpdateText = "Update to v" + check.Update.Version;
        if (AppState.Settings.AutoUpdate)
        {
            try { await _updates.DownloadAsync(check.Update); }
            catch (Exception e) { AppState.Log("Background download failed: " + e.Message); }
        }
        return $"Version {check.Update.Version} is available. Use the \"{UpdateText}\" button at the top right of the main window.";
    }
}
