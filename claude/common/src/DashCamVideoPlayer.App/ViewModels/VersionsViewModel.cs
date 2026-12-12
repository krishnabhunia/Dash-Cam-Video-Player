using DashCamVideoPlayer.App.Services;
using DashCamVideoPlayer.Core;

namespace DashCamVideoPlayer.App.ViewModels;

/// <summary>One of the three filter buttons, with the number of versions behind it.</summary>
public sealed class FilterVm(string label, Action select) : ObservableObject
{
    private int _count;
    private bool _isOn;

    public string Label { get; } = label;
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

/// <summary>One version in the lists: a line to choose, with a link to its notes on GitHub.</summary>
public sealed class VersionRowVm : ObservableObject
{
    private bool _isSelected;

    public VersionRowVm(VersionChoice choice, Action<VersionRowVm> select, Action<VersionRowVm> open)
    {
        Choice = choice;
        Version = "v" + choice.Release.Version;
        Date = VersionLists.DateText(choice.Release);
        Page = VersionLists.ReleasePage(choice.Release);
        SelectCommand = new RelayCommand(() => select(this), () => CanInstall);
        PageCommand = new RelayCommand(() => open(this));
    }

    public VersionChoice Choice { get; }
    /// <summary>Below the current version: choosing it is a downgrade.</summary>
    public bool IsOlder => Choice.Older;
    public string Version { get; }
    public bool IsBeta => Choice.IsBeta;
    public bool IsRelease => !Choice.IsBeta;
    public string Channel => Choice.IsBeta ? "Beta" : "Release";
    public bool Latest => Choice.Latest;
    public bool CanInstall => Choice.CanInstall;
    public bool HasNote => Note.Length > 0;
    public string Note => Choice.Blocked ?? Choice.Warning ?? "";
    public string Date { get; }
    /// <summary>The release's page on GitHub, opened by "What's changed".</summary>
    public string Page { get; }
    public string LinkText => VersionLists.ChangesLink;
    public RelayCommand SelectCommand { get; }
    public RelayCommand PageCommand { get; }
    public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }
    /// <summary>What a screen reader says for the line.</summary>
    public string Spoken => $"{Version}, {Channel}{(Latest ? ", latest" : "")}{(IsOlder ? ", older" : ", newer")}{(Date.Length > 0 ? ", " + Date : "")}{(HasNote ? ". " + Note : "")}";
    public string LinkSpoken => $"{LinkText} in {Version}";
}

/// <summary>One of the two parts of the list: the newer versions, or the older ones. Its heading folds it.</summary>
public sealed class VersionSectionVm : ObservableObject
{
    private IReadOnlyList<VersionRowVm> _rows = Array.Empty<VersionRowVm>();
    private string _emptyText = "";
    private bool _isOpen = true;

    public VersionSectionVm(string heading, bool isDowngrade)
    {
        Heading = heading;
        IsDowngrade = isDowngrade;
        ToggleCommand = new RelayCommand(() => IsOpen = !IsOpen);
    }

    public string Heading { get; }
    public bool IsDowngrade { get; }
    public RelayCommand ToggleCommand { get; }
    public IReadOnlyList<VersionRowVm> Rows { get => _rows; private set => Set(ref _rows, value); }
    public string EmptyText { get => _emptyText; private set => Set(ref _emptyText, value); }
    public string CountText => VersionLists.SectionCount(Rows.Count);
    public bool ShowRows => IsOpen && Rows.Count > 0;
    public bool ShowEmpty => IsOpen && Rows.Count == 0;
    public bool IsShut => !IsOpen;
    public string Spoken => $"{Heading}, {CountText}, {(IsOpen ? "open" : "folded")}";

    public bool IsOpen
    {
        get => _isOpen;
        set { if (Set(ref _isOpen, value)) Changed(); }
    }

    public void Show(IReadOnlyList<VersionRowVm> rows, string emptyText)
    {
        Rows = rows;
        EmptyText = emptyText;
        Changed();
    }

    private void Changed()
    {
        Raise(nameof(CountText));
        Raise(nameof(ShowRows));
        Raise(nameof(ShowEmpty));
        Raise(nameof(IsShut));
        Raise(nameof(Spoken));
    }
}

