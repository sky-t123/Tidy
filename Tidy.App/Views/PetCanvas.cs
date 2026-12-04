using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace Tidy.App.Views;

/// <summary>
/// Draws the pet in code: a little green cat-alien (pointed ears tipped with glowing orbs, gold slit eyes,
/// whiskers, a striped tail) under a glass dome, riding a silver saucer whose rim lights
/// chase in a colour per mood. Drawn in an 80×80 design box, shifted down by <see cref="Headroom"/> so bounces
/// and thought bubbles never leave the control (it is 80 wide × 80+Headroom tall). All motion is computed per
/// frame from time, so changing state never snaps: light colour, facing and tilt ease toward their targets.
/// </summary>
public sealed class PetCanvas : FrameworkElement
{
    private const double Cx = 40;        // centre line of the saucer
    private const double RimY = 53;      // centre of the saucer's rim disc
    private const double DomeBase = 48;  // where the glass dome sits on the hull
    /// <summary>Design-box y of the beam emitter under the hull (add <see cref="Headroom"/> for control coordinates).</summary>
    public const double EmitterY = 63;
    public const double Headroom = 14;   // extra space above the design box for bounces and thought dots

    private readonly DispatcherTimer _timer;
    private readonly Random _random = new();
    private DateTime _last = DateTime.UtcNow;
    private double _t;                   // seconds since start
    private double _stateTime;           // seconds in the current state

    private SpriteState _state = SpriteState.Idle;
    private bool _facingRight = true;
    private double _face = 1;            // eases between -1 (left) and +1 (right)
    private Color _color = IdleColor;    // the rim lights / emitter / antenna tips

    private double _nextBlink = 2;       // seconds until the next blink
    private double _blinkT = -1;         // >= 0 while a blink is running

    private static readonly Color IdleColor = Color.FromRgb(0x5F, 0xD3, 0xE8);
    private static readonly Color ExcitedColor = Color.FromRgb(0xF5, 0xB0, 0x41);
    private static readonly Color ThinkingColor = Color.FromRgb(0xB1, 0x8C, 0xF0);
    private static readonly Color HappyColor = Color.FromRgb(0x8B, 0xE0, 0x6A);
    private static readonly Color SadColor = Color.FromRgb(0x7E, 0x8E, 0xA0);
    private static readonly Color WorkingColor = Color.FromRgb(0x4F, 0xE0, 0xB0);

