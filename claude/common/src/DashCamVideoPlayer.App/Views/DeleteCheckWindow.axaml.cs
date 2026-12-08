using System.Globalization;
using System.Text;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using DashCamVideoPlayer.App.Services;
using DashCamVideoPlayer.Core;

namespace DashCamVideoPlayer.App.Views;

/// <summary>What the check step hands back: go ahead, with or without a copy first.</summary>
public sealed record DeleteGo(string? CopyTo);

/// <summary>
/// "Check before deleting": says exactly what will go and what is kept, offers a copy to the computer first,
/// and unlocks its Delete button only after "I know this cannot be undone" is ticked.
/// </summary>
public partial class DeleteCheckWindow : Window
{
    private const int LinesShown = 10;
    private const int FilesShown = 2000;
    private static readonly CultureInfo English = CultureInfo.GetCultureInfo("en-GB");
    private readonly string _root;
    private readonly DeletePlan _plan;

    // The XAML loader needs a constructor without arguments.
    public DeleteCheckWindow() : this("", DeletePlan.Empty, new DeleteOptions()) { }

    public DeleteCheckWindow(string root, DeletePlan plan, DeleteOptions options)
    {
        InitializeComponent();
        _root = root;
        _plan = plan;
        var scale = AppState.Settings.TextScale;
        if (Math.Abs(scale - 1) > 0.001) Scaler.LayoutTransform = new ScaleTransform(scale, scale);

        var things = DeleteWindow.Things(plan.Clips, plan.Pictures);
        Heading.Text = $"{things} will be deleted from {root}";
        DeleteLabel.Text = "Delete " + things;
        foreach (var line in plan.Lines.Take(LinesShown))
        {
            var day = line.Date.ToString(line.OddDate ? "dd MMM yyyy" : "ddd dd MMM yyyy", English) + (line.OddDate ? " (odd date)" : "");
            Lines.Children.Add(new TextBlock { Text = $"{day} · {line.What} · {DeleteWindow.Things(line.Clips, line.Pictures)} · {Sizes.Text(line.Bytes)}", TextWrapping = TextWrapping.Wrap });
        }
        if (plan.Lines.Count > LinesShown)
            Lines.Children.Add(new TextBlock { Text = $"and {plan.Lines.Count - LinesShown} more days", Classes = { "sub" } });

        var cameras = new List<string>();
        if (options.Front) cameras.Add("Front");
        if (options.Rear) cameras.Add("Rear");
        if (options.Previews) cameras.Add("the small preview copies");
        CamerasText.Text = $"{Join(cameras)} · {plan.Items.Count} files · {Sizes.Text(plan.Bytes)} in all.";
        FilesLabel.Text = $"Show all {plan.Items.Count} files";

        var kept = new List<string>();
        if (!options.Emergency) kept.Add(plan.KeptEmergencyClips > 0 ? $"every emergency clip ({plan.KeptEmergencyClips} in what is ticked)" : "every emergency clip");
        if (!options.Normal) kept.Add("the normal recordings");
        if (!options.Events) kept.Add("the event pictures");
        if (!options.Timelapse) kept.Add("the timelapse pictures");
        if (!options.Parking) kept.Add("the parking recordings");
        kept.Add("the camera's own files");
        kept.Add("every folder");
        KeptText.Text = "Kept: " + string.Join(", ", kept.Take(kept.Count - 1)) + " and " + kept[^1] + ".";

        CopyCheck.IsChecked = AppState.Settings.DeleteCopyFirst;
        CopyBox.Text = AppState.Settings.DeleteCopyFolder ?? Path.Combine(SaveRunner.FolderFor(AppState.Settings), "Before deleting");
        CopyCheck.IsCheckedChanged += (_, _) => Refresh();
        KnowCheck.IsCheckedChanged += (_, _) => Refresh();
        CopyBox.TextChanged += (_, _) => Refresh();
        Refresh();
    }

