using System.Diagnostics;
using System.Windows.Media;

namespace Tidy.App.Beam;

/// <summary>Frame-by-frame animation for things storyboards can't easily drive (window positions, custom drawing).</summary>
internal static class Tween
{
    /// <summary>Calls <paramref name="frame"/> with eased progress 0→1 once per rendered frame for <paramref name="ms"/>.</summary>
    public static Task RunAsync(double ms, Action<double> frame, Func<double, double>? ease = null)
    {
        ease ??= EaseOutCubic;
        var done = new TaskCompletionSource();
        if (ms <= 0)
        {
            frame(1);
            done.SetResult();
            return done.Task;
        }
        var clock = Stopwatch.StartNew();
        EventHandler? onRender = null;
        onRender = (_, _) =>
        {
            double p = Math.Min(1, clock.Elapsed.TotalMilliseconds / ms);
            frame(ease(p));
            if (p >= 1)
            {
                CompositionTarget.Rendering -= onRender;
                done.TrySetResult();
            }
        };
        CompositionTarget.Rendering += onRender;
        return done.Task;
    }

    public static double EaseOutCubic(double p) => 1 - Math.Pow(1 - p, 3);
    public static double EaseInCubic(double p) => p * p * p;
    public static double EaseInOut(double p) => p < 0.5 ? 4 * p * p * p : 1 - Math.Pow(-2 * p + 2, 3) / 2;

    public static double Lerp(double a, double b, double p) => a + (b - a) * p;
}
