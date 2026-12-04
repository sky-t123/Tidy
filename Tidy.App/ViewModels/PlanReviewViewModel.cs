using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tidy.Core.Planning;
using Tidy.Core.Scanning;

namespace Tidy.App.ViewModels;

public partial class FileItemViewModel : ObservableObject
{
    private readonly RuleItemViewModel _parent;

    public FileItemViewModel(RuleItemViewModel parent, FileRecord file, PlannedOperation operation)
    {
        _parent = parent;
        File = file;
        Operation = operation;
        if (operation.Type == OperationType.Remove)
            DestinationText = "→ quarantine (undoable)";
    }

    public FileRecord File { get; }
    public PlannedOperation Operation { get; }

    [ObservableProperty]
    private bool _isChecked = true;

    /// <summary>Where the file will end up, e.g. "→ Images\a.jpg" (renames on name clashes are shown).</summary>
    [ObservableProperty]
    private string _destinationText = "";

    /// <summary>True when a name clash means the file will get a " (2)"-style name.</summary>
    [ObservableProperty]
    private bool _willBeRenamed;

    partial void OnIsCheckedChanged(bool value) => _parent.OnFileToggled();

    public string Label => $"{File.RelativePath}  ({OllamaPlanner.FormatSize(File.SizeBytes)})";

    internal void SetPredictedDestination(string? destination)
    {
        if (Operation.Type != OperationType.Move) return;
        var planned = Operation.DestinationRelativePath ?? "";
        var dest = destination ?? planned;
        WillBeRenamed = !string.Equals(dest, planned, StringComparison.OrdinalIgnoreCase);
        DestinationText = WillBeRenamed
            ? $"→ {dest}  (renamed: \"{Path.GetFileName(planned)}\" is taken)"
            : $"→ {dest}";
    }
}

public partial class RuleItemViewModel : ObservableObject
{
    private readonly PlanReviewViewModel _owner;
    private bool _suppressFileEvents;
    private bool _syncingFromFiles;

    public RuleItemViewModel(PlanReviewViewModel owner, ExpandedRule rule)
    {
        _owner = owner;
        Expanded = rule;
        if (rule.Rule.ParsedAction is RuleAction.Move or RuleAction.Remove or RuleAction.Dedupe)
        {
            // Operations correspond 1:1 with matched files, in order.
            for (int i = 0; i < rule.MatchedFiles.Count; i++)
                Files.Add(new FileItemViewModel(this, rule.MatchedFiles[i], rule.Operations[i]));
        }
    }

    public ExpandedRule Expanded { get; }
    public ObservableCollection<FileItemViewModel> Files { get; } = [];

    /// <summary>True = all of it, false = none, null = some files unticked (shown as a dash).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Header))]
    [NotifyPropertyChangedFor(nameof(Summary))]
    private bool? _isChecked = true;

    [ObservableProperty]
    private bool _isExpanded;

    /// <summary>A rule with files is "on" if any of its files are; one without files follows its checkbox.</summary>
    public bool IsIncluded => Files.Count > 0 ? Files.Any(f => f.IsChecked) : IsChecked == true;

    public int CheckedCount => Files.Count(f => f.IsChecked);

    partial void OnIsCheckedChanged(bool? value)
    {
        if (_syncingFromFiles) return;
        if (value is not bool all)
        {
            // The user can't pick "some" by clicking; treat a stray null as "all".
            IsChecked = true;
            return;
        }
        _suppressFileEvents = true;
        foreach (var f in Files) f.IsChecked = all;
        _suppressFileEvents = false;
        _owner.Recompute();
    }

    internal void OnFileToggled()
    {
        if (_suppressFileEvents) return;
        SyncFromFiles();
        _owner.Recompute();
    }

    private void SyncFromFiles()
    {
        var n = CheckedCount;
        _syncingFromFiles = true;
        IsChecked = n == Files.Count ? true : n == 0 ? false : null;
        _syncingFromFiles = false;
    }

    internal void RefreshHeader()
    {
        OnPropertyChanged(nameof(Header));
        OnPropertyChanged(nameof(Summary));
    }

    private string Count(string one, string many)
    {
        var n = CheckedCount;
        var noun = Files.Count == 1 ? one : many;
        return n == Files.Count ? $"{Files.Count} {noun}" : $"{n} of {Files.Count} {noun}";
    }