    private static readonly Brush Ink = Frozen(new SolidColorBrush(Color.FromRgb(0x14, 0x16, 0x1B)));
    private static readonly Brush White = Brushes.White;
    private static readonly Brush Skin = Frozen(new SolidColorBrush(Color.FromRgb(0x93, 0xD6, 0x5E)));
    private static readonly Brush SkinShade = Frozen(new SolidColorBrush(Color.FromRgb(0x6A, 0xAE, 0x40)));
    private static readonly Brush SkinLineBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x3B, 0x6B, 0x24)));
    private static readonly Brush Blush = Frozen(new SolidColorBrush(Color.FromArgb(0x60, 0xFF, 0x7A, 0x90)));
    private static readonly Brush Tongue = Frozen(new SolidColorBrush(Color.FromRgb(0xF0, 0x6E, 0x80)));
    private static readonly Brush EarPink = Frozen(new SolidColorBrush(Color.FromRgb(0xF2, 0x9A, 0xAE)));
    private static readonly Brush Iris = MakeIris();
    private static readonly Pen Stripe = FrozenPen(Frozen(new SolidColorBrush(Color.FromRgb(0x6A, 0xAE, 0x40))), 1.1);
    private static readonly Pen Whisker = FrozenPen(Frozen(new SolidColorBrush(Color.FromArgb(0xC8, 0xF4, 0xF1, 0xE6))), 0.55);
    private static readonly Pen TailOutline = FrozenPen(Frozen(new SolidColorBrush(Color.FromRgb(0x3B, 0x6B, 0x24))), 4.2);
    private static readonly Pen TailFill = FrozenPen(Frozen(new SolidColorBrush(Color.FromRgb(0x93, 0xD6, 0x5E))), 2.4);
    private static readonly Brush Shadow = Frozen(new SolidColorBrush(Color.FromArgb(0x30, 0, 0, 0)));
    private static readonly Brush Spark = Frozen(new SolidColorBrush(Color.FromRgb(0xFF, 0xD5, 0x4A)));
    private static readonly Brush Folder = Frozen(new SolidColorBrush(Color.FromRgb(0xF2, 0xC2, 0x4E)));
    private static readonly Brush FolderBack = Frozen(new SolidColorBrush(Color.FromRgb(0xD9, 0x9E, 0x2B)));
    private static readonly Pen InkPen = FrozenPen(Ink, 1.6);
    private static readonly Pen InkThin = FrozenPen(Ink, 1.1);
    private static readonly Pen SkinLine = FrozenPen(SkinLineBrush, 1.1);
    private static readonly Pen HullLine = FrozenPen(Frozen(new SolidColorBrush(Color.FromRgb(0x3A, 0x42, 0x50))), 1.1);
    private static readonly Pen GlassLine = FrozenPen(Frozen(new SolidColorBrush(Color.FromArgb(0x90, 0xDD, 0xF4, 0xFF))), 1);
    private static readonly Pen Glint = FrozenPen(Frozen(new SolidColorBrush(Color.FromArgb(0xC0, 0xFF, 0xFF, 0xFF))), 2.2);

    private static readonly Brush RimFill = Vertical(Color.FromRgb(0xEC, 0xF0, 0xF6), Color.FromRgb(0xB4, 0xBF, 0xCC), Color.FromRgb(0x6A, 0x76, 0x86));
    private static readonly Brush UpperFill = Vertical(Color.FromRgb(0xFA, 0xFC, 0xFF), Color.FromRgb(0xD6, 0xDD, 0xE6), Color.FromRgb(0xA9, 0xB4, 0xC2));
    private static readonly Brush LowerFill = Vertical(Color.FromRgb(0x95, 0xA0, 0xAF), Color.FromRgb(0x69, 0x74, 0x84), Color.FromRgb(0x46, 0x4F, 0x5C));
    private static readonly Brush CollarFill = Vertical(Color.FromRgb(0xE4, 0xE9, 0xEF), Color.FromRgb(0xB9, 0xC2, 0xCD), Color.FromRgb(0x8A, 0x95, 0xA3));
    private static readonly Brush GlassFill = VerticalArgb(Color.FromArgb(0x48, 0xD6, 0xF0, 0xFF), Color.FromArgb(0x1C, 0xB8, 0xE4, 0xFF));

    public PetCanvas()
    {
        Width = 80;
        Height = 80 + Headroom;
        _timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
        _timer.Tick += (_, _) => Step();
        Loaded += (_, _) => { _last = DateTime.UtcNow; _timer.Start(); };
        Unloaded += (_, _) => _timer.Stop();
    }

    public SpriteState State
    {
        get => _state;
        set
        {
            if (_state == value) return;
            _state = value;
            _stateTime = 0;
        }
    }

    public bool FacingRight
    {
        get => _facingRight;
        set => _facingRight = value;
    }

    /// <summary>Hold the current frame (e.g. while the chat window is animated from a cached picture of itself).</summary>
    public bool IsFrozen { get; set; }

    private void Step()
    {
        var now = DateTime.UtcNow;
        if (IsFrozen)
        {
            _last = now;
            return;
        }
        double dt = Math.Clamp((now - _last).TotalSeconds, 0, 0.1);
        _last = now;
        _t += dt;
        _stateTime += dt;

        double k = 1 - Math.Exp(-dt * 8);
        _color = Lerp(_color, ColorFor(_state), k);
        _face += ((_facingRight ? 1 : -1) - _face) * (1 - Math.Exp(-dt * 10));

        if (_blinkT >= 0)
        {
            _blinkT += dt;
            if (_blinkT > 0.14) { _blinkT = -1; _nextBlink = 2 + _random.NextDouble() * 3.5; }
        }
        else if ((_nextBlink -= dt) <= 0)
            _blinkT = 0;

        InvalidateVisual();
    }

    private static Color ColorFor(SpriteState s) => s switch
    {
        SpriteState.Excited => ExcitedColor,
        SpriteState.Thinking => ThinkingColor,
        SpriteState.Happy => HappyColor,
        SpriteState.Sad => SadColor,
        SpriteState.Working => WorkingColor,
        _ => IdleColor,
    };

    protected override void OnRender(DrawingContext dc)
    {
        // ---- Motion for this frame: the saucer hovers, tilts and bounces; the alien rides along ----
        double bob = 0, lift = 0, tilt = 0, shake = 0, alienHop = 0;
        double lightSpeed = 4, lightLevel = 1;
        switch (_state)
        {
            case SpriteState.Idle:
                bob = Math.Sin(_t * 2) * 1.8;
                tilt = Math.Sin(_t * 1.3) * 2.5;
                break;
            case SpriteState.Walk:                              // flying: lean into the direction of travel
                bob = Math.Sin(_t * 4) * 1.2;
                tilt = _face * 9 + Math.Sin(_t * 6);
                lightSpeed = 10;
                break;
            case SpriteState.Excited:
                lift = Math.Abs(Math.Sin(_t * 9)) * 5;
                shake = Math.Sin(_t * 31) * 1.2;
                tilt = Math.Sin(_t * 9) * 5;
                alienHop = Math.Abs(Math.Sin(_t * 12)) * 1.6;
                lightSpeed = 16;
                break;
            case SpriteState.Thinking:
                bob = Math.Sin(_t * 1.6) * 1.5;
                tilt = Math.Sin(_t * 1.1) * 4;
                lightSpeed = 2.5;
                break;
            case SpriteState.Happy:
                lift = Math.Abs(Math.Sin(_t * 6)) * 7;
                tilt = Math.Sin(_t * 6) * 8;
                alienHop = Math.Abs(Math.Sin(_t * 12)) * 1.4;
                lightSpeed = 14;
                break;
            case SpriteState.Sad:                               // sinks low, lists to one side, lights fade
                bob = 4 + Math.Sin(_t * 1.1) * 0.8;
                tilt = 7;
                lightSpeed = 1;
                lightLevel = 0.3;
                break;
            case SpriteState.Working:
                bob = Math.Sin(_t * 3);
                tilt = Math.Sin(_t * 2) * 1.5;
                lightSpeed = 8;
                break;
        }
        // A little jolt upward when a state starts.
        if (_stateTime < 0.25)
            bob -= Math.Sin(_stateTime / 0.25 * Math.PI) * 3;

        dc.PushTransform(new TranslateTransform(0, Headroom));

        // ---- Shadow on the "ground" far below, smaller the higher the saucer is ----
        double height = lift - bob;
        double sh = Math.Clamp(1 - height / 30, 0.5, 1.2);
        dc.DrawEllipse(Shadow, null, new Point(Cx, 78), 20 * sh, 2.6 * sh);

        dc.PushTransform(new TranslateTransform(shake, bob - lift));
        if (_state == SpriteState.Working) DrawTractorBeam(dc);

        dc.PushTransform(new RotateTransform(tilt, Cx, RimY));
        DrawHull(dc);
        DrawLights(dc, lightSpeed, lightLevel);
        DrawAlien(dc, -alienHop);
        DrawDome(dc);
        dc.Pop(); // tilt
        dc.Pop(); // bob

        if (_state == SpriteState.Thinking) DrawThoughtDots(dc);
        if (_state == SpriteState.Happy) DrawSparkles(dc);

        dc.Pop(); // headroom
    }

    // ---- The ship ----

    private void DrawHull(DrawingContext dc)
    {
        // Underside with the glowing beam emitter.
        dc.DrawEllipse(LowerFill, HullLine, new Point(Cx, 58), 19, 6);
        var glow = new RadialGradientBrush(Color.FromArgb(0xB0, _color.R, _color.G, _color.B), Color.FromArgb(0, _color.R, _color.G, _color.B));
        dc.DrawEllipse(glow, null, new Point(Cx, EmitterY), 11, 4.5);
        dc.DrawEllipse(new SolidColorBrush(Lighten(_color, 0.45)), null, new Point(Cx, EmitterY - 0.6), 5.5, 1.7);

        // Wide rim disc, then the raised upper hull.
        dc.DrawEllipse(RimFill, HullLine, new Point(Cx, RimY), 36, 6);
        dc.DrawEllipse(UpperFill, HullLine, new Point(Cx, 49), 26, 6);
        // A hairline seam where the hull meets the rim.
        dc.DrawLine(FrozenPen(Frozen(new SolidColorBrush(Color.FromArgb(0x50, 0xFF, 0xFF, 0xFF))), 0.8),
            new Point(Cx - 33, RimY - 1.2), new Point(Cx - 25, RimY - 3.2));
    }

    private void DrawLights(DrawingContext dc, double speed, double level)
    {
        // Seven lights along the front of the rim, chasing left to right.
        const int n = 7;
        for (int i = 0; i < n; i++)
        {
            double a = Math.PI * (0.88 - 0.76 * i / (n - 1));    // 0.88π (left) → 0.12π (right)
            var p = new Point(Cx + 31 * Math.Cos(a), RimY + 4.1 * Math.Sin(a));
            double phase = ((_t * speed - i) % n + n) % n;
            double b = Math.Max(0.25, 1 - phase / 2.5) * level;
            if (_state == SpriteState.Sad && i == 4 && _random.NextDouble() < 0.15) b = 0.9; // one light flickers
            var c = _state == SpriteState.Happy && i % 2 == 1 ? Color.FromRgb(0xFF, 0xD5, 0x4A) : _color;
            dc.DrawEllipse(new SolidColorBrush(Color.FromArgb((byte)(110 * b), c.R, c.G, c.B)), null, p, 3.4, 2.6);
            dc.DrawEllipse(new SolidColorBrush(Lerp(Color.FromRgb(0x5A, 0x64, 0x72), Lighten(c, 0.35), b)), null, p, 1.7, 1.4);
        }
    }

    private void DrawDome(DrawingContext dc)
    {
        var dome = new StreamGeometry();
        using (var c = dome.Open())
        {
            c.BeginFigure(new Point(Cx - 20, DomeBase), true, true);
            c.ArcTo(new Point(Cx + 20, DomeBase), new Size(20, 28), 0, false, SweepDirection.Clockwise, true, true);
        }
        dome.Freeze();
        dc.DrawGeometry(GlassFill, GlassLine, dome);

        // Glint on the glass (light from the top left).
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(new Point(Cx - 15.5, 41), false, false);
            c.QuadraticBezierTo(new Point(Cx - 16.5, 28), new Point(Cx - 7, 23), true, true);
        }
        dc.DrawGeometry(null, Glint, g);
        dc.DrawEllipse(White, null, new Point(Cx - 3.5, 21.6), 1, 0.8);

        // Metal collar the dome sits in.
        dc.DrawEllipse(CollarFill, HullLine, new Point(Cx, DomeBase), 21, 3.4);
    }

    private void DrawTractorBeam(DrawingContext dc)
    {
        // A beam from the emitter down to the ground, with a folder floating up into the ship.
        var beam = new StreamGeometry();
        using (var c = beam.Open())
        {
            c.BeginFigure(new Point(Cx - 6, EmitterY), true, true);
            c.LineTo(new Point(Cx + 6, EmitterY), false, false);
            c.LineTo(new Point(Cx + 17, 79), false, false);
            c.LineTo(new Point(Cx - 17, 79), false, false);
        }
        beam.Freeze();
        var fill = new LinearGradientBrush(Color.FromArgb(0xA0, _color.R, _color.G, _color.B),
            Color.FromArgb(0x14, _color.R, _color.G, _color.B), 90);
        dc.DrawGeometry(fill, null, beam);

        dc.PushClip(beam);
        for (int i = 0; i < 3; i++)                           // rings rising through the beam
        {
            double p = (_t * 0.9 + i / 3.0) % 1.0;
            double y = 79 - p * (79 - EmitterY);
            double w = 6 + (y - EmitterY) / (79 - EmitterY) * 11;
            dc.DrawEllipse(null, FrozenPen(new SolidColorBrush(Color.FromArgb((byte)(120 * (1 - p)), 0xFF, 0xFF, 0xFF)), 0.8),
                new Point(Cx, y), w, 1.4);
        }
        dc.Pop();

        double f = (_t * 0.75) % 1.0;                          // the folder rises, shrinks and fades into the hull
        double fy = 76 - f * 13, s = 1 - f * 0.45;
        byte a = (byte)(255 * Math.Min(1, (1 - f) * 2.5));
        dc.PushOpacity(a / 255.0);
        dc.PushTransform(new ScaleTransform(s, s, Cx, fy));
        dc.PushTransform(new RotateTransform(Math.Sin(_t * 5) * 10, Cx, fy));
        dc.DrawRoundedRectangle(FolderBack, null, new Rect(Cx - 5, fy - 4.5, 4.5, 2), 0.8, 0.8);
        dc.DrawRoundedRectangle(Folder, FrozenPen(FolderBack, 0.6), new Rect(Cx - 5, fy - 3.2, 10, 7), 1, 1);
        dc.Pop();
        dc.Pop();
        dc.Pop();
    }

    // ---- The pilot: half cat, half alien ----

    private void DrawAlien(DrawingContext dc, double dy)
    {
        double shift = _face * 2.2;                           // turns toward where it's going
        double hx = Cx + shift * 0.5;
        dc.PushTransform(new TranslateTransform(0, dy));

        DrawTail(dc);

        // Shoulders (mostly hidden by the collar).
        dc.DrawEllipse(SkinShade, SkinLine, new Point(Cx, 47.5), 8.5, 3.4);

        DrawEar(dc, hx, -1);
        DrawEar(dc, hx, 1);

        // Head: a wide forehead tapering to a small chin, with tabby stripes.
        var head = new StreamGeometry();
        using (var c = head.Open())
        {
            c.BeginFigure(new Point(hx, 28), true, true);
            c.BezierTo(new Point(hx + 9, 28), new Point(hx + 12.5, 31.5), new Point(hx + 12.5, 36), true, true);
            c.BezierTo(new Point(hx + 12.5, 41), new Point(hx + 6, 45.5), new Point(hx, 46), true, true);
            c.BezierTo(new Point(hx - 6, 45.5), new Point(hx - 12.5, 41), new Point(hx - 12.5, 36), true, true);
            c.BezierTo(new Point(hx - 12.5, 31.5), new Point(hx - 9, 28), new Point(hx, 28), true, true);
        }
        head.Freeze();
        var fill = new RadialGradientBrush
        {
            GradientOrigin = new Point(0.38, 0.3),
            Center = new Point(0.45, 0.4),
            RadiusX = 0.7,
            RadiusY = 0.7,
        };
        fill.GradientStops.Add(new GradientStop(Color.FromRgb(0xB8, 0xEA, 0x8A), 0));
        fill.GradientStops.Add(new GradientStop(Color.FromRgb(0x93, 0xD6, 0x5E), 0.55));
        fill.GradientStops.Add(new GradientStop(Color.FromRgb(0x6A, 0xAE, 0x40), 1));
        dc.DrawGeometry(fill, SkinLine, head);

        double sx = shift * 0.4;
        dc.DrawLine(Stripe, new Point(hx - 3.2 + sx, 29.2), new Point(hx - 2.5 + sx, 31.6));
        dc.DrawLine(Stripe, new Point(hx + sx, 28.8), new Point(hx + sx, 32.2));
        dc.DrawLine(Stripe, new Point(hx + 3.2 + sx, 29.2), new Point(hx + 2.5 + sx, 31.6));

        DrawFace(dc, hx + shift * 0.6);
        dc.Pop();
    }

    /// <summary>
    /// A pointed cat ear tipped with a glowing orb (where an alien would have an antenna). Ears perk, twitch,
    /// tilt and flatten with the mood.
    /// </summary>
    private void DrawEar(DrawingContext dc, double hx, int side)
    {
        double twitch = ((_t + (side > 0 ? 1.7 : 0)) % 4.3) < 0.22 ? Math.Sin(((_t + (side > 0 ? 1.7 : 0)) % 4.3) / 0.22 * Math.PI) * 14 : 0;
        double angle = _state switch
        {
            SpriteState.Excited => -6 + Math.Sin(_t * 20 + side) * 5,     // perked and quivering
            SpriteState.Happy => Math.Sin(_t * 12 + side) * 6,
            SpriteState.Thinking => side > 0 ? 18 : -2,                  // one ear cocked
            SpriteState.Sad => 42,                                        // flattened
            SpriteState.Working => 8,
            SpriteState.Walk => 12,                                       // swept back in flight
            _ => twitch,
        };
        var pivot = new Point(hx + side * 7.5, 30.5);
        dc.PushTransform(new RotateTransform(side * angle, pivot.X, pivot.Y));

        var tip = new Point(hx + side * 8.8, 24.6);
        var ear = new StreamGeometry();
        using (var c = ear.Open())
        {
            c.BeginFigure(new Point(hx + side * 3.2, 29.4), true, true);
            c.QuadraticBezierTo(new Point(hx + side * 7.5, 25), tip, true, true);
            c.QuadraticBezierTo(new Point(hx + side * 11.6, 28), new Point(hx + side * 12, 33.5), true, true);
        }
        ear.Freeze();
        dc.DrawGeometry(Skin, SkinLine, ear);
        var inner = new StreamGeometry();
        using (var c = inner.Open())
        {
            c.BeginFigure(new Point(hx + side * 5.2, 29.6), true, true);
            c.QuadraticBezierTo(new Point(hx + side * 8, 26.8), new Point(hx + side * 9.2, 26.2), true, true);
            c.QuadraticBezierTo(new Point(hx + side * 10.4, 28.6), new Point(hx + side * 10.6, 31.6), true, true);
        }
        inner.Freeze();
        dc.DrawGeometry(EarPink, null, inner);

        dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(0x70, _color.R, _color.G, _color.B)), null, tip, 2.8, 2.8);
        dc.DrawEllipse(new SolidColorBrush(Lighten(_color, 0.3)), SkinLine, tip, 1.5, 1.5);
        dc.Pop();
    }

    /// <summary>A striped tail curling up behind the head on the side away from travel; it swishes with the mood.</summary>
    private void DrawTail(DrawingContext dc)
    {
        double side = _face >= 0 ? -1 : 1;
        double swish = _state switch
        {
            SpriteState.Happy => Math.Sin(_t * 10) * 3,
            SpriteState.Excited => Math.Sin(_t * 16) * 2,
            SpriteState.Thinking => Math.Sin(_t * 3) * 1.5,      // tip flicks while pondering
            _ => Math.Sin(_t * 1.5) * 1.5,
        };
        bool low = _state == SpriteState.Sad;
        var start = new Point(Cx + side * 6, 47);
        var tip = low ? new Point(Cx + side * 15, 44) : new Point(Cx + side * (15 + swish * 0.3), 33 + swish);
        var ctrl = low ? new Point(Cx + side * 12, 48) : new Point(Cx + side * 17.5, 45);
        var tail = new StreamGeometry();
        using (var c = tail.Open())
        {
            c.BeginFigure(start, false, false);
            c.QuadraticBezierTo(ctrl, tip, true, true);
        }
        tail.Freeze();
        dc.DrawGeometry(null, TailOutline, tail);
        dc.DrawGeometry(null, TailFill, tail);
        dc.DrawEllipse(SkinShade, null, tip, 1.5, 1.5);          // darker tip
    }

    private void DrawFace(DrawingContext dc, double fx)
    {
        var eyeL = new Point(fx - 5.1, 36.8);
        var eyeR = new Point(fx + 5.1, 36.8);

        if (_state is SpriteState.Happy or SpriteState.Excited)
        {
            dc.DrawEllipse(Blush, null, new Point(fx - 8.4, 41.2), 2.3, 1.3);
            dc.DrawEllipse(Blush, null, new Point(fx + 8.4, 41.2), 2.3, 1.3);
        }

        double open = 1;
        if (_blinkT >= 0) open = Math.Abs(1 - _blinkT / 0.07);  // close then reopen
        Vector look = new(_face * 0.7, 0);
        switch (_state)
        {
            case SpriteState.Happy:
                Arc(dc, eyeL.X - 3.2, eyeL.Y + 1.2, eyeL.X + 3.2, eyeL.Y + 1.2, eyeL.Y - 3.4);   // ^ ^
                Arc(dc, eyeR.X - 3.2, eyeR.Y + 1.2, eyeR.X + 3.2, eyeR.Y + 1.2, eyeR.Y - 3.4);
                break;
            case SpriteState.Excited:                            // big round pupils
                Eye(dc, eyeL, open, look, 4.1, 3.5, 10, 2.5);
                Eye(dc, eyeR, open, look, 4.1, 3.5, -10, 2.5);
                break;
            case SpriteState.Thinking:
                Eye(dc, eyeL, open, new Vector(0.8, -0.9), 3.9, 3, 14, 1.1);
                Eye(dc, eyeR, open, new Vector(0.8, -0.9), 3.9, 3, -14, 1.1);
                break;
            case SpriteState.Sad:                                // heavy lids, outer corners down
                Eye(dc, eyeL, open * 0.62, new Vector(0, 0.5), 3.7, 3, -12, 1.4);
                Eye(dc, eyeR, open * 0.62, new Vector(0, 0.5), 3.7, 3, 12, 1.4);
                break;
            case SpriteState.Working:                            // narrowed, slit pupils on the job
                Eye(dc, eyeL, open * 0.75, new Vector(0, 0.8), 3.9, 3, 14, 0.7);
                Eye(dc, eyeR, open * 0.75, new Vector(0, 0.8), 3.9, 3, -14, 0.7);
                break;
            default:
                Eye(dc, eyeL, open, look, 3.9, 3, 14, 1);
                Eye(dc, eyeR, open, look, 3.9, 3, -14, 1);
                break;
        }

        // Whiskers (droop when sad, flick with the ears).
        double droop = _state == SpriteState.Sad ? 2 : 0;
        double flick = _state is SpriteState.Excited or SpriteState.Happy ? Math.Sin(_t * 18) * 0.6 : 0;
        for (int side = -1; side <= 1; side += 2)
        {
            dc.DrawLine(Whisker, new Point(fx + side * 6.2, 40.6), new Point(fx + side * 15.5, 39.2 + droop + flick));
            dc.DrawLine(Whisker, new Point(fx + side * 6.2, 41.8), new Point(fx + side * 15.5, 42.6 + droop - flick));
        }

        // Nose, then the mouth hanging from it.
        var n = new Point(fx, 40.3);
        var nose = new StreamGeometry();
        using (var c = nose.Open())
        {
            c.BeginFigure(new Point(n.X - 1.3, n.Y - 0.6), true, true);
            c.LineTo(new Point(n.X + 1.3, n.Y - 0.6), true, true);
            c.LineTo(new Point(n.X, n.Y + 0.8), true, true);
        }
        nose.Freeze();

        var m = new Point(fx, 41.3);
        switch (_state)
        {
            case SpriteState.Happy:
                OpenMouth(dc, new Point(m.X, m.Y + 0.5), 2.5, 2);
                break;
            case SpriteState.Excited:
                dc.DrawEllipse(Ink, null, new Point(m.X, m.Y + 1.4), 1.3, 1.6);
                break;
            case SpriteState.Sad:
                Arc(dc, m.X - 2.2, m.Y + 2, m.X + 2.2, m.Y + 2, m.Y + 0.4, InkThin);
                break;
            case SpriteState.Thinking:
            {
                double wig = Math.Sin(_t * 4) * 0.5;
                var g = new StreamGeometry();
                using (var c = g.Open())
                {
                    c.BeginFigure(new Point(m.X - 1.6, m.Y + 1), false, false);
                    c.BezierTo(new Point(m.X, m.Y + wig), new Point(m.X + 1.4, m.Y + 2 - wig), new Point(m.X + 2.8, m.Y + 0.8), true, true);
                }
                dc.DrawGeometry(null, InkThin, g);
                break;
            }
            case SpriteState.Working:                            // a little "blep": tongue poking out
                dc.DrawEllipse(Tongue, null, new Point(m.X + 0.6, m.Y + 1.9), 1.1, 1.1);
                CatMouth(dc, m);
                break;
            default:
                CatMouth(dc, m);
                break;
        }
        dc.DrawGeometry(EarPink, FrozenPen(Frozen(new SolidColorBrush(Color.FromRgb(0xC2, 0x5A, 0x72))), 0.5), nose);
    }

    /// <summary>The cat "ω" mouth: two small curves meeting under the nose.</summary>
    private static void CatMouth(DrawingContext dc, Point m)
    {
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(new Point(m.X - 2.8, m.Y + 0.3), false, false);
            c.QuadraticBezierTo(new Point(m.X - 1.4, m.Y + 2.2), new Point(m.X, m.Y + 0.2), true, true);
            c.QuadraticBezierTo(new Point(m.X + 1.4, m.Y + 2.2), new Point(m.X + 2.8, m.Y + 0.3), true, true);
        }
        dc.DrawGeometry(null, InkThin, g);
    }

    /// <summary>
    /// A slanted almond cat eye: gold iris, a vertical pupil (<paramref name="pupil"/> is its half-width: thin slit
    /// to round), and a catchlight.
    /// </summary>
    private static void Eye(DrawingContext dc, Point c, double open, Vector look, double rx, double ry, double angle, double pupil)
    {
        if (open < 0.25)
        {
            dc.PushTransform(new RotateTransform(angle, c.X, c.Y));
            dc.DrawLine(InkPen, new Point(c.X - rx + 0.6, c.Y), new Point(c.X + rx - 0.6, c.Y));
            dc.Pop();
            return;
        }
        dc.PushTransform(new RotateTransform(angle, c.X, c.Y));
        var shape = new EllipseGeometry(c, rx, ry * open);
        dc.DrawGeometry(Iris, null, shape);
        dc.PushClip(shape);
        var p = c + look;
        dc.DrawEllipse(Ink, null, p, pupil, ry * 0.95);
        dc.DrawEllipse(White, null, new Point(p.X - 1.1, p.Y - 1.1 * open), 0.95, 0.95);   // catchlight
        dc.Pop();
        dc.DrawGeometry(null, FrozenPen(Ink, 0.9), shape);
        dc.Pop();
    }

    private static void OpenMouth(DrawingContext dc, Point m, double w, double h)
    {
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(new Point(m.X - w, m.Y - 0.4), true, true);
            c.BezierTo(new Point(m.X - w, m.Y + h * 1.3), new Point(m.X + w, m.Y + h * 1.3), new Point(m.X + w, m.Y - 0.4), true, true);
        }
        g.Freeze();
        dc.DrawGeometry(Ink, null, g);
        dc.PushClip(g);
        dc.DrawEllipse(Tongue, null, new Point(m.X, m.Y + h), w * 0.6, h * 0.55);
        dc.Pop();
    }

    private static void Arc(DrawingContext dc, double x1, double y1, double x2, double y2, double ctrlY, Pen? pen = null)
    {
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(new Point(x1, y1), false, false);
            c.QuadraticBezierTo(new Point((x1 + x2) / 2, ctrlY), new Point(x2, y2), true, true);
        }
        dc.DrawGeometry(null, pen ?? InkPen, g);
    }

    // ---- Extras around the ship ----

    private void DrawThoughtDots(DrawingContext dc)
    {
        double side = _face >= 0 ? 1 : -1;
        for (int i = 0; i < 3; i++)
        {
            double phase = (_t * 1.4 - i * 0.33) % 1.0;
            if (phase < 0) phase += 1;
            double alpha = phase < 0.15 ? phase / 0.15 : phase > 0.8 ? (1 - phase) / 0.2 : 1;
            var b = new SolidColorBrush(Color.FromArgb((byte)(alpha * 230), 0xFF, 0xFF, 0xFF));
            var center = new Point(Cx + side * (24 + i * 5), 20 - i * 7 - phase * 2);
            dc.DrawEllipse(b, FrozenPen(new SolidColorBrush(Color.FromArgb((byte)(alpha * 160), 0x60, 0x60, 0x80)), 0.8),
                center, 1.8 + i * 0.9, 1.8 + i * 0.9);
        }
    }

    private void DrawSparkles(DrawingContext dc)
    {
        Point[] spots = [new(6, 30), new(74, 24), new(73, 64), new(7, 66)];
        for (int i = 0; i < spots.Length; i++)
        {
            double s = Math.Max(0, Math.Sin(_t * 5 + i * 1.7));
            if (s < 0.05) continue;
            Star(dc, spots[i], 3.5 * s);
        }
    }

    private static void Star(DrawingContext dc, Point c, double r)
    {
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(new Point(c.X, c.Y - r), true, true);
            ctx.QuadraticBezierTo(c, new Point(c.X + r, c.Y), true, true);
            ctx.QuadraticBezierTo(c, new Point(c.X, c.Y + r), true, true);
            ctx.QuadraticBezierTo(c, new Point(c.X - r, c.Y), true, true);
            ctx.QuadraticBezierTo(c, new Point(c.X, c.Y - r), true, true);
        }
        dc.DrawGeometry(Spark, null, g);
    }

    // ---- colour helpers ----

    private static Color Lerp(Color a, Color b, double k) => Color.FromRgb(
        (byte)(a.R + (b.R - a.R) * k), (byte)(a.G + (b.G - a.G) * k), (byte)(a.B + (b.B - a.B) * k));

    private static Color Lighten(Color c, double f) => Color.FromRgb(
        (byte)(c.R + (255 - c.R) * f), (byte)(c.G + (255 - c.G) * f), (byte)(c.B + (255 - c.B) * f));

    private static Brush Vertical(Color top, Color mid, Color bottom)
    {
        var b = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        b.GradientStops.Add(new GradientStop(top, 0));
        b.GradientStops.Add(new GradientStop(mid, 0.5));
        b.GradientStops.Add(new GradientStop(bottom, 1));
        b.Freeze();
        return b;
    }

    private static Brush VerticalArgb(Color top, Color bottom)
    {
        var b = new LinearGradientBrush(top, bottom, 90);
        b.Freeze();
        return b;
    }

    private static Brush MakeIris()
    {
        var b = new RadialGradientBrush(Color.FromRgb(0xFF, 0xE8, 0x7C), Color.FromRgb(0xD9, 0x9A, 0x22))
        {
            GradientOrigin = new Point(0.5, 0.35),
        };
        b.Freeze();
        return b;
    }

    private static Brush Frozen(SolidColorBrush b) { b.Freeze(); return b; }

    private static Pen FrozenPen(Brush b, double w)
    {
        var p = new Pen(b, w) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        p.Freeze();
        return p;
    }
}
