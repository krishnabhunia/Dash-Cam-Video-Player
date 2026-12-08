using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using DashCamVideoPlayer.App.Services;
using DashCamVideoPlayer.Core;

namespace DashCamVideoPlayer.App.Views;

/// <summary>
/// "Delete from card": the one window that deletes from the dashcam card. Quick picks tick rows in the list of
/// days, every tick can be changed by hand, and nothing is deleted before the check step. The rules are in
/// <see cref="DeleteList"/> and <see cref="CardDeleter"/>; this window only shows them.
/// </summary>
public partial class DeleteWindow : Window
{
    private static readonly CultureInfo English = CultureInfo.GetCultureInfo("en-GB");
    private readonly MainWindow? _main;
    private readonly string _root;
    private readonly HashSet<DateOnly> _open = new();
    private readonly Dictionary<DateOnly, string> _notes = new();
    private readonly Dictionary<DateOnly, Control> _rows = new();
    private DeleteList _list;
    private IReadOnlyList<SavedVideo> _saved = Array.Empty<SavedVideo>();
    private DeletePlan _plan = DeletePlan.Empty;
    private CancellationTokenSource? _stop;
    private DeleteResult? _result;

    // The XAML loader needs a constructor without arguments.
    public DeleteWindow() : this(null, "", null) { }

    public DeleteWindow(MainWindow? main, string root, DateOnly? openDay)
    {
        InitializeComponent();
        _main = main;
        _root = root;
        _list = new DeleteList(new Card(root, Array.Empty<Clip>()), Array.Empty<ExtraFile>(), TimeZoneInfo.Local);
        var scale = AppState.Settings.TextScale;
        if (Math.Abs(scale - 1) > 0.001)
        {
            Scaler.LayoutTransform = new ScaleTransform(scale, scale);
            Width *= scale;
            Height *= scale;
            MinWidth *= scale;
            MinHeight *= scale;
        }

        var settings = AppState.Settings;
        OlderBox.Text = settings.DeleteOlderThanDays.ToString(English);
        NewestBox.Text = settings.DeleteKeepNewestDays.ToString(English);
        FreeBox.Text = settings.DeleteFreeGigabytes.ToString(English);
        // Every time the window opens it starts from the safe choice: normal recordings only.
        NormalCheck.IsChecked = FrontCheck.IsChecked = RearCheck.IsChecked = PreviewCheck.IsChecked = true;
        foreach (var check in new[] { NormalCheck, EmergencyCheck, EventCheck, ParkingCheck, TimelapseCheck, FrontCheck, RearCheck, PreviewCheck })
            check.IsCheckedChanged += (_, _) => { BuildRows(); Refresh(); };

        // While files are being deleted the window stays, so the result is always seen.
        Closing += (_, e) => { if (_stop is not null) e.Cancel = true; };
        Reload();
        if (openDay is { } day) OpenDay(day);
    }

    // ---------------------------------------------------------------- what the self-test and the main window use

    public DeleteList List => _list;
    public DeletePlan Plan => _plan;
    public string SummaryShown => SummaryText.Text ?? "";
    public bool CanCheck => CheckButton.IsEnabled && CheckButton.IsVisible;
    public bool Busy => _stop is not null;
    public bool DoneShown => DonePanel.IsVisible;
    public string DoneHeadingShown => DoneHeading.Text ?? "";
    public DeleteResult? Result => _result;
    /// <summary>"Older than" counts back from this day. The self-test sets it, so its sample card always gives the same answer.</summary>
    public DateOnly Today { get; set; } = DateOnly.FromDateTime(DateTime.Today);

    public DeleteOptions Options => new(
        NormalCheck.IsChecked == true, EmergencyCheck.IsChecked == true, EventCheck.IsChecked == true, ParkingCheck.IsChecked == true,
        TimelapseCheck.IsChecked == true, FrontCheck.IsChecked == true, RearCheck.IsChecked == true, PreviewCheck.IsChecked == true);

    public void SetOptions(DeleteOptions options)
    {
        NormalCheck.IsChecked = options.Normal;
        EmergencyCheck.IsChecked = options.Emergency;
        EventCheck.IsChecked = options.Events;
        ParkingCheck.IsChecked = options.Parking;
        TimelapseCheck.IsChecked = options.Timelapse;
        FrontCheck.IsChecked = options.Front;
        RearCheck.IsChecked = options.Rear;
        PreviewCheck.IsChecked = options.Previews;
        BuildRows();
        Refresh();
    }

