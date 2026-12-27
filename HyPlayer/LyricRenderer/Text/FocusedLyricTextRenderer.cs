#nullable enable
using HyPlayer.LyricRenderer.Abstraction;
using HyPlayer.LyricRenderer.Native;
using HyPlayer.UI.Effects;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Brushes;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.Graphics.Canvas.Text;
using System;
using System.Collections.Generic;
using System.Numerics;
using Windows.Foundation;
using Windows.UI;

namespace HyPlayer.LyricRenderer.Text;

/// <summary>Draws cached glyph runs directly with shared brushes and numeric motion.</summary>
public sealed class FocusedLyricTextRenderer : IDisposable
{
    private CanvasSolidColorBrush? _solid;
    private CanvasLinearGradientBrush? _highlight;
    private CanvasLinearGradientBrush? _pending;
    private LyricTextLayoutSnapshot? _brushLayout;
    private Color _solidColor;
    private Color _focusColor;
    private float _rampStart = float.NaN;
    private float _rampEnd = float.NaN;
    private Dictionary<LyricGlyphCluster, GlyphGlow>? _glows;
    private GlyphRunBuffers? _buffers;
    private int _runGlyphCount;
    private LyricGlyphCluster? _runFirst;
    private LyricGlyphCluster? _runLast;
    private int _runLength;
    private Color _runColor;
    private Vector2 _runOffset;

    internal int LastFrameGlyphRunCount { get; private set; }

    private readonly record struct GlyphGlow(ShadowEffect Effect, CanvasCommandList Glyphs);

    /// <summary>Draws all three text layers. Translation remains independent of the scan.</summary>
    public void Render(CanvasDrawingSession session, LyricTextLayoutSnapshot layout, RenderContext context) =>
        Render(session, layout, context, layout.FocusingColor);

    internal void Render(GlyphTarget session, LyricTextLayoutSnapshot layout, RenderContext context,
        Color focusColor)
    {
        EnsureBrushes(session.Resources, layout, focusColor);
        LastFrameGlyphRunCount = 0;
        if (layout.HasStaticContent) session.DrawImage(layout.StaticPersistCache, 0, 0, layout.SizePixelRect);
        DrawLayer(session, layout, context, LyricTextLayer.Lyric);
        if (context.EnableTransliteration)
            DrawLayer(session, layout, context, LyricTextLayer.Transliteration);
        if (context.EnableTranslation && layout.TranslationLayout is not null)
            session.DrawImage(layout.GetLayerImage(session.Resources, LyricTextLayer.Translation), 0,
                layout.TranslationRenderActualTop, layout.SizePixelRect);
    }

    private void EnsureBrushes(CanvasDrawingSession session, LyricTextLayoutSnapshot layout, Color focusColor)
    {
        if (ReferenceEquals(layout, _brushLayout) && focusColor == _focusColor) return;
        Dispose();
        _focusColor = focusColor;
        _solid = new CanvasSolidColorBrush(session, layout.IdleColor);
        _solidColor = layout.IdleColor;
        _highlight = CreateGradient(session, _focusColor, true);
        _pending = CreateGradient(session, layout.IdleColor, false);
        _brushLayout = layout;
    }

    private static CanvasLinearGradientBrush CreateGradient(CanvasDrawingSession session, Color color, bool highlighted)
    {
        // Clamp supplies the old five-stop mask's two constant outer regions.
        Color At(float alpha) => Color.FromArgb((byte)Math.Round(color.A * alpha), color.R, color.G, color.B);
        return new CanvasLinearGradientBrush(session,
        [
            new CanvasGradientStop { Position = 0, Color = At(highlighted ? 1 : 0) },
            new CanvasGradientStop { Position = 0.5f, Color = At(highlighted ? 0.0625f : 0.9375f) },
            new CanvasGradientStop { Position = 1, Color = At(highlighted ? 0 : 1) }
        ]);
    }

