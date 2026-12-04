using System.Windows;

namespace Tidy.App.Beam;

/// <summary>
/// Where the UFO and the chat go when a folder is dropped: the chat hangs centred under the saucer's beam emitter,
/// inside the work area. If there's no room below, the UFO flies up (and sideways near screen edges) to make room;
/// on a very short screen the chat gets shorter, down to its minimum height.
/// </summary>
public static class ChatBeamLayout
{
    public readonly record struct Result(Point SpriteTopLeft, Rect Chat);

    /// <param name="work">The screen's work area.</param>
    /// <param name="sprite">The sprite window's current bounds.</param>
    /// <param name="emitter">The beam emitter's offset from the sprite window's top-left corner.</param>
    /// <param name="chat">The chat window's preferred size.</param>
    /// <param name="minChatHeight">The shortest the chat may get.</param>
    /// <param name="gap">Space between the emitter and the chat window's top edge (the beam).</param>
    public static Result Compute(Rect work, Rect sprite, Vector emitter, Size chat, double minChatHeight, double gap)
    {
        double chatH = Math.Max(minChatHeight, Math.Min(chat.Height, work.Height - emitter.Y - gap));
        double chatW = Math.Min(chat.Width, work.Width);

        double chatLeft = Clamp(sprite.Left + emitter.X - chatW / 2, work.Left, work.Right - chatW);
        double spriteLeft = Clamp(chatLeft + chatW / 2 - emitter.X, work.Left, work.Right - sprite.Width);

        double spriteTop = Clamp(sprite.Top, work.Top, work.Bottom - chatH - gap - emitter.Y);
        double chatTop = spriteTop + emitter.Y + gap;

        return new Result(new Point(spriteLeft, spriteTop), new Rect(chatLeft, chatTop, chatW, chatH));
    }

    /// <summary>Where the chat window goes so it hangs centred under <paramref name="emitter"/> (screen point).</summary>
    public static Point ChatTopLeftFor(Point emitter, double chatWidth, double gap) =>
        new(emitter.X - chatWidth / 2, emitter.Y + gap);

    /// <summary>Where the sprite window goes so its emitter sits centred above <paramref name="chat"/>; the inverse of <see cref="ChatTopLeftFor"/>.</summary>
    public static Point SpriteTopLeftFor(Rect chat, Vector emitter, double gap) =>
        new(chat.Left + chat.Width / 2 - emitter.X, chat.Top - gap - emitter.Y);

    /// <summary>Like Math.Clamp, but when the range is empty the lower bound wins (stay on screen at the top/left).</summary>
    private static double Clamp(double v, double lo, double hi) => Math.Max(lo, Math.Min(v, hi));
}
