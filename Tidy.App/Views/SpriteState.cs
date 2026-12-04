namespace Tidy.App.Views;

public enum SpriteState
{
    Idle,
    Walk,
    Excited,
    Thinking,
    Happy,
    Sad,
    /// <summary>Files are being moved (a cleanup or an undo is running).</summary>
    Working,
}
