#nullable enable

using HyPlayer.LyricRenderer.Abstraction;
using HyPlayer.LyricRenderer.Abstraction.Render;
using HyPlayer.LyricRenderer.Animator;
using HyPlayer.LyricRenderer.Animator.EaseFunctions;
using HyPlayer.LyricRenderer.Text;
using HyPlayer.LyricRenderer.Native;
using HyPlayer.UI.Effects;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Text;
using System;
using System.Collections.Generic;
using Windows.Foundation;
using Windows.UI;
using Windows.UI.Xaml.Media.Animation;

namespace HyPlayer.LyricRenderer.LyricLineRenderers;

public partial class TextRenderingLyricLine : RenderingLyricLine
{
    private readonly ILyricTextLayouter _layouter;
    private FocusedLyricTextRenderer? _focusedTextRenderer;
    private FocusedLyricTextRenderer FocusedRenderer => _focusedTextRenderer ??= new();
    private float _stableWidth = float.PositiveInfinity;

    internal bool CanVirtualize => _layouter is Win2DLyricTextLayouter;
    internal bool HasLayout => _layout is not null;
    private CanvasCommandList? _idleLineCache;
    private Recording? _recording;

    private readonly record struct ContentKey(double Time, int Phase, bool Active, float Focus, Color Color,
        bool Translation, bool Transliteration, bool Scan, FocusedTextSettings Settings, LyricGlyphEffects Effects);
    private sealed record Recording(ContentKey Key, CanvasCommandList Image);

    private LyricTextLayoutSnapshot? _layout;
    private int _planFailures;
    private bool _wasActive;
    private bool _tail;
    private float _tailFocus;
    private LyricScalarTransition _focusTransition;

    public TextRenderingLyricLine()
        : this(new Win2DLyricTextLayouter())
    {
    }

    public TextRenderingLyricLine(
        ILyricTextLayouter layouter)
    {
        ArgumentNullException.ThrowIfNull(layouter);
        _layouter = layouter;
    }

    public const float TextPadding = 16;
    public const float LiftAmount = 3;
    private const float FocusFadeDurationMs = 300;

    public string? Text { get; set; }
    public override bool IsTextLine => true;
    internal int LastFrameGlyphRunCount => _focusedTextRenderer?.LastFrameGlyphRunCount ?? 0;
    public List<LyricTextToken> Tokens { get; set; } = [];
    public string? Transliteration { get; set; }
    public string? Translation { get; set; }
    public EaseFunctionBase EaseFunction { get; set; } = new CustomCircleEase { EasingMode = EasingMode.EaseOut };


    protected override bool RenderCore(CanvasDrawingSession session, RenderContext context)
    {
        if (_layout is null) return true;
        if (IsActive || _tail) DrawAnimated(session, _layout, context);
        else DrawIdle(session, _layout);
        return true;
    }

    private protected override bool RecordContent(CanvasDrawingSession parent, CanvasCommandList recording,
        RenderContext context)
    {
        // Keep virtual RenderCore dispatch for specialized line types.
        if (GetType() != typeof(TextRenderingLyricLine) || _layout is null || (!IsActive && !_tail))
            return base.RecordContent(parent, recording, context);

        using var pass = new GlyphRecording(parent, recording, context.TextParameters);
        DrawAnimated(pass.Target, _layout, context);
        return true;
    }

    private void DrawAnimated(GlyphTarget target, LyricTextLayoutSnapshot layout, RenderContext context)
    {
        var focusColor = TypographySelector(static t => t?.FocusingColor, context)!.Value;
        if (IsActive) FocusedRenderer.Render(target, layout, context, focusColor);
        else FocusedRenderer.RenderTail(target, layout, context, _tailFocus, focusColor);
    }

    private static void DrawIdle(CanvasDrawingSession session, LyricTextLayoutSnapshot layout, bool flatten = false)
    {
        if (layout.HasStaticContent) session.DrawImage(layout.StaticPersistCache, 0, 0, layout.SizePixelRect, 1);
        DrawLayer(LyricTextLayer.Transliteration, layout.TransliterationLayout, 0, layout.DrawingOffsetY);
        DrawLayer(LyricTextLayer.Lyric, layout.TextLayout, layout.TextRenderActualTop, 0);
        DrawLayer(LyricTextLayer.Translation, layout.TranslationLayout, layout.TranslationRenderActualTop, 0);

        void DrawLayer(LyricTextLayer layer, CanvasTextLayout? text, float top, float textTop)
        {
            if (text is null) return;
            var size = layout.SizePixelRect;
            // Preserve the existing fractional positioning and bitmap sampling. Integral
            // command-list layers can be drawn straight into the combined idle list.
            if (!flatten || !layout.CanFlatten(top))
            {
                layout.DrawLayerImage(session, layer, top);
                return;
            }

            using var clip = session.CreateLayer(1, new Rect(size.X, size.Y + top, size.Width, size.Height));
            session.DrawTextLayout(text, layout.DrawOffsetX, top + textTop, layout.IdleColor);
        }
    }

