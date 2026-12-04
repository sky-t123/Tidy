using System.Windows;
using System.Windows.Threading;

namespace Tidy.App.Beam;

/// <summary>
/// Opens the chat under the UFO "UFO-beam style": the saucer glides to where the chat fits below it, a beam shines
/// down, the chat materialises in it, and a faint beam stays connecting the two, and they move together when either is dragged.
/// Closing reverses it: the chat is pulled up into the beam and the beam retracts.
/// </summary>
internal sealed class ChatBeam
{
    /// <summary>Space between the emitter and the chat window's top edge (the window has a 10px shadow margin).</summary>
    private const double Gap = 62;
    private const double RestingStrength = 0.45;

    private readonly SpriteWindow _sprite;
    private readonly ChatWindow _chat;
    private readonly BeamWindow _beam = new();
    private bool _open;

    private ChatBeam(SpriteWindow sprite, ChatWindow chat)
    {
        _sprite = sprite;
        _chat = chat;
    }

    public static Task OpenAsync(SpriteWindow sprite, ChatWindow chat) => new ChatBeam(sprite, chat).RunOpenAsync();

    private async Task RunOpenAsync()
    {
        var layout = ChatBeamLayout.Compute(SystemParameters.WorkArea,
            new Rect(_sprite.Left, _sprite.Top, _sprite.ActualWidth, _sprite.ActualHeight),
            _sprite.EmitterOffset, new Size(_chat.Width, _chat.Height), _chat.MinHeight, Gap);
        _chat.Left = layout.Chat.Left;
        _chat.Top = layout.Chat.Top;
        _chat.Height = layout.Chat.Height;
        _chat.Closed += (_, _) => _beam.Close();

        // Build the chat now, invisible, while the UFO is still: creating and laying out a window is the one
        // expensive step, and doing it mid-animation is what made the opening stutter.
        _chat.DeferStart = true;
        _chat.PrepareBeamIn();
        _chat.Show();
        await _chat.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);

        await _sprite.FlyToAsync(layout.SpriteTopLeft);

        // Beam on, reaching down to where the chat will be.
        Reposition();
        _beam.Show();
        BringToFront(_chat);
        BringToFront(_sprite);
        var v = _beam.Visual;
        await Tween.RunAsync(240, p => { v.Strength = p; v.Reach = p; });

        // The chat materialises in the beam, a scan line passing down it.
        await Task.WhenAll(
            _chat.BeamInAsync(),
            Tween.RunAsync(420, p => _chat.SetWash(1, p), Tween.EaseInOut));
        _chat.SetWash(1, 0);

        // Now it's solid: start scanning the folder, and settle into a faint beam that stays while the chat is open.
        _ = _chat.StartChatAsync();
        await Tween.RunAsync(450, p => { _chat.SetWash(1 - p, 0); v.Strength = Tween.Lerp(1, RestingStrength, p); });

        _open = true;
        _sprite.LocationChanged += OnSpriteMoved;
        _chat.LocationChanged += OnChatMoved;
        _chat.SizeChanged += OnChatMoved;
        _chat.Closed += (_, _) =>
        {
            _sprite.LocationChanged -= OnSpriteMoved;
            _chat.LocationChanged -= OnChatMoved;
            _chat.SizeChanged -= OnChatMoved;
        };
        _chat.BeamOut = BeamOutAsync;
    }

    private async Task BeamOutAsync()
    {
        if (!_open) return;
        _open = false;
        var v = _beam.Visual;
        Reposition();
        double from = v.Strength;
        await Tween.RunAsync(160, p => { v.Strength = Tween.Lerp(from, 1, p); _chat.SetWash(p * 0.6, 0); });
        await Task.WhenAll(
            _chat.BeamOutAsync(),
            Tween.RunAsync(340, p => _chat.SetWash(0.6 * (1 - p), 0)));
        await Tween.RunAsync(220, p => { v.Reach = 1 - p; v.Strength = 1 - p; }, Tween.EaseInCubic);
    }

    // The UFO and the chat move as one: drag either and the other follows, keeping the chat hanging
    // centred under the emitter at the same distance. (Resizing the chat keeps the UFO over its centre.)
    private bool _syncing;

    private void OnSpriteMoved(object? sender, EventArgs e)
    {
        if (!_open || _syncing) return;
        _syncing = true;
        try
        {
            var p = ChatBeamLayout.ChatTopLeftFor(Emitter(), ChatWidth(), Gap);
            _chat.Left = p.X;
            _chat.Top = p.Y;
        }
        finally { _syncing = false; }
        Reposition();
    }

    private void OnChatMoved(object? sender, EventArgs e)
    {
        if (!_open || _syncing) return;
        _syncing = true;
        try
        {
            var p = ChatBeamLayout.SpriteTopLeftFor(new Rect(_chat.Left, _chat.Top, ChatWidth(), 0), _sprite.EmitterOffset, Gap);
            _sprite.Left = p.X;
            _sprite.Top = p.Y;
        }
        finally { _syncing = false; }
        Reposition();
    }

    private double ChatWidth() => _chat.ActualWidth > 0 ? _chat.ActualWidth : _chat.Width;

    private void Reposition() => _beam.Place(Emitter(), Card());

    private Point Emitter() => new Point(_sprite.Left, _sprite.Top) + _sprite.EmitterOffset;

    /// <summary>The visible chat card: the chat window minus its 10px shadow margin.</summary>
    private Rect Card()
    {
        double w = double.IsNaN(_chat.Width) ? _chat.ActualWidth : _chat.Width;
        double h = double.IsNaN(_chat.Height) ? _chat.ActualHeight : _chat.Height;
        if (_chat.ActualWidth > 0) { w = _chat.ActualWidth; h = _chat.ActualHeight; }
        return new Rect(_chat.Left + 10, _chat.Top + 10, Math.Max(0, w - 20), Math.Max(0, h - 20));
    }

    /// <summary>Topmost windows stack in show order; re-assert one to put it above the beam.</summary>
    private static void BringToFront(Window w)
    {
        w.Topmost = false;
        w.Topmost = true;
    }
}
