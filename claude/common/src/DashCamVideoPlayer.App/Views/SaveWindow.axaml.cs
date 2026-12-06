using System.Globalization;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using DashCamVideoPlayer.App.Services;
using DashCamVideoPlayer.Core;

namespace DashCamVideoPlayer.App.Views;

public enum SaveScope { Trip, Day, Range, Days }

/// <summary>
/// "Save as one file": opened from the player's Save buttons, it starts with the trip or day being watched and
/// with the choices from Settings. It returns what to save; the main window does the saving.
/// </summary>
public partial class SaveWindow : Window
{
    private static readonly CultureInfo English = CultureInfo.GetCultureInfo("en-GB");
    private readonly CardIndex? _index;
    private readonly DayTimeline? _day;
    private readonly Trip? _trip;
    private readonly List<(CheckBox Box, DateOnly Date)> _days = new();
    private IReadOnlyList<SaveRequest> _requests = Array.Empty<SaveRequest>();

    // The XAML loader needs a constructor without arguments.
    public SaveWindow() : this(null, null, null, SaveScope.Day, DateTime.Now) { }

    public SaveWindow(CardIndex? index, DayTimeline? day, Trip? trip, SaveScope scope, DateTime now)
    {
        InitializeComponent();
        _index = index;
        _day = day;
        _trip = trip;
        var scale = AppState.Settings.TextScale;
        if (Math.Abs(scale - 1) > 0.001) Scaler.LayoutTransform = new ScaleTransform(scale, scale);
        var settings = AppState.Settings;

        if (day is not null)
        {
            var date = day.Date.ToString("ddd dd MMM yyyy", English);
            TripText.Text = trip is null ? "This trip" : $"This trip · Trip {trip.Number}, {date}, {day.Local(trip.StartUnix):HH:mm} to {day.Local(trip.EndUnix):HH:mm}";
            DayText.Text = $"Whole day · {date}, {day.Trips.Count} {(day.Trips.Count == 1 ? "trip" : "trips")}";
            var from = trip is null ? now : day.Local(trip.StartUnix);
            FromBox.Text = now.ToString("HH:mm", English);
            ToBox.Text = now.AddMinutes(10).ToString("HH:mm", English);
            if (from > now) FromBox.Text = from.ToString("HH:mm", English);
            RearCheck.IsEnabled = day.HasRear;
            if (!day.HasRear) RearCheck.IsChecked = false;
        }
        TripChoice.IsEnabled = trip is not null;
        (scope switch { SaveScope.Trip when trip is not null => TripChoice, SaveScope.Range => RangeChoice, SaveScope.Days => DaysChoice, _ => DayChoice }).IsChecked = true;

        if (index is not null)
        {
            foreach (var entry in index.Days.Where(d => !d.OddDate || settings.ShowOddDates))
            {
                var box = new CheckBox { Content = new TextBlock { Text = $"{entry.Date.ToString("ddd dd MMM yyyy", English)} · {entry.Clips} clips" }, IsChecked = entry.Date == day?.Date };
                box.IsCheckedChanged += (_, _) => Refresh();
                _days.Add((box, entry.Date));
                DaysList.Children.Add(box);
            }
        }

        (settings.SaveEmergency switch { EmergencyMode.Separate => SeparateChoice, EmergencyMode.Only => OnlyChoice, _ => InPlaceChoice }).IsChecked = true;
        (settings.SaveQuality switch { SaveQuality.Compact => CompactChoice, SaveQuality.Preview => PreviewChoice, _ => FullChoice }).IsChecked = true;
        ChaptersCheck.IsChecked = settings.SaveChapters;
        ReportCheck.IsChecked = settings.SaveReport;
        FolderBox.Text = SaveRunner.FolderFor(settings);

        foreach (var radio in new[] { TripChoice, DayChoice, RangeChoice, DaysChoice, InPlaceChoice, SeparateChoice, OnlyChoice, FullChoice, CompactChoice, PreviewChoice })
            radio.IsCheckedChanged += (_, _) => Refresh();
        foreach (var check in new[] { FrontCheck, RearCheck, ChaptersCheck, ReportCheck }) check.IsCheckedChanged += (_, _) => Refresh();
        foreach (var box in new[] { FromBox, ToBox, FolderBox }) box.TextChanged += (_, _) => Refresh();
        Refresh();
    }