    private void DrawLayer(GlyphTarget session, LyricTextLayoutSnapshot layout, RenderContext context,
        LyricTextLayer layer, float? tailFocus = null)
    {
        _buffers = context.GlyphBuffers;
        var main = layer == LyricTextLayer.Lyric;
        var clusters = main ? layout.LyricGlyphClusters : layout.TransliterationGlyphClusters;
        var lines = main ? layout.LyricVisualLines : layout.TransliterationVisualLines;
        var animation = new LyricGlyphAnimation(layout, context, layer, tailFocus);
        var feather = context.Settings.Focused.FeatherDip;
        var baseTransform = session.BaseTransform;
        foreach (var line in lines)
        {
            var sweep = animation.SampleLine(line);
            for (var index = line.Start; index < line.End; index++)
            {
                var cluster = clusters[index];
                var pose = animation.Sample(cluster, out var paint);
                if (pose.Opacity <= 0) continue;

                // Baseline shifts stay on the direct, batchable path. All other local effects
                // share one transform and (only for fractional opacity) one opacity layer.
                var origin = cluster.BaseState.Origin - new Vector2(0, pose.Lift);
                if (pose.Transform.IsIdentity && !pose.HasGlow && pose.Opacity >= 1)
                {
                    PaintGlyph(session, cluster, origin, layout, paint, sweep, feather);
                    continue;
                }

                FlushSolid(session);
                try
                {
                    session.SetTransform(pose.Transform * baseTransform);
                    using var fade = pose.Opacity < 1 ? session.PushLayer(pose.Opacity) : default;
                    if (pose.HasGlow) DrawGlyphGlow(session, cluster, pose);
                    PaintGlyph(session, cluster, origin, layout, paint, sweep, feather);
                    FlushSolid(session);
                }
                finally
                {
                    session.SetTransform(baseTransform);
                }
            }
        }
        FlushSolid(session);
    }

    private void PaintGlyph(GlyphTarget session, LyricGlyphCluster cluster, Vector2 origin,
        LyricTextLayoutSnapshot layout, LyricGlyphPaint paint, in LyricGlyphAnimation.LineSweep sweep, float feather)
    {
        switch (paint.Fill)
        {
            case LyricGlyphFill.Sweep:
                var edge = sweep.At(cluster.LayerClusterIndex);
                DrawReveal(session, cluster, origin, layout, edge.Boundary, edge.Progress,
                    edge.RightToLeft, edge.Left, edge.Right, feather);
                break;
            case LyricGlyphFill.Blend:
                DrawSolid(session, cluster, origin, Blend(layout.IdleColor, _focusColor, paint.Highlight));
                break;
            case LyricGlyphFill.CrossFade:
                DrawHighlight(session, cluster, origin, layout, paint.Highlight);
                break;
        }
    }

    private void DrawHighlight(GlyphTarget session, LyricGlyphCluster cluster, Vector2 origin,
        LyricTextLayoutSnapshot layout, float progress)
    {
        if (progress <= 0 || progress >= 1)
        {
            DrawSolid(session, cluster, origin, progress <= 0 ? layout.IdleColor : _focusColor);
            return;
        }

        FlushSolid(session);
        LastFrameGlyphRunCount += 2;
        try
        {
            SetSolidColor(layout.IdleColor);
            _solid!.Opacity = 1 - progress;
            DrawGlyphRun(session, cluster.BaseState, origin, _solid);
            SetSolidColor(_focusColor);
            _solid.Opacity = progress;
            DrawGlyphRun(session, cluster.BaseState, origin, _solid);
        }
        finally
        {
            _solid!.Opacity = 1;
        }
    }

