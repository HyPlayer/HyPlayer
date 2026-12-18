namespace HyPlayer.LyricRenderer.Text;

public readonly record struct FocusedEffectOutsets(float Left, float Top, float Right, float Bottom)
{
    public static FocusedEffectOutsets None => new(0, 0, 0, 0);
}