    protected override void PrepareVisual(CanvasDrawingSession session, RenderContext context)
    {
        if (_layout is null) return;
        if (context.IsPlaying && _recording?.Key.Phase == -1) ReleaseRecording();
        var focus = _focusTransition.Update(IsActive ? 1 : 0, context.CurrentLyricTime,
            IsActive ? 0 : FocusFadeDurationMs, context.IsSeek);
        if (IsActive)
        {
            PrepareAnimation(session, _layout);
            return;
        }

        _tailFocus = focus > 0.001f ? focus : 0;
        var tail = _tailFocus > 0 || HasTail(_layout, context);
        if (tail && _layout.NeedsAnimationPlan)
        {
            PrepareAnimation(session, _layout);
            // Binding can exclude a provisional group made entirely of whitespace.
            tail = _tailFocus > 0 || HasTail(_layout, context);
        }

        if (!tail)
        {
            ReleaseRecording();
            if (_tail) _focusedTextRenderer?.Dispose();
        }
        _tail = tail;
    }

    private void PrepareAnimation(CanvasDrawingSession session, LyricTextLayoutSnapshot layout)
    {
        if (!layout.NeedsAnimationPlan || _planFailures >= 2) return;
        try
        {
            layout.EnsureAnimationPlan(session);
        }
        catch (Exception error)
        {
            // The idle image is already complete. Keep it visible and retry once
            // instead of aborting the entire frame on a deferred shaping failure.
            _planFailures++;
            System.Diagnostics.Debug.WriteLine($"Lyric animation {RuntimeIndex} failed (0x{error.HResult:X8}).");
        }
    }

    private static bool HasTail(LyricTextLayoutSnapshot layout, RenderContext context) =>
        context.GlyphEffects.KeepsTailAlive(LyricGlyphFrame.From(layout, context.Settings.Focused,
            context.PreciseLyricTime, LyricTextLayer.Lyric, 0));

    private bool TryGetPlaybackPhase(RenderContext context, out int phase)
    {
        // Only built-in effects have known time-invariant intervals.
        phase = 0;
        if (!ReferenceEquals(context.GlyphEffects, LyricGlyphEffects.Default)) return false;
        if (!IsActive)
            return _tailFocus == 0 && _layout!.Emphasis is { } emphasis &&
                   emphasis.TryGetSettledPhase(context.PreciseLyricTime, out phase);

        var settings = context.Settings.Focused;
        return !_layout!.HasRealWords && !settings.InferWords &&
               (!settings.LiftEnabled || settings.UntimedLift == UntimedLiftMode.DoNotLift);
    }

    // Only reuse content on the path which would already record a command list.
    // Scrolling, scale, blur and opacity remain live in the outer line renderer.
    protected override bool TryGetRecordedImage(CanvasDrawingSession session, RenderContext context,
        out ICanvasImage image)
    {
        image = null!;
        if (_layout is null || (!IsActive && !_tail)) return false;
        var phase = -1;
        if (context.IsPlaying && !TryGetPlaybackPhase(context, out phase))
        {
            ReleaseRecording();
            return false;
        }

        var time = context.IsPlaying ? 0 : context.PreciseLyricTime;
        var key = new ContentKey(time, phase, IsActive, IsActive ? 1 : _tailFocus,
            TypographySelector(static t => t?.FocusingColor, context)!.Value,
            context.EnableTranslation, context.EnableTransliteration, context.Effects.TransliterationScanning,
            context.Settings.Focused, context.GlyphEffects);
        if (_recording is null || _recording.Key != key)
        {
            ReleaseRecording();
            var recording = new CanvasCommandList(session);
            try
            {
                RecordContent(session, recording, context);
            }
            catch
            {
                recording.Dispose();
                throw;
            }
            _recording = new Recording(key, recording);
        }

        image = _recording.Image;
        return true;
    }

    private void ReleaseRecording()
    {
        _recording?.Image.Dispose();
        _recording = null;
    }

    protected override bool TryGetStaticSourceImage(
        CanvasDrawingSession session,
        RenderContext context,
        out ICanvasImage image)
    {
        if (_layout is not null && (_layout.NeedsAnimationPlan || (!IsActive && !_tail)))
        {
            image = _idleLineCache ??= CreateIdleLineCache(session, _layout);
            return true;
        }

        image = null!;
        return false;
    }