    internal void RenderTail(GlyphTarget session, LyricTextLayoutSnapshot layout, RenderContext context,
        float focus, Color focusColor)
    {
        EnsureBrushes(session.Resources, layout, focusColor);
        LastFrameGlyphRunCount = 0;
        if (layout.HasStaticContent) session.DrawImage(layout.StaticPersistCache, 0, 0, layout.SizePixelRect);
        focus = focus > 0.001f ? Math.Min(focus, 1) : 0;
        if (focus > 0 && context.EnableTransliteration && layout.TransliterationGlyphClusters.Count > 0)
            DrawLayer(session, layout, context, LyricTextLayer.Transliteration, focus);
        else if (layout.TransliterationLayout is not null)
            session.DrawImage(layout.GetLayerImage(session.Resources, LyricTextLayer.Transliteration), 0, 0, layout.SizePixelRect);
        DrawLayer(session, layout, context, LyricTextLayer.Lyric, focus);
        if (layout.TranslationLayout is not null)
            session.DrawImage(layout.GetLayerImage(session.Resources, LyricTextLayer.Translation), 0,
                layout.TranslationRenderActualTop, layout.SizePixelRect);
    }

    internal static Color Blend(Color from, Color to, float amount)
    {
        if (amount <= 0) return from;
        if (amount >= 1) return to;
        var alpha = from.A + (to.A - from.A) * amount;
        if (alpha <= 0) return Color.FromArgb(0, to.R, to.G, to.B);
        return Color.FromArgb(
            (byte)MathF.Round(alpha),
            BlendChannel(from.R, from.A, to.R, to.A, amount, alpha),
            BlendChannel(from.G, from.A, to.G, to.A, amount, alpha),
            BlendChannel(from.B, from.A, to.B, to.A, amount, alpha));
    }

    private static byte BlendChannel(byte from, byte fromAlpha, byte to, byte toAlpha, float amount, float alpha)
    {
        var start = from * (float)fromAlpha;
        var end = to * (float)toAlpha;
        return (byte)Math.Clamp(MathF.Round((start + (end - start) * amount) / alpha), 0, 255);
    }

    private void DrawGlyphGlow(GlyphTarget session, LyricGlyphCluster cluster, in LyricGlyphPose pose)
    {
        var color = _focusColor;
        _glows ??= [];
        ShadowEffect glow;
        if (_glows.TryGetValue(cluster, out var cached))
        {
            glow = cached.Effect;
        }
        else
        {
            var glyphs = new CanvasCommandList(session.Resources);
            try
            {
                using var pass = new GlyphRecording(session.Resources, glyphs, _brushLayout!.TextParameters);
                SetSolidColor(color);
                DrawGlyphRun(pass.Target, cluster.BaseState, cluster.BaseState.Origin, _solid!);
            }
            catch
            {
                glyphs.Dispose();
                throw;
            }

            glow = new ShadowEffect { Source = glyphs };
            _glows.Add(cluster, new GlyphGlow(glow, glyphs));
        }
        glow.BlurAmount = pose.GlowRadius / 2;
        glow.ShadowColor = Color.FromArgb((byte)(Math.Clamp(pose.GlowOpacity, 0, 1) * 255), color.R, color.G, color.B);
        session.DrawImage(glow, 0, -pose.Lift);
    }

    private void DrawReveal(GlyphTarget session, LyricGlyphCluster cluster, Vector2 origin,
        LyricTextLayoutSnapshot layout, float boundary, float progress, bool rtl, float left, float right, float feather)
    {
        if (progress <= 0) { DrawSolid(session, cluster, origin, layout.IdleColor); return; }
        if (progress >= 1) { DrawSolid(session, cluster, origin, _focusColor); return; }
        feather = Math.Min(feather, Math.Max(rtl ? right - boundary : boundary - left, 0));
        var rampEnd = rtl ? Math.Max(left, boundary - feather) : Math.Min(right, boundary + feather);
        var rampLeft = Math.Min(boundary, rampEnd);
        var rampRight = Math.Max(boundary, rampEnd);
        if (rtl ? cluster.VisualLeft >= rampRight : cluster.VisualRight <= rampLeft)
        { DrawSolid(session, cluster, origin, _focusColor); return; }
        if (rtl ? cluster.VisualRight <= rampLeft : cluster.VisualLeft >= rampRight)
        { DrawSolid(session, cluster, origin, layout.IdleColor); return; }
        if (feather <= 0 || Math.Abs(rampEnd - boundary) < 0.001f)
        {
            DrawClipped(session, cluster, origin, layout.IdleColor, boundary, !rtl, layout.RenderingHeight);
            DrawClipped(session, cluster, origin, _focusColor, boundary, rtl, layout.RenderingHeight);
            return;
        }
        if (_rampStart != boundary || _rampEnd != rampEnd)
        {
            _highlight!.StartPoint = _pending!.StartPoint = new(boundary, 0);
            _highlight.EndPoint = _pending.EndPoint = new(rampEnd, 0);
            _rampStart = boundary;
            _rampEnd = rampEnd;
        }
        FlushSolid(session);
        LastFrameGlyphRunCount += 2;
        DrawGlyphRun(session, cluster.BaseState, origin, _pending!);
        DrawGlyphRun(session, cluster.BaseState, origin, _highlight!);
    }

