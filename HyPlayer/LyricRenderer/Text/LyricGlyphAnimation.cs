#nullable enable
using HyPlayer.LyricRenderer.Abstraction;
using System;
using System.Collections.Generic;
using System.Numerics;

namespace HyPlayer.LyricRenderer.Text;

internal enum LyricGlyphFill { CrossFade, Blend, Sweep }
internal readonly record struct LyricGlyphPaint(LyricGlyphFill Fill, float Highlight);
internal readonly record struct LyricSweep(float Boundary, float Progress, bool RightToLeft, float Left, float Right);

/// <summary>Samples one layer. Reveal owns the paint; any number of effects can contribute motion.</summary>
internal readonly struct LyricGlyphAnimation
{
    private readonly IReadOnlyList<LyricTextToken> _tokens;
    private readonly LyricGlyphFrame _frame;
    private readonly LyricGlyphEffects _effects;
    private readonly bool _wholeLine;
    private readonly bool _useWords;
    private readonly bool _useSweep;

    internal LyricGlyphAnimation(LyricTextLayoutSnapshot layout, RenderContext context, LyricTextLayer layer,
        float? tailFocus = null)
    {
        var settings = context.Settings.Focused;
        _tokens = layout.Tokens;
        _frame = LyricGlyphFrame.From(layout, settings, context.PreciseLyricTime, layer, tailFocus);
        _effects = context.GlyphEffects;
        _wholeLine = layer == LyricTextLayer.Transliteration &&
            (settings.Transliteration == TransliterationProgressMode.WholeLine || !context.Effects.TransliterationScanning);
        _useWords = layout.HasRealWords || settings.UntimedHighlight == UntimedHighlightMode.InferWords;
        _useSweep = !_wholeLine && _useWords && tailFocus is null &&
            settings.RevealMode == HighlightRevealMode.RectangleClip;
    }

    internal LyricGlyphPose Sample(LyricGlyphCluster cluster, out LyricGlyphPaint paint)
    {
        var index = cluster.TokenStartIndex;
        var token = (uint)index < (uint)_tokens.Count ? _tokens[index] : null;
        var glyph = new LyricGlyphSample(cluster.LayerClusterIndex, cluster.LayerClusterCount,
            token is null ? -1 : index, cluster.TokenClusterIndex, cluster.TokenClusterCount,
            token?.StartTime ?? _frame.LineStartMs, token?.EndTime ?? _frame.LineEndMs,
            new Vector2((cluster.VisualLeft + cluster.VisualRight) / 2, (cluster.VisualTop + cluster.VisualBottom) / 2),
            cluster.BaseState.FontSize);
        paint = SamplePaint(glyph);
        return _effects.Sample(_frame, glyph);
    }

    private LyricGlyphPaint SamplePaint(in LyricGlyphSample glyph)
    {
        var settings = _frame.Settings;
        var focus = _frame.Focus;
        // A releasing line blends the two colors once. Active words cross-fade two glyph runs.
        var fill = _frame.TailFocus.HasValue ? LyricGlyphFill.Blend : LyricGlyphFill.CrossFade;
        if (_wholeLine || !_useWords || !glyph.HasToken || focus <= 0)
        {
            var highlighted = _wholeLine || settings.UntimedHighlight == UntimedHighlightMode.WholeLine;
            return new(fill, highlighted ? focus : 0);
        }

        if (_useSweep) return new(LyricGlyphFill.Sweep, 0);
        var progress = GetRevealWordProgress(_frame.TimeMs, glyph.StartMs, glyph.EndMs, settings.RevealTimeOffsetMs);
        var highlight = FocusedTextProgress.GetRevealProgress(settings.RevealMode, progress,
            glyph.IndexInToken, glyph.CountInToken);
        return new(fill, highlight * focus);
    }

    internal LineSweep SampleLine(DirectLyricVisualLine line) =>
        _useSweep ? new(line, _frame.TimeMs, _frame.Settings.RevealTimeOffsetMs) : default;

    // Sample the continuous edge once per visual line. Mixed-direction runs use their own span.
    internal readonly struct LineSweep
    {
        private readonly DirectLyricVisualLine _line;
        private readonly double _time;
        private readonly FocusedLineRevealSample _sample;

        internal LineSweep(DirectLyricVisualLine line, double time, float offset)
        {
            _line = line;
            var timeline = line.Timeline;
            _time = AdjustLineRevealTime(time, timeline.StartTimeMs, timeline.EndTimeMs, offset);
            _sample = timeline.SampleSmooth(_time);
        }

        internal LyricSweep At(int index)
        {
            var timeline = _line.Timeline;
            if (timeline.IsSpatiallyMonotone)
                return new(_sample.Position, _sample.Progress, timeline.IsRightToLeft, timeline.Left, timeline.Right);

            var span = timeline.Spans[_line.SpanIndexes[index - _line.Start]];
            var sample = timeline.SampleSpan(span, _time);
            return new(sample.Position, sample.Progress, span.Trailing < span.Leading,
                Math.Min(span.Leading, span.Trailing), Math.Max(span.Leading, span.Trailing));
        }
    }

    private static float GetRevealWordProgress(double time, long start, long end, float offset)
    {
        var adjustedStart = offset < 0 ? start - (double)offset : start;
        var adjustedEnd = offset > 0 ? end - (double)offset : end;
        return adjustedEnd <= adjustedStart ? time >= adjustedEnd ? 1 : 0 : (float)Math.Clamp((time - adjustedStart) / (adjustedEnd - adjustedStart), 0, 1);
    }

    private static double AdjustLineRevealTime(double timeMs, long startMs, long endMs, float offset)
    {
        if (endMs <= startMs) return timeMs;
        var adjustedStart = offset < 0 ? startMs - (double)offset : startMs;
        var adjustedEnd = offset > 0 ? endMs - (double)offset : endMs;
        if (adjustedEnd <= adjustedStart) return timeMs >= adjustedEnd ? endMs : startMs;
        var progress = Math.Clamp((timeMs - adjustedStart) / (adjustedEnd - adjustedStart), 0, 1);
        return startMs + (endMs - startMs) * progress;
    }
}