    private long CheckedBytes => Files.Where(f => f.IsChecked).Sum(f => f.File.SizeBytes);

    public string Header
    {
        get
        {
            var r = Expanded.Rule;
            return r.ParsedAction switch
            {
                RuleAction.CreateFolder => $"Create folder \"{r.Destination}\"",
                RuleAction.Move => $"Move {Count("file", "files")} → \"{r.Destination}\"",
                RuleAction.Remove => $"Tuck away {Count("file", "files")} ({OllamaPlanner.FormatSize(CheckedBytes)})",
                RuleAction.Dedupe => $"Remove {Count("duplicate", "duplicates")} ({OllamaPlanner.FormatSize(CheckedBytes)})",
                RuleAction.RemoveEmptyFolders =>
                    (Expanded.Operations.Count == 1 ? "Delete 1 empty folder: " : $"Delete {Expanded.Operations.Count} empty folders: ") +
                    string.Join(", ", Expanded.Operations.Take(4).Select(o => $"\"{o.SourceRelativePath}\"")) +
                    (Expanded.Operations.Count > 4 ? ", …" : ""),
                _ => r.Action,
            };
        }
    }

    public string Reason => Expanded.Rule.Reason;

    /// <summary>Short label for the kind of step, shown as a tag ("MOVE", "TUCK AWAY", ...).</summary>
    public string Kind => Expanded.Rule.ParsedAction switch
    {
        RuleAction.Move => "MOVE",
        RuleAction.CreateFolder => "NEW FOLDER",
        RuleAction.Remove => "TUCK AWAY",
        RuleAction.Dedupe => "DUPLICATES",
        RuleAction.RemoveEmptyFolders => "EMPTY FOLDERS",
        _ => Expanded.Rule.Action.ToUpperInvariant(),
    };

    /// <summary>True for steps that take files or folders away (shown in a warmer colour).</summary>
    public bool IsRemoval => Expanded.Rule.ParsedAction is RuleAction.Remove or RuleAction.Dedupe or RuleAction.RemoveEmptyFolders;

    /// <summary>The step without its target, e.g. "4 files" or "2 of 3 files"; pairs with <see cref="Target"/>.</summary>
    public string Summary
    {
        get
        {
            var r = Expanded.Rule;
            return r.ParsedAction switch
            {
                RuleAction.Move => Count("file", "files"),
                RuleAction.CreateFolder => "create",
                RuleAction.Remove => $"{Count("file", "files")} · {OllamaPlanner.FormatSize(CheckedBytes)}",
                RuleAction.Dedupe => $"{Count("extra copy", "extra copies")} · {OllamaPlanner.FormatSize(CheckedBytes)}",
                RuleAction.RemoveEmptyFolders => Expanded.Operations.Count == 1 ? "1 empty folder" : $"{Expanded.Operations.Count} empty folders",
                _ => Header,
            };
        }
    }

    /// <summary>Where the step puts things: a folder for moves/new folders, the quarantine for removals.</summary>
    public string Target => Expanded.Rule.ParsedAction switch
    {
        RuleAction.Move or RuleAction.CreateFolder => Expanded.Rule.Destination ?? "",
        RuleAction.Remove or RuleAction.Dedupe => "quarantine",
        RuleAction.RemoveEmptyFolders => string.Join(", ", Expanded.Operations.Take(3).Select(o => o.SourceRelativePath)) +
            (Expanded.Operations.Count > 3 ? ", …" : ""),
        _ => "",
    };
}

public partial class PlanReviewViewModel : ObservableObject
{
    private readonly Func<IReadOnlyList<PlannedOperation>, Task> _apply;
    private readonly Action _cancel;
    private readonly ScanResult? _scan;
    private bool _bulk;

    public PlanReviewViewModel(
        ExpandedPlan plan,
        Func<IReadOnlyList<PlannedOperation>, Task> apply,
        Action cancel,
        ScanResult? scan = null)
    {
        _apply = apply;
        _cancel = cancel;
        _scan = scan;
        foreach (var rule in plan.Rules)
            Rules.Add(new RuleItemViewModel(this, rule));
        Recompute();
    }

    public ObservableCollection<RuleItemViewModel> Rules { get; } = [];

    public string StepCountText => Rules.Count == 1 ? "1 step" : $"{Rules.Count} steps";

