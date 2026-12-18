using System;

namespace HyPlayer.LyricRenderer.Abstraction;

/// <summary>Fixed highlight and lift parameters, independent of the line appearance.</summary>
public sealed record FocusedTextSettings
{
    public LyricHighlightPreset Preset { get; init; } = LyricHighlightPreset.SoftLift;
    public HighlightRevealMode RevealMode { get; init; } = HighlightRevealMode.RectangleClip;
    public UntimedHighlightMode UntimedHighlight { get; init; } = UntimedHighlightMode.InferWords;
    public TransliterationProgressMode Transliteration { get; init; } = TransliterationProgressMode.FollowMain;
    public float FeatherDip { get; init; } = 40;
    public float RevealTimeOffsetMs { get; init; }
    public bool LiftEnabled { get; init; } = true;
    public float LiftHeight { get; init; } = 2;
    public float LiftOverlap { get; init; } = 0.7f;
    public float WholeWordThresholdMs { get; init; } = 1000;
    public float LiftTimeOffsetMs { get; init; }
    public float LiftFinishDurationMs { get; init; } = 250;
    public GlyphLiftUnit LiftUnit { get; init; } = GlyphLiftUnit.Auto;
    public GlyphLiftMotion LiftMotion { get; init; } = GlyphLiftMotion.Hold;
    public UntimedLiftMode UntimedLift { get; init; } = UntimedLiftMode.InferWords;
    public bool LongNoteEmphasis { get; init; } = true;

    public bool InferWords => UntimedHighlight == UntimedHighlightMode.InferWords ||
                              LiftEnabled && UntimedLift == UntimedLiftMode.InferWords;

    public static FocusedTextSettings ForPreset(LyricHighlightPreset preset) => preset switch
    {
        LyricHighlightPreset.Default => new() { Preset = preset, LiftHeight = 3, UntimedLift = UntimedLiftMode.DoNotLift },
        _ => new()
    };

    public FocusedTextSettings Normalize() => this with
    {
        Preset = Enum.IsDefined(Preset) ? Preset : LyricHighlightPreset.SoftLift,
        RevealMode = Enum.IsDefined(RevealMode) ? RevealMode : HighlightRevealMode.RectangleClip,
        UntimedHighlight = Enum.IsDefined(UntimedHighlight) ? UntimedHighlight : UntimedHighlightMode.InferWords,
        Transliteration = Enum.IsDefined(Transliteration) ? Transliteration : TransliterationProgressMode.FollowMain,
        UntimedLift = Enum.IsDefined(UntimedLift) ? UntimedLift : UntimedLiftMode.InferWords,
        LiftUnit = Enum.IsDefined(LiftUnit) ? LiftUnit : GlyphLiftUnit.Auto,
        LiftMotion = Enum.IsDefined(LiftMotion) ? LiftMotion : GlyphLiftMotion.Hold,
        FeatherDip = LyricLineEffectSettings.Limit(FeatherDip, 0, 200, 40),
        RevealTimeOffsetMs = LyricLineEffectSettings.Limit(RevealTimeOffsetMs, -10000, 10000, 0),
        LiftHeight = LyricLineEffectSettings.Limit(LiftHeight, 0, 32, 2),
        LiftOverlap = LyricLineEffectSettings.Limit(LiftOverlap, 0, 1, 0.7f),
        WholeWordThresholdMs = LyricLineEffectSettings.Limit(WholeWordThresholdMs, 0, 10000, 1000),
        LiftTimeOffsetMs = LyricLineEffectSettings.Limit(LiftTimeOffsetMs, -10000, 10000, 0),
        LiftFinishDurationMs = LyricLineEffectSettings.Limit(LiftFinishDurationMs, 0, 10000, 250)
    };
}
