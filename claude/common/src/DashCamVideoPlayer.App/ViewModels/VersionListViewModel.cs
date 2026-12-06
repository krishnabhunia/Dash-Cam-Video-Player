using DashCamVideoPlayer.App.Services;
using DashCamVideoPlayer.Core;

namespace DashCamVideoPlayer.App.ViewModels;

/// <summary>One of the three filter buttons, with the number of versions behind it.</summary>
public sealed class FilterVm(string label, bool isDowngrade, Action select) : ObservableObject
{
    private int _count;
    private bool _isOn;

    public string Label { get; } = label;
    public bool IsDowngrade { get; } = isDowngrade;
    public RelayCommand Command { get; } = new(select);
    public int Count { get => _count; set => Set(ref _count, value); }
    public bool IsOn { get => _isOn; set => Set(ref _isOn, value); }
}

/// <summary>One step of the list shown while a version is being put in place.</summary>
public sealed class InstallStepVm(InstallStep step, string text) : ObservableObject
{
    private bool _isDone;
    private bool _isNow;

    public InstallStep Step { get; } = step;
    public string Text { get; } = text;
    public bool IsDone { get => _isDone; set => Set(ref _isDone, value); }
    public bool IsNow { get => _isNow; set => Set(ref _isNow, value); }
}

/// <summary>One version in the list.</summary>
public sealed class VersionRowVm(VersionChoice choice, bool isDowngrade)
{
    public VersionChoice Choice { get; } = choice;
    public bool IsDowngrade { get; } = isDowngrade;
    public string Version { get; } = "v" + choice.Release.Version;
    public bool IsBeta => Choice.IsBeta;
    public bool IsRelease => !Choice.IsBeta;
    public string Channel => Choice.IsBeta ? "Beta" : "Release";
    public bool Latest => Choice.Latest;
    public bool CanInstall => Choice.CanInstall;
    public bool HasNote => Note.Length > 0;
    public string Note => Choice.Blocked ?? Choice.Warning ?? "";
    public string Date { get; } = VersionLists.DateText(choice.Release);
    /// <summary>What a screen reader says for the line.</summary>
    public string Spoken => $"{Version}, {Channel}{(Latest ? ", latest" : "")}{(Date.Length > 0 ? ", " + Date : "")}{(HasNote ? ". " + Note : "")}";
}

/// <summary>
/// What the Update window and the Downgrade window have in common: a list, three filters, one selected line
/// and one button. Which versions are listed, the names of the filters and every text come from the two
/// subclasses, which read them from <see cref="VersionLists"/>.
/// </summary>
public abstract class VersionListViewModel : ObservableObject
{
    private readonly AppVersion _current;
    private IReadOnlyList<VersionChoice> _all = Array.Empty<VersionChoice>();
    private IReadOnlyList<VersionChoice> _shown = Array.Empty<VersionChoice>();
    private IReadOnlyList<VersionRowVm> _rows = Array.Empty<VersionRowVm>();
    private VersionRowVm? _selected;
    private int _filter;
    private string _checkedText = "";
    private string _statusText = "";
    private string _emptyText = "";
    private bool _isChecking;
    private bool _isBusy;
    private bool _canCancel = true;
    private bool _loaded;
    private AppVersion? _prefer;

    protected VersionListViewModel(AppVersion current, bool installedCopy, bool isDowngrade, string heading, string rule, IReadOnlyList<string> filterLabels)
    {
        _current = current;
        InstalledCopy = installedCopy;
        IsDowngrade = isDowngrade;
        Heading = heading;
        InstalledLine = $"Installed: v{current} · {rule}";
        Filters = filterLabels.Select((label, index) => new FilterVm(label, isDowngrade, () => SelectFilter(index))).ToArray();
        Filters[0].IsOn = true;
        ActionCommand = new RelayCommand(() => { if (Selected is { CanInstall: true } row) ActionRequested?.Invoke(row.Choice); }, () => CanAct);
        NotesCommand = new RelayCommand(() => { if (Selected is { } row) NotesRequested?.Invoke(row.Choice); }, () => Selected is not null && !IsBusy);
        CheckCommand = new RelayCommand(() => CheckRequested?.Invoke(), () => !IsChecking && !IsBusy);
        CancelCommand = new RelayCommand(() => CancelRequested?.Invoke(), () => CanCancel);
        _statusText = Status(_shown);
        _emptyText = Empty(0);
    }

    protected AppVersion Current => _current;
    protected bool InstalledCopy { get; }