/// <summary>
/// The Update or downgrade window (Krishna, 12 Dec 2026): the current version on top, the newer versions under
/// "Newer versions · update", the older ones under "Older versions · downgrade", three filters for both parts,
/// one selected line and one button that updates or downgrades. Every text comes from <see cref="VersionLists"/>.
/// </summary>
public sealed class VersionsViewModel : ObservableObject
{
    private readonly AppVersion _current;
    private readonly bool _installedCopy;
    private VersionSides _all = VersionSides.None;
    private VersionSides _shown = VersionSides.None;
    private VersionRowVm? _selected;
    private int _filter;
    private string _checkedText = "";
    private string _statusText = "";
    private string _messageText = "Reading the list of versions from GitHub…";
    private string _currentDate = "";
    private string? _currentPage;
    private bool _isChecking;
    private bool _isBusy;
    private bool _busyIsDowngrade;
    private bool _canCancel = true;
    private bool _loaded;
    private AppVersion? _prefer;

    public VersionsViewModel(AppVersion current, bool installedCopy)
    {
        _current = current;
        _installedCopy = installedCopy;
        Lead = VersionLists.Lead(current);
        CurrentVersion = "v" + current;
        Filters = VersionLists.Filters.Select((filter, index) => new FilterVm(VersionLists.Label(filter), () => SelectFilter(index))).ToArray();
        Filters[0].IsOn = true;
        Newer = new VersionSectionVm(VersionLists.NewerHeading, false);
        Older = new VersionSectionVm(VersionLists.OlderHeading, true);
        ActionCommand = new RelayCommand(() => { if (Selected is { CanInstall: true } row) ActionRequested?.Invoke(row.Choice); }, () => CanAct);
        CheckCommand = new RelayCommand(() => CheckRequested?.Invoke(), () => !IsChecking && !IsBusy);
        CancelCommand = new RelayCommand(() => CancelRequested?.Invoke(), () => CanCancel);
        CurrentPageCommand = new RelayCommand(() => { if (CurrentPage is { } page) PageRequested?.Invoke(page, null); });
    }

    public string Heading => "Update or downgrade Dash Cam Video Player";
    public string Lead { get; }
    public string CurrentBadge => VersionLists.CurrentBadge;
    public string CurrentVersion { get; }
    public bool CurrentIsBeta => _current.IsBeta;
    public bool CurrentIsRelease => !_current.IsBeta;
    public string CurrentChannel => _current.IsBeta ? "Beta" : "Release";
    public string CurrentDate { get => _currentDate; private set => Set(ref _currentDate, value); }
    /// <summary>The current version's page on GitHub; null when GitHub does not list this version (a local build).</summary>
    public string? CurrentPage { get => _currentPage; private set { if (Set(ref _currentPage, value)) Raise(nameof(HasCurrentPage)); } }
    public bool HasCurrentPage => CurrentPage is not null;
    public string CurrentLinkText => VersionLists.CurrentLink;
    public string CurrentSpoken => $"{CurrentBadge}: {CurrentVersion}, {CurrentChannel}{(CurrentDate.Length > 0 ? ", " + CurrentDate : "")}";

    public IReadOnlyList<FilterVm> Filters { get; }
    public VersionSectionVm Newer { get; }
    public VersionSectionVm Older { get; }
    public RelayCommand ActionCommand { get; }
    public RelayCommand CheckCommand { get; }
    public RelayCommand CancelCommand { get; }
    public RelayCommand CurrentPageCommand { get; }

    public event Action<VersionChoice>? ActionRequested;
    /// <summary>A "What's changed" link: the page to open, and the version it belongs to (null for the current one).</summary>
    public event Action<string, VersionChoice?>? PageRequested;
    public event Action? CheckRequested;
    public event Action? CancelRequested;

    public int Filter => _filter;

    public VersionRowVm? Selected
    {
        get => _selected;
        set
        {
            // A line that cannot be installed is never the selected one.
            if (value is { CanInstall: false }) value = null;
            var before = _selected;
            if (!Set(ref _selected, value)) return;
            if (before is not null) before.IsSelected = false;
            if (value is not null) value.IsSelected = true;
            StatusText = VersionLists.Status(_shown, value?.Choice);
            Raise(nameof(ActionText));
            Raise(nameof(CanAct));
            Raise(nameof(IsDowngrade));
            ActionCommand.RaiseCanExecuteChanged();
        }
    }

