using System;

namespace HyPlayer.LyricRenderer.Abstraction;

/// <summary>Immutable settings consumed once per frame; no executable configuration.</summary>
public sealed record LyricLineEffectSettings
{
    public LyricLinePreset Preset { get; init; } = LyricLinePreset.SoftDepth;
    public float GlowRadius { get; init; } = 6;
    public float GlowOpacity { get; init; } = 0.4f;
    public float NearOpacity { get; init; } = 0.5f;
    public float FarOpacity { get; init; } = 0.05f;
    public float MaximumBlur { get; init; } = 16;
    public float DistantScale { get; init; } = 0.72f;
    public bool HoverBackground { get; init; } = true;
    public bool Background { get; init; }
    public bool ProgressUnderline { get; init; }

    public static LyricLineEffectSettings ForPreset(LyricLinePreset preset) => preset switch
    {
        LyricLinePreset.Clear => new() { Preset = preset, NearOpacity = 0.72f, FarOpacity = 0.4f, MaximumBlur = 0, DistantScale = 0.9f },
        LyricLinePreset.Layered => new() { Preset = preset, NearOpacity = 0.4f, FarOpacity = 0, MaximumBlur = 6, DistantScale = 0.8f },
        LyricLinePreset.None => new() { Preset = preset, GlowRadius = 0, GlowOpacity = 0, NearOpacity = 1, FarOpacity = 1, MaximumBlur = 0, DistantScale = 1, HoverBackground = false },
        LyricLinePreset.Default => new() { Preset = preset },
        _ => new()
    };

    public LyricLineEffectSettings Normalize() => this with
    {
        Preset = Enum.IsDefined(Preset) ? Preset : LyricLinePreset.SoftDepth,
        GlowRadius = Limit(GlowRadius, 0, 64, 6), GlowOpacity = Limit(GlowOpacity, 0, 1, 0.4f),
        NearOpacity = Limit(NearOpacity, 0, 1, 0.5f), FarOpacity = Limit(FarOpacity, 0, 1, 0.05f),
        MaximumBlur = Limit(MaximumBlur, 0, 64, 16), DistantScale = Limit(DistantScale, 0.1f, 1, 0.72f)
    };

    internal static float Limit(float value, float minimum, float maximum, float fallback) =>
        float.IsFinite(value) ? Math.Clamp(value, minimum, maximum) : fallback;
}