    public bool IsDowngrade { get; }
    public string Heading { get; }
    public string InstalledLine { get; }
    public IReadOnlyList<FilterVm> Filters { get; }
    public RelayCommand ActionCommand { get; }
    public RelayCommand NotesCommand { get; }
    public RelayCommand CheckCommand { get; }
    public RelayCommand CancelCommand { get; }

    public event Action<VersionChoice>? ActionRequested;
    public event Action<VersionChoice>? NotesRequested;
    public event Action? CheckRequested;
    public event Action? CancelRequested;

    protected abstract IReadOnlyList<VersionChoice> Build(IEnumerable<ReleaseInfo> releases);
    protected abstract IReadOnlyList<VersionChoice> Shown(IReadOnlyList<VersionChoice> all, int filter);
    protected abstract string Empty(int filter);
    protected abstract string Status(IReadOnlyList<VersionChoice> shown);
    protected abstract string Action(VersionChoice? selected);
    protected abstract string StepText(InstallStep step, AppVersion target);
    protected abstract IReadOnlyList<InstallStep> StepOrder { get; }

    public int Filter => _filter;
    public IReadOnlyList<VersionRowVm> Rows { get => _rows; private set => Set(ref _rows, value); }

    public VersionRowVm? Selected
    {
        get => _selected;
        set
        {
            // A line that cannot be installed is never the selected one.
            if (value is { CanInstall: false }) value = null;
            if (!Set(ref _selected, value)) return;
            Raise(nameof(ActionText));
            Raise(nameof(CanAct));
            ActionCommand.RaiseCanExecuteChanged();
            NotesCommand.RaiseCanExecuteChanged();
        }
    }

    public string ActionText => Action(Selected?.Choice);
    public bool CanAct => Selected is { CanInstall: true } && !IsBusy && !IsChecking;
    public string CheckedText { get => _checkedText; private set => Set(ref _checkedText, value); }
    public string StatusText { get => _statusText; private set => Set(ref _statusText, value); }
    public string EmptyText { get => _emptyText; private set => Set(ref _emptyText, value); }
    public bool ShowList => !IsBusy && Rows.Count > 0;
    public bool ShowEmpty => !IsBusy && Rows.Count == 0;
    public IReadOnlyList<InstallStepVm> Steps { get; private set; } = Array.Empty<InstallStepVm>();

    public bool IsChecking
    {
        get => _isChecking;
        private set { if (Set(ref _isChecking, value)) Changed(); }
    }

    /// <summary>A version is being put in place: the steps are shown instead of the list.</summary>
    public bool IsBusy
    {
        get => _isBusy;
        private set { if (Set(ref _isBusy, value)) Changed(); }
    }

    public bool CanCancel
    {
        get => _canCancel;
        private set { if (Set(ref _canCancel, value)) CancelCommand.RaiseCanExecuteChanged(); }
    }

    /// <summary>The version to select once the list is there (the one the Update button named).</summary>
    public void Prefer(AppVersion version) => _prefer = version;

    public void BeginCheck()
    {
        IsChecking = true;
        CheckedText = "Checking…";
    }

    public void CheckFailed(string error)
    {
        IsChecking = false;
        CheckedText = "Not checked";
        if (!_loaded) EmptyText = error;
        StatusText = error;
    }

    /// <summary>Shows the releases GitHub returned. Each window keeps only its own side of the installed version.</summary>
    public void Load(IEnumerable<ReleaseInfo> releases, string checkedText = "Checked just now")
    {
        _all = Build(releases);
        _loaded = true;
        IsChecking = false;
        CheckedText = checkedText;
        for (var i = 0; i < Filters.Count; i++) Filters[i].Count = Shown(_all, i).Count;
        Refresh(_prefer ?? Selected?.Choice.Release.Version);
        _prefer = null;
    }

    public void SelectFilter(int index)
    {
        if (index < 0 || index >= Filters.Count || IsBusy) return;
        _filter = index;
        for (var i = 0; i < Filters.Count; i++) Filters[i].IsOn = i == index;
        Raise(nameof(Filter));
        Refresh(Selected?.Choice.Release.Version);
    }

    private void Refresh(AppVersion? keep)
    {
        _shown = Shown(_all, _filter);
        var rows = _shown.Select(c => new VersionRowVm(c, IsDowngrade)).ToArray();
        var chosen = VersionLists.Preselect(_shown, keep);
        Selected = null;
        Rows = rows;
        EmptyText = Empty(_filter);
        StatusText = Status(_shown);
        Raise(nameof(ShowList));
        Raise(nameof(ShowEmpty));
        Selected = chosen is null ? null : rows.First(r => ReferenceEquals(r.Choice, chosen));
    }