    /// <summary>The selected line is an older version (or one is being put back): the button and the steps use the second colour.</summary>
    public bool IsDowngrade => IsBusy ? _busyIsDowngrade : Selected is { IsOlder: true };
    public string ActionText => VersionLists.Action(Selected?.Choice);
    public bool CanAct => Selected is { CanInstall: true } && !IsBusy && !IsChecking;
    public string CheckedText { get => _checkedText; private set => Set(ref _checkedText, value); }
    public string StatusText { get => _statusText; private set => Set(ref _statusText, value); }
    /// <summary>Shown instead of the lists until GitHub has answered once: "reading…" or why it could not be read.</summary>
    public string MessageText { get => _messageText; private set => Set(ref _messageText, value); }
    public bool ShowList => !IsBusy && _loaded;
    public bool ShowMessage => !IsBusy && !_loaded;
    public IReadOnlyList<InstallStepVm> Steps { get; private set; } = Array.Empty<InstallStepVm>();

    public bool IsChecking
    {
        get => _isChecking;
        private set { if (Set(ref _isChecking, value)) Changed(); }
    }

    /// <summary>A version is being put in place: the steps are shown instead of the lists.</summary>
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
        if (!_loaded) MessageText = error;
        StatusText = error;
    }

    /// <summary>Shows the releases GitHub returned, split around the current version.</summary>
    public void Load(IEnumerable<ReleaseInfo> releases, string checkedText = "Checked just now")
    {
        _all = VersionLists.Sides(releases, _current, _installedCopy);
        _loaded = true;
        IsChecking = false;
        CheckedText = checkedText;
        CurrentDate = _all.Current is { } current ? VersionLists.DateText(current) : "";
        CurrentPage = _all.Current is { } listed ? VersionLists.ReleasePage(listed) : null;
        Raise(nameof(CurrentSpoken));
        for (var i = 0; i < Filters.Count; i++) Filters[i].Count = VersionLists.Count(_all, VersionLists.Filters[i]);
        Refresh(_prefer ?? Selected?.Choice.Release.Version);
        _prefer = null;
        Changed();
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
        var filter = VersionLists.Filters[_filter];
        _shown = VersionLists.Apply(_all, filter);
        VersionRowVm Row(VersionChoice c) => new(c, row => Selected = row, row => PageRequested?.Invoke(row.Page, row.Choice));
        var newer = _shown.Newer.Select(Row).ToArray();
        var older = _shown.Older.Select(Row).ToArray();
        var chosen = VersionLists.Preselect(_shown, keep);
        Selected = null;
        Newer.Show(newer, VersionLists.NewerEmpty(filter));
        Older.Show(older, VersionLists.OlderEmpty(filter));
        StatusText = VersionLists.Status(_shown, null);
        Selected = chosen is null ? null : newer.Concat(older).First(r => ReferenceEquals(r.Choice, chosen));
    }

    /// <summary>The chosen version is on its way in: the steps replace the lists.</summary>
    public void Start(VersionChoice target)
    {
        var version = target.Release.Version;
        _busyIsDowngrade = target.Older;
        var order = target.Older ? DowngradePipeline.Steps : UpdatePipeline.Steps;
        Steps = order.Select(s => new InstallStepVm(s, StepText(s, version, target.Older))).ToArray();
        Raise(nameof(Steps));
        CanCancel = true;
        IsBusy = true;
    }

    public static string StepText(InstallStep step, AppVersion target, bool downgrade) => step switch
    {
        InstallStep.Backup => "Save a backup of the settings",
        InstallStep.Download => $"Download v{target}",
        InstallStep.Verify => "Check the SHA-256",
        InstallStep.Install => downgrade ? $"Put v{target} back" : $"Install v{target}",
        _ => "Restart Dash Cam Video Player",
    };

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

    /// <summary>It did not work, or it was cancelled: back to the lists.</summary>
    public void Stop()
    {
        IsBusy = false;
        CanCancel = true;
    }

    private void Changed()
    {
        Raise(nameof(CanAct));
        Raise(nameof(IsDowngrade));
        Raise(nameof(ShowList));
        Raise(nameof(ShowMessage));
        ActionCommand.RaiseCanExecuteChanged();
        CheckCommand.RaiseCanExecuteChanged();
    }
}
