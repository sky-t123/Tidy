using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace Tidy.App.Beam;

/// <summary>
/// A transparent, click-through window that draws the tractor beam from the UFO down to the chat.
/// Positions are in screen DIPs; the window resizes itself to cover the emitter and the chat card.
/// </summary>
internal sealed class BeamWindow : Window
{
    private const double Pad = 24;
    private readonly BeamVisual _visual = new();

    public BeamWindow()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        IsHitTestVisible = false;
        Content = _visual;
        SourceInitialized += (_, _) => MakeClickThrough();
    }

    public BeamVisual Visual => _visual;

    /// <summary>
    /// Cover the emitter point and the top edge of the chat card (both in screen DIPs). Only the cone is drawn here;
    /// the wash over the card is drawn by the chat itself, so this layered window stays small and cheap to update.
    /// </summary>
    public void Place(Point emitter, Rect card)
    {
        var bounds = new Rect(emitter, emitter);
        bounds.Union(new Rect(card.Left, card.Top, card.Width, 1));
        bounds.Inflate(Pad, Pad);
        Left = bounds.Left;
        Top = bounds.Top;
        Width = bounds.Width;
        Height = bounds.Height;
        _visual.Emitter = new Point(emitter.X - bounds.Left, emitter.Y - bounds.Top);
        _visual.Card = new Rect(card.Left - bounds.Left, card.Top - bounds.Top, card.Width, card.Height);
        _visual.InvalidateVisual();
    }

    private void MakeClickThrough()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        int style = GetWindowLong(hwnd, GwlExStyle);
        SetWindowLong(hwnd, GwlExStyle, style | WsExTransparent | WsExLayered | WsExToolWindow | WsExNoActivate);
    }

    private const int GwlExStyle = -20;
    private const int WsExTransparent = 0x20, WsExLayered = 0x80000, WsExToolWindow = 0x80, WsExNoActivate = 0x8000000;

    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hWnd, int nIndex);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
}

/// <summary>
/// The beam itself: a soft green cone from the emitter to the top of the chat card, with rings sliding down it.
/// <see cref="Reach"/> grows it downward and <see cref="Strength"/> fades it.
/// </summary>
internal sealed class BeamVisual : FrameworkElement
{
    private static readonly Color Beam = Color.FromRgb(0x9D, 0xCB, 0x5E);
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly DateTime _start = DateTime.UtcNow;

    public Point Emitter { get; set; }
    public Rect Card { get; set; }
    public double Reach { get; set; }      // 0 = nothing below the emitter, 1 = reaches the chat
    public double Strength { get; set; }   // overall opacity

    public BeamVisual()
    {
        _timer.Tick += (_, _) => InvalidateVisual();
        Loaded += (_, _) => _timer.Start();
        Unloaded += (_, _) => _timer.Stop();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (Strength <= 0.01 || Card.IsEmpty) return;
        double t = (DateTime.UtcNow - _start).TotalSeconds;
        double s = Strength * (0.92 + 0.08 * Math.Sin(t * 3.1));

        // The cone, from just under the hull to the top edge of the card.
        var e = Emitter;
        double cardTop = Card.Top + 1;
        double bottomY = e.Y + (cardTop - e.Y) * Reach;
        double bx = e.X + (Card.Left + Card.Width / 2 - e.X) * Reach;
        double topHalf = 7;
        double bottomHalf = topHalf + (Math.Min(Card.Width / 2 - 8, Card.Width * 0.34) - topHalf) * Reach;
        if (bottomY > e.Y - 6)
        {
            var cone = new StreamGeometry();
            using (var c = cone.Open())
            {
                c.BeginFigure(new Point(e.X - topHalf, e.Y - 8), true, true);
                c.LineTo(new Point(e.X + topHalf, e.Y - 8), true, false);
                c.LineTo(new Point(bx + bottomHalf, bottomY), true, false);
                c.LineTo(new Point(bx - bottomHalf, bottomY), true, false);
            }
            cone.Freeze();
            var fill = new LinearGradientBrush
            {
                MappingMode = BrushMappingMode.Absolute,
                StartPoint = new Point(0, e.Y),
                EndPoint = new Point(0, Math.Max(e.Y + 1, bottomY)),
            };
            fill.GradientStops.Add(new GradientStop(A(Beam, 0.62 * s), 0));
            fill.GradientStops.Add(new GradientStop(A(Beam, 0.22 * s), 0.7));
            fill.GradientStops.Add(new GradientStop(A(Beam, 0.30 * s), 1));
            dc.DrawGeometry(fill, null, cone);

            // Brighter edges.
            var edge = new Pen(new SolidColorBrush(A(Color.FromRgb(0xC9, 0xE8, 0x9E), 0.55 * s)), 1.2);
            dc.DrawLine(edge, new Point(e.X - topHalf, e.Y - 4), new Point(bx - bottomHalf, bottomY));
            dc.DrawLine(edge, new Point(e.X + topHalf, e.Y - 4), new Point(bx + bottomHalf, bottomY));

            // Rings sliding down the beam.
            dc.PushClip(cone);
            for (int i = 0; i < 4; i++)
            {
                double p = (t * 0.6 + i / 4.0) % 1.0;
                double y = e.Y + p * (bottomY - e.Y);
                double half = topHalf + (bottomHalf - topHalf) * p;
                double x = e.X + (bx - e.X) * p;
                var pen = new Pen(new SolidColorBrush(A(Colors.White, 0.35 * s * Math.Sin(p * Math.PI))), 1);
                dc.DrawEllipse(null, pen, new Point(x, y), half, 2 + 4 * p);
            }
            dc.Pop();

            // Where the beam lands, a soft pool of light along the card's top edge.
            var pool = new RadialGradientBrush(A(Beam, 0.55 * s), A(Beam, 0));
            dc.DrawEllipse(pool, null, new Point(bx, bottomY), bottomHalf + 6, 7);
        }
    }

    private static Color A(Color c, double alpha) => Color.FromArgb((byte)Math.Clamp(alpha * 255, 0, 255), c.R, c.G, c.B);
}
