using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using DashCamVideoPlayer.App.Services;

namespace DashCamVideoPlayer.App.Views;

/// <summary>What a save ended with: the videos made, or why it stopped.</summary>
public partial class SaveDoneWindow : Window
{
    private readonly SaveResult _result;
    private readonly string _folder;

    public SaveDoneWindow() : this(new SaveResult(Array.Empty<string>(), null, null, false), "") { }

    public SaveDoneWindow(SaveResult result, string folder)
    {
        InitializeComponent();
        _result = result;
        _folder = folder;
        var scale = AppState.Settings.TextScale;
        if (Math.Abs(scale - 1) > 0.001) Scaler.LayoutTransform = new ScaleTransform(scale, scale);

        var count = result.Files.Count;
        var videos = count == 1 ? "1 video" : $"{count} videos";
        if (result.Ok) Heading.Text = "Saved " + videos;
        else if (result.Cancelled) Heading.Text = count > 0 ? $"Saving was cancelled after {videos}" : "Saving was cancelled";
        else Heading.Text = "Saving stopped";
        if (!result.Ok)
        {
            Detail.IsVisible = true;
            Detail.Text = (result.Error is null ? "" : result.Error + " ")
                + "The unfinished file was removed. The clips on the card are untouched.";
            Hint.IsVisible = count > 0;
        }
        foreach (var file in result.Files)
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
            row.Children.Add(new TextBlock { Text = Path.GetFileName(file), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
            var play = new Button { Content = new TextBlock { Text = "Play" }, Classes = { "secondary" }, Height = 34, Padding = new Avalonia.Thickness(14, 0) };
            play.Click += (_, _) => MainWindow.OpenInSystem(file);
            Grid.SetColumn(play, 1);
            row.Children.Add(play);
            Files.Children.Add(new Border { Classes = { "card" }, Padding = new Avalonia.Thickness(12, 6), Child = row });
        }
        ReportBox.IsVisible = ReportButton.IsVisible = result.ReportFile is not null;
        if (result.ReportFile is not null)
            ReportText.Text = "The report lists each place where the camera recorded no picture for more than half a second, with the time and how long. It is saved next to the videos as " + Path.GetFileName(result.ReportFile) + ".";
        FolderButton.IsVisible = count > 0;
    }

    private void OnFolder(object? sender, RoutedEventArgs e) => MainWindow.OpenInSystem(_folder, isFolder: true);

    private void OnReport(object? sender, RoutedEventArgs e)
    {
        if (_result.ReportFile is not null) MainWindow.OpenInSystem(_result.ReportFile);
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close();
}