    /// <summary>The chosen version is on its way in: the steps replace the list.</summary>
    public void Start(AppVersion target)
    {
        Steps = StepOrder.Select(s => new InstallStepVm(s, StepText(s, target))).ToArray();
        Raise(nameof(Steps));
        CanCancel = true;
        IsBusy = true;
    }

    public void Advance(InstallStep step)
    {
        var reached = false;
        foreach (var s in Steps)
        {
            if (s.Step == step) { reached = true; s.IsDone = false; s.IsNow = true; continue; }
            s.IsNow = false;
            s.IsDone = !reached;
        }
        // Once files are being replaced there is nothing left to cancel.
        if (step is InstallStep.Install or InstallStep.Restart) CanCancel = false;
    }

    /// <summary>It did not work, or it was cancelled: back to the list.</summary>
    public void Stop()
    {
        IsBusy = false;
        CanCancel = true;
    }

    private void Changed()
    {
        Raise(nameof(CanAct));
        Raise(nameof(ShowList));
        Raise(nameof(ShowEmpty));
        ActionCommand.RaiseCanExecuteChanged();
        NotesCommand.RaiseCanExecuteChanged();
        CheckCommand.RaiseCanExecuteChanged();
    }
}

/// <summary>The Update window: only newer versions, with All, New Release and Beta Updates.</summary>
public sealed class UpdateListViewModel(AppVersion current, bool installedCopy)
    : VersionListViewModel(current, installedCopy, false, "Update Dash Cam Video Player", "Only newer versions are listed.",
        VersionLists.UpdateFilters.Select(VersionLists.Label).ToArray())
{
    protected override IReadOnlyList<InstallStep> StepOrder => UpdatePipeline.Steps;
    protected override IReadOnlyList<VersionChoice> Build(IEnumerable<ReleaseInfo> releases) => VersionLists.ForUpdate(releases, Current, InstalledCopy);
    protected override IReadOnlyList<VersionChoice> Shown(IReadOnlyList<VersionChoice> all, int filter) => VersionLists.Apply(all, VersionLists.UpdateFilters[filter]);
    protected override string Empty(int filter) => VersionLists.UpdateEmpty(VersionLists.UpdateFilters[filter]);
    protected override string Status(IReadOnlyList<VersionChoice> shown) => VersionLists.UpdateStatus(shown);
    protected override string Action(VersionChoice? selected) => VersionLists.UpdateAction(selected);

    protected override string StepText(InstallStep step, AppVersion target) => step switch
    {
        InstallStep.Download => $"Download v{target}",
        InstallStep.Verify => "Check the SHA-256",
        InstallStep.Install => $"Install v{target}",
        _ => "Restart Dash Cam Video Player",
    };
}

/// <summary>The Downgrade window: only older versions, with All Older Version, Old Beta Version and Old Release Version.</summary>
public sealed class DowngradeListViewModel(AppVersion current, bool installedCopy)
    : VersionListViewModel(current, installedCopy, true, "Downgrade Dash Cam Video Player", "Only older versions are listed.",
        VersionLists.DowngradeFilters.Select(VersionLists.Label).ToArray())
{
    protected override IReadOnlyList<InstallStep> StepOrder => DowngradePipeline.Steps;
    protected override IReadOnlyList<VersionChoice> Build(IEnumerable<ReleaseInfo> releases) => VersionLists.ForDowngrade(releases, Current, InstalledCopy);
    protected override IReadOnlyList<VersionChoice> Shown(IReadOnlyList<VersionChoice> all, int filter) => VersionLists.Apply(all, VersionLists.DowngradeFilters[filter]);
    protected override string Empty(int filter) => VersionLists.DowngradeEmpty(VersionLists.DowngradeFilters[filter]);
    protected override string Status(IReadOnlyList<VersionChoice> shown) => VersionLists.DowngradeStatus(shown);
    protected override string Action(VersionChoice? selected) => VersionLists.DowngradeAction(selected);

    protected override string StepText(InstallStep step, AppVersion target) => step switch
    {
        InstallStep.Backup => "Save a backup of the settings",
        InstallStep.Download => $"Download v{target}",
        InstallStep.Verify => "Check the SHA-256",
        InstallStep.Install => $"Put v{target} back",
        _ => "Restart Dash Cam Video Player",
    };
}