    public static string ListFolder => Path.Combine(SaveRunner.FolderFor(AppState.Settings), "Deleted lists");

    /// <summary>"63 clips", "63 clips and 12 pictures", "1 picture".</summary>
    public static string Things(int clips, int pictures)
    {
        var c = clips == 1 ? "1 clip" : $"{clips} clips";
        var p = pictures == 1 ? "1 picture" : $"{pictures} pictures";
        return clips > 0 && pictures > 0 ? $"{c} and {p}" : pictures > 0 ? p : c;
    }

    private static string Count(int n, string one, string many) => n == 1 ? $"1 {one}" : $"{n} {many}";

    // ---------------------------------------------------------------- reading the card

    /// <summary>Reads the card again. Ticks are dropped, because the days and trips may have changed.</summary>
    public void Reload()
    {
        var settings = AppState.Settings;
        var card = _root.Length > 0 && Directory.Exists(_root) ? CardScanner.Scan(_root) : new Card(_root, Array.Empty<Clip>());
        var extras = _root.Length > 0 && Directory.Exists(_root) ? CardExtras.Scan(_root) : Array.Empty<ExtraFile>();
        _list = new DeleteList(card, extras, TimeZoneInfo.Local, settings.TripBreakMinutes);
        _saved = SavedVideos.InFolder(SaveRunner.FolderFor(settings));
        _notes.Clear();
        foreach (var button in new[] { OlderButton, NewestButton, FreeButton, SavedPickButton, OddButton }) button.Classes.Remove("on");
        PickText.IsVisible = false;
        CardText.Text = _root + Space();
        BuildRows();
        Refresh();
    }

