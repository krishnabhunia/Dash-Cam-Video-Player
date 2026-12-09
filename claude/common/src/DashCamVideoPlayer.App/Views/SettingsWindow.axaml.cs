using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using DashCamVideoPlayer.App.Services;
using DashCamVideoPlayer.Core;

namespace DashCamVideoPlayer.App.Views;

/// <summary>Settings take effect straight away and are saved when the window closes.</summary>
public partial class SettingsWindow : Window
{
    private readonly MainWindow? _main;
    private readonly AppSettings _before = AppState.Settings;
    private bool _filling = true;

    public SettingsWindow() : this(null) { }

    public SettingsWindow(MainWindow? main)
    {
        InitializeComponent();
        _main = main;
        var s = AppState.Settings;
        ApplyScale();
        VersionLine.Text = $"Dash Cam Video Player {BuildInfo.DisplayVersion} · {BuildInfo.Channel} · {BuildInfo.InstallKind}";

        CardBox.Text = s.CardFolder ?? "";
        SaveBox.Text = SaveRunner.FolderFor(s);
        CameraBox.ItemsSource = new[] { "Front camera", "Rear camera", "Both cameras" };
        CameraBox.SelectedIndex = (int)s.FirstView;
        BothLayoutBox.ItemsSource = new[] { "Two equal halves", "One large, one small" };
        BothLayoutBox.SelectedIndex = (int)s.BothLayout;
        BothFirstBox.ItemsSource = new[] { "Front", "Rear" };
        BothFirstBox.SelectedIndex = s.BothFirst == Camera.Rear ? 1 : 0;
        SoundFromBox.ItemsSource = new[] { "Front camera", "Rear camera" };
        SoundFromBox.SelectedIndex = s.SoundFrom == Camera.Rear ? 1 : 0;
        IdleBox.ItemsSource = new[] { "A small clock and a progress line", "Nothing" };
        IdleBox.SelectedIndex = (int)s.FullScreenIdle;
        HideBox.Value = s.FullScreenHideSeconds;
        PictureBox.ItemsSource = new[] { "Full quality", "Preview (lighter)" };
        PictureBox.SelectedIndex = s.Picture == StreamKind.Preview ? 1 : 0;
        BreakBox.Value = s.TripBreakMinutes;
        TripEndBox.ItemsSource = new[] { "Go on to the next trip", "Stop" };
        TripEndBox.SelectedIndex = s.ContinueToNextTrip ? 0 : 1;
        SoundCheck.IsChecked = s.Sound;
        OddCheck.IsChecked = s.ShowOddDates;
        QualityBox.ItemsSource = new[] { "Full quality", "Compact", "Preview" };
        QualityBox.SelectedIndex = (int)s.SaveQuality;
        EmergencyBox.ItemsSource = new[] { "Keep them in their place", "Separate files", "Emergency clips only" };
        EmergencyBox.SelectedIndex = (int)s.SaveEmergency;
        ChaptersCheck.IsChecked = s.SaveChapters;
        ReportCheck.IsChecked = s.SaveReport;
        ThemeBox.ItemsSource = AppSettings.Themes;
        ThemeBox.SelectedIndex = Math.Max(0, AppSettings.Themes.ToList().IndexOf(s.Theme));
        TextSizeBox.ItemsSource = AppSettings.TextSizes;
        TextSizeBox.SelectedIndex = Math.Max(0, AppSettings.TextSizes.ToList().IndexOf(s.TextSize));
        AutoUpdate.IsChecked = s.AutoUpdate;
        IncludeBeta.IsChecked = s.IncludeBeta;
        _filling = false;

        foreach (var box in new[] { CameraBox, PictureBox, TripEndBox, QualityBox, EmergencyBox, ThemeBox, TextSizeBox, BothLayoutBox, BothFirstBox, SoundFromBox, IdleBox }) box.SelectionChanged += (_, _) => Read();
        HideBox.ValueChanged += (_, _) => Read();
        foreach (var check in new[] { SoundCheck, OddCheck, ChaptersCheck, ReportCheck }) check.IsCheckedChanged += (_, _) => Read();
        BreakBox.ValueChanged += (_, _) => Read();
        SaveBox.LostFocus += (_, _) => Read();
        CardBox.LostFocus += (_, _) => Read();
        AutoUpdate.IsCheckedChanged += (_, _) =>
        {
            // While updates are paused the box is only a picture of the pause; it changes nothing.
            if (!_filling && !AppState.Settings.UpdatesPaused) AppState.Settings = AppState.Settings with { AutoUpdate = AutoUpdate.IsChecked == true };
        };
        IncludeBeta.IsCheckedChanged += (_, _) =>
        {
            if (_filling) return;
            AppState.Settings = AppState.Settings with { IncludeBeta = IncludeBeta.IsChecked == true };
            _main?.ChannelChanged();
        };
        Closing += (_, _) =>
        {
            Read();
            AppState.Save();
            var now = AppState.Settings;
            // A new folder or trip break means the card is read again.
            var card = !string.Equals(now.CardFolder, _before.CardFolder, StringComparison.OrdinalIgnoreCase) || now.TripBreakMinutes != _before.TripBreakMinutes;
            _main?.SettingsChanged(card);
        };
        RefreshPause();
    }

