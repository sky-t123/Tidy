using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using H.NotifyIcon;
using Tidy.App.Beam;
using Tidy.App.ViewModels;
using Tidy.App.Views;
using Tidy.Core;
using Tidy.Core.Execution;
using Tidy.Core.Planning;

namespace Tidy.App;

public partial class App : Application
{
    private TaskbarIcon? _trayIcon;
    private SpriteWindow? _sprite;
    private ChatWindow? _chat;
    private OllamaOptions _ollamaOptions = new();
    private DispatcherTimer? _moodResetTimer;
    private Mutex? _singleInstance; // held for the app's lifetime

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Started from inside another app's package? Our files would be hidden in its storage: restart as a normal app.
        if (PackageContext.IsPackaged() && PackageContext.TryRelaunchUnpackaged())
        {
            Shutdown();
            return;
        }

        // One Tidy at a time: two would mean two UFOs, and two processes writing cleanup logs.
        // (Taken after the relaunch check, so a packaged copy never holds it while handing over.)
        _singleInstance = new Mutex(initiallyOwned: true, @"Local\Tidy.SingleInstance", out bool first);
        if (!first)
        {
            _singleInstance.Dispose();
            _singleInstance = null;
            Shutdown();
            return;
        }

        LoadSettings();

        _sprite = new SpriteWindow();
        _sprite.FolderDropped += OnFolderDropped;
        _sprite.Show();

        CreateTrayIcon();

        _ = CheckOllamaAsync();