    private string Space()
    {
        try
        {
            if (_root.Length == 0 || Path.GetPathRoot(Path.GetFullPath(_root)) is not { Length: > 0 } drive) return "";
            var info = new DriveInfo(drive);
            return $" · {Sizes.Text(info.AvailableFreeSpace)} free of {Sizes.Text(info.TotalSize)}";
        }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException or NotSupportedException)
        {
            return "";
        }
    }

    // ---------------------------------------------------------------- the list of days

    private void BuildRows()
    {
        DayRows.Children.Clear();
        _rows.Clear();
        EmptyText.IsVisible = _list.Days.Count == 0;
        var oddHeading = false;
        foreach (var day in _list.Days)
        {
            if (day.OddDate && !oddHeading)
            {
                oddHeading = true;
                DayRows.Children.Add(new TextBlock
                {
                    Text = "Odd dates · recorded before the camera clock was set", FontWeight = FontWeight.SemiBold, Margin = new Thickness(12, 12, 12, 6), TextWrapping = TextWrapping.Wrap,
                });
            }
            var row = Row(day);
            _rows[day.Date] = row;
            DayRows.Children.Add(row);
        }
    }

    private static string DayName(DeleteDay day) => day.Date.ToString(day.OddDate ? "dd MMM yyyy" : "ddd dd MMM yyyy", English);

    private Control Row(DeleteDay day)
    {
        var date = day.Date;
        var name = DayName(day);
        var options = Options;
        var whole = _list.IsDayTicked(date);
        var partly = _list.IsDayPartlyTicked(date);

        var tick = new CheckBox { IsChecked = whole ? true : partly ? null : false, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 6, 0) };
        AutomationProperties.SetName(tick, name);
        // A click on a partly ticked day ticks all of it. The list is rebuilt after the click has been handled.
        tick.IsCheckedChanged += (_, _) => Dispatcher.UIThread.Post(() => TickDay(date, partly || tick.IsChecked == true));

        var facts = new List<string>();
        if (day.NormalClips > 0 || day.EmergencyClips > 0)
            facts.Add(Count(day.NormalClips, "clip", "clips") + (day.EmergencyClips > 0 ? $" + {day.EmergencyClips} emergency" : ""));
        if (day.Timeline.Trips.Count > 0) facts.Add(Count(day.Timeline.Trips.Count, "trip", "trips"));
        if (day.FullBytes > 0) facts.Add(Sizes.Text(day.FullBytes) + " full size");
        if (day.PreviewBytes > 0) facts.Add(Sizes.Text(day.PreviewBytes) + " previews");
        if (day.Pictures > 0) facts.Add(Count(day.Pictures, "picture", "pictures"));
        if (day.ParkingClips > 0) facts.Add(Count(day.ParkingClips, "parking clip", "parking clips"));
        var text = new StackPanel
        {
            Children =
            {
                new TextBlock { Text = name, FontWeight = FontWeight.SemiBold },
                new TextBlock { Text = string.Join(" · ", facts), Classes = { "sub" }, TextWrapping = TextWrapping.Wrap },
            },
        };
        Grid.SetColumn(text, 1);

        var note = new TextBlock
        {
            Text = _notes.GetValueOrDefault(date) ?? "", Classes = { "sub" }, TextWrapping = TextWrapping.Wrap, MaxWidth = 150,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0),
        };
        Grid.SetColumn(note, 2);

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto,Auto") };
        grid.Children.Add(tick);
        grid.Children.Add(text);
        grid.Children.Add(note);

        var isOpen = _open.Contains(date);
        if (day.Timeline.Trips.Count > 0)
        {
            var open = new Button
            {
                Content = new TextBlock { Text = isOpen ? "Hide trips" : "Trips" }, Classes = { "secondary" }, Height = 34, Padding = new Thickness(12, 0),
                Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center,
            };
            AutomationProperties.SetName(open, (isOpen ? "Hide the trips of " : "Show the trips of ") + name);
            open.Click += (_, _) => Dispatcher.UIThread.Post(() =>
            {
                if (!_open.Add(date)) _open.Remove(date);
                BuildRows();
            });
            Grid.SetColumn(open, 3);
            grid.Children.Add(open);
        }
        if (!day.Timeline.IsEmpty && _main is not null)
        {
            var play = new Button { Content = new TextBlock { Text = "Play" }, Classes = { "secondary" }, Height = 34, Padding = new Thickness(12, 0), VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(play, "Play " + name);
            play.Click += (_, _) =>
            {
                _main.ShowDay(date, play: true);
                _main.Activate();
            };
            Grid.SetColumn(play, 4);
            grid.Children.Add(play);
        }

        var body = new StackPanel { Children = { grid } };
        if (isOpen) body.Children.Add(Inside(day, options));
        var border = new Border { Classes = { "dayrow" }, Child = body };
        if (whole || partly) border.Classes.Add("ticked");
        return border;
    }

    /// <summary>The opened part of a day: its trips to tick, and what else the day holds.</summary>
    private Control Inside(DeleteDay day, DeleteOptions options)
    {
        var date = day.Date;
        var timeline = day.Timeline;
        var panel = new StackPanel { Margin = new Thickness(30, 4, 0, 2), Spacing = 2 };
        foreach (var trip in timeline.Trips)
        {
            var moments = Enumerable.Range(trip.First, trip.Last - trip.First + 1).Select(i => timeline.Moments[i]).ToList();
            var normal = moments.Count(m => !m.IsEmergency);
            var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            line.Children.Add(new TextBlock
            {
                Text = $"Trip {trip.Number} · {timeline.Local(trip.StartUnix):HH:mm} to {timeline.Local(trip.EndUnix):HH:mm} · {Count(normal, "clip", "clips")}",
                VerticalAlignment = VerticalAlignment.Center,
            });
            if (SavedVideos.Covers(_saved, timeline, trip))
                line.Children.Add(new Border { Classes = { "tag" }, Child = new TextBlock { Text = "Saved as one file" }, VerticalAlignment = VerticalAlignment.Center });
            var tick = new CheckBox { IsChecked = _list.IsTripTicked(date, trip.Number), Content = line };
            var number = trip.Number;
            tick.IsCheckedChanged += (_, _) => Dispatcher.UIThread.Post(() => TickTrip(date, number, tick.IsChecked == true));
            panel.Children.Add(tick);
        }
        if (timeline.Emergencies.Count > 0)
        {
            var times = string.Join(", ", timeline.Emergencies.Select(e => timeline.Local(e.StartUnix).ToString("HH:mm", English)));
            var fate = options.Emergency ? "deleted with their trip, because Emergency clips is ticked" : "kept";
            panel.Children.Add(new TextBlock
            {
                Text = $"{Count(timeline.EmergencyClipCount, "emergency clip", "emergency clips")} at {times} · {fate}", TextWrapping = TextWrapping.Wrap,
                Foreground = Brush("Dc.EmergencyText"), Margin = new Thickness(28, 4, 0, 0),
            });
        }
        if (day.Extras.Count > 0)
        {
            var parts = new List<string>();
            var events = day.Extras.Count(e => e.Thing == CardThing.Event);
            var timelapse = day.Extras.Count(e => e.Thing == CardThing.Timelapse);
            if (events > 0) parts.Add(Count(events, "event picture", "event pictures"));
            if (timelapse > 0) parts.Add(Count(timelapse, "timelapse picture", "timelapse pictures"));
            if (day.ParkingClips > 0) parts.Add(Count(day.ParkingClips, "parking clip", "parking clips"));
            panel.Children.Add(new TextBlock
            {
                Text = string.Join(", ", parts) + " · " + Sizes.Text(day.ExtraBytes) + " · they go only with the whole day, when their kind is ticked on the left",
                Classes = { "sub" }, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(28, 4, 0, 0),
            });
        }
        return panel;
    }

    private IBrush Brush(string key) =>
        this.TryFindResource(key, ActualThemeVariant, out var value) && value is IBrush brush ? brush : Brushes.Gray;

    /// <summary>The save folder or the colours changed: the "Saved as one file" marks and the rows are made again. Ticks stay.</summary>
    public void SavedChanged()
    {
        _saved = SavedVideos.InFolder(SaveRunner.FolderFor(AppState.Settings));
        if (_stop is not null) return;
        BuildRows();
        Refresh();
    }

    /// <summary>Opens a day's trips and brings the day into view.</summary>
    public void OpenDay(DateOnly date)
    {
        if (_list.Day(date) is null) return;
        _open.Add(date);
        BuildRows();
        if (_rows.TryGetValue(date, out var row)) Dispatcher.UIThread.Post(row.BringIntoView, DispatcherPriority.Background);
    }

    public void TickDay(DateOnly date, bool on)
    {
        _list.TickDay(date, on);
        if (!on) _notes.Remove(date);
        BuildRows();
        Refresh();
    }

    public void TickTrip(DateOnly date, int trip, bool on)
    {
        _list.TickTrip(date, trip, on);
        BuildRows();
        Refresh();
    }

    // ---------------------------------------------------------------- quick picks

    private void OnOlder(object? sender, RoutedEventArgs e) => PickOlderThan();
    private void OnNewest(object? sender, RoutedEventArgs e) => PickNewest();
    private void OnFree(object? sender, RoutedEventArgs e) => PickFreeUp();
    private void OnSavedPick(object? sender, RoutedEventArgs e) => PickSaved();
    private void OnOdd(object? sender, RoutedEventArgs e) => PickOdd();
    private void OnClear(object? sender, RoutedEventArgs e) => ClearTicks();

    public bool PickOlderThan(int? days = null)
    {
        if (days is { } given) OlderBox.Text = given.ToString(English);
        if (!Number(OlderBox, 0, 3650, "days", out var n)) return false;
        AppState.Settings = AppState.Settings with { DeleteOlderThanDays = n };
        Picked(OlderButton, $"Older than {Count(n, "day", "days")}", () => _list.PickOlderThan(n, Today), "No day on the card is that old.");
        return true;
    }

    public bool PickNewest(int? days = null)
    {
        if (days is { } given) NewestBox.Text = given.ToString(English);
        if (!Number(NewestBox, 0, 3650, "days", out var n)) return false;
        AppState.Settings = AppState.Settings with { DeleteKeepNewestDays = n };
        Picked(NewestButton, $"Not among the newest {Count(n, "day", "days")}", () => _list.PickKeepNewest(n), $"The card holds no more than {Count(n, "day", "days")}.");
        return true;
    }

    public bool PickFreeUp(int? gigabytes = null)
    {
        if (gigabytes is { } given) FreeBox.Text = given.ToString(English);
        if (!Number(FreeBox, 1, 2000, "GB", out var n)) return false;
        AppState.Settings = AppState.Settings with { DeleteFreeGigabytes = n };
        var options = Options;
        Picked(FreeButton, $"To free up {n} GB", () => _list.PickFreeUp(n, options), "Enough is ticked already.");
        if (_plan.Bytes < n * 1_000_000_000L && _list.AnyTicks)
            PickText.Text += $" Every day is ticked now, and that frees {Sizes.Text(_plan.Bytes)}.";
        return true;
    }

    public void PickSaved()
    {
        var before = TickedTrips();
        var count = _list.PickSaved(_saved);
        foreach (var (date, _) in TickedTrips().Except(before)) _notes[date] = "Saved as one file";
        SavedPickButton.Classes.Add("on");
        foreach (var (date, _) in TickedTrips().Except(before)) _open.Add(date);
        Say(count == 0 ? "No trip on the card is saved as one file for every camera it has." : $"Already saved as one file: {Count(count, "trip", "trips")} ticked.");
        BuildRows();
        Refresh();
    }

    public void PickOdd() => Picked(OddButton, "Clock was not set", () => _list.PickOddDates(), "There are no odd dates on the card.");

    public void ClearTicks()
    {
        _list.Clear();
        _notes.Clear();
        foreach (var button in new[] { OlderButton, NewestButton, FreeButton, SavedPickButton, OddButton }) button.Classes.Remove("on");
        PickText.IsVisible = false;
        BuildRows();
        Refresh();
    }

    private HashSet<(DateOnly, int)> TickedTrips() =>
        _list.Days.SelectMany(d => d.Timeline.Trips.Where(t => _list.IsTripTicked(d.Date, t.Number)).Select(t => (d.Date, t.Number))).ToHashSet();

    private void Picked(Button button, string note, Func<int> pick, string none)
    {
        var before = _list.Days.Where(d => _list.IsDayTicked(d.Date)).Select(d => d.Date).ToHashSet();
        var count = pick();
        foreach (var day in _list.Days.Where(d => _list.IsDayTicked(d.Date) && !before.Contains(d.Date))) _notes[day.Date] = note;
        button.Classes.Add("on");
        BuildRows();
        Refresh();
        Say(count == 0 ? none : $"{note}: {Count(count, "day", "days")} ticked.");
    }

    private void Say(string text)
    {
        PickText.Text = text;
        PickText.IsVisible = true;
    }

    private bool Number(TextBox box, int smallest, int largest, string unit, out int value)
    {
        if (int.TryParse((box.Text ?? "").Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out value) && value >= smallest && value <= largest) return true;
        Say($"Type a whole number of {unit}, from {smallest} to {largest}.");
        return false;
    }

    // ---------------------------------------------------------------- what is ticked

    /// <summary>Works out the plan from the ticks and says what it holds.</summary>
    public void Refresh()
    {
        _plan = _list.Plan(Options);
        var saving = _main?.SavingShown == true;
        if (!_list.AnyTicks) SummaryText.Text = "Nothing is ticked. Tick days or trips in the list, or use a quick pick.";
        else if (_plan.IsEmpty) SummaryText.Text = "The ticked days hold nothing of the kinds and cameras chosen on the left.";
        else
        {
            var text = $"Ticked: {Count(_plan.Lines.Count, "day", "days")} · {Things(_plan.Clips, _plan.Pictures)} · {Sizes.Text(_plan.Bytes)} in {Count(_plan.Items.Count, "file", "files")}";
            if (_plan.KeptEmergencyClips > 0) text += $" · {Count(_plan.KeptEmergencyClips, "emergency clip", "emergency clips")} kept";
            SummaryText.Text = text + (saving ? " · Deleting can start when saving has finished." : "");
        }
        CheckButton.IsEnabled = !_plan.IsEmpty && !saving && _stop is null;
    }

    // ---------------------------------------------------------------- check, deleting, done

    private async void OnCheck(object? sender, RoutedEventArgs e)
    {
        Refresh();
        if (_plan.IsEmpty || !CheckButton.IsEnabled) return;
        // Exactly the plan that the check step showed is the plan that is deleted.
        var plan = _plan;
        var go = await new DeleteCheckWindow(_root, plan, Options).ShowDialog<DeleteGo?>(this);
        if (go is not null) await RunDeleteAsync(go.CopyTo, plan);
    }

    private void OnStop(object? sender, RoutedEventArgs e)
    {
        _stop?.Cancel();
        StopButton.IsEnabled = false;
    }

    /// <summary>Asks a running deletion to stop; the main window calls it when the app closes.</summary>
    public void StopNow() => _stop?.Cancel();

    /// <summary>
    /// Deletes what is ticked. The check step comes before this; the self-test calls it directly on its own sample card.
    /// </summary>
    public async Task<DeleteResult?> RunDeleteAsync(string? copyTo, DeletePlan? confirmed = null)
    {
        Refresh();
        var plan = confirmed ?? _plan;
        if (plan.IsEmpty || _stop is not null || _main?.SavingShown == true) return null;
        _stop = new CancellationTokenSource();
        // The player lets go of its clip first: a file that is open cannot be deleted.
        _main?.BeforeDelete();
        if (_main is not null) await Task.Delay(300); // VLC closes its file a moment after it stops
        ChoosePanel.IsVisible = DonePanel.IsVisible = false;
        BusyPanel.IsVisible = true;
        CheckButton.IsVisible = false;
        CloseButton.IsEnabled = false;
        StopButton.IsEnabled = true;
        BusyProgress.Value = 0;
        BusyText.Text = $"Starting · {Count(plan.Items.Count, "file", "files")}";
        SummaryText.Text = $"Deleting {Things(plan.Clips, plan.Pictures)} from {_root}";

        var progress = new Progress<DeleteProgress>(p =>
        {
            BusyText.Text = $"{(p.Copying ? "Copying" : "Deleting")} file {p.Number} of {p.Total} · {p.Item.Date.ToString("ddd dd MMM yyyy", English)}";
            BusyProgress.Value = (double)p.Number / Math.Max(1, p.Total);
        });
        var request = new DeleteRequest(_root, plan.Items, copyTo, ListFolder);
        var stop = _stop.Token;
        DeleteResult result;
        try
        {
            result = await Task.Run(() => CardDeleter.Run(request, progress, stop, DateTime.Now));
        }
        catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException)
        {
            AppState.Log("Deleting failed: " + e.Message);
            result = new DeleteResult(plan.Items.Count, Array.Empty<DeleteItem>(), new[] { new DeleteFailure(plan.Items[0], e.Message) }, 0, false, false, false, null);
        }
        finally
        {
            _stop.Dispose();
            _stop = null;
        }
        _result = result;
        AppState.Log($"Deleted {result.Deleted.Count} of {result.Total} files from {_root}" + (result.ListFile is null ? "" : ", list: " + result.ListFile));
        Reload();
        _main?.AfterDelete();
        ShowDone(plan, result, copyTo);
        return result;
    }

    private void ShowDone(DeletePlan plan, DeleteResult result, string? copyTo)
    {
        BusyPanel.IsVisible = ChoosePanel.IsVisible = false;
        DonePanel.IsVisible = true;
        CloseButton.IsEnabled = true;
        DoneHeading.Text = result.Complete ? Things(plan.Clips, plan.Pictures) + " deleted"
            : result.Locked ? "Nothing was deleted: the card refuses changes"
            : result.CardGone ? "The card was taken out"
            : result.Stopped ? "Deleting was stopped"
            : "Some files could not be deleted";
        DoneLines.Children.Clear();
        void Line(string text) => DoneLines.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap });
        Line($"{result.Deleted.Count} of {Count(result.Total, "file", "files")} deleted · {Sizes.Text(result.Bytes)} freed.");
        if (result.Copied > 0 && copyTo is not null) Line($"{Count(result.Copied, "file was", "files were")} copied to {copyTo} first.");
        if (result.Locked) Line("If the card's lock switch is on, slide it and try again.");
        if (result.Failures.Count > 0) Line($"{Count(result.Failures.Count, "file", "files")} could not be deleted. " + (result.ListFile is null ? result.Failures[0].Reason : "They are named in the list, with the reason."));
        if (result.NotReached > 0) Line($"{Count(result.NotReached, "file was", "files were")} not reached and {(result.NotReached == 1 ? "is" : "are")} still on the card.");
        if (Space() is { Length: > 3 } space) Line("The card now has" + space[2..] + ".");
        DoneList.Text = result.ListFile is null ? "" : "A list of what was deleted is saved as " + result.ListFile + ".";
        DoneList.IsVisible = ListButton.IsVisible = result.ListFile is not null;
        AgainLabel.Text = result.Complete ? "Delete something else" : "Back to the list";
        SummaryText.Text = "The calendar and the day list in the player were read again.";
    }

    private void OnOpenList(object? sender, RoutedEventArgs e)
    {
        if (_result?.ListFile is { } file) MainWindow.OpenInSystem(file);
    }

    private void OnBackToList(object? sender, RoutedEventArgs e) => ShowList();

    /// <summary>Back from the Done step to the list of days.</summary>
    public void ShowList()
    {
        if (_stop is not null) return;
        DonePanel.IsVisible = BusyPanel.IsVisible = false;
        ChoosePanel.IsVisible = true;
        CheckButton.IsVisible = true;
        Refresh();
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close();
}
