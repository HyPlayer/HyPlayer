#nullable enable
using HyPlayer.LyricRenderer.Abstraction;
using System;
using System.Numerics;

namespace HyPlayer.LyricRenderer.Text;

/// <summary>Shared by a text layer at one instant. A null tail focus means the line is active.</summary>
internal readonly record struct LyricGlyphFrame(
    FocusedTextSettings Settings, double TimeMs, long LineStartMs, long LineEndMs,
    bool HasRealWords, LyricTextLayer Layer, float? TailFocus, LyricEmphasisPlan? Emphasis)
{
    internal float Focus => TailFocus ?? 1;

    internal static LyricGlyphFrame From(LyricTextLayoutSnapshot layout, FocusedTextSettings settings,
        double timeMs, LyricTextLayer layer, float? tailFocus) =>
        new(settings, timeMs, layout.StartTimeMs, layout.EndTimeMs, layout.HasRealWords,
            layer, tailFocus, layout.Emphasis);
}

/// <summary>Geometry in unanimated line coordinates, with the original token's timing.</summary>
internal readonly record struct LyricGlyphSample(
    int Index, int Count, int TokenIndex, int IndexInToken, int CountInToken,
    long StartMs, long EndMs, Vector2 Center, float FontSize)
{
    internal bool HasToken => TokenIndex >= 0;

    /// <summary>One shared word window at overlap 1, sequential clusters at 0. Untimed glyphs use line time.</summary>
    internal float ProgressAt(double timeMs, float overlap = 1)
    {
        var progress = EndMs <= StartMs ? (timeMs >= StartMs ? 1f : 0f)
            : (float)Math.Clamp((timeMs - StartMs) / (EndMs - (double)StartMs), 0, 1);
        return overlap >= 1 ? progress :
            FocusedTextProgress.GetGlyphWindowProgress(progress, IndexInToken, CountInToken, overlap);
    }
}

/// <summary>
/// Effects add baseline lift, append local transforms in declaration order and multiply opacity.
/// A single glow uses the maximum requested strength and radius. No device resources live here.
/// </summary>
internal struct LyricGlyphPose
{
    internal float Lift { get; private set; }
    internal Matrix3x2 Transform { get; private set; }
    internal float Opacity { get; private set; }
    internal float GlowOpacity { get; private set; }
    internal float GlowRadius { get; private set; }
    internal bool HasGlow => GlowOpacity > 0.01f && GlowRadius > 0.1f;

    internal static LyricGlyphPose Identity => new() { Transform = Matrix3x2.Identity, Opacity = 1 };

    internal void LiftBy(float dip) => Lift += dip;
    internal void Then(Matrix3x2 transform) => Transform *= transform;
    internal void Fade(float opacity) => Opacity *= Math.Clamp(opacity, 0, 1);

    internal void AddGlow(float opacity, float radius)
    {
        GlowOpacity = Math.Max(GlowOpacity, opacity);
        GlowRadius = Math.Max(GlowRadius, radius);
    }
}

/// <summary>Stateless samplers shared across frames. Effects must not depend on the previous sample.</summary>
internal abstract class LyricGlyphEffect
{
    internal abstract void Apply(in LyricGlyphFrame frame, in LyricGlyphSample glyph, ref LyricGlyphPose pose);

    // Only needed if the effect outlives the line's normal focus fade.
    internal virtual bool KeepsTailAlive(in LyricGlyphFrame frame) => false;
}

/// <summary>A view can reuse one ordered set for all its lines without per-frame registration.</summary>
internal sealed class LyricGlyphEffects
{
    internal static LyricGlyphEffect Lift { get; } = new LiftEffect();
    internal static LyricGlyphEffect LongNote { get; } = new LongNoteEffect();
    internal static LyricGlyphEffects Default { get; } = new(Lift, LongNote);

    private readonly LyricGlyphEffect[] _effects;

    internal LyricGlyphEffects(params ReadOnlySpan<LyricGlyphEffect> effects) => _effects = effects.ToArray();

    internal LyricGlyphPose Sample(in LyricGlyphFrame frame, in LyricGlyphSample glyph)
    {
        var pose = LyricGlyphPose.Identity;
        foreach (var effect in _effects) effect.Apply(frame, glyph, ref pose);
        return pose;
    }

    internal bool KeepsTailAlive(in LyricGlyphFrame frame)
    {
        foreach (var effect in _effects)
            if (effect.KeepsTailAlive(frame)) return true;
        return false;
    }

    private sealed class LiftEffect : LyricGlyphEffect
    {
        internal override void Apply(in LyricGlyphFrame frame, in LyricGlyphSample glyph, ref LyricGlyphPose pose)
        {
            var settings = frame.Settings;
            if (frame.Layer != LyricTextLayer.Lyric || frame.Focus <= 0 ||
                !settings.LiftEnabled || settings.LiftHeight == 0) return;
            if (!frame.HasRealWords && settings.UntimedLift == UntimedLiftMode.DoNotLift) return;
            var asLine = !frame.HasRealWords && settings.UntimedLift == UntimedLiftMode.WholeLine;
            if (!asLine && !glyph.HasToken) return;
            var start = asLine ? frame.LineStartMs : glyph.StartMs;
            var end = asLine ? frame.LineEndMs : glyph.EndMs;
            var raw = FocusedTextProgress.GetTimedProgress(frame.TimeMs, start, end, settings.LiftTimeOffsetMs,
                settings.LiftFinishDurationMs, settings.LiftMotion);
            var progress = FocusedTextProgress.GetLiftProgress(raw, end - start, glyph.IndexInToken,
                glyph.CountInToken, settings.LiftOverlap, settings.WholeWordThresholdMs,
                asLine ? GlyphLiftUnit.Word : settings.LiftUnit, settings.LiftMotion);
            pose.LiftBy(settings.LiftHeight * progress * frame.Focus);
        }
    }

    private sealed class LongNoteEffect : LyricGlyphEffect
    {
        internal override bool KeepsTailAlive(in LyricGlyphFrame frame) =>
            frame.Layer == LyricTextLayer.Lyric && frame.Settings.LongNoteEmphasis &&
            frame.Emphasis?.IsActiveAt((long)Math.Floor(frame.TimeMs)) == true;

        internal override void Apply(in LyricGlyphFrame frame, in LyricGlyphSample glyph, ref LyricGlyphPose pose)
        {
            if (frame.Layer != LyricTextLayer.Lyric || !frame.Settings.LongNoteEmphasis ||
                frame.Emphasis is not { } plan ||
                !plan.TrySample(glyph.Index, frame.TimeMs, glyph.FontSize, out var note)) return;

            pose.Then(Matrix3x2.CreateScale(note.Scale, glyph.Center) *
                      Matrix3x2.CreateTranslation(note.OffsetX, note.OffsetY));
            pose.AddGlow(note.GlowOpacity, note.GlowRadius);
        }
    }
}
