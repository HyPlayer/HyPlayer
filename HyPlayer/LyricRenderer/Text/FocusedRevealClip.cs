namespace HyPlayer.LyricRenderer.Text;

public readonly record struct FocusedRevealClip(float Left, float Top, float Width, float Height)
{
    public float Right => Left + Width;
    public float Bottom => Top + Height;
}
