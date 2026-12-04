using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tidy.Core;
using Tidy.App.Views;
using Tidy.Core.Execution;
using Tidy.Core.Planning;
using Tidy.Core.Scanning;

namespace Tidy.App.ViewModels;

public partial class ChatViewModel : ObservableObject
{
    private readonly IPlanner _planner;
    private readonly FolderScanner _scanner = new();
    private readonly Executor _executor = new();
    private readonly UndoService _undoService = new();
    private ScanResult? _scan;
    private CancellationTokenSource? _scanCts;
    private readonly CancellationTokenSource _lifetimeCts = new();
    private SessionLog? _lastLog;
    private readonly List<ChatTurn> _history = [];

    public ChatViewModel(string folderPath, IPlanner planner)
    {
        FolderPath = folderPath;
        _planner = planner;
    }

    public string FolderPath { get; }
    public ObservableCollection<ChatMessage> Messages { get; } = [];

    /// <summary>Lets the sprite react to what's happening in chat.</summary>
    public event Action<SpriteState>? MoodChanged;

    [ObservableProperty]
    private string _inputText = "";

    [ObservableProperty]
    private bool _isScanning;

    [ObservableProperty]
    private string _busyText = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(UndoCommand))]
    private bool _isBusy;

    [ObservableProperty]
    private bool _canSend;

    [ObservableProperty]
    private PlanReviewViewModel? _planReview;

    [ObservableProperty]
    private bool _showUndo;

    private void Say(string text) => Messages.Add(new ChatMessage(false, text));

    /// <summary>The chat window closed: stop scanning/planning (an apply in progress finishes; it is logged and undoable from the tray).</summary>
    public void Shutdown()
    {
        _scanCts?.Cancel();
        _lifetimeCts.Cancel();
    }

    public async Task StartAsync()
    {
        IsScanning = true;
        BusyText = "Scanning…";
        _scanCts = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCts.Token);
        var progress = new Progress<ScanProgress>(p => BusyText = $"{p.Phase}… {p.Processed}");
        try
        {
            _scan = await _scanner.ScanAsync(FolderPath, progress, _scanCts.Token);
            Say(SummaryText(_scan));
            Say("What would you like me to do? (e.g. \"Organize this by file type and remove duplicates\")");
            CanSend = true;
        }
        catch (OperationCanceledException)
        {
            Say("Okay, I stopped scanning. Close this window and drop the folder again any time!");
        }
        catch (Exception ex)
        {
            Say($"I couldn't scan that folder: {ex.Message}");
            MoodChanged?.Invoke(SpriteState.Sad);
        }
        finally
        {
            IsScanning = false;
            BusyText = "";
            _scanCts = null;
        }
    }

    [RelayCommand]
    private void CancelScan() => _scanCts?.Cancel();

    private static string SummaryText(ScanResult scan)
    {
        var s = scan.Summary;
        var name = Path.GetFileName(scan.RootPath);
        var topExt = string.Join(", ", s.ByExtension.Take(5).Select(x => $"{x.Extension} ×{x.Count}"));
        var parts = new List<string>
        {
            $"Here's what I found in \"{name}\": {s.TotalCount} files, {OllamaPlanner.FormatSize(s.TotalSizeBytes)} total.",
        };
        if (topExt.Length > 0) parts.Add($"Main types: {topExt}.");
        if (s.DuplicateGroups.Count > 0)
            parts.Add($"{s.DuplicateGroups.Count} groups of duplicates ({s.DuplicateGroups.Sum(g => g.Files.Count - 1)} redundant copies).");
        if (s.EmptyFolders.Count > 0) parts.Add($"{s.EmptyFolders.Count} empty folders.");
        if (s.OldestModifiedUtc is { } oldest) parts.Add($"Oldest file is from {oldest:yyyy-MM-dd}.");
        return string.Join(" ", parts);
    }

    [RelayCommand]
    private async Task SendAsync()
    {
        var request = InputText.Trim();
        if (request.Length == 0 || _scan is null || IsBusy) return;

        Messages.Add(new ChatMessage(true, request));
        InputText = "";
        CanSend = false;
        PlanReview = null;
        IsBusy = true;
        BusyText = "Thinking…";
        MoodChanged?.Invoke(SpriteState.Thinking);

        try
        {
            var plan = await _planner.PlanAsync(request, _scan, _history, _lifetimeCts.Token);
            var expanded = RuleExpander.Expand(plan, _scan);

            if (!string.IsNullOrWhiteSpace(plan.Message))
                Say(plan.Message);
            foreach (var note in plan.Notes)
                Say(note);

            _history.Add(new ChatTurn("user", request));
            _history.Add(new ChatTurn("assistant", string.Join("\n", new[] { plan.Message }.Concat(plan.Notes))));

            if (plan.Rules.Count == 0)
            {
                // The model answered a question — no changes proposed, nothing more to show.
                MoodChanged?.Invoke(SpriteState.Happy);
            }
            else if (expanded.Rules.Count == 0)
            {
                Say("Nothing needs to change for that — either everything is already where it belongs, or no files match. Ask me something else?");
                _history.Add(new ChatTurn("assistant", "(The proposed rules matched no files, so nothing was done.)"));
                MoodChanged?.Invoke(SpriteState.Idle);
            }
            else
            {
                Say("Here's my plan — untick anything you want to keep as-is, then hit Apply:");
                PlanReview = new PlanReviewViewModel(expanded, ApplyPlanAsync, CancelPlan, _scan);
                MoodChanged?.Invoke(SpriteState.Happy);
            }
        }
        catch (OperationCanceledException) when (_lifetimeCts.IsCancellationRequested)
        {
            // window closed while thinking
        }
        catch (PlannerException ex)
        {
            Say(ex.Message);
            MoodChanged?.Invoke(SpriteState.Sad);
        }
        catch (Exception ex)
        {
            Say($"Something went wrong while planning: {ex.Message}");
            MoodChanged?.Invoke(SpriteState.Sad);
        }
        finally
        {
            IsBusy = false;
            BusyText = "";
            CanSend = true;
        }
    }

    private void CancelPlan()
    {
        PlanReview = null;
        Say("No problem, plan scrapped! Tell me what you'd like instead.");
        _history.Add(new ChatTurn("assistant", "(The user cancelled that plan; nothing was done.)"));
        MoodChanged?.Invoke(SpriteState.Idle);
    }

    /// <summary>Refresh the scan quietly so follow-up requests see the folder as it is now.</summary>
    private async Task RescanAsync()
    {
        try
        {
            _scan = await _scanner.ScanAsync(FolderPath, cancellationToken: _lifetimeCts.Token);
        }
        catch (Exception)
        {
            // keep the old scan; the next request may still mostly work
        }
    }

    private async Task ApplyPlanAsync(IReadOnlyList<PlannedOperation> operations)
    {
        PlanReview = null;
        IsBusy = true;
        CanSend = false;
        BusyText = "Tidying up…";
        MoodChanged?.Invoke(SpriteState.Working);

        try
        {
            var progress = new Progress<string>(msg => BusyText = msg);
            var result = await _executor.ExecuteAsync(FolderPath, operations, progress);
            _lastLog = result.Log;

            var bits = new List<string>();
            if (result.MovedCount > 0) bits.Add($"moved {Words.Count(result.MovedCount, "file")}");
            if (result.QuarantinedCount > 0) bits.Add($"tucked {Words.Count(result.QuarantinedCount, "file")} into quarantine");
            if (result.FoldersCreated > 0) bits.Add($"created {Words.Count(result.FoldersCreated, "folder")}");
            if (result.FoldersDeleted > 0) bits.Add($"deleted {Words.Count(result.FoldersDeleted, "empty folder")}");
            var summary = bits.Count > 0 ? $"All done! I {string.Join(", ", bits)}." : "Hmm, there was nothing to do.";
            if (result.Failures.Count > 0)
            {
                summary += $" {Words.Count(result.Failures.Count, "item")} couldn't be done:";
                Say(summary);
                foreach (var f in result.Failures.Take(5))
                    Say($"• {f.Operation.SourceRelativePath ?? f.Operation.DestinationRelativePath}: {f.Error}");
                if (result.Failures.Count > 5)
                    Say($"…and {result.Failures.Count - 5} more.");
                MoodChanged?.Invoke(SpriteState.Sad);
            }
            else
            {
                Say(summary);
                MoodChanged?.Invoke(SpriteState.Happy);
            }
            ShowUndo = result.MovedCount + result.QuarantinedCount + result.FoldersCreated + result.FoldersDeleted > 0;
            _history.Add(new ChatTurn("assistant", $"(Plan applied: {summary})"));
            await RescanAsync();
        }
        catch (Exception ex)
        {
            Say($"Something went wrong while tidying: {ex.Message}");
            MoodChanged?.Invoke(SpriteState.Sad);
        }
        finally
        {
            IsBusy = false;
            BusyText = "";
            CanSend = true;
        }
    }

    private bool CanUndo() => !IsBusy;

    [RelayCommand(CanExecute = nameof(CanUndo))]
    private async Task UndoAsync()
    {
        if (_lastLog is null) return;

        // The tray may have undone this session already; trust the log on disk.
        var log = SessionLog.Load(_lastLog.FilePath) ?? _lastLog;
        if (log.Undone)
        {
            _lastLog = null;
            ShowUndo = false;
            Say("That cleanup was already undone (from the tray menu), so there's nothing to put back.");
            await RescanAsync();
            return;
        }

        await RunUndoAsync(log, label: null);
    }

    /// <summary>This folder's cleanups (including ones from earlier chats or inside/around it), newest first.</summary>
    public IReadOnlyList<CleanupRecord> FolderHistory() =>
        CleanupHistory.List().Where(r => CleanupHistory.Overlaps(r.Log.RootPath, FolderPath)).ToList();

    /// <summary>Undo one particular cleanup, picked from the chat's history menu.</summary>
    public async Task UndoCleanupAsync(string sessionId)
    {
        if (IsBusy || OperationGate.IsBusy)
        {
            Say("I'm in the middle of something. Try that again in a moment.");
            return;
        }
        var record = CleanupHistory.List().FirstOrDefault(r => r.Log.SessionId == sessionId);
        if (record is null)
        {
            Say("I can't find that cleanup any more.");
            return;
        }
        if (!record.CanUndo)
        {
            Say(record.Status switch
            {
                CleanupStatus.Undone => "That cleanup was already undone.",
                CleanupStatus.Blocked => "A newer cleanup changed the same files, so undo that one first.",
                CleanupStatus.FolderGone => "The folder that cleanup worked in doesn't exist any more, so there's nowhere to put things back.",
                _ => "That cleanup can't be undone.",
            });
            return;
        }
        await RunUndoAsync(record.Log, record.Log.StartedUtc.ToLocalTime().ToString("MMM d, HH:mm"));
    }

    /// <summary>Undo <paramref name="log"/>; <paramref name="label"/> names an older cleanup in the reply (null = the one from this chat).</summary>
    private async Task RunUndoAsync(SessionLog log, string? label)
    {
        // A plan on screen was made for the folder as it is now; after undo it would be stale.
        if (PlanReview is not null)
        {
            PlanReview = null;
            Say("(I dropped the plan that was on screen — it was made before this undo.)");
        }

        IsBusy = true;
        CanSend = false;
        BusyText = "Putting everything back…";
        MoodChanged?.Invoke(SpriteState.Working);
        try
        {
            var result = await _undoService.UndoAsync(log);
            // A partly failed undo stays on offer so it can be retried.
            if (label is null || _lastLog?.SessionId == log.SessionId)
            {
                _lastLog = result.Failures.Count > 0 ? log : null;
                ShowUndo = result.Failures.Count > 0;
            }
            var msg = (label is null ? "Everything's back where it was — " : $"Undid the cleanup from {label} — ") + $"restored {Words.Count(result.RestoredCount, "file")}";
            if (result.FoldersRemoved > 0) msg += $", removed {Words.Count(result.FoldersRemoved, "folder")} I had created";
            if (result.FoldersRecreated > 0) msg += $", brought back {Words.Count(result.FoldersRecreated, "empty folder")}";
            msg += ".";
            if (result.RecycleBinNote is { } note) msg += " " + note;
            if (result.Failures.Count > 0)
                msg += $" {Words.Count(result.Failures.Count, "item")} couldn't be restored yet: {string.Join("; ", result.Failures.Take(3))}. " +
                    (label is null ? "Close whatever is using them and press Undo again." : "Close whatever is using them and pick it from the history again.");
            Say(msg);
            _history.Add(new ChatTurn("assistant", label is null
                ? "(The user undid that cleanup; the folder is back to how it was.)"
                : $"(The user undid an earlier cleanup from {label}; the folder changed, so rescan before planning.)"));
            await RescanAsync();
            MoodChanged?.Invoke(result.Failures.Count > 0 ? SpriteState.Sad : SpriteState.Happy);
        }
        catch (Exception ex)
        {
            Say($"Undo hit a snag: {ex.Message}");
            MoodChanged?.Invoke(SpriteState.Sad);
        }
        finally
        {
            IsBusy = false;
            BusyText = "";
            CanSend = true;
        }
    }
}