    public SaveScope Scope => TripChoice.IsChecked == true ? SaveScope.Trip : RangeChoice.IsChecked == true ? SaveScope.Range : DaysChoice.IsChecked == true ? SaveScope.Days : SaveScope.Day;
    public EmergencyMode Emergency => SeparateChoice.IsChecked == true ? EmergencyMode.Separate : OnlyChoice.IsChecked == true ? EmergencyMode.Only : EmergencyMode.InPlace;
    public SaveQuality Quality => CompactChoice.IsChecked == true ? SaveQuality.Compact : PreviewChoice.IsChecked == true ? SaveQuality.Preview : SaveQuality.Full;
    /// <summary>What Start saving would save right now; the self-test reads it.</summary>
    public IReadOnlyList<SaveRequest> Requests => _requests;
    public bool CanStart => StartButton.IsEnabled;
    public string Problem => ProblemText.IsVisible ? ProblemText.Text ?? "" : "";

    /// <summary>Sets the choices from code; the self-test uses it.</summary>
    public void Choose(SaveScope scope, EmergencyMode emergency, SaveQuality quality, string folder, string? from = null, string? to = null)
    {
        (scope switch { SaveScope.Trip => TripChoice, SaveScope.Range => RangeChoice, SaveScope.Days => DaysChoice, _ => DayChoice }).IsChecked = true;
        (emergency switch { EmergencyMode.Separate => SeparateChoice, EmergencyMode.Only => OnlyChoice, _ => InPlaceChoice }).IsChecked = true;
        (quality switch { SaveQuality.Compact => CompactChoice, SaveQuality.Preview => PreviewChoice, _ => FullChoice }).IsChecked = true;
        FolderBox.Text = folder;
        if (from is not null) FromBox.Text = from;
        if (to is not null) ToBox.Text = to;
        Refresh();
    }