    private void DrawSolid(GlyphTarget session, LyricGlyphCluster cluster, Vector2 origin, Color color)
    {
        var offset = origin - cluster.BaseState.Origin;
        if (_runLast is { } last && cluster.ContinuesRun && cluster.Layer == last.Layer &&
            cluster.LayerClusterIndex == last.LayerClusterIndex + 1 && color == _runColor && offset == _runOffset)
        {
            _runLast = cluster;
            _runGlyphCount += cluster.BaseState.Glyphs.Length;
            _runLength++;
            return;
        }

        FlushSolid(session);
        _runFirst = _runLast = cluster;
        _runGlyphCount = cluster.BaseState.Glyphs.Length;
        _runLength = 1;
        _runColor = color;
        _runOffset = offset;
    }

    private void FlushSolid(GlyphTarget session)
    {
        if (_runFirst is not { } first) return;
        var length = _runLength;
        _runFirst = _runLast = null;
        _runLength = 0;
        SetSolidColor(_runColor);
        LastFrameGlyphRunCount++;
        var state = first.BaseState;
        if (length == 1)
        {
            DrawGlyphRun(session, state, state.Origin + _runOffset, _solid!);
            return;
        }

        GlyphSubmission.Draw(session, state.FontFace, state.FontSize, MergedGlyphs(first, length),
            _runGlyphCount, state.Origin + _runOffset, state.IsSideways, state.BidiLevel, _solid!, state.MeasuringMode);
    }

    private CanvasGlyph[] MergedGlyphs(LyricGlyphCluster first, int length)
    {
        var merged = _buffers!.GetForDraw(_runGlyphCount);
        var clusters = first.Layer == LyricTextLayer.Transliteration
            ? _brushLayout!.TransliterationGlyphClusters
            : _brushLayout!.LyricGlyphClusters;
        var position = 0;
        for (var index = 0; index < length; index++)
        {
            var glyphs = clusters[first.LayerClusterIndex + index].BaseState.Glyphs;
            if (glyphs.Length == 1) merged[position] = glyphs[0];
            else Array.Copy(glyphs, 0, merged, position, glyphs.Length);
            position += glyphs.Length;
        }

        return merged;
    }

    private void SetSolidColor(Color color)
    {
        if (_solidColor == color) return;
        _solid!.Color = color;
        _solidColor = color;
    }

    private void DrawClipped(GlyphTarget session, LyricGlyphCluster cluster, Vector2 origin,
        Color color, float boundary, bool rtl, float height)
    {
        var clip = new Rect(rtl ? boundary : -10000, -height, rtl ? 10000 : Math.Max(0, boundary + 10000), height * 3);
        FlushSolid(session);
        using var layer = session.PushLayer(1, clip);
        DrawSolid(session, cluster, origin, color);
        FlushSolid(session);
    }

    internal static void DrawGlyphRun(GlyphTarget session, LyricGlyphDrawState state, Vector2 origin, ICanvasBrush brush) =>
        GlyphSubmission.Draw(session, state.FontFace, state.FontSize, state.Glyphs, state.Glyphs.Length, origin, state.IsSideways,
            state.BidiLevel, brush, state.MeasuringMode);

