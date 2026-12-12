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

/// <summary>
/// One line of the list: a newer version, the current version, or an older one. Two tags say which:
/// New / Current / Old, then Release / Beta. Pressing the line selects it.
/// </summary>
public sealed class VersionRowVm : ObservableObject
{
    private bool _isSelected;

    /// <summary>A newer or an older version.</summary>
    public VersionRowVm(VersionChoice choice, Action<VersionRowVm> select)
    {
        Choice = choice;
        Version = "v" + choice.Release.Version;
        IsBeta = choice.IsBeta;
        Tag = VersionLists.Tag(choice);
        Date = VersionLists.DateText(choice.Release);
        Page = VersionLists.ReleasePage(choice.Release);
        SelectCommand = new RelayCommand(() => select(this));
    }

    /// <summary>The current version, in its place between the newer and the older ones.</summary>
    /// <param name="listed">Its release on GitHub, or null for a build GitHub does not list (then it has no date and no notes).</param>
    public VersionRowVm(AppVersion current, ReleaseInfo? listed, Action<VersionRowVm> select)
    {
        IsCurrent = true;
        Version = "v" + current;
        IsBeta = current.IsBeta;
        Tag = VersionLists.CurrentTag;
        Date = listed is null ? "" : VersionLists.DateText(listed);
        Page = listed is null ? null : VersionLists.ReleasePage(listed);
        SelectCommand = new RelayCommand(() => select(this));
    }

    /// <summary>The version to install; null on the current version's line.</summary>
    public VersionChoice? Choice { get; }
    public bool IsCurrent { get; }
    /// <summary>Above the current version: choosing it is an update.</summary>
    public bool IsNew => Choice is { Older: false };
    /// <summary>Below the current version: choosing it is a downgrade.</summary>
    public bool IsOlder => Choice is { Older: true };
    /// <summary>New, Current or Old.</summary>
    public string Tag { get; }
    public string Version { get; }
    public bool IsBeta { get; }
    public bool IsRelease => !IsBeta;
    public string Channel => VersionLists.ChannelTag(IsBeta);
    public bool Latest => Choice is { Latest: true };
    public bool CanInstall => Choice is { CanInstall: true };
    /// <summary>Listed, but this copy cannot install it: the line is greyed.</summary>
    public bool IsOff => Choice is { CanInstall: false };
    public bool HasNote => Note.Length > 0;
    public string Note => Choice?.Blocked ?? Choice?.Warning ?? "";
    public string Date { get; }
    /// <summary>The release's page on GitHub, opened by "What's changed"; null when GitHub does not list the version.</summary>
    public string? Page { get; }
    public RelayCommand SelectCommand { get; }
    public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }
    /// <summary>What a screen reader says for the line.</summary>
    public string Spoken => $"{Version}, {Tag}, {Channel}{(Latest ? ", latest" : "")}{(Date.Length > 0 ? ", " + Date : "")}{(HasNote ? ". " + Note : "")}";
}