    public bool CanDelete => DeleteButton.IsEnabled;
    public string Problem => ProblemText.IsVisible ? ProblemText.Text ?? "" : "";
    public string ActionText => DeleteLabel.Text ?? "";
    public string KeptShown => KeptText.Text ?? "";

    /// <summary>Sets the choices from code; the self-test uses it.</summary>
    public void Choose(bool know, bool copy, string? folder = null)
    {
        KnowCheck.IsChecked = know;
        CopyCheck.IsChecked = copy;
        if (folder is not null) CopyBox.Text = folder;
        Refresh();
    }

    private static string Join(IReadOnlyList<string> parts) => parts.Count switch
    {
        0 => "Nothing",
        1 => Upper(parts[0]),
        _ => Upper(string.Join(", ", parts.Take(parts.Count - 1)) + " and " + parts[^1]),
    };

    private static string Upper(string text) => text.Length == 0 ? text : char.ToUpper(text[0], English) + text[1..];

    private void Refresh()
    {
        var copy = CopyCheck.IsChecked == true;
        CopyBox.IsEnabled = BrowseButton.IsEnabled = copy;
        var folder = (CopyBox.Text ?? "").Trim();
        string? problem = null;
        if (_plan.IsEmpty) problem = "Nothing is ticked.";
        else if (copy)
        {
            if (folder.Length == 0 || !Path.IsPathRooted(folder)) problem = "Choose a folder on the computer for the copy.";
            else if (CardGuard.IsOnCard(_root, folder)) problem = "The folder for the copy is on the card itself. Choose a folder on the computer.";
            else if (FreeSpace(folder) is { } free && _plan.Bytes > free - 50_000_000)
                problem = $"Not enough space for the copy: it needs {Sizes.Text(_plan.Bytes)} and that drive has {Sizes.Text(free)} free.";
        }
        CopyText.Text = copy
            ? "Each file is copied, checked for size, and only then deleted from the card. The copy keeps the card's folders."
            : "Without a copy, the files are gone for good.";
        ProblemText.Text = problem;
        ProblemText.IsVisible = problem is not null;
        DeleteButton.IsEnabled = problem is null && KnowCheck.IsChecked == true;
    }

    private static long? FreeSpace(string folder)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(folder));
            return string.IsNullOrEmpty(root) ? null : new DriveInfo(root).AvailableFreeSpace;
        }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }

    private void OnFiles(object? sender, RoutedEventArgs e)
    {
        if (FilesBox.IsVisible)
        {
            FilesBox.IsVisible = false;
            FilesLabel.Text = $"Show all {_plan.Items.Count} files";
            return;
        }
        var text = new StringBuilder();
        foreach (var item in _plan.Items.Take(FilesShown)) text.Append(Path.GetRelativePath(_root, item.Path)).Append("   ").AppendLine(Sizes.Text(item.Size));
        if (_plan.Items.Count > FilesShown) text.Append("and ").Append(_plan.Items.Count - FilesShown).AppendLine(" more files");
        FilesText.Text = text.ToString().TrimEnd();
        FilesBox.IsVisible = true;
        FilesLabel.Text = "Hide the files";
    }

    private async void OnBrowse(object? sender, RoutedEventArgs e)
    {
        var picked = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Copy the files to", AllowMultiple = false });
        if (picked.Count > 0 && picked[0].TryGetLocalPath() is { } path) CopyBox.Text = path;
    }

    private void OnBack(object? sender, RoutedEventArgs e) => Close(null);

    private void OnDelete(object? sender, RoutedEventArgs e)
    {
        Refresh();
        if (!DeleteButton.IsEnabled) return;
        var copy = CopyCheck.IsChecked == true;
        var folder = (CopyBox.Text ?? "").Trim();
        // The choice is remembered for the next time; the tick that unlocks deleting never is.
        AppState.Settings = AppState.Settings with { DeleteCopyFirst = copy, DeleteCopyFolder = copy ? folder : AppState.Settings.DeleteCopyFolder };
        AppState.Save();
        Close(new DeleteGo(copy ? folder : null));
    }
}