    [ObservableProperty]
    private string _summaryLine = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ApplyCommand))]
    private bool _canApply;

    [ObservableProperty]
    private int _renameCount;

    [RelayCommand]
    private void SelectAll() => SetAll(true);

    [RelayCommand]
    private void SelectNone() => SetAll(false);

    private void SetAll(bool value)
    {
        _bulk = true;
        foreach (var rule in Rules) rule.IsChecked = value;
        _bulk = false;
        Recompute();
    }

    internal void Recompute()
    {
        if (_bulk) return;

        int moveCount = 0, removeCount = 0, emptyFolderCount = 0;
        long removeBytes = 0;
        var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var rule in Rules)
        {
            rule.RefreshHeader();
            var action = rule.Expanded.Rule.ParsedAction;
            if (action == RuleAction.CreateFolder)
            {
                if (rule.IsIncluded)
                    folders.Add(rule.Expanded.Rule.Destination!);
                continue;
            }
            if (action == RuleAction.RemoveEmptyFolders)
            {
                if (rule.IsIncluded)
                    emptyFolderCount += rule.Expanded.Operations.Count;
                continue;
            }
            var checkedFiles = rule.Files.Where(f => f.IsChecked).ToList();
            if (action == RuleAction.Move)
            {
                moveCount += checkedFiles.Count;
                if (checkedFiles.Count > 0)
                    folders.Add(rule.Expanded.Rule.Destination!);
            }
            else
            {
                removeCount += checkedFiles.Count;
                removeBytes += checkedFiles.Sum(f => f.File.SizeBytes);
            }
        }

        RefreshDestinations();

        // Only the parts that do something, e.g. "Move 16 files into 4 folders · quarantine 3 files (2 MB) · 1 renamed (name taken)".
        var parts = new List<string>();
        if (moveCount > 0)
            parts.Add($"move {Plural(moveCount, "file")} into {Plural(folders.Count, "folder")}");
        else if (folders.Count > 0)
            parts.Add($"create {Plural(folders.Count, "folder")}");
        if (removeCount > 0)
            parts.Add($"quarantine {Plural(removeCount, "file")} ({OllamaPlanner.FormatSize(removeBytes)})");
        if (emptyFolderCount > 0)
            parts.Add($"delete {Plural(emptyFolderCount, "empty folder")}");
        if (RenameCount > 0)
            parts.Add($"{RenameCount} renamed (name taken)");
        var line = parts.Count == 0 ? "Nothing ticked." : string.Join(" · ", parts);
        SummaryLine = char.ToUpperInvariant(line[0]) + line[1..];
        CanApply = moveCount + removeCount + folders.Count + emptyFolderCount > 0;
    }

    private static string Plural(int n, string noun) => n == 1 ? $"1 {noun}" : $"{n} {noun}s";

    /// <summary>Show each move's real landing spot given what is ticked right now.</summary>
    private void RefreshDestinations()
    {
        if (_scan is null)
        {
            foreach (var f in Rules.SelectMany(r => r.Files)) f.SetPredictedDestination(null);
            RenameCount = 0;
            return;
        }
        var predicted = DestinationPreview.Predict(_scan, CollectOperations());
        int renames = 0;
        foreach (var f in Rules.SelectMany(r => r.Files))
        {
            // An unticked file keeps its planned name in the preview; it isn't competing for one.
            f.SetPredictedDestination(f.IsChecked && predicted.TryGetValue(f.Operation, out var d) ? d : null);
            if (f.IsChecked && f.WillBeRenamed) renames++;
        }
        RenameCount = renames;
    }

    public IReadOnlyList<PlannedOperation> CollectOperations()
    {
        var chosen = new List<PlannedOperation>();
        foreach (var rule in Rules)
        {
            var action = rule.Expanded.Rule.ParsedAction;
            if (action is RuleAction.CreateFolder or RuleAction.RemoveEmptyFolders)
            {
                if (rule.IsIncluded) chosen.AddRange(rule.Expanded.Operations);
                continue;
            }
            chosen.AddRange(rule.Files.Where(f => f.IsChecked).Select(f => f.Operation));
        }
        return OperationOrder.ForExecution(chosen);
    }

    [RelayCommand(CanExecute = nameof(CanApply))]
    private async Task ApplyAsync() => await _apply(CollectOperations());

    [RelayCommand]
    private void Cancel() => _cancel();
}
