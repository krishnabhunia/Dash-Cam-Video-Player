using Avalonia.Controls;
using DashCamVideoPlayer.App.Services;
using DashCamVideoPlayer.App.ViewModels;
using DashCamVideoPlayer.Core;

namespace DashCamVideoPlayer.App.Views;

/// <summary>
/// The Update or downgrade window (Krishna, 12 Dec 2026). One window with one list, newest first: every newer
/// version on top (an update), the current version in its place, every older version below (a downgrade),
/// filtered by All, Release or Beta. "What's changed" at the bottom left opens the notes of the selected line.
/// It opens from the "Update to vx.y.z" button and from Settings. A release installs straight away, a beta asks
/// once, and a downgrade always asks, saves a copy of the settings first and pauses updates afterwards.
/// </summary>
public partial class VersionsWindow : Window
{
    private readonly MainWindow? _main;
    private readonly VersionsViewModel _vm;
    private readonly AppVersion _current;
    private CancellationTokenSource? _running;

    // The XAML loader needs a constructor without arguments.
    public VersionsWindow() : this(null) { }

    /// <param name="sample">Only the self-test passes releases (and the version to pretend is the current one), so it never uses the network.</param>
    public VersionsWindow(MainWindow? main, IReadOnlyList<ReleaseInfo>? sample = null, AppVersion? current = null, bool? installedCopy = null)
    {
        InitializeComponent();
        _main = main;
        _current = current ?? BuildInfo.Version;
        _vm = new VersionsViewModel(_current, installedCopy ?? BuildInfo.IsInstalled);
        DataContext = _vm;
        _vm.CancelRequested += OnCancel;
        _vm.CheckRequested += async () => await LoadAsync();
        _vm.PageRequested += async (page, choice) => await OpenPageAsync(page, choice);
        _vm.ActionRequested += async choice => await RunAsync(choice);
        Closing += (_, _) => _running?.Cancel();
        if (sample is not null) _vm.Load(sample);
        else Opened += async (_, _) => await LoadAsync();
    }

    public VersionsViewModel ViewModel => _vm;

    /// <summary>Only the self-test sets it: "What's changed" then records the page instead of opening a browser.</summary>
    public Action<string>? PageOpener { get; set; }

    private async Task LoadAsync()
    {
        if (_main is null || _vm.IsChecking) return;
        _vm.BeginCheck();
        var list = await _main.Updates.ListAsync();
        if (list.Error is not null) _vm.CheckFailed(list.Error);
        else _vm.Load(list.Releases);
    }

    private void OnCancel()
    {
        if (_running is { } running) running.Cancel();
        else Close();
    }

    /// <summary>"What's changed": the release's page on GitHub, in the browser. When no browser opens, the notes are shown here.</summary>
    private async Task OpenPageAsync(string page, VersionChoice? choice)
    {
        if (PageOpener is { } opener) { opener(page); return; }
        var opened = false;
        try
        {
            opened = Uri.TryCreate(page, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && await Launcher.LaunchUriAsync(uri);
        }
        catch (Exception e)
        {
            AppState.Log("Opening the release page failed: " + e.Message);
        }
        if (opened) return;
        if (choice is not null) VersionDialogs.ShowNotes(this, choice);
        else await new MessageWindow("Release notes", "The page could not be opened. You can read it here:\n" + page).ShowDialog(this);
    }

    private async Task RunAsync(VersionChoice choice)
    {
        if (_main is null || _running is not null) return;
        // A downgrade always asks first. A beta is a test build, so it asks once. A release goes straight in.
        if (choice.Older)
        {
            if (!await VersionDialogs.ConfirmDowngradeAsync(this, _current, choice.Release.Version)) return;
        }
        else if (choice.IsBeta && !await VersionDialogs.ConfirmBetaAsync(this, choice.Release.Version)) return;

        _running = new CancellationTokenSource();
        _vm.Start(choice);
        var progress = new Progress<InstallStep>(_vm.Advance);
        try
        {
            if (choice.Older) await new DowngradePipeline(_main.Updates).RunAsync(choice.Release, progress, _running.Token);
            else await new UpdatePipeline(_main.Updates).RunAsync(choice.Release, progress, _running.Token);
        }
        catch (OperationCanceledException)
        {
            _vm.Stop();
            return;
        }
        catch (Exception e)
        {
            AppState.Log((choice.Older ? "Downgrade" : "Update") + " failed: " + e);
            _vm.Stop();
            await VersionDialogs.ShowFailureAsync(this, choice.Older ? "Downgrade" : "Update",
                choice.Older ? "The older version could not be put back. Nothing was changed." : "The update could not be installed.", e);
            return;
        }
        finally
        {
            _running.Dispose();
            _running = null;
        }
        _main.CloseForInstall();
    }
}
