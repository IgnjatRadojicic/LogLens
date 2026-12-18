using System.Collections.ObjectModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LogLens.AI.Backends;
using LogLens.AI.Explaining;
using LogLens.AI.Foundry;
using LogLens.App.Services;
using LogLens.Core;
using LogLens.Core.Configuration;
using LogLens.Core.Grouping;

namespace LogLens.App.ViewModels;

/// <summary>What the status bar shows, in Visual Studio's three colours.</summary>
public enum ShellState
{
    /// <summary>No log open (Visual Studio: no solution, purple).</summary>
    NoLog,

    /// <summary>A log is open and the model is idle or done (blue).</summary>
    Ready,

    /// <summary>Reading a log, or the model is loading or explaining (Visual Studio: debugging, orange).</summary>
    Busy,
}

/// <summary>The bottom tool windows, in the order of their tabs.</summary>
public enum BottomWindow
{
    CallStack,
    ExceptionChain,
    LinesBefore,
    Facts,
    Output,
}

/// <summary>What the window needs from the platform: pickers, the clipboard and dialogs.</summary>
public interface IShellServices
{
    Task<IReadOnlyList<string>> PickLogFilesAsync();

    Task<string?> ReadClipboardTextAsync();

    void CopyText(string text);

    Task ShowMessageAsync(string title, string message);
}

/// <summary>
/// State of the main window: the open log, Error Groups, documents, tool windows, the status bar and the explain
/// queue. Lives on the UI thread; the analysis and the model run on the thread pool and report back here.
/// </summary>
public sealed partial class MainViewModel : ObservableObject
{
    private readonly IShellServices _shell;
    private readonly AppSettings _settings = AppSettings.Load(AppSettings.DefaultPath);
    private readonly ModelRunner _model = new();
    private readonly List<GroupItem> _queue = [];
    private readonly Dictionary<string, bool> _expanded = [];
    private IReadOnlyList<GroupItem> _groups = [];
    private CancellationTokenSource? _explaining;
    private bool _workerRunning;
    private bool _reading;

    public MainViewModel(IShellServices shell)
    {
        _shell = shell;
        UseModel = _settings.UseModel;
        Backend = _settings.Backend;
        // The mock's canned answers never mix with real explanations.
        Cache = new ExplanationCache(ModelRunner.IsMock
            ? Path.Combine(Path.GetDirectoryName(ExplanationCache.DefaultPath)!, "explanations-mock.json")
            : ExplanationCache.DefaultPath);
        RefreshRecent();
        if (ModelRunner.IsMock)
        {
            Log($"{ModelRunner.MockEnvironmentVariable}=1: the mock model answers, not a real one.");
        }
    }

    public ExplanationCache Cache { get; }