    /// <summary>Releases device brushes; the next draw creates them for the current layout.</summary>
    public void Dispose()
    {
        _solid?.Dispose(); _solid = null;
        _highlight?.Dispose(); _highlight = null;
        _pending?.Dispose(); _pending = null;
        if (_glows is not null)
        {
            foreach (var glow in _glows.Values)
            {
                glow.Effect?.Dispose();
                glow.Glyphs?.Dispose();
            }
            _glows = null;
        }
        _brushLayout = null;
        _buffers = null;
        _runFirst = _runLast = null;
        _runLength = 0;
        _rampStart = _rampEnd = float.NaN;
    }
    internal static FocusedRevealClip? GetLineVectorContributionClip(
        float clusterLeft,
        float clusterRight,
        float boundary,
        bool highlighted,
        bool isRightToLeft,
        float renderingHeight)
    {
        clusterRight = Math.Max(clusterRight, clusterLeft);
        var visibleLeft = highlighted == isRightToLeft ? boundary : clusterLeft;
        var visibleRight = highlighted == isRightToLeft ? clusterRight : boundary;
        visibleLeft = Math.Clamp(visibleLeft, clusterLeft, clusterRight);
        visibleRight = Math.Clamp(visibleRight, clusterLeft, clusterRight);
        if (visibleLeft <= clusterLeft && visibleRight >= clusterRight) return null;
        var height = Math.Max(renderingHeight, 1);
        return new FocusedRevealClip(visibleLeft, -height, Math.Max(visibleRight - visibleLeft, 0), height * 3);
    }

    internal static RectangleMaskPlan CreateRectangleMaskPlan(
        float reveal,
        bool highlighted,
        bool isRightToLeft,
        float feather,
        float width)
    {
        if (highlighted && reveal >= 1 || !highlighted && reveal <= 0)
            return new RectangleMaskPlan(1, 0, 0, 0, 1, 1, 1, 1, 1);
        if (highlighted && reveal <= 0 || !highlighted && reveal >= 1)
            return new RectangleMaskPlan(0, 0, 0, 0, 0, 0, 0, 0, 0);

        var boundaryProgress = Math.Clamp(reveal, 0, 1);
        var normalizedFeather = Math.Max(feather, 0) / Math.Max(width, 0.001f);
        // The timeline position is the fully highlighted edge. Feathering leads that
        // edge and may spill into the next token; it must never pull the solid edge
        // back inside the token that has just completed.
        var rampStart = boundaryProgress;
        // Contract the feather at the line end. Raising the opacity of the
        // entire remaining line would light its final glyphs before the scan.
        var rampEnd = Math.Min(1, boundaryProgress + normalizedFeather);
        var rampMiddle = (rampStart + rampEnd) / 2;
        var firstStop = isRightToLeft
            ? 1 - Math.Clamp(rampEnd, 0, 1)
            : Math.Clamp(rampStart, 0, 1);
        var middleStop = isRightToLeft
            ? 1 - Math.Clamp(rampMiddle, 0, 1)
            : Math.Clamp(rampMiddle, 0, 1);
        var secondStop = isRightToLeft
            ? 1 - Math.Clamp(rampStart, 0, 1)
            : Math.Clamp(rampEnd, 0, 1);

        float OpacityAt(float position)
        {
            var scanPosition = isRightToLeft ? 1 - position : position;
            var featherOpacity = scanPosition <= rampStart
                ? 1
                : scanPosition >= rampEnd
                    ? 0
                    : MathF.Pow(
                        (rampEnd - scanPosition) / Math.Max(rampEnd - rampStart, float.Epsilon),
                        4f);
            return highlighted ? featherOpacity : 1 - featherOpacity;
        }

        return new RectangleMaskPlan(
            null,
            firstStop,
            middleStop,
            secondStop,
            OpacityAt(0),
            OpacityAt(firstStop),
            OpacityAt(middleStop),
            OpacityAt(secondStop),
            OpacityAt(1));
    }

    internal readonly record struct RectangleMaskPlan(float? ConstantOpacity, float FirstStop, float MiddleStop, float SecondStop, float StartOpacity, float FirstOpacity, float MiddleOpacity, float SecondOpacity, float EndOpacity);
}