    private static bool Time(string? text, out TimeOnly time) =>
        TimeOnly.TryParseExact((text ?? "").Trim().Replace('.', ':'), new[] { "H:mm", "HH:mm" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out time);

    private void Refresh()
    {
        DaysBox.IsVisible = DaysChoice.IsChecked == true;
        // The camera keeps a small preview of the front picture only.
        RearCheck.IsEnabled = _day?.HasRear == true && Quality != SaveQuality.Preview;
        string? problem = null;
        var requests = new List<SaveRequest>();
        var options = new SaveOptions(FrontCheck.IsChecked == true, RearCheck.IsChecked == true && RearCheck.IsEnabled, Emergency, Quality, ChaptersCheck.IsChecked == true);
        var folder = (FolderBox.Text ?? "").Trim();
        var report = ReportCheck.IsChecked == true;

        void Add(DayTimeline day, IReadOnlyList<SaveJob> jobs, string title)
        {
            if (jobs.Count > 0) requests.Add(new SaveRequest(day, jobs, Quality, folder, report, title));
        }

        if (_day is { } shown && _index is { } index)
        {
            var date = shown.Date.ToString("ddd dd MMM yyyy", English);
            switch (Scope)
            {
                case SaveScope.Trip when _trip is not null:
                    Add(shown, SavePlanner.ForTrip(shown, _trip, options), $"{date} · Trip {_trip.Number}");
                    break;
                case SaveScope.Range:
                    if (!Time(FromBox.Text, out var from) || !Time(ToBox.Text, out var to)) problem = "Type both times like 13:45.";
                    else if (to <= from) problem = "The end time must be after the start time.";
                    else Add(shown, SavePlanner.ForRange(shown, from, to, options), $"{date} · {from:HH:mm} to {to:HH:mm}");
                    break;
                case SaveScope.Days:
                    foreach (var (box, day) in _days.Where(d => d.Box.IsChecked == true))
                    {
                        var timeline = day == shown.Date ? shown : index.Day(day);
                        Add(timeline, SavePlanner.ForDay(timeline, options), day.ToString("ddd dd MMM yyyy", English));
                    }
                    if (!_days.Any(d => d.Box.IsChecked == true)) problem = "Tick at least one day.";
                    break;
                default:
                    Add(shown, SavePlanner.ForDay(shown, options), date);
                    break;
            }
        }
        if (problem is null && !options.Front && !options.Rear) problem = "Tick at least one camera.";
        if (problem is null && requests.Count == 0)
            problem = Emergency == EmergencyMode.Only ? "There are no emergency clips in this choice." : "There are no clips in this choice.";
        if (problem is null && folder.Length == 0) problem = "Choose a folder to save to.";

        FilesList.Children.Clear();
        var names = requests.SelectMany(r => r.Jobs).ToList();
        foreach (var job in names.Take(8))
            FilesList.Children.Add(new TextBlock { Text = $"{job.FileName} · {job.Clips.Count} clips", TextWrapping = TextWrapping.Wrap });
        if (names.Count > 8) FilesList.Children.Add(new TextBlock { Text = $"and {names.Count - 8} more files", Classes = { "sub" } });

        long bytes = names.Sum(j => j.Bytes);
        var size = Quality == SaveQuality.Compact ? "much smaller than the " + Bytes(bytes) + " of the clips" : "about " + Bytes(bytes);
        var free = FreeSpace(folder);
        SizeText.Text = names.Count == 0 ? "" : $"Size: {size}." + (free is null ? "" : $" Free on the drive: {Bytes(free.Value)}.");
        if (problem is null && Quality != SaveQuality.Compact && free is { } room && bytes > room - 50_000_000)
            problem = $"Not enough space to save: the videos need about {Bytes(bytes)} and the drive has {Bytes(room)} free. Choose another folder, or use Compact quality.";
        if (problem is null && FfmpegLocator.Find() is null) problem = SaveRunner.MissingFfmpeg;

        ProblemText.Text = problem;
        ProblemText.IsVisible = problem is not null;
        StartButton.IsEnabled = problem is null;
        _requests = problem is null ? requests : Array.Empty<SaveRequest>();
    }

    public static string Bytes(long bytes) => bytes >= 1_000_000_000
        ? (bytes / 1e9).ToString("0.0", English) + " GB"
        : Math.Max(1, bytes / 1_000_000).ToString(English) + " MB";

    /// <summary>Free bytes on the drive that holds a folder (the folder may not exist yet); null when unknown.</summary>
    private static long? FreeSpace(string folder)
    {
        try
        {
            if (folder.Length == 0 || !Path.IsPathRooted(folder)) return null;
            var root = Path.GetPathRoot(Path.GetFullPath(folder));
            return string.IsNullOrEmpty(root) ? null : new DriveInfo(root).AvailableFreeSpace;
        }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }

    private async void OnBrowse(object? sender, RoutedEventArgs e)
    {
        var picked = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Save videos to", AllowMultiple = false });
        if (picked.Count > 0 && picked[0].TryGetLocalPath() is { } path) FolderBox.Text = path;
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(null);

    private void OnStart(object? sender, RoutedEventArgs e)
    {
        Refresh();
        if (_requests.Count == 0) return;
        // The folder typed here becomes the save folder from now on.
        var folder = _requests[0].Folder;
        if (!string.Equals(folder, SaveRunner.FolderFor(AppState.Settings), StringComparison.OrdinalIgnoreCase))
        {
            AppState.Settings = AppState.Settings with { SaveFolder = folder };
            AppState.Save();
        }
        Close(_requests);
    }
}
