#nullable enable

using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Text;
using System;
using System.Collections.Generic;
using Windows.Foundation;
using Windows.UI;

namespace HyPlayer.LyricRenderer.Text;

public sealed partial class LyricTextLayoutSnapshot : IDisposable
{
    public required string Text { get; init; }
    public required IReadOnlyList<LyricTextToken> Tokens { get; init; }
    // The direct drawing path reads Tokens. Only the source-position resolver
    // needs these parallel arrays, so avoid allocating them for every neighbour.
    private long[]? _tokenStartTimes;
    public long[] TokenStartTimes
    {
        get => _tokenStartTimes ??= Win2DLyricTextLayouter.CreateTokenStartTimes(Tokens);
        init => _tokenStartTimes = value;
    }
    private bool? _sortedTimes;
    public bool TokenStartTimesAreSorted
    {
        get => _sortedTimes ??= Win2DLyricTextLayouter.AreTokenStartTimesSorted(Tokens);
        init => _sortedTimes = value;
    }
    private int[]? _tokenSourceStarts;
    public int[] TokenSourceStarts
    {
        get => _tokenSourceStarts ??= Win2DLyricTextLayouter.CreateTokenSourceStarts(Tokens, static t => t.Text);
        init => _tokenSourceStarts = value;
    }
    private int[]? _transliterationStarts;
    public int[] TransliterationSourceStarts
    {
        get => _transliterationStarts ??= Win2DLyricTextLayouter.CreateTokenSourceStarts(Tokens, static t => t.Transliteration ?? string.Empty);
        init => _transliterationStarts = value;
    }
    public required bool HasRealWords { get; init; }
    public required CanvasTextLayout TextLayout { get; init; }
    public CanvasTextLayout? TranslationLayout { get; init; }
    public CanvasTextLayout? TransliterationLayout { get; init; }
    public ICanvasImage? StaticPersistCache { get; init; }
    public ICanvasImage? DefaultTextPersistCache { get; private set; }
    public ICanvasImage? DefaultTranslationPersistCache { get; private set; }
    public ICanvasImage? DefaultTransliterationPersistCache { get; private set; }
    [System.Diagnostics.CodeAnalysis.MemberNotNullWhen(true, nameof(StaticPersistCache))]
    public bool HasStaticContent => StaticPersistCache is not null;
    internal bool CacheRenderTarget { get; init; }
    internal CanvasTextRenderingParameters? TextParameters { get; init; }
    internal float RasterDpi { get; init; } = 96;
    internal float DrawOffsetX { get; init; }
    public required Rect SizePixelRect { get; init; }
    public required float TextRenderActualTop { get; init; }
    public required float TranslationRenderActualTop { get; init; }
    public required float DrawingOffsetY { get; init; }
    public required float RenderingWidth { get; init; }
    public required float RenderingHeight { get; init; }
    public required float ScalingCenterX { get; init; }
    public float StableMinimumWidth { get; init; } = float.PositiveInfinity;
    public required Windows.UI.Color IdleColor { get; init; }
    public required Windows.UI.Color FocusingColor { get; init; }
    private IReadOnlyList<LyricGlyphCluster> _mainClusters = [];
    private IReadOnlyList<LyricGlyphCluster> _phoneticClusters = [];
    public IReadOnlyList<LyricGlyphCluster> LyricGlyphClusters { get => _mainClusters; init => _mainClusters = value; }
    public IReadOnlyList<LyricGlyphCluster> TransliterationGlyphClusters
    {
        get => _phoneticClusters;
        init => _phoneticClusters = value;
    }

    public bool KeepsLayoutAt(float requestedWidth) => requestedWidth >= StableMinimumWidth;

    internal bool CanFlatten(float top) => !CacheRenderTarget && MathF.Floor(top) == top;

    // Respect explicit full pre-rendering. Command lists only need standalone
    // images for fractional baselines, independently drawn translations and tails.
    internal void PrepareLayerImages(CanvasDrawingSession session)
    {
        try
        {
            if (!CanFlatten(TextRenderActualTop)) GetLayerImage(session, LyricTextLayer.Lyric);
            if (TranslationLayout is not null) GetLayerImage(session, LyricTextLayer.Translation);
            if (CacheRenderTarget && TransliterationLayout is not null)
                GetLayerImage(session, LyricTextLayer.Transliteration);
        }
        catch
        {
            ReleaseLayerImages();
            throw;
        }
    }

    internal void DrawLayerImage(CanvasDrawingSession session, LyricTextLayer layer, float top) =>
        session.DrawImage(GetLayerImage(session, layer), 0, top, SizePixelRect, 1);

    internal ICanvasImage GetLayerImage(CanvasDrawingSession session, LyricTextLayer layer) => layer switch
    {
        LyricTextLayer.Lyric => DefaultTextPersistCache ??= Record(session, TextLayout, 0),
        LyricTextLayer.Transliteration when TransliterationLayout is { } text =>
            DefaultTransliterationPersistCache ??= Record(session, text, DrawingOffsetY),
        LyricTextLayer.Translation when TranslationLayout is { } text =>
            DefaultTranslationPersistCache ??= Record(session, text, 0),
        _ => throw new ArgumentOutOfRangeException(nameof(layer))
    };

    private ICanvasImage Record(CanvasDrawingSession session, CanvasTextLayout text, float top)
    {
        ICanvasImage image = CacheRenderTarget
            ? new CanvasRenderTarget(session, RenderingWidth, RenderingHeight, RasterDpi)
            : new CanvasCommandList(session);
        try
        {
            using var drawing = image is CanvasRenderTarget target
                ? target.CreateDrawingSession() : ((CanvasCommandList)image).CreateDrawingSession();
            drawing.TextRenderingParameters = TextParameters;
            drawing.Clear(Colors.Transparent);
            drawing.DrawTextLayout(text, DrawOffsetX, top, IdleColor);
            return image;
        }
        catch
        {
            image.Dispose();
            throw;
        }
    }

    internal void ReleaseTransientImages()
    {
        if (CacheRenderTarget) return;
        DefaultTransliterationPersistCache?.Dispose();
        DefaultTransliterationPersistCache = null;
    }

    private void ReleaseLayerImages()
    {
        DefaultTextPersistCache?.Dispose();
        DefaultTransliterationPersistCache?.Dispose();
        DefaultTranslationPersistCache?.Dispose();
        DefaultTextPersistCache = DefaultTransliterationPersistCache = DefaultTranslationPersistCache = null;
    }

    public void Dispose()
    {
        ReleaseLayerImages();
        TextLayout.Dispose();
        TranslationLayout?.Dispose();
        TransliterationLayout?.Dispose();
        StaticPersistCache?.Dispose();
    }
}