    private void ApplyScale()
    {
        var scale = AppState.Settings.TextScale;
        Scaler.LayoutTransform = Math.Abs(scale - 1) < 0.001 ? null : new ScaleTransform(scale, scale);
    }

    /// <summary>Takes every choice into the settings. Colours and text size show at once.</summary>
    public void Read()
    {
        if (_filling) return;
        var s = AppState.Settings;
        var card = (CardBox.Text ?? "").Trim();
        string? cardFolder = s.CardFolder;
        FolderProblem.IsVisible = false;
        if (card.Length > 0 && !string.Equals(card, s.CardFolder, StringComparison.OrdinalIgnoreCase))
        {
            if (CardScanner.Resolve(card) is { } resolved)
            {
                cardFolder = resolved;
                CardBox.Text = resolved;
            }
            else
            {
                FolderProblem.Text = $"{card} holds no Qubo dashcam recordings (no Rec folder), so the dashcam folder was not changed.";
                FolderProblem.IsVisible = true;
            }
        }
        var save = (SaveBox.Text ?? "").Trim();
        var look = (ThemeBox.SelectedIndex, TextSizeBox.SelectedIndex);
        AppState.Settings = s with
        {
            CardFolder = cardFolder,
            SaveFolder = save.Length == 0 || string.Equals(save, SaveRunner.DefaultFolder, StringComparison.OrdinalIgnoreCase) ? null : save,
            StartCamera = CameraBox.SelectedIndex == 1 ? Camera.Rear : Camera.Front,
            StartView = (PlayerView)Math.Clamp(CameraBox.SelectedIndex, 0, 2),
            BothLayout = BothLayoutBox.SelectedIndex == 1 ? BothLayout.LargeSmall : BothLayout.Halves,
            BothFirst = BothFirstBox.SelectedIndex == 1 ? Camera.Rear : Camera.Front,
            SoundFrom = SoundFromBox.SelectedIndex == 1 ? Camera.Rear : Camera.Front,
            FullScreenIdle = IdleBox.SelectedIndex == 1 ? FullScreenIdle.Nothing : FullScreenIdle.ClockAndLine,
            FullScreenHideSeconds = (int)Math.Clamp(HideBox.Value ?? 3, AppSettings.SmallestHideSeconds, AppSettings.LargestHideSeconds),
            Picture = PictureBox.SelectedIndex == 1 ? StreamKind.Preview : StreamKind.Full,
            TripBreakMinutes = (int)Math.Clamp(BreakBox.Value ?? 3, AppSettings.SmallestTripBreak, AppSettings.LargestTripBreak),
            ContinueToNextTrip = TripEndBox.SelectedIndex != 1,
            Sound = SoundCheck.IsChecked == true,
            ShowOddDates = OddCheck.IsChecked == true,
            SaveQuality = (SaveQuality)Math.Clamp(QualityBox.SelectedIndex, 0, 2),
            SaveEmergency = (EmergencyMode)Math.Clamp(EmergencyBox.SelectedIndex, 0, 2),
            SaveChapters = ChaptersCheck.IsChecked == true,
            SaveReport = ReportCheck.IsChecked == true,
            Theme = AppSettings.Themes[Math.Clamp(look.Item1, 0, AppSettings.Themes.Count - 1)],
            TextSize = AppSettings.TextSizes[Math.Clamp(look.Item2, 0, AppSettings.TextSizes.Count - 1)],
        };
        if (AppState.Settings.Theme != s.Theme || AppState.Settings.TextSize != s.TextSize)
        {
            ApplyScale();
            _main?.ApplyLook();
            if (_main is null) (Avalonia.Application.Current as App)?.ApplyTheme(AppState.Settings.Theme);
        }
    }