        // Logs of fully undone cleanups can never be replayed; drop the old ones quietly.
        _ = Task.Run(() =>
        {
            try { QuarantineKeeper.PruneUndoneLogs(TimeSpan.FromDays(UndoneLogDays)); }
            catch (Exception) { /* next start */ }
        });
    }

    /// <summary>
    /// At startup: make sure Ollama is up and has our model. If a local Ollama is installed but not running, start
    /// its app and wait for it. Only says something (a speech bubble from the pet) when there's a problem, or when
    /// it had to start Ollama.
    /// </summary>
    private async Task CheckOllamaAsync()
    {
        try
        {
            await Task.Delay(1500); // let the pet settle in first
            var health = await OllamaHealth.CheckAsync(_ollamaOptions.BaseUrl, _ollamaOptions.Model);
            bool started = false;
            if (health.Status == OllamaStatus.NotRunning && OllamaHealth.IsLocal(_ollamaOptions.BaseUrl) &&
                OllamaHealth.FindDesktopApp() is { } ollamaApp)
            {
                Say("Starting Ollama for you…", SpriteState.Thinking, seconds: 0);
                Process.Start(new ProcessStartInfo(ollamaApp) { UseShellExecute = true });
                started = true;
                for (int i = 0; i < 20 && health.Status == OllamaStatus.NotRunning; i++)
                {
                    await Task.Delay(TimeSpan.FromSeconds(1.5));
                    health = await OllamaHealth.CheckAsync(_ollamaOptions.BaseUrl, _ollamaOptions.Model);
                }
            }

            if (health.IsReady)
            {
                if (started) Say("Ollama's up. Drop a folder on me!", SpriteState.Happy, seconds: 4);
                else _sprite?.HideBubble();
                return;
            }
            Say(health.Message, SpriteState.Sad, seconds: 12);
        }
        catch (Exception)
        {
            // A failed check must never take the app down; the chat reports planner errors anyway.
        }
    }

    private DispatcherTimer? _bubbleTimer;

    /// <summary>The pet says something in a bubble, with a mood, for a while (0 seconds = until replaced).</summary>
    private void Say(string message, SpriteState mood, double seconds)
    {
        if (_sprite is null) return;
        _bubbleTimer?.Stop();
        _sprite.ShowBubble(message);
        _sprite.SetMood(mood);
        if (seconds <= 0) return;
        _bubbleTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(seconds) };
        _bubbleTimer.Tick += (_, _) =>
        {
            _bubbleTimer?.Stop();
            _sprite?.HideBubble();
            if (_chat is null) _sprite?.SetMood(SpriteState.Idle);
        };
        _bubbleTimer.Start();
    }

    private void LoadSettings()
    {
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
            if (!File.Exists(path)) return;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (doc.RootElement.TryGetProperty("Ollama", out var ollama))
            {
                if (ollama.TryGetProperty("BaseUrl", out var url) && url.GetString() is { Length: > 0 } u)
                    _ollamaOptions.BaseUrl = u;
                if (ollama.TryGetProperty("Model", out var model) && model.GetString() is { Length: > 0 } m)
                    _ollamaOptions.Model = m;
            }
        }
        catch (Exception)
        {
            // fall back to defaults
        }

        // A model picked from the tray wins over appsettings.json.
        if (UserSettings.Load().Model is { Length: > 0 } picked)
            _ollamaOptions.Model = picked;
    }

    /// <summary>Fill the Model submenu from what Ollama has installed. Planners read the model per request, so a pick applies to the very next message.</summary>
    private async Task RebuildModelMenuAsync(MenuItem modelMenu)
    {
        modelMenu.Items.Clear();
        modelMenu.Items.Add(new MenuItem { Header = "Asking Ollama…", IsEnabled = false });
        var installed = await OllamaModels.ListAsync(_ollamaOptions.BaseUrl);
        modelMenu.Items.Clear();

        if (installed is null)
        {
            modelMenu.Items.Add(new MenuItem { Header = "Ollama isn't running — start it to pick a model", IsEnabled = false });
            modelMenu.Items.Add(new MenuItem { Header = $"Current: {_ollamaOptions.Model}", IsEnabled = false });
            return;
        }

        var names = installed.ToList();
        bool currentMissing = !names.Any(n => OllamaModels.Same(n, _ollamaOptions.Model));
        if (currentMissing) names.Insert(0, _ollamaOptions.Model);

        foreach (var name in names)
        {
            var label = name;
            if (OllamaModels.Same(name, OllamaModels.Tested)) label += "  (tested)";
            if (currentMissing && name == _ollamaOptions.Model) label += $"  (not installed — ollama pull {name})";
            var item = new MenuItem
            {
                Header = label,
                IsCheckable = true,
                IsChecked = OllamaModels.Same(name, _ollamaOptions.Model),
            };
            var chosen = name;
            item.Click += (_, _) =>
            {
                _ollamaOptions.Model = chosen;
                try { new UserSettings { Model = chosen }.Save(); }
                catch (Exception ex) { MessageBox.Show($"I'll use {chosen} until I quit, but couldn't remember it: {ex.Message}", "Tidy"); }
            };
            modelMenu.Items.Add(item);
        }

        modelMenu.Items.Add(new Separator());
        modelMenu.Items.Add(new MenuItem
        {
            Header = $"Safety checks apply to every model; plans were tuned on {OllamaModels.Tested}. More: ollama pull <name>",
            IsEnabled = false,
        });
    }

    private void CreateTrayIcon()
    {
        var menu = new ContextMenu();

        var undo = new MenuItem { Header = "Undo last cleanup" };
        undo.Click += async (_, _) => await UndoLastCleanupAsync();
        menu.Items.Add(undo);

        // Older cleanups, newest first; each folder's cleanups unwind newest-first.
        var history = new MenuItem { Header = "Recent cleanups" };
        history.Items.Add(new MenuItem()); // placeholder so the arrow shows; rebuilt on open
        menu.Items.Add(history);

        var quarantine = new MenuItem { Header = "Open quarantine folder" };
        quarantine.Click += (_, _) =>
        {
            Directory.CreateDirectory(TidyPaths.QuarantineRoot);
            Process.Start(new ProcessStartInfo("explorer.exe", TidyPaths.QuarantineRoot) { UseShellExecute = true });
        };
        menu.Items.Add(quarantine);

        var quarantineInfo = new MenuItem { IsEnabled = false };
        var releaseOld = new MenuItem { Header = $"Send quarantine older than {OldQuarantineDays} days to Recycle Bin…" };
        releaseOld.Click += async (_, _) => await ReleaseQuarantineAsync(onlyOld: true);
        var releaseAll = new MenuItem { Header = "Send all quarantine to Recycle Bin…" };
        releaseAll.Click += async (_, _) => await ReleaseQuarantineAsync(onlyOld: false);
        menu.Items.Add(quarantineInfo);
        menu.Items.Add(releaseOld);
        menu.Items.Add(releaseAll);

        // Fresh numbers every time the menu opens.
        menu.Opened += (_, _) =>
        {
            RebuildHistoryMenu(history, id => UndoCleanupAsync(id));
            var sessions = QuarantineKeeper.List();
            var old = QuarantineKeeper.OlderThan(sessions, TimeSpan.FromDays(OldQuarantineDays));
            quarantineInfo.Header = sessions.Count == 0
                ? "Quarantine is empty"
                : $"Quarantine: {Words.Count(sessions.Sum(s => s.FileCount), "file")}, {OllamaPlanner.FormatSize(sessions.Sum(s => s.Bytes))}";
            releaseOld.IsEnabled = old.Count > 0;
            releaseAll.IsEnabled = sessions.Count > 0;
        };

        menu.Items.Add(new Separator());

        var modelMenu = new MenuItem { Header = "Model" };
        modelMenu.Items.Add(new MenuItem()); // placeholder so the arrow shows; filled on open
        menu.Items.Add(modelMenu);
        menu.Opened += async (_, _) =>
        {
            modelMenu.Header = $"Model: {_ollamaOptions.Model}";
            await RebuildModelMenuAsync(modelMenu);
        };

        menu.Items.Add(new Separator());

        var startup = new StartWithWindows(new RegistryRunKey(), Environment.ProcessPath ?? "");
        var startWithWindows = new MenuItem { Header = "Start with Windows", IsCheckable = true };
        startWithWindows.Click += (_, _) =>
        {
            try { startup.Set(startWithWindows.IsChecked); }
            catch (Exception ex) { MessageBox.Show($"Couldn't change that: {ex.Message}", "Tidy"); }
            startWithWindows.IsChecked = startup.IsEnabled;
        };
        menu.Opened += (_, _) =>
        {
            startWithWindows.IsChecked = startup.IsEnabled;
            startWithWindows.ToolTip = startup.OtherEntry is { } other
                ? $"Windows currently starts a different copy of Tidy: {other}. Tick to start this one instead."
                : null;
        };
        menu.Items.Add(startWithWindows);
        menu.Items.Add(new Separator());

        var quit = new MenuItem { Header = "Quit" };
        quit.Click += (_, _) => Shutdown();
        menu.Items.Add(quit);

        _trayIcon = new TaskbarIcon
        {
            ToolTipText = "Tidy — drop a folder on the UFO!",
            Icon = CreateUfoIcon(),
            ContextMenu = menu,
        };
        _trayIcon.ForceCreate();
    }

    /// <summary>A tiny version of the pet for the tray: the cat-alien's head under a glass dome on a silver saucer.</summary>
    private static Icon CreateUfoIcon()
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using var glass = new SolidBrush(System.Drawing.Color.FromArgb(0x70, 0xC8, 0xEC, 0xFF));
            using var skin = new SolidBrush(System.Drawing.Color.FromArgb(0x93, 0xD6, 0x5E));
            using var hull = new SolidBrush(System.Drawing.Color.FromArgb(0xC4, 0xCC, 0xD6));
            using var under = new SolidBrush(System.Drawing.Color.FromArgb(0x6E, 0x79, 0x88));
            using var light = new SolidBrush(System.Drawing.Color.FromArgb(0x5F, 0xD3, 0xE8));
            using var iris = new SolidBrush(System.Drawing.Color.FromArgb(0xF2, 0xC2, 0x4E));
            using var edge = new Pen(System.Drawing.Color.FromArgb(0x3A, 0x42, 0x50), 1.2f);
            g.FillEllipse(glass, 8, 4, 16, 20);                  // dome
            g.FillPolygon(skin, new[] { new PointF(10.5f, 12), new PointF(11.5f, 5.5f), new PointF(15, 9) });   // cat ears
            g.FillPolygon(skin, new[] { new PointF(21.5f, 12), new PointF(20.5f, 5.5f), new PointF(17, 9) });
            g.FillEllipse(skin, 10.5f, 8, 11, 10);               // head
            g.FillEllipse(iris, 12, 11.5f, 3.5f, 2.8f);           // gold cat eyes with slit pupils
            g.FillEllipse(iris, 16.5f, 11.5f, 3.5f, 2.8f);
            g.FillRectangle(System.Drawing.Brushes.Black, 13.4f, 11.6f, 0.9f, 2.6f);
            g.FillRectangle(System.Drawing.Brushes.Black, 17.9f, 11.6f, 0.9f, 2.6f);
            g.FillEllipse(under, 9, 19, 14, 8);                  // underside
            g.FillEllipse(hull, 1, 15, 30, 9);                   // rim
            g.DrawEllipse(edge, 1, 15, 30, 9);
            foreach (var x in new[] { 6f, 12f, 18f, 24f })
                g.FillEllipse(light, x, 20, 3, 2.4f);
        }
        return Icon.FromHandle(bmp.GetHicon());
    }

    private async void OnFolderDropped(string folder)
    {
        _chat?.Close();

        var vm = new ChatViewModel(folder, new OllamaPlanner(_ollamaOptions));
        vm.MoodChanged += OnMoodChanged;

        var chat = new ChatWindow(vm);
        _chat = chat;
        chat.Closed += (_, _) =>
        {
            if (_chat != chat) return;   // an older chat finishing its beam-up after a new drop
            _chat = null;
            if (_sprite is not null)
            {
                _sprite.WanderPaused = false;
                _sprite.SetMood(SpriteState.Idle);
            }
        };

        if (_sprite is null)
        {
            chat.Show();
            return;
        }
        _sprite.WanderPaused = true;
        await ChatBeam.OpenAsync(_sprite, chat);   // the chat drops down out of the UFO's beam
    }

    private void OnMoodChanged(SpriteState state)
    {
        if (_sprite is null) return;
        _moodResetTimer?.Stop();
        _sprite.SetMood(state);

        // Happy/Sad are transient; Thinking persists until the next mood.
        if (state is SpriteState.Happy or SpriteState.Sad)
        {
            _moodResetTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
            _moodResetTimer.Tick += (_, _) =>
            {
                _moodResetTimer?.Stop();
                _sprite?.SetMood(SpriteState.Idle);
            };
            _moodResetTimer.Start();
        }
    }

    internal const int HistoryMenuSize = 10;

    internal static void RebuildHistoryMenu(MenuItem history, Func<string, Task> undo)
    {
        history.Items.Clear();
        foreach (var item in HistoryItems(CleanupHistory.List(), undo, "No cleanups yet"))
            history.Items.Add(item);
    }

    /// <summary>
    /// Menu items for past cleanups, newest first: each undoes its cleanup when clicked, or is greyed out with the
    /// reason it can't be undone. Shared by the tray's Recent cleanups menu and the chat's history button.
    /// </summary>
    internal static List<MenuItem> HistoryItems(IReadOnlyList<CleanupRecord> records, Func<string, Task> undo, string emptyText)
    {
        var items = new List<MenuItem>();
        if (records.Count == 0)
        {
            items.Add(new MenuItem { Header = emptyText, IsEnabled = false });
            return items;
        }
        foreach (var r in records.Take(HistoryMenuSize))
        {
            var item = new MenuItem
            {
                Header = r.Status switch
                {
                    CleanupStatus.Undone => r.Label + "  (undone)",
                    CleanupStatus.PartlyUndone => r.Label + "  (partly undone — retry)",
                    CleanupStatus.Blocked => r.Label + "  (undo the newer one first)",
                    CleanupStatus.FolderGone => r.Label + "  (folder no longer exists)",
                    _ => r.Label,
                },
                IsEnabled = r.CanUndo,
            };
            if (r.Status == CleanupStatus.Blocked && r.BlockedBy is { } newer)
            {
                item.ToolTip = $"A newer cleanup ({newer.StartedUtc.ToLocalTime():MMM d, HH:mm}) changed the same folder. Undo that one first.";
                ToolTipService.SetShowOnDisabled(item, true);
            }
            var sessionId = r.Log.SessionId;
            item.Click += async (_, _) => await undo(sessionId);
            items.Add(item);
        }
        if (records.Count > HistoryMenuSize)
            items.Add(new MenuItem { Header = $"…and {records.Count - HistoryMenuSize} older", IsEnabled = false });
        return items;
    }

    private Task UndoLastCleanupAsync() => UndoCleanupAsync(sessionId: null);

    /// <summary>Undo a cleanup: the newest one when <paramref name="sessionId"/> is null.</summary>
    private async Task UndoCleanupAsync(string? sessionId)
    {
        // A cleanup (or undo) still running would be replayed half-written.
        if (OperationGate.IsBusy)
        {
            MessageBox.Show("I'm busy tidying right now — try again when I'm done!", "Tidy");
            return;
        }

        // Re-check at click time: the menu may be stale.
        var records = CleanupHistory.List();
        var record = sessionId is null
            ? records.FirstOrDefault(r => r.CanUndo)
            : records.FirstOrDefault(r => r.Log.SessionId == sessionId);
        if (record is null)
        {
            MessageBox.Show("Nothing to undo — no cleanup has been done yet!", "Tidy");
            return;
        }
        if (!record.CanUndo)
        {
            MessageBox.Show(record.Status == CleanupStatus.Undone
                ? "That cleanup was already undone."
                : record.Status == CleanupStatus.FolderGone
                ? "The folder that cleanup tidied doesn't exist any more, so there's nowhere to put things back."
                : "A newer cleanup changed the same folder — undo that one first.", "Tidy");
            return;
        }
        var log = record.Log;

        var confirm = MessageBox.Show(
            $"Undo this cleanup?\n\n{record.Label}\n{log.RootPath}",
            "Tidy — Undo cleanup", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;

        try
        {
            OnMoodChanged(SpriteState.Working);
            var result = await new UndoService().UndoAsync(log);
            OnMoodChanged(result.Failures.Count > 0 ? SpriteState.Sad : SpriteState.Happy);
            var msg = $"Restored {Words.Count(result.RestoredCount, "file")}.";
            if (result.FoldersRemoved > 0) msg += $" Removed {Words.Count(result.FoldersRemoved, "created folder")}.";
            if (result.FoldersRecreated > 0) msg += $" Brought back {Words.Count(result.FoldersRecreated, "empty folder")}.";
            if (result.RecycleBinNote is { } note) msg += "\n" + note;
            if (result.Failures.Count > 0)
                msg += $"\n{Words.Count(result.Failures.Count, "item")} couldn't be restored yet:\n" + string.Join("\n", result.Failures.Take(5)) +
                    "\n\nClose whatever is using them and undo it again from \"Recent cleanups\".";
            MessageBox.Show(msg, "Tidy — Undo");
        }
        catch (Exception ex)
        {
            OnMoodChanged(SpriteState.Sad);
            MessageBox.Show($"Undo failed: {ex.Message}", "Tidy — Undo");
        }
    }

    private const int OldQuarantineDays = 30;
    private const int UndoneLogDays = 90;

    private async Task ReleaseQuarantineAsync(bool onlyOld)
    {
        if (OperationGate.IsBusy)
        {
            MessageBox.Show("I'm busy tidying right now — try again when I'm done!", "Tidy");
            return;
        }
        var all = QuarantineKeeper.List();
        var chosen = onlyOld ? QuarantineKeeper.OlderThan(all, TimeSpan.FromDays(OldQuarantineDays)) : all;
        if (chosen.Count == 0)
        {
            MessageBox.Show(onlyOld ? $"Nothing in quarantine is older than {OldQuarantineDays} days." : "Quarantine is already empty.", "Tidy");
            return;
        }

        var files = chosen.Sum(s => s.FileCount);
        var size = OllamaPlanner.FormatSize(chosen.Sum(s => s.Bytes));
        var confirm = MessageBox.Show(
            $"Send {Words.Count(files, "file")} ({size}) from {Words.Count(chosen.Count, "cleanup")} to the Recycle Bin?\n\n" +
            "Undo won't be able to put these files back any more, but you can still restore them " +
            "from the Recycle Bin until you empty it. Files that were only moved are not affected.",
            "Tidy — Quarantine", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        if (confirm != MessageBoxResult.Yes) return;

        try
        {
            OnMoodChanged(SpriteState.Working);
            var result = await QuarantineKeeper.ReleaseAsync(chosen, new RecycleBin());
            OnMoodChanged(result.Failures.Count > 0 ? SpriteState.Sad : SpriteState.Happy);
            var msg = $"Sent {Words.Count(result.FilesReleased, "file")} ({OllamaPlanner.FormatSize(result.BytesReleased)}) to the Recycle Bin.";
            if (result.Failures.Count > 0)
                msg += $"\n{Words.Count(result.Failures.Count, "cleanup")} {Words.WasWere(result.Failures.Count)} left in quarantine:\n" + string.Join("\n", result.Failures.Take(5));
            MessageBox.Show(msg, "Tidy — Quarantine");
        }
        catch (Exception ex)
        {
            OnMoodChanged(SpriteState.Sad);
            MessageBox.Show($"Couldn't clear quarantine: {ex.Message}", "Tidy — Quarantine");
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _trayIcon?.Dispose();
        base.OnExit(e);
    }
}
