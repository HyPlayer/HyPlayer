namespace HyPlayer.LyricRenderer.Abstraction;

/// <summary>Atomically transfers the two immutable settings snapshots to a canvas.</summary>
public sealed record LyricRenderSettings(LyricLineEffectSettings Line, FocusedTextSettings Focused)
{
    public static LyricRenderSettings Default { get; } = new(new(), new());
}