/// <summary>
/// The Update or downgrade window (Krishna, 12 Dec 2026, design UD2 revision 4, option B): ONE list, newest first,
/// so the new versions are on top, the current version is in its place (light yellow) and the old versions are below.
/// Nothing folds. Three filters for the whole list, one selected line, one "What's changed" button for that line,
/// and one main button that updates or downgrades. Every text comes from <see cref="VersionLists"/>.
/// </summary>
public sealed class VersionsViewModel : ObservableObject
{
    private readonly AppVersion _current;
    private readonly bool _installedCopy;
    private VersionSides _all = VersionSides.None;
    private VersionSides _shown = VersionSides.None;
    private IReadOnlyList<VersionRowVm> _newerRows = Array.Empty<VersionRowVm>();
    private IReadOnlyList<VersionRowVm> _olderRows = Array.Empty<VersionRowVm>();
    private VersionRowVm _currentRow;
    private VersionRowVm? _selected;
    private int _filter;
    private string _newerEmptyText = "";
    private string _olderEmptyText = "";
    private string _checkedText = "";
    private string _statusText = "";
    private string _messageText = "Reading the list of versions from GitHub…";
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
        _currentRow = new VersionRowVm(current, null, Select);
        Filters = VersionLists.Filters.Select((filter, index) => new FilterVm(VersionLists.Label(filter), () => SelectFilter(index))).ToArray();
        Filters[0].IsOn = true;
        ActionCommand = new RelayCommand(() => { if (Selected is { CanInstall: true, Choice: { } choice }) ActionRequested?.Invoke(choice); }, () => CanAct);
        PageCommand = new RelayCommand(() => { if (Selected is { Page: { } page } row) PageRequested?.Invoke(page, row.Choice); }, () => CanOpenPage);
        CheckCommand = new RelayCommand(() => CheckRequested?.Invoke(), () => !IsChecking && !IsBusy);
        CancelCommand = new RelayCommand(() => CancelRequested?.Invoke(), () => CanCancel);
    }

    public string Heading => "Update or downgrade Dash Cam Video Player";
    public string Lead => VersionLists.Lead;

    public IReadOnlyList<FilterVm> Filters { get; }
    /// <summary>The versions above the current one, newest first.</summary>
    public IReadOnlyList<VersionRowVm> NewerRows { get => _newerRows; private set => Set(ref _newerRows, value); }
    /// <summary>The current version's own line; it stays whatever the filter.</summary>
    public VersionRowVm CurrentRow { get => _currentRow; private set => Set(ref _currentRow, value); }
    /// <summary>The versions below the current one, newest first.</summary>
    public IReadOnlyList<VersionRowVm> OlderRows { get => _olderRows; private set => Set(ref _olderRows, value); }
    /// <summary>Every line of the list, top to bottom.</summary>
    public IEnumerable<VersionRowVm> Rows => NewerRows.Append(CurrentRow).Concat(OlderRows);
    public string NewerEmptyText { get => _newerEmptyText; private set => Set(ref _newerEmptyText, value); }
    public string OlderEmptyText { get => _olderEmptyText; private set => Set(ref _olderEmptyText, value); }
    public bool ShowNewerEmpty => NewerRows.Count == 0;
    public bool ShowOlderEmpty => OlderRows.Count == 0;

    public RelayCommand ActionCommand { get; }
    /// <summary>"What's changed": the release notes of the selected line.</summary>
    public RelayCommand PageCommand { get; }
    public RelayCommand CheckCommand { get; }
    public RelayCommand CancelCommand { get; }

    public event Action<VersionChoice>? ActionRequested;
    /// <summary>"What's changed": the page to open, and the version it belongs to (null for the current one).</summary>
    public event Action<string, VersionChoice?>? PageRequested;
    public event Action? CheckRequested;
    public event Action? CancelRequested;

    public int Filter => _filter;

    public VersionRowVm? Selected
    {
        get => _selected;
        set
        {
            var before = _selected;
            if (!Set(ref _selected, value)) return;
            if (before is not null) before.IsSelected = false;
            if (value is not null) value.IsSelected = true;
            StatusText = VersionLists.Status(_shown, value?.Choice, value is { IsCurrent: true });
            Raise(nameof(ActionText));
            Raise(nameof(SelectedVersion));
            Changed();
        }
    }

    private void Select(VersionRowVm row)
    {
        if (!IsBusy) Selected = row;
    }

    /// <summary>The selected line is an older version (or one is being put back): the button and the steps use the second colour.</summary>
    public bool IsDowngrade => IsBusy ? _busyIsDowngrade : Selected is { IsOlder: true, CanInstall: true };
    public string ActionText => VersionLists.Action(Selected?.Choice, Selected is { IsCurrent: true });
    public bool CanAct => Selected is { CanInstall: true } && !IsBusy && !IsChecking;
    public string ChangesText => VersionLists.ChangesLink;
    /// <summary>Shown beside "What's changed", so it is clear whose notes it opens.</summary>
    public string SelectedVersion => Selected?.Version ?? "";
    public bool CanOpenPage => Selected is { Page: not null } && !IsBusy;
    public string CheckedText { get => _checkedText; private set => Set(ref _checkedText, value); }
    public string StatusText { get => _statusText; private set => Set(ref _statusText, value); }
    /// <summary>Shown instead of the list until GitHub has answered once: "reading…" or why it could not be read.</summary>
    public string MessageText { get => _messageText; private set => Set(ref _messageText, value); }
    public bool ShowList => !IsBusy && _loaded;
    public bool ShowMessage => !IsBusy && !_loaded;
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
        if (!_loaded) MessageText = error;
        StatusText = error;
    }

    /// <summary>Shows the releases GitHub returned, around the current version.</summary>
    public void Load(IEnumerable<ReleaseInfo> releases, string checkedText = "Checked just now")
    {
        var keep = _prefer ?? Selected?.Choice?.Release.Version;
        var keepCurrent = _prefer is null && Selected is { IsCurrent: true };
        _prefer = null;
        _all = VersionLists.Sides(releases, _current, _installedCopy);
        _loaded = true;
        IsChecking = false;
        CheckedText = checkedText;
        Selected = null;
        CurrentRow = new VersionRowVm(_current, _all.Current, Select);
        for (var i = 0; i < Filters.Count; i++) Filters[i].Count = VersionLists.Count(_all, VersionLists.Filters[i]);
        Refresh(keep, keepCurrent);
    }

    public void SelectFilter(int index)
    {
        if (index < 0 || index >= Filters.Count || IsBusy) return;
        _filter = index;
        for (var i = 0; i < Filters.Count; i++) Filters[i].IsOn = i == index;
        Raise(nameof(Filter));
        Refresh(Selected?.Choice?.Release.Version, Selected is { IsCurrent: true });
    }

    private void Refresh(AppVersion? keep, bool keepCurrent)
    {
        var filter = VersionLists.Filters[_filter];
        _shown = VersionLists.Apply(_all, filter);
        var newer = _shown.Newer.Select(c => new VersionRowVm(c, Select)).ToArray();
        var older = _shown.Older.Select(c => new VersionRowVm(c, Select)).ToArray();
        // An older version is never selected for the user: with nothing newer to offer, the current version's line is.
        var chosen = keepCurrent ? null : VersionLists.Preselect(_shown, keep);
        Selected = null;
        NewerRows = newer;
        OlderRows = older;
        NewerEmptyText = VersionLists.NewerEmpty(filter);
        OlderEmptyText = VersionLists.OlderEmpty(filter);
        Raise(nameof(ShowNewerEmpty));
        Raise(nameof(ShowOlderEmpty));
        Selected = chosen is null ? CurrentRow : newer.Concat(older).First(r => ReferenceEquals(r.Choice, chosen));
        Changed();
    }

    /// <summary>The chosen version is on its way in: the steps replace the list.</summary>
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

    /// <summary>It did not work, or it was cancelled: back to the list.</summary>
    public void Stop()
    {
        IsBusy = false;
        CanCancel = true;
    }

    private void Changed()
    {
        Raise(nameof(CanAct));
        Raise(nameof(CanOpenPage));
        Raise(nameof(IsDowngrade));
        Raise(nameof(ShowList));
        Raise(nameof(ShowMessage));
        ActionCommand.RaiseCanExecuteChanged();
        PageCommand.RaiseCanExecuteChanged();
        CheckCommand.RaiseCanExecuteChanged();
    }
}
