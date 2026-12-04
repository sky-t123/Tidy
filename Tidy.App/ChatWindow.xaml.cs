using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Tidy.App.Beam;
using Tidy.App.ViewModels;
using Tidy.App.Views;

namespace Tidy.App;

public partial class ChatWindow : Window
{
    private readonly ChatViewModel _vm;
    private readonly DispatcherTimer _settle = new() { Interval = TimeSpan.FromSeconds(3) };
    private readonly ScaleTransform _scale = new(1, 1);
    private bool _beamedOut, _closed;

    public ChatWindow(ChatViewModel vm)
    {
        InitializeComponent();
        _vm = vm;
        DataContext = vm;
        Frame.RenderTransform = _scale;
        Closing += OnClosing;
        vm.Messages.CollectionChanged += OnMessagesChanged;
        vm.MoodChanged += OnMoodChanged;
        _settle.Tick += (_, _) => { _settle.Stop(); HeaderPet.State = SpriteState.Idle; };
        Loaded += async (_, _) =>
        {
            if (!DeferStart) await StartChatAsync();
        };
        Closed += (_, _) =>
        {
            _closed = true;
            _settle.Stop();
            vm.MoodChanged -= OnMoodChanged;
            vm.Shutdown();
        };
    }

    /// <summary>The pet in the title bar mirrors the big one; happy/sad faces settle back to idle after a moment.</summary>
    private void OnMoodChanged(SpriteState state)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => OnMoodChanged(state));
            return;
        }
        _settle.Stop();
        HeaderPet.State = state;
        if (state is SpriteState.Happy or SpriteState.Sad)
            _settle.Start();
    }

    private void OnMessagesChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        Dispatcher.BeginInvoke(MessageScroll.ScrollToEnd);

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    /// <summary>Lists this folder's past cleanups; picking one undoes it (through the chat, so it reports back here).</summary>
    private void OnHistoryClick(object sender, RoutedEventArgs e)
    {
        var button = (FrameworkElement)sender;
        var menu = new ContextMenu
        {
            PlacementTarget = button,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
        };
        foreach (var item in App.HistoryItems(_vm.FolderHistory(), id => _vm.UndoCleanupAsync(id), "No cleanups of this folder yet"))
            menu.Items.Add(item);
        button.ContextMenu = menu;   // as the button's own menu it picks up this window's dark styles
        menu.IsOpen = true;
    }

    private void OnInputKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && _vm.SendCommand.CanExecute(null))
        {
            _vm.SendCommand.Execute(null);
            e.Handled = true;
        }
    }

    // ---- Beaming in and out of the UFO (driven by Beam/ChatBeam) ----

    /// <summary>Set by <see cref="ChatBeam"/> once the chat is open: plays the beam-up when the window closes.</summary>
    internal Func<Task>? BeamOut { get; set; }

    /// <summary>
    /// Set by <see cref="ChatBeam"/>: don't scan the folder as soon as the window loads, wait for
    /// <see cref="StartChatAsync"/> (so scan progress doesn't redraw the chat mid-animation).
    /// </summary>
    internal bool DeferStart { get; set; }

    private bool _started;

    internal Task StartChatAsync()
    {
        if (_started) return Task.CompletedTask;
        _started = true;
        return _vm.StartAsync();
    }

    /// <summary>
    /// Start squashed to a sliver at the top, invisible, ready to drop down out of the beam. Call before Show so
    /// building and laying out the window happens now, not on the first frames of the animation.
    /// </summary>
    internal void PrepareBeamIn()
    {
        _scale.ScaleX = 0.55;
        _scale.ScaleY = 0.02;
        Frame.Opacity = 0;
        Frame.IsHitTestVisible = false;
        UseSnapshot(true);
    }

    internal async Task BeamInAsync()
    {
        await Tween.RunAsync(420, p =>
        {
            _scale.ScaleX = Tween.Lerp(0.55, 1, p);
            _scale.ScaleY = Tween.Lerp(0.02, 1, p);
            Frame.Opacity = Math.Min(1, p * 1.6);
        });
        UseSnapshot(false);
        Frame.IsHitTestVisible = true;
    }

    internal Task BeamOutAsync()
    {
        UseSnapshot(true);
        Frame.IsHitTestVisible = false;
        return Tween.RunAsync(340, p =>
        {
            _scale.ScaleX = Tween.Lerp(1, 0.55, p);
            _scale.ScaleY = Tween.Lerp(1, 0.02, p);
            Frame.Opacity = 1 - p;
        }, Tween.EaseInCubic);
    }

    /// <summary>
    /// While the window grows or shrinks, draw a cached picture of the chat instead of re-laying-out text, shadow and
    /// all every frame; the title-bar pet holds still so the picture stays valid. Off again once it's settled (crisp text).
    /// </summary>
    private void UseSnapshot(bool on)
    {
        Card.CacheMode = on ? new BitmapCache { SnapsToDevicePixels = true } : null;
        CardShadow.CacheMode = on ? new BitmapCache() : null;
        HeaderPet.IsFrozen = on;
    }

    /// <summary>The beam's green wash over the chat (0–1) and a bright scan line passing down it (0–1; 0 or 1 hides it).</summary>
    internal void SetWash(double glow, double sweep)
    {
        WashFill.Opacity = glow;
        bool scanning = sweep > 0 && sweep < 1;
        ScanLine.Visibility = scanning ? Visibility.Visible : Visibility.Collapsed;
        if (scanning) ScanY.Y = BeamWash.ActualHeight * sweep - ScanLine.Height / 2;
    }

    private async void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_beamedOut || BeamOut is null) return;
        e.Cancel = true;              // close for real once the beam-up has played
        _beamedOut = true;
        try { await BeamOut(); }
        finally
        {
            if (!_closed) Close();
        }
    }
}
