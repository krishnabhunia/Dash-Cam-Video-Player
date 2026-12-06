using Avalonia.Controls;
using DashCamVideoPlayer.App.Services;
using DashCamVideoPlayer.App.ViewModels;
using DashCamVideoPlayer.Core;

namespace DashCamVideoPlayer.App.Views;

/// <summary>
/// The Update window: only versions newer than the installed one, filtered by All, New Release or Beta Updates.
/// It opens from the "Update to vx.y.z" button and from Settings. Going back to an older version is a
/// separate window with its own pipeline (<see cref="DowngradeWindow"/>).
/// </summary>
public partial class UpdateWindow : Window
{
    private readonly MainWindow? _main;
    private readonly UpdateListViewModel _vm;
    private CancellationTokenSource? _running;

    // The XAML loader needs a constructor without arguments.
    public UpdateWindow() : this(null) { }

    /// <param name="sample">Only the self-test passes releases (and the version to pretend is installed), so it never uses the network.</param>
    public UpdateWindow(MainWindow? main, IReadOnlyList<ReleaseInfo>? sample = null, AppVersion? current = null, bool? installedCopy = null)
    {
        InitializeComponent();
        _main = main;
        _vm = new UpdateListViewModel(current ?? BuildInfo.Version, installedCopy ?? BuildInfo.IsInstalled);
        DataContext = _vm;
        _vm.CancelRequested += OnCancel;
        _vm.CheckRequested += async () => await LoadAsync();
        _vm.NotesRequested += choice => VersionDialogs.ShowNotes(this, choice);
        _vm.ActionRequested += async choice => await RunAsync(choice);
        Closing += (_, _) => _running?.Cancel();
        if (sample is not null) _vm.Load(sample);
        else Opened += async (_, _) => await LoadAsync();
    }

    public UpdateListViewModel ViewModel => _vm;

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

    private async Task RunAsync(VersionChoice choice)
    {
        if (_main is null || _running is not null) return;
        // A beta is a test build, so it asks once more. A release goes straight in.
        if (choice.IsBeta && !await VersionDialogs.ConfirmBetaAsync(this, choice.Release.Version)) return;

        _running = new CancellationTokenSource();
        _vm.Start(choice.Release.Version);
        try
        {
            await new UpdatePipeline(_main.Updates).RunAsync(choice.Release, new Progress<InstallStep>(_vm.Advance), _running.Token);
        }
        catch (OperationCanceledException)
        {
            _vm.Stop();
            return;
        }
        catch (Exception e)
        {
            AppState.Log("Update failed: " + e);
            _vm.Stop();
            await VersionDialogs.ShowFailureAsync(this, "Update", "The update could not be installed.", e);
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