    protected override void OnRenderingChanged(bool rendering)
    {
        if (!rendering) ReleaseVisuals(keepIdle: _layout?.CacheRenderTarget == false);
    }

    private void ReleaseVisuals(bool keepIdle = false)
    {
        ReleaseRecording();
        ReleaseDrawingResources();
        _focusTransition = default;
        _focusedTextRenderer?.Dispose();
        _focusedTextRenderer = null;
        if (!keepIdle)
        {
            _idleLineCache?.Dispose();
            _idleLineCache = null;
        }
        _layout?.ReleaseTransientImages();
    }

    protected override void OnKeyFrameCore(CanvasDrawingSession session, RenderContext context)
    {
        if (_wasActive && !IsActive)
        {
            if (Hidden) _focusedTextRenderer?.Dispose();
            else _tail = true;
        }
        _wasActive = IsActive;
    }

    public override void OnRenderSizeChanged(CanvasDrawingSession session, RenderContext context)
    {
        if (HiddenOnBlur && !IsActive)
        {
            Hidden = true;
        }

        if (!KeepsLayoutAt(context.ItemWidth - TextPadding)) OnTypographyChanged(session, context);
    }

    internal bool KeepsLayoutAt(float requestedWidth) => requestedWidth >= _stableWidth;

    // Geometry remains valid for rolling, scroll limits and hit testing after eviction.
    internal void MeasureOffscreen(CanvasDrawingSession session, RenderContext context, bool sizeOnly)
    {
        if (sizeOnly && KeepsLayoutAt(context.ItemWidth - TextPadding)) return;
        var size = Win2DLyricTextLayouter.Measure(CreateRequest(session, context));
        RenderingHeight = size.Height;
        RenderingWidth = size.Width;
        _stableWidth = size.StableWidth;
    }

    private LyricTextLayoutRequest CreateRequest(CanvasDrawingSession session, RenderContext context) =>
        new()
        {
            Session = session,
            Context = context,
            Typography = Typography ?? context.PreferTypography,
            Text = Text ?? string.Empty,
            Tokens = Tokens,
            LineStartTime = StartTime,
            LineEndTime = EndTime,
            Translation = Translation,
            Transliteration = Transliteration,
            DeferAnimation = !IsActive && CanVirtualize && LyricLayoutQueue.UsesVirtualization(context),
            HiddenOnBlur = HiddenOnBlur,
            TextPadding = TextPadding,
            LiftAmount = LiftAmount,
            IdleColor = TypographySelector(static t => t?.IdleColor, context)!.Value,
            FocusingColor = TypographySelector(static t => t?.FocusingColor, context)!.Value,
            CanvasHeight = context.ViewHeight,
            Alignment = TypographySelector(static t => t?.Alignment, context)!.Value,
            LyricFontSize = TypographySelector(static t => t?.LyricFontSize, context)!.Value,
            TranslationFontSize = TypographySelector(static t => t?.TranslationFontSize, context)!.Value,
            TransliterationFontSize = TypographySelector(static t => t?.TransliterationFontSize, context)!.Value,
            FontFamily = TypographySelector(static t => t?.Font, context)
        };

    public override void OnTypographyChanged(CanvasDrawingSession session, RenderContext context)
    {
        var replacement = _layouter.CreateLayout(CreateRequest(session, context));

        // In command mode this list replaces separate integral layers. Record once
        // under the layout budget instead of re-recording text on every re-entry.
        CanvasCommandList? idle = null;
        try
        {
            if (!replacement.CacheRenderTarget) idle = CreateIdleLineCache(session, replacement);
        }
        catch
        {
            replacement.Dispose();
            throw;
        }

        ReleaseVisuals();
        _layout?.Dispose();
        _layout = replacement;
        _planFailures = 0;
        _stableWidth = replacement.StableMinimumWidth;
        _idleLineCache = idle;
        RenderingHeight = _layout.RenderingHeight;
        RenderingWidth = _layout.RenderingWidth;
    }

    private static CanvasCommandList CreateIdleLineCache(
        CanvasDrawingSession session,
        LyricTextLayoutSnapshot layout)
    {
        var cache = new CanvasCommandList(session);
        try
        {
            using var idleSession = cache.CreateDrawingSession();
            idleSession.TextRenderingParameters = layout.TextParameters;
            DrawIdle(idleSession, layout, flatten: true);
            return cache;
        }
        catch
        {
            cache.Dispose();
            throw;
        }
    }

    internal void EvictLayout()
    {
        ReleaseVisuals();
        _layout?.Dispose();
        _layout = null;
    }

    public override void Dispose() => EvictLayout();
}
