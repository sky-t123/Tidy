using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using Tidy.App.Beam;
using Tidy.App.Views;
using Tidy.Core;

namespace Tidy.App;

public partial class SpriteWindow : Window
{
    private enum WanderPhase { Idling, Walking }

    private readonly DispatcherTimer _wanderTimer;
    private readonly Random _random = new();
    private WanderPhase _phase = WanderPhase.Idling;
    private double _idleRemaining = 2;
    private Point _target;
    private const double Speed = 70; // px per second
    private const double TickSeconds = 0.03;
    private bool _dragging;
    private bool _flying;
    private bool _dragHover; // something is being dragged over the pet: stand still so it can be dropped
    private SpriteState _stickyState = SpriteState.Idle;
    private Popup? _bubble;

    /// <summary>Raised when the user drops a valid, non-blocked folder on the sprite.</summary>
    public event Action<string>? FolderDropped;

    public SpriteWindow()
    {
        InitializeComponent();
        _wanderTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(TickSeconds) };
        _wanderTimer.Tick += OnWanderTick;
        Loaded += OnLoaded;
    }

    /// <summary>While true, the pet stands still (chat open, busy, etc.).</summary>
    public bool WanderPaused { get; set; }

    /// <summary>Set a state that overrides wander animation (Thinking, Happy, Sad...). Idle resumes normal behavior.</summary>
    public void SetMood(SpriteState state)
    {
        _stickyState = state;
        if (state != SpriteState.Idle)
            Sprite.State = state;
    }

    /// <summary>The UFO's beam emitter, relative to this window's top-left corner.</summary>
    public Vector EmitterOffset =>
        new(ActualWidth / 2, (ActualHeight - Sprite.Height) / 2 + PetCanvas.Headroom + PetCanvas.EmitterY);

    /// <summary>Glide to a new top-left position, leaning into the flight, then hover.</summary>
    public async Task FlyToAsync(Point topLeft)
    {
        double x0 = Left, y0 = Top;
        double distance = (topLeft - new Point(x0, y0)).Length;
        if (distance < 2) return;
        var previous = Sprite.State;
        _flying = true;
        if (Math.Abs(topLeft.X - x0) > 1) Sprite.FacingRight = topLeft.X > x0;
        Sprite.State = SpriteState.Walk;
        await Tween.RunAsync(Math.Clamp(distance * 1.2, 250, 700), p =>
        {
            Left = Tween.Lerp(x0, topLeft.X, p);
            Top = Tween.Lerp(y0, topLeft.Y, p);
        }, Tween.EaseInOut);
        Sprite.State = previous;
        _flying = false;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        var area = SystemParameters.WorkArea;
        Left = area.Left + _random.NextDouble() * Math.Max(0, area.Width - Width);
        Top = area.Top + _random.NextDouble() * Math.Max(0, area.Height - Height);
        _idleRemaining = RandomIdleSeconds();
        _wanderTimer.Start();
    }

    private double RandomIdleSeconds() => 2 + _random.NextDouble() * 4;

    private void PickNewTarget()
    {
        var area = SystemParameters.WorkArea;
        _target = new Point(
            area.Left + _random.NextDouble() * Math.Max(0, area.Width - Width),
            area.Top + _random.NextDouble() * Math.Max(0, area.Height - Height));
    }

    private void OnWanderTick(object? sender, EventArgs e)
    {
        if (_flying) return;    // FlyToAsync is driving position and look
        if (_dragHover) return; // hold still (and keep the Excited look) under a pending drop

        if (_dragging || WanderPaused || _stickyState != SpriteState.Idle)
        {
            if (_stickyState == SpriteState.Idle)
                Sprite.State = SpriteState.Idle;
            return;
        }

        switch (_phase)
        {
            case WanderPhase.Idling:
                Sprite.State = SpriteState.Idle;
                _idleRemaining -= TickSeconds;
                if (_idleRemaining <= 0)
                {
                    PickNewTarget();
                    _phase = WanderPhase.Walking;
                }
                break;

            case WanderPhase.Walking:
                Sprite.State = SpriteState.Walk;
                var pos = new Point(Left, Top);
                var delta = _target - pos;
                double step = Speed * TickSeconds;
                if (delta.Length <= step)
                {
                    Left = _target.X;
                    Top = _target.Y;
                    _phase = WanderPhase.Idling;
                    _idleRemaining = RandomIdleSeconds();
                }
                else
                {
                    delta.Normalize();
                    Left += delta.X * step;
                    Top += delta.Y * step;
                    if (Math.Abs(delta.X) > 0.1)
                        Sprite.FacingRight = delta.X > 0;
                }
                break;
        }
    }

    private void OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragging = true;
        Sprite.State = _stickyState == SpriteState.Idle ? SpriteState.Excited : Sprite.State;
        try { DragMove(); }
        catch (InvalidOperationException) { /* button released before DragMove */ }
        finally
        {
            _dragging = false;
            _phase = WanderPhase.Idling;
            _idleRemaining = RandomIdleSeconds();
        }
    }

    // ---- Folder drag & drop ----

    private static string? GetSingleDroppedFolder(IDataObject data, out string? refusal)
    {
        refusal = null;
        if (data.GetData(DataFormats.FileDrop) is not string[] paths || paths.Length == 0)
        {
            refusal = "I only understand folders, sorry!";
            return null;
        }
        if (paths.Length > 1)
        {
            refusal = "One folder at a time, please!";
            return null;
        }
        if (!Directory.Exists(paths[0]))
        {
            refusal = "That's a file — drop a folder on me instead!";
            return null;
        }
        return paths[0];
    }

    private void OnDragEnter(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            _dragHover = true;
            Sprite.State = SpriteState.Excited;
        }
        e.Handled = true;
    }

    private void OnDragLeave(object sender, DragEventArgs e)
    {
        _dragHover = false;
        if (_stickyState == SpriteState.Idle)
            Sprite.State = SpriteState.Idle;
        e.Handled = true;
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Link : DragDropEffects.None;
        e.Handled = true;
    }

    private bool _checkingDrop;

    private async void OnDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        _dragHover = false;
        var folder = GetSingleDroppedFolder(e.Data, out var refusal);
        if (folder is null)
        {
            Refuse(refusal!);
            return;
        }
        if (_checkingDrop) return; // still checking the previous drop
        _checkingDrop = true;
        SetMood(SpriteState.Thinking);
        try
        {
            // The check walks the whole tree looking for git repos: never on the UI thread.
            var (blocked, reason) = await Task.Run(() => (BlockedPaths.IsBlocked(folder, out var r), r));
            if (blocked)
            {
                Refuse(reason);
                return;
            }
            SetMood(SpriteState.Idle);
            Sprite.State = SpriteState.Happy;
            FolderDropped?.Invoke(folder);
        }
        finally
        {
            _checkingDrop = false;
        }
    }

    private void Refuse(string message)
    {
        SetMood(SpriteState.Sad);
        ShowBubble(message);
        var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        t.Tick += (_, _) =>
        {
            t.Stop();
            SetMood(SpriteState.Idle);
            HideBubble();
        };
        t.Start();
    }

    public void ShowBubble(string message)
    {
        HideBubble();
        _bubble = new Popup
        {
            Placement = PlacementMode.Top,
            PlacementTarget = this.Sprite,
            AllowsTransparency = true,
            Child = new Border
            {
                Background = System.Windows.Media.Brushes.White,
                BorderBrush = System.Windows.Media.Brushes.Gray,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10, 6, 10, 6),
                MaxWidth = 220,
                Child = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
            },
            IsOpen = true,
        };
    }

    public void HideBubble()
    {
        if (_bubble is not null)
        {
            _bubble.IsOpen = false;
            _bubble = null;
        }
    }
}