    public AppSettings Settings => _settings;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WindowTitle), nameof(HasLog))]
    public partial string? LogName { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(OpenCommand), nameof(PasteCommand), nameof(StopCommand), nameof(ExplainAllCommand), nameof(ExplainSelectedCommand))]
    public partial ShellState State { get; set; } = ShellState.NoLog;

    /// <summary>Left side of the status bar: what LogLens is doing.</summary>
    [ObservableProperty]
    public partial string StatusText { get; set; } = "Ready";

    /// <summary>Right side of the status bar: the model and where it runs.</summary>
    [ObservableProperty]
    public partial string ModelText { get; set; } = "Model not loaded";

    /// <summary>The toolbar's Explain with Model toggle: off means grouping only, the model is never loaded.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ExplainAllCommand), nameof(ExplainSelectedCommand))]
    public partial bool UseModel { get; set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BackendText))]
    public partial BackendChoice Backend { get; set; }

    [ObservableProperty]
    public partial bool ShowErrorGroups { get; set; } = true;

    [ObservableProperty]
    public partial bool ShowProperties { get; set; } = true;

    [ObservableProperty]
    public partial bool ShowBottomWindows { get; set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BottomWindowTitle))]
    public partial BottomWindow SelectedBottomWindow { get; set; } = BottomWindow.CallStack;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    [NotifyCanExecuteChangedFor(nameof(CopySuggestedFixCommand), nameof(ExplainSelectedCommand), nameof(ShowInLogCommand))]
    public partial GroupItem? SelectedGroup { get; set; }

    [ObservableProperty]
    public partial DocumentItem? ActiveDocument { get; set; }

    [ObservableProperty]
    public partial string SearchText { get; set; } = "";

    /// <summary>
    /// Error Groups' roots: category folders, or the groups themselves when the model is off. A new list on every
    /// change: WinUI's TreeView does not follow moves inside a bound list reliably.
    /// </summary>
    [ObservableProperty]
    public partial IReadOnlyList<object> TreeRoots { get; set; } = [];

    public ObservableCollection<DocumentItem> Documents { get; } = [];

    public ObservableCollection<string> OutputLines { get; } = [];

    public ObservableCollection<RecentLog> RecentLogs { get; } = [];

    public LogDocument? LogDocument { get; private set; }

    public bool HasLog => LogName is not null;

    public bool HasSelection => SelectedGroup is not null;

    public bool HasRecent => RecentLogs.Count > 0;

    public string WindowTitle => LogName is null ? "LogLens" : $"{LogName} - LogLens";

    public string BackendText => Backend switch
    {
        BackendChoice.PhiSilica => "Phi Silica (NPU)",
        BackendChoice.FoundryLocal => "Foundry Local (GPU)",
        _ => "Automatic",
    };

    public string BottomWindowTitle => SelectedBottomWindow switch
    {
        BottomWindow.CallStack => "Call Stack",
        BottomWindow.ExceptionChain => "Exception Chain",
        BottomWindow.LinesBefore => "Lines Before",
        BottomWindow.Facts => "Facts",
        BottomWindow.Output => "Output",
        _ => string.Empty,
    };

    /// <summary>Raised after Error Groups changed shape, so the view can select <see cref="SelectedGroup"/> again.</summary>
    public event EventHandler? TreeRebuilt;

    // ----- Opening -----

    [RelayCommand(CanExecute = nameof(CanOpen))]
    private async Task OpenAsync()
    {
        var paths = await _shell.PickLogFilesAsync();
        if (paths.Count > 0)
        {
            await OpenFilesAsync(paths);
        }
    }

    [RelayCommand(CanExecute = nameof(CanOpen))]
    private async Task PasteAsync()
    {
        var text = await _shell.ReadClipboardTextAsync();
        if (string.IsNullOrWhiteSpace(text))
        {
            StatusText = "The clipboard has no text to read.";
            return;
        }

        var lines = text.ReplaceLineEndings("\n").Split('\n');
        await LoadAsync("Pasted text", () =>
        {
            var analysis = new LogAnalyzer().AnalyzeLines(lines);
            return ([("Pasted text", analysis)], [.. lines]);
        });
    }

    [RelayCommand(CanExecute = nameof(CanOpen))]
    private Task OpenRecentAsync(RecentLog recent) => OpenFilesAsync([recent.Path]);

    public async Task OpenFilesAsync(IReadOnlyList<string> paths)
    {
        if (!CanOpen())
        {
            return;
        }

        var name = paths.Count == 1 ? Path.GetFileName(paths[0]) : $"{paths.Count} logs";
        var opened = await LoadAsync(name, () =>
        {
            // loglens.json next to the first log, as the CLI looks for it
            var config = Path.Combine(Path.GetDirectoryName(paths[0])!, LogLensOptions.FileName);
            var analyzer = new LogAnalyzer(File.Exists(config) ? LogLensOptions.Load(config) : null);
            var files = paths.Select(p => (Path.GetFileName(p), analyzer.AnalyzeFile(p))).ToList();
            var lines = paths.Count == 1 ? File.ReadAllLines(paths[0]) : [];
            return (files, lines);
        });

        if (opened)
        {
            foreach (var path in paths)
            {
                _settings.AddRecent(path);
            }

            _settings.Save(AppSettings.DefaultPath);
            RefreshRecent();
        }
    }

    private bool CanOpen() => !_reading;

    /// <summary>Reads and groups on the thread pool, then fills the window. Returns false when the log could not be read.</summary>
    private async Task<bool> LoadAsync(string name, Func<(List<(string Name, LogAnalysis Analysis)> Files, string[] Lines)> read)
    {
        await StopExplainingAsync(unload: false);
        var previous = State;
        State = ShellState.Busy;
        _reading = true;
        NotifyCommands();
        StatusText = $"Reading {name}";
        var clock = Stopwatch.StartNew();
        List<(string Name, LogAnalysis Analysis)> files;
        string[] lines;
        try
        {
            (files, lines) = await Task.Run(read);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or InvalidDataException or System.Text.Json.JsonException)
        {
            _reading = false;
            NotifyCommands();
            State = previous;
            StatusText = $"Could not read {name}";
            Log($"Could not read {name}: {e.Message}");
            await _shell.ShowMessageAsync("Could not read the log", e.Message);
            return false;
        }

        _reading = false;
        NotifyCommands();
        var merged = GroupMerger.Merge(files);
        _groups = [.. merged.Select(m => new GroupItem(m))];
        foreach (var group in _groups)
        {
            if (Cache.TryGet(group.Fingerprint, out var cached))
            {
                group.Explanation = cached.Explanation;
                group.ModelId = cached.ModelId;
                group.FromCache = true;
                group.State = ExplainState.Explained;
            }
        }

        LogName = name;
        Documents.Clear();
        LogDocument = lines.Length > 0 ? new LogDocument(name, [.. lines.Select((text, i) => new LogLine(i + 1, text))]) : null;
        SelectedGroup = null;
        ActiveDocument = null;
        _expanded.Clear();
        SearchText = "";
        RebuildTree();

        var events = files.Sum(f => f.Analysis.Grouping.EventCount);
        var formats = string.Join(", ", files.Select(f => f.Analysis.Format.Name).Distinct());
        var cachedCount = _groups.Count(g => g.FromCache);
        State = ShellState.Ready;
        StatusText = _groups.Count == 0
            ? $"No problems found in {events:N0} events"
            : $"{_groups.Count} groups from {events:N0} events";
        Log($"Read {name} as {formats}: {events:N0} events, {_groups.Count} groups ({clock.Elapsed.TotalSeconds:N1} s).");
        if (files.Any(f => f.Analysis.AppPrefixesGuessed))
        {
            Log($"Your code was guessed from the logger names: {string.Join(", ", files.SelectMany(f => f.Analysis.Classifier.AppPrefixes).Distinct())}.");
        }

        if (cachedCount > 0)
        {
            Log($"{cachedCount} of {_groups.Count} groups were explained before and come from the cache.");
        }

        if (LogDocument is not null)
        {
            OpenDocument(LogDocument, preview: false);
        }

        if (_groups.Count > 0)
        {
            SelectGroup(_groups[0], preview: true);
            if (UseModel && _settings.AutoExplain)
            {
                ExplainAll();
            }
        }

        return true;
    }

    private void RefreshRecent()
    {
        RecentLogs.Clear();
        foreach (var path in _settings.RecentLogs)
        {
            RecentLogs.Add(new RecentLog(path));
        }

        OnPropertyChanged(nameof(HasRecent));
    }

    // ----- Error Groups -----

    partial void OnSearchTextChanged(string value) => RebuildTree();

    partial void OnUseModelChanged(bool value)
    {
        _settings.UseModel = value;
        _settings.Save(AppSettings.DefaultPath);
        RebuildTree();
        if (!value)
        {
            _ = StopExplainingAsync(unload: true);
        }
        else if (HasLog && _settings.AutoExplain)
        {
            ExplainAll();
        }
    }

    partial void OnBackendChanged(BackendChoice value)
    {
        _settings.Backend = value;
        _settings.Save(AppSettings.DefaultPath);
        if (_model.IsLoaded && !_workerRunning)
        {
            _ = UnloadAsync(); // the next explain starts the chosen engine
        }
        else if (_workerRunning)
        {
            Log($"{BackendText} is used from the next start of the model.");
        }
    }

    partial void OnSelectedGroupChanged(GroupItem? oldValue, GroupItem? newValue)
    {
        oldValue?.PropertyChanged -= SelectedGroup_PropertyChanged;
        newValue?.PropertyChanged += SelectedGroup_PropertyChanged;

        // The group being looked at is explained next.
        if (newValue is { State: ExplainState.Waiting } && _queue.Remove(newValue))
        {
            _queue.Insert(0, newValue);
        }
    }

    private void SelectedGroup_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(GroupItem.Explanation))
        {
            CopySuggestedFixCommand.NotifyCanExecuteChanged();
        }
    }

    /// <summary>
    /// Rebuilds Error Groups: folders keep their expanded state by category, and the view selects
    /// <see cref="SelectedGroup"/> again and keeps its scroll position.
    /// </summary>
    private void RebuildTree()
    {
        var visible = _groups.Where(g => SearchText.Length == 0 || g.Matches(SearchText)).ToList();
        var running = _workerRunning || _queue.Count > 0;
        TreeRoots = UseModel
            ? [.. CategoryNode.Build(visible, running).Select(node =>
            {
                node.IsExpanded = !_expanded.TryGetValue(node.Category ?? "", out var expanded) || expanded;
                return (object)node;
            })]
            : [.. visible];

        TreeRebuilt?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The user expanded or collapsed a folder; rebuilds keep it that way.</summary>
    public void SetExpanded(CategoryNode node, bool expanded) => _expanded[node.Category ?? ""] = expanded;

    // ----- Documents -----

    /// <summary>A click in Error Groups: show the group in the preview tab, as Solution Explorer does.</summary>
    public void SelectGroup(GroupItem group, bool preview)
    {
        SelectedGroup = group;
        var existing = Documents.OfType<GroupDocument>().FirstOrDefault(d => d.Group == group);
        OpenDocument(existing ?? new GroupDocument(group), preview);
    }

    public void OpenDocument(DocumentItem document, bool preview)
    {
        if (!Documents.Contains(document))
        {
            // One preview tab at a time: the next click replaces it.
            var oldPreview = Documents.FirstOrDefault(d => d.IsPreview);
            if (preview && oldPreview is not null)
            {
                Documents[Documents.IndexOf(oldPreview)] = document;
            }
            else
            {
                Documents.Add(document);
            }

            document.IsPreview = preview;
        }
        else if (!preview)
        {
            document.IsPreview = false; // a double click keeps the preview tab
        }

        ActivateDocument(document);
    }

    public void ActivateDocument(DocumentItem document)
    {
        foreach (var d in Documents)
        {
            d.IsActive = d == document;
        }

        ActiveDocument = document;
        if (document is GroupDocument g && SelectedGroup != g.Group)
        {
            SelectedGroup = g.Group;
            TreeRebuilt?.Invoke(this, EventArgs.Empty);
        }
    }

    [RelayCommand]
    private void CloseDocument(DocumentItem document)
    {
        var index = Documents.IndexOf(document);
        if (index < 0)
        {
            return;
        }

        Documents.RemoveAt(index);
        if (document.IsActive)
        {
            var next = Documents.Count == 0 ? null : Documents[Math.Min(index, Documents.Count - 1)];
            if (next is null)
            {
                ActiveDocument = null;
            }
            else
            {
                ActivateDocument(next);
            }
        }
    }

    [RelayCommand(CanExecute = nameof(CanShowInLog))]
    private void ShowInLog()
    {
        if (LogDocument is null || SelectedGroup is null)
        {
            return;
        }

        OpenDocument(LogDocument, preview: false);
        LogDocument.TargetLine = 0; // a change even when the same line is asked twice
        LogDocument.TargetLine = SelectedGroup.Group.Example.LineNumber;
    }

    private bool CanShowInLog() => SelectedGroup is not null && LogDocument is not null;

    [RelayCommand(CanExecute = nameof(CanCopyFix))]
    private void CopySuggestedFix()
    {
        if (SelectedGroup?.Explanation is { } explanation)
        {
            _shell.CopyText(explanation.SuggestedFix);
            StatusText = "Suggested fix copied";
        }
    }

    private bool CanCopyFix() => SelectedGroup?.Explanation is not null;

    // ----- Explaining -----

    /// <summary>Every group not yet explained, in rank order, the selected one first.</summary>
    [RelayCommand(CanExecute = nameof(CanExplain))]
    private void ExplainAll()
    {
        foreach (var group in _groups.Where(g => g.State is ExplainState.NotExplained or ExplainState.Failed))
        {
            Enqueue(group, first: false);
        }

        if (SelectedGroup is { State: ExplainState.Waiting } selected)
        {
            Enqueue(selected, first: true);
        }

        StartWorker();
    }

    /// <summary>The selected group, before anything else in the queue (again, when it was explained before).</summary>
    [RelayCommand(CanExecute = nameof(CanExplainSelected))]
    private void ExplainSelected()
    {
        if (SelectedGroup is not { } group || group.State == ExplainState.Explaining)
        {
            return;
        }

        Enqueue(group, first: true);
        StartWorker();
    }

    /// <summary>
    /// Asks the model 3 more times about an explained group and lowers its evidence level when the causes disagree.
    /// Runs only while nothing else uses the model; groups queued meanwhile start afterwards.
    /// </summary>
    public async Task DoubleCheckAsync(GroupItem group)
    {
        if (!UseModel || _workerRunning || !group.CanDoubleCheck || group.Explanation is not { } explanation)
        {
            StatusText = _workerRunning ? "Wait until the model is free to double-check" : StatusText;
            return;
        }

        _workerRunning = true;
        _explaining = new CancellationTokenSource();
        var cancellationToken = _explaining.Token;
        group.IsDoubleChecking = true;
        NotifyCommands();
        try
        {
            State = ShellState.Busy;
            if (!_model.IsLoaded && !await StartModelAsync(cancellationToken))
            {
                return;
            }

            StatusText = $"Double-checking group {group.Number}";
            var evidence = await _model.DoubleCheckAsync(group.Group, explanation, cancellationToken);
            group.Explanation = explanation with { Evidence = evidence };
            Cache.Set(group.Fingerprint, group.Explanation, group.ModelId);
            StatusText = $"Double-checked group {group.Number}: evidence {evidence.Level.ToString().ToLowerInvariant()}";
            Log($"Group {group.Number} double-checked: {evidence.Level}, {evidence.Reason}");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            StatusText = "Stopped";
        }
        catch (Exception e)
        {
            StatusText = "The double-check failed";
            Log($"Double-check of group {group.Number} failed: {e.Message}");
        }
        finally
        {
            group.IsDoubleChecking = false;
            _workerRunning = false;
            _explaining.Dispose();
            _explaining = null;
            State = HasLog ? ShellState.Ready : ShellState.NoLog;
            NotifyCommands();
            StartWorker();
        }
    }

    private bool CanExplain() => UseModel && _groups.Count > 0;

    private bool CanExplainSelected() => UseModel && SelectedGroup is not null;

    /// <summary>Stops the queue and frees the model's memory.</summary>
    [RelayCommand(CanExecute = nameof(CanStop))]
    private Task StopAsync() => StopExplainingAsync(unload: true);

    private bool CanStop() => _workerRunning || _model.IsLoaded;

    private void Enqueue(GroupItem group, bool first)
    {
        _queue.Remove(group);
        _queue.Insert(first ? 0 : _queue.Count, group);
        group.State = ExplainState.Waiting;
        group.Error = null;
    }

    private async void StartWorker()
    {
        if (_workerRunning || _queue.Count == 0)
        {
            return;
        }

        _workerRunning = true;
        _explaining = new CancellationTokenSource();
        NotifyCommands();
        RebuildTree();
        try
        {
            await RunQueueAsync(_explaining.Token);
        }
        finally
        {
            _workerRunning = false;
            foreach (var group in _queue)
            {
                group.State = ExplainState.NotExplained;
            }

            _queue.Clear();
            _explaining.Dispose();
            _explaining = null;
            State = HasLog ? ShellState.Ready : ShellState.NoLog;
            NotifyCommands();
            RebuildTree();
        }
    }

    private async Task RunQueueAsync(CancellationToken cancellationToken)
    {
        State = ShellState.Busy;
        if (!_model.IsLoaded && !await StartModelAsync(cancellationToken))
        {
            return;
        }

        var clock = Stopwatch.StartNew();
        var done = 0;
        var failed = 0;
        while (_queue.Count > 0)
        {
            var group = _queue[0];
            _queue.RemoveAt(0);
            group.State = ExplainState.Explaining;
            StatusText = $"Explaining group {group.Number} ({done + 1} of {done + 1 + _queue.Count})";
            ExplanationResult result;
            try
            {
                result = await _model.ExplainAsync(group.Group, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                group.State = ExplainState.NotExplained;
                StatusText = "Stopped";
                Log("Stopped.");
                return;
            }
            catch (Exception e)
            {
                // The model stopped answering (host crash, timeout): every later group would fail the same way.
                group.State = ExplainState.Failed;
                group.Error = $"The model stopped answering: {e.Message}";
                StatusText = "The model stopped answering";
                Log($"The model stopped answering at group {group.Number}: {e.Message}");
                await UnloadAsync();
                return;
            }

            done++;
            group.Result = result;
            group.ModelId = result.ModelId;
            group.FromCache = false;
            if (result.Succeeded)
            {
                group.Explanation = result.Explanation;
                group.State = ExplainState.Explained;
                Cache.Set(group.Fingerprint, result.Explanation!, result.ModelId);
                Log($"Group {group.Number}: {result.Explanation!.Title} ({result.Duration.TotalSeconds:N0} s)");
            }
            else
            {
                failed++;
                group.State = ExplainState.Failed;
                group.Error = result.Error;
                Log($"Group {group.Number}: no readable answer after {result.Attempts} attempts: {result.Error}");
            }

            RebuildTree();
        }

        StatusText = failed == 0
            ? (done == 1 ? "Explained 1 group" : $"Explained {done} groups") + $" in {Seconds(clock.Elapsed)}"
            : $"Explained {done - failed} of {done} groups in {Seconds(clock.Elapsed)}: {failed} without a readable answer";
    }

    private async Task<bool> StartModelAsync(CancellationToken cancellationToken)
    {
        StatusText = "Starting the model";
        Log($"Starting the model ({BackendText}).");
        var progress = new Progress<BackendProgress>(step =>
        {
            StatusText = step.Percent is { } percent ? $"{step.Step} {percent:N0}%" : step.Step;
            if (step.Percent is null or 0 or >= 100)
            {
                Log(StatusText);
            }
        });

        try
        {
            var selection = await _model.StartAsync(ModelRunner.Backends(Backend, _settings.AllowCpu), progress, cancellationToken);
            foreach (var skipped in selection.Skipped)
            {
                Log($"{skipped.Name} skipped: {skipped.Reason}");
            }

            ModelText = selection.Session.Description;
            Log($"Model ready: {selection.Session.Description}");
            NotifyCommands();
            return true;
        }
        catch (NoBackendAvailableException e)
        {
            foreach (var skipped in e.Skipped)
            {
                Log($"{skipped.Name}: {skipped.Reason}");
            }

            StatusText = "No model could start: see Output";
            ModelText = "Model not loaded";
            SelectedBottomWindow = BottomWindow.Output;
            ShowBottomWindows = true;
            return false;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            StatusText = "Stopped";
            Log("Stopped while the model was starting.");
            return false;
        }
        catch (Exception e)
        {
            StatusText = "The model could not start: see Output";
            Log($"The model could not start: {e.Message}");
            SelectedBottomWindow = BottomWindow.Output;
            return false;
        }
    }

    private async Task StopExplainingAsync(bool unload)
    {
        _explaining?.Cancel();
        while (_workerRunning)
        {
            await Task.Delay(50);
        }

        if (unload)
        {
            await UnloadAsync();
        }
    }

    private async Task UnloadAsync()
    {
        if (!_model.IsLoaded)
        {
            return;
        }

        ModelText = "Unloading the model";
        await _model.UnloadAsync();
        ModelText = "Model not loaded";
        Log("Model unloaded: its memory is free.");
        NotifyCommands();
    }

    /// <summary>Called when the window closes: frees Foundry Local's model.</summary>
    public async Task ShutdownAsync()
    {
        _explaining?.Cancel();
        await _model.DisposeAsync();
    }

    // ----- Tools -----

    [RelayCommand]
    private void ClearCache()
    {
        var count = Cache.Count;
        StatusText = Cache.Clear()
            ? $"Explanation cache cleared ({count} explanations)"
            : "The explanation cache could not be deleted";
        Log(StatusText + ".");
    }

    /// <summary>Tools → Model Status: what each engine says about this machine, and what is loaded.</summary>
    public async Task<IReadOnlyList<(string Name, string Value)>> GetModelStatusAsync()
    {
        var rows = new List<(string, string)>
        {
            ("Choice", BackendText + (ModelRunner.IsMock ? " (LOGLENS_MOCK=1: mock model)" : "")),
            ("Loaded", _model.Description ?? "No"),
        };

        var backends = ModelRunner.Backends(Backend, _settings.AllowCpu);
        var answers = await Task.Run(() => backends.Select(b =>
        {
            try
            {
                return (b.Name, b.CanRun(out var reason) ? "Can run here" : reason!);
            }
            catch (Exception e)
            {
                return (b.Name, $"Could not check: {e.Message}");
            }
        }).ToList());
        rows.AddRange(answers);

        var foundry = FoundryLocalSettings.FromEnvironment();
        var remembered = new VariantMemory(VariantMemory.DefaultPath).Load();
        rows.Add(("Foundry model", foundry.ModelAlias));
        rows.Add(("Worked last time", remembered.LastWorkingId ?? "—"));
        if (remembered.CrashedIds.Count > 0)
        {
            rows.Add(("Crashed before", string.Join(", ", remembered.CrashedIds)));
        }

        rows.Add(("CPU variants", _settings.AllowCpu ? "Allowed" : "Not allowed (Tools → Options)"));
        rows.Add(("Explanation cache", $"{Cache.Count} explanations in {Cache.FilePath}"));
        return rows;
    }

    public void SaveSettings() => _settings.Save(AppSettings.DefaultPath);

    private void NotifyCommands()
    {
        StopCommand.NotifyCanExecuteChanged();
        OpenCommand.NotifyCanExecuteChanged();
        PasteCommand.NotifyCanExecuteChanged();
        OpenRecentCommand.NotifyCanExecuteChanged();
        ExplainAllCommand.NotifyCanExecuteChanged();
        ExplainSelectedCommand.NotifyCanExecuteChanged();
    }

    private void Log(string line) => OutputLines.Add($"{DateTime.Now:HH:mm:ss}  {line}");

    private static string Seconds(TimeSpan time) =>
        time.TotalMinutes >= 1 ? $"{(int)time.TotalMinutes} min {time.Seconds} s" : $"{time.TotalSeconds:N0} s";
}

/// <summary>An entry of the start page's Recent list.</summary>
public sealed record RecentLog(string Path)
{
    public string Name => System.IO.Path.GetFileName(Path);

    public string Folder => System.IO.Path.GetDirectoryName(Path) ?? "";
}
