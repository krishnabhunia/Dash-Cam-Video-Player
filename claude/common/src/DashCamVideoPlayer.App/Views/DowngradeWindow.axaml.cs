using Avalonia.Controls;
using DashCamVideoPlayer.App.Services;
using DashCamVideoPlayer.App.ViewModels;
using DashCamVideoPlayer.Core;

namespace DashCamVideoPlayer.App.Views;

/// <summary>
/// The Downgrade window: only versions older than the installed one, filtered by All Older Version,
/// Old Beta Version or Old Release Version. It opens from Settings only, always asks before it starts,
/// saves a copy of the settings first and pauses updates afterwards.
/// </summary>
public partial class DowngradeWindow : Window
{
    private readonly MainWindow? _main;
    private readonly DowngradeListViewModel _vm;
    private readonly AppVersion _current;
    private CancellationTokenSource? _running;

    // The XAML loader needs a constructor without arguments.
    public DowngradeWindow() : this(null) { }

    /// <param name="sample">Only the self-test passes releases (and the version to pretend is installed), so it never uses the network.</param>
    public DowngradeWindow(MainWindow? main, IReadOnlyList<ReleaseInfo>? sample = null, AppVersion? current = null, bool? installedCopy = null)
    {
        InitializeComponent();
        _main = main;
        _current = current ?? BuildInfo.Version;
        _vm = new DowngradeListViewModel(_current, installedCopy ?? BuildInfo.IsInstalled);
        DataContext = _vm;
        _vm.CancelRequested += OnCancel;
        _vm.CheckRequested += async () => await LoadAsync();
        _vm.NotesRequested += choice => VersionDialogs.ShowNotes(this, choice);
        _vm.ActionRequested += async choice => await RunAsync(choice);
        Closing += (_, _) => _running?.Cancel();
        if (sample is not null) _vm.Load(sample);
        else Opened += async (_, _) => await LoadAsync();
    }

    public DowngradeListViewModel ViewModel => _vm;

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
        // A downgrade always asks first.
        if (!await VersionDialogs.ConfirmDowngradeAsync(this, _current, choice.Release.Version)) return;

        _running = new CancellationTokenSource();
        _vm.Start(choice.Release.Version);
        try
        {
            await new DowngradePipeline(_main.Updates).RunAsync(choice.Release, new Progress<InstallStep>(_vm.Advance), _running.Token);
        }
        catch (OperationCanceledException)
        {
            _vm.Stop();
            return;
        }
        catch (Exception e)
        {
            AppState.Log("Downgrade failed: " + e);
            _vm.Stop();
            await VersionDialogs.ShowFailureAsync(this, "Downgrade", "The older version could not be put back. Nothing was changed.", e);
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