    /// <summary>Sets the choices for both cameras and full screen from code; the self-test uses it.</summary>
    public void ChooseViews(PlayerView start, BothLayout layout, Camera first, Camera soundFrom, FullScreenIdle idle, int hideSeconds)
    {
        CameraBox.SelectedIndex = (int)start;
        BothLayoutBox.SelectedIndex = (int)layout;
        BothFirstBox.SelectedIndex = first == Camera.Rear ? 1 : 0;
        SoundFromBox.SelectedIndex = soundFrom == Camera.Rear ? 1 : 0;
        IdleBox.SelectedIndex = (int)idle;
        HideBox.Value = hideSeconds;
        Read();
    }

    /// <summary>Sets the colours and text size from code; the self-test uses it.</summary>
    public void ChooseLook(string theme, string textSize)
    {
        ThemeBox.SelectedIndex = Math.Max(0, AppSettings.Themes.ToList().IndexOf(theme));
        TextSizeBox.SelectedIndex = Math.Max(0, AppSettings.TextSizes.ToList().IndexOf(textSize));
        Read();
    }

    /// <summary>After a downgrade: the "updates are paused" line with Resume updates, and automatic install switched off.</summary>
    public void RefreshPause()
    {
        var paused = AppState.Settings.UpdatesPaused;
        PausedRow.IsVisible = paused;
        AutoUpdate.IsEnabled = !paused;
        _filling = true;
        AutoUpdate.IsChecked = AppState.Settings.AutoUpdate;
        _filling = false;
    }

    private async Task<string?> PickAsync(string title)
    {
        var picked = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title, AllowMultiple = false });
        return picked.Count > 0 ? picked[0].TryGetLocalPath() : null;
    }

    private async void OnBrowseCard(object? sender, RoutedEventArgs e)
    {
        if (await PickAsync("Choose the dashcam folder") is not { } folder) return;
        CardBox.Text = folder;
        Read();
    }

    private async void OnBrowseSave(object? sender, RoutedEventArgs e)
    {
        if (await PickAsync("Save videos to") is not { } folder) return;
        SaveBox.Text = folder;
        Read();
    }

    private void OnUpdate(object? sender, RoutedEventArgs e) => _main?.ShowUpdate(this);

    private void OnDowngrade(object? sender, RoutedEventArgs e)
    {
        if (_main is not null) new DowngradeWindow(_main).ShowDialog(this);
    }

    private void OnResume(object? sender, RoutedEventArgs e)
    {
        _main?.ResumeUpdates();
        RefreshPause();
    }

    private void OnInfo(object? sender, RoutedEventArgs e) => new InfoWindow().ShowDialog(this);

    private void OnClose(object? sender, RoutedEventArgs e) => Close();
}
