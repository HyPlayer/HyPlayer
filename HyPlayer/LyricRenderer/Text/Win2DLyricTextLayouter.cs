#nullable enable

using HyPlayer.LyricRenderer.Abstraction;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Text;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Windows.Foundation;
using Windows.UI.Text;
using Windows.UI.Xaml;

namespace HyPlayer.LyricRenderer.Text;

public sealed class Win2DLyricTextLayouter : ILyricTextLayouter
{
    public LyricTextLayoutSnapshot CreateLayout(LyricTextLayoutRequest request) =>
        CreateLayoutCore(request, false, out _)!;

    internal static (float Width, float Height, float StableWidth) Measure(LyricTextLayoutRequest request)
    {
        CreateLayoutCore(request, true, out var size);
        return size;
    }

    private static LyricTextLayoutSnapshot? CreateLayoutCore(LyricTextLayoutRequest request, bool measureOnly,
        out (float Width, float Height, float StableWidth) size)
    {
        // Inferred tokens partition the existing strings. Measuring the same unbroken
        // source needs no segmentation, timing arrays or transliteration slices.
        var tokens = measureOnly || request.Tokens.Count > 0
            ? request.Tokens
            : request.Context.Settings.Focused.InferWords
                ? InferredLyricWordTokenizer.Infer(
                    request.Text,
                    request.Transliteration,
                    request.LineStartTime,
                    request.LineEndTime)
                : [];
        using var textFormat = CreateTextFormat(
            request.LyricFontSize,
            request.Alignment,
            request.FontFamily,
            FontWeights.SemiBold,
            CanvasWordWrapping.WholeWord);

        var hasTokenTransliteration = request.Context.EnableTransliteration &&
            tokens.Any(static t => !string.IsNullOrEmpty(t.Transliteration));
        var transliterationActual = hasTokenTransliteration
            ? string.Join("", tokens.Select(t => t.Transliteration ?? string.Empty))
            : request.Transliteration;

        CanvasTextLayout? textLayout = null;
        CanvasTextLayout? transliterationLayout = null;
        CanvasTextLayout? translationLayout = null;
        try
        {
            var additionalHeight = 0.0f;
            var requestedWidth = Math.Clamp(request.Context.ItemWidth - request.TextPadding, 0, int.MaxValue);

            if (request.Context.EnableTransliteration && !string.IsNullOrWhiteSpace(transliterationActual))
            {
                using var transliterationFormat = CreateTextFormat(
                    request.TransliterationFontSize,
                    request.Alignment,
                    request.FontFamily,
                    FontWeights.Normal,
                    CanvasWordWrapping.Wrap);
                transliterationLayout = new CanvasTextLayout(
                    request.Session,
                    transliterationActual,
                    transliterationFormat,
                    requestedWidth,
                    request.CanvasHeight);
                additionalHeight += 10;
            }

            if (!string.IsNullOrWhiteSpace(request.Translation) && request.Context.EnableTranslation)
            {
                using var translationFormat = CreateTextFormat(
                    request.TranslationFontSize,
                    request.Alignment,
                    request.FontFamily,
                    FontWeights.Normal,
                    CanvasWordWrapping.Wrap);
                translationLayout = new CanvasTextLayout(
                    request.Session,
                    request.Translation.TrimEnd(),
                    translationFormat,
                    Math.Clamp(request.Context.ItemWidth - request.TextPadding, 10, int.MaxValue),
                    request.CanvasHeight);
            }

            var phoneticBounds = transliterationLayout?.LayoutBounds;
            var translationBounds = translationLayout?.LayoutBounds;
            additionalHeight += (float)(phoneticBounds?.Height ?? 0);
            additionalHeight += (float)(translationBounds?.Height ?? 0);

            var actualText = tokens.Count > 0
                ? string.Join("", tokens.Select(t => t.Text))
                : request.Text;
            var wrappedText = WrapText(request.Session, actualText, textFormat, requestedWidth, request.CanvasHeight,
                out var wrapped, out var measuredWidth);
            textLayout = new CanvasTextLayout(request.Session, wrappedText, textFormat, requestedWidth, request.CanvasHeight);
            var bounds = textLayout.LayoutBounds;
            var stableMinimumWidth = wrapped || textLayout.LineCount != 1 ||
                                     translationLayout is { LineCount: not 1 } ||
                                     transliterationLayout is { LineCount: not 1 }
                ? float.PositiveInfinity
                : MathF.Ceiling((float)Math.Max(
                    Math.Max(measuredWidth, bounds.Width),
                    Math.Max(translationBounds?.Width ?? 0, phoneticBounds?.Width ?? 0))) +
                  StableWidthSlack;
            var renderStartX = (float)Math.Min(bounds.Left,
                Math.Min(phoneticBounds?.Left ?? bounds.Left, translationBounds?.Left ?? bounds.Left));
            var renderEndX = (float)Math.Max(Math.Max(0, bounds.Right),
                Math.Max(phoneticBounds?.Right ?? 0, translationBounds?.Right ?? 0));
            var drawOffsetX = -renderStartX + request.TextPadding;
            var scalingCenterX = GetScalingCenterX(bounds, renderStartX, request.TextPadding, request.Alignment);
            var drawingOffsetY = request.LyricFontSize / 8f;
            var renderingHeight = (float)bounds.Height + drawingOffsetY + additionalHeight;
            var renderingWidth = Math.Max(1, renderEndX - renderStartX + request.TextPadding * 2);
            size = (renderingWidth, renderingHeight, stableMinimumWidth);
            if (measureOnly) return null;

            var textRenderActualTop = drawingOffsetY + (float)(phoneticBounds?.Height ?? 0);
            var translationRenderActualTop = translationLayout is null
                ? 0 : textRenderActualTop + (float)bounds.Height;

            var snapshot = new LyricTextLayoutSnapshot
            {
                Text = actualText,
                Tokens = tokens.ToArray(),
                HasRealWords = tokens.Any(token => !token.IsInferred),
                TextLayout = textLayout,
                TranslationLayout = translationLayout,
                TransliterationLayout = transliterationLayout,
                CacheRenderTarget = request.Context.Effects.CacheRenderTarget,
                TextParameters = request.Context.TextParameters,
                RasterDpi = request.Context.Dpi,
                DrawOffsetX = drawOffsetX,
                SizePixelRect = new Rect(0, 0, renderingWidth, renderingHeight),
                TextRenderActualTop = textRenderActualTop,
                TranslationRenderActualTop = translationRenderActualTop,
                DrawingOffsetY = drawingOffsetY,
                RenderingWidth = renderingWidth,
                RenderingHeight = renderingHeight,
                ScalingCenterX = scalingCenterX,
                StableMinimumWidth = stableMinimumWidth,
                IdleColor = request.IdleColor,
                FocusingColor = request.FocusingColor,
            };
            snapshot.InitializeTiming(request.LineStartTime, request.LineEndTime, wrappedText,
                transliterationActual, hasTokenTransliteration);
            if (!request.DeferAnimation) snapshot.EnsureAnimationPlan(request.Session);
            snapshot.PrepareLayerImages(request.Session);
            // Transfer ownership only after both shaping and recording have succeeded.
            textLayout = translationLayout = transliterationLayout = null;
            return snapshot;
        }
        finally
        {
            textLayout?.Dispose();
            translationLayout?.Dispose();
            transliterationLayout?.Dispose();
        }
    }

    internal static (IReadOnlyList<LyricGlyphCluster> Main, IReadOnlyList<LyricGlyphCluster> Phonetic)
        PrepareAnimatedLayers(CanvasDrawingSession session, LyricTextLayoutSnapshot layout,
            string wrappedText, string? transliterationActual, bool hasTokenTransliteration)
    {
        var tokens = layout.Tokens;
        // Glyph bounds depend on both DPI and transform. Measure in local coordinates
        // at the layer DPI, borrowing the host session only when the DPI matches.
        var bitmap = layout.CacheRenderTarget;
        var needsScratch = session.Dpi != (bitmap ? layout.RasterDpi : 96);
        using var commands = needsScratch && !bitmap ? new CanvasCommandList(session) : null;
        using var target = needsScratch && bitmap
            ? new CanvasRenderTarget(session, 1, 1, layout.RasterDpi) : null;
        using var scratch = commands?.CreateDrawingSession() ?? target?.CreateDrawingSession();
        var measurement = scratch ?? session;
        var original = measurement.Transform;
        try
        {
            if (!original.IsIdentity) measurement.Transform = System.Numerics.Matrix3x2.Identity;
            // Only the main text and transliteration are animated. Translation is drawn as
            // a single layout, so it needs neither a glyph plan nor synthetic word timing.
            var lyricGlyphClusters = CollectGlyphClusters(
                measurement, LyricTextLayer.Lyric, layout.TextLayout, layout.DrawOffsetX, layout.TextRenderActualTop,
                CreateSourceIndexMap(wrappedText, layout.Text), CreateTokenIndexMap(tokens, static t => t.Text),
                layout.RasterDpi, tokens.Count);
            // Win2D can omit the last token association in a wrapped CJK run.
            RepairTokenMappings(lyricGlyphClusters, tokens, layout.StartTimeMs, layout.EndTimeMs);

            IReadOnlyList<LyricGlyphCluster> transliterationGlyphClusters = [];
            if (layout.TransliterationLayout is not null)
            {
                var sourceMap = CreateSourceIndexMap(transliterationActual!, transliterationActual!);
                var tokenMap = hasTokenTransliteration
                    ? CreateTokenIndexMap(tokens, static t => t.Transliteration ?? string.Empty)
                    : [];
                transliterationGlyphClusters = CollectGlyphClusters(
                    measurement, LyricTextLayer.Transliteration, layout.TransliterationLayout, layout.DrawOffsetX, layout.DrawingOffsetY,
                    sourceMap, tokenMap, layout.RasterDpi, tokens.Count,
                    proportionalTokenWeights: hasTokenTransliteration ? null : CreateTokenGlyphWeights(lyricGlyphClusters, tokens.Count));
            }
            return (lyricGlyphClusters, transliterationGlyphClusters);
        }
        finally
        {
            if (!original.IsIdentity) measurement.Transform = original;
        }
    }

    internal static long[] CreateTokenStartTimes(IReadOnlyList<LyricTextToken> tokens)
    {
        var result = new long[tokens.Count];
        for (var index = 0; index < tokens.Count; index++) result[index] = tokens[index].StartTime;
        return result;
    }

    internal static bool AreTokenStartTimesSorted(IReadOnlyList<LyricTextToken> tokens)
    {
        for (var index = 1; index < tokens.Count; index++)
            if (tokens[index].StartTime < tokens[index - 1].StartTime) return false;
        return true;
    }

    internal static int[] CreateTokenSourceStarts(
        IReadOnlyList<LyricTextToken> tokens,
        Func<LyricTextToken, string> textSelector)
    {
        var result = new int[tokens.Count];
        var position = 0;
        for (var index = 0; index < tokens.Count; index++)
        {
            result[index] = position;
            position += textSelector(tokens[index]).Length;
        }
        return result;
    }

    private static void RetimeInferredTokens(IReadOnlyList<LyricTextToken> tokens, int[] glyphWeights,
        long lineStartTime, long lineEndTime)
    {
        var totalGlyphCount = 0;
        var overlaps = 0;
        for (var i = 0; i < glyphWeights.Length; i++)
        {
            overlaps += glyphWeights[i];
            glyphWeights[i] = Math.Max(1, overlaps);
            totalGlyphCount += glyphWeights[i];
        }

        var lineDuration = Math.Max(0, lineEndTime - lineStartTime);
        var elapsedGlyphCount = 0;
        for (var index = 0; index < tokens.Count; index++)
        {
            var start = lineStartTime + lineDuration * elapsedGlyphCount / totalGlyphCount;
            elapsedGlyphCount += glyphWeights[index];
            var end = index == tokens.Count - 1
                ? lineEndTime
                : lineStartTime + lineDuration * Math.Min(elapsedGlyphCount, totalGlyphCount) / totalGlyphCount;
            tokens[index].StartTime = start;
            tokens[index].EndTime = end;
            tokens[index].Duration = end - start;
        }
    }

    internal static void RepairTokenMappings(
        IReadOnlyList<LyricGlyphCluster> clusters, IReadOnlyList<LyricTextToken> tokens,
        long lineStartTime, long lineEndTime)
    {
        if (tokens.Count == 0) return;
        var weights = tokens.Any(static token => !token.IsInferred) ? null : new int[tokens.Count];

        var tokenStarts = new int[tokens.Count + 1];
        var sourcePosition = 0;
        for (var tokenIndex = 0; tokenIndex < tokens.Count; tokenIndex++)
        {
            tokenStarts[tokenIndex] = sourcePosition;
            sourcePosition += tokens[tokenIndex].Text.Length;
        }
        tokenStarts[tokens.Count] = sourcePosition;

        for (var clusterIndex = 0; clusterIndex < clusters.Count; clusterIndex++)
        {
            var cluster = clusters[clusterIndex];
            if (cluster.SourceStart < 0 || cluster.SourceEnd <= cluster.SourceStart) continue;

            var (first, end) = FindOverlappingTokens(tokenStarts, cluster.SourceStart, cluster.SourceEnd);

            if (first >= 0)
            {
                cluster.TokenStartIndex = first;
                cluster.TokenEndIndexExclusive = end;
                if (weights is not null)
                {
                    // Add one to every token touched by this cluster. A ligature may span
                    // several tokens and the visual order need not match source order.
                    weights[first]++;
                    if (end < weights.Length) weights[end]--;
                }
            }
        }

        if (weights is not null) RetimeInferredTokens(tokens, weights, lineStartTime, lineEndTime);
    }

    internal static (int First, int End) FindOverlappingTokens(
        IReadOnlyList<int> boundaries, int sourceStart, int sourceEnd)
    {
        if (sourceStart < 0 || sourceEnd <= sourceStart || boundaries.Count <= 1) return (-1, -1);
        var count = boundaries.Count - 1;
        var low = 0;
        var high = count;
        // First token whose end is strictly after the source start.
        while (low < high)
        {
            var middle = low + (high - low) / 2;
            if (boundaries[middle + 1] <= sourceStart) low = middle + 1;
            else high = middle;
        }
        var first = low;
        high = count;
        // First token whose start is at or after the source end.
        while (low < high)
        {
            var middle = low + (high - low) / 2;
            if (boundaries[middle] < sourceEnd) low = middle + 1;
            else high = middle;
        }
        return first < low ? (first, low) : (-1, -1);
    }

    private static CanvasTextFormat CreateTextFormat(
        float fontSize,
        TextAlignment alignment,
        string? fontFamily,
        FontWeight fontWeight,
        CanvasWordWrapping wordWrapping)
    {
        return new CanvasTextFormat
        {
            FontSize = fontSize,
            HorizontalAlignment = alignment switch
            {
                TextAlignment.Right => CanvasHorizontalAlignment.Right,
                TextAlignment.Center => CanvasHorizontalAlignment.Center,
                _ => CanvasHorizontalAlignment.Left
            },
            VerticalAlignment = CanvasVerticalAlignment.Top,
            WordWrapping = wordWrapping,
            Direction = CanvasTextDirection.LeftToRightThenTopToBottom,
            FontFamily = fontFamily,
            FontWeight = fontWeight
        };
    }

    private const float StableWidthSlack = 2;

    private static string WrapText(
        CanvasDrawingSession session,
        string text,
        CanvasTextFormat textFormat,
        float requestedWidth,
        float canvasHeight,
        out bool wrapped,
        out double measuredWidth)
    {
        wrapped = false;
        measuredWidth = 0;
        using var tmpTextLayout = new CanvasTextLayout(session, text, textFormat, int.MaxValue, canvasHeight);
        var span = text.AsSpan();
        var lastSpaceIndex = 0;
        var currentLineLength = 0.0;
        var sb = new StringBuilder();

        for (var i = 0; i <= span.Length; i++)
        {
            if (i != span.Length && span[i] is not (' ' or '　')) continue;

            var region = tmpTextLayout.GetCharacterRegions(lastSpaceIndex, i - lastSpaceIndex);
            var length = 0.0;
            if (region.Length > 0)
            {
                length += region[0].LayoutBounds.Width;
            }

            measuredWidth += length;
            if (currentLineLength + length > requestedWidth)
            {
                wrapped = true;
                if (lastSpaceIndex != 0)
                {
                    sb.Append('\n');
                    sb.Append(span[(lastSpaceIndex + 1)..i]);
                }
                else
                {
                    sb.Append(span[lastSpaceIndex..i]);
                }

                currentLineLength = 0;
                lastSpaceIndex = i;
                i++;
            }
            else
            {
                sb.Append(span[lastSpaceIndex..i]);
                currentLineLength += length;
                lastSpaceIndex = i;
            }
        }

        return sb.ToString();
    }

    private static IReadOnlyList<LyricGlyphCluster> CollectGlyphClusters(
        CanvasDrawingSession layoutSession,
        LyricTextLayer layer,
        CanvasTextLayout layout,
        float drawOffsetX,
        float drawOffsetY,
        IReadOnlyList<int> sourceIndexMap,
        IReadOnlyList<int> tokenIndexMap,
        float dpi,
        int tokenCount,
        IReadOnlyList<int>? proportionalTokenWeights = null)
    {
        var collector = new LyricGlyphPlanCollector(layoutSession, layer, sourceIndexMap, tokenIndexMap, dpi);
        layout.DrawToTextRenderer(collector, drawOffsetX, drawOffsetY);
        var clusters = collector.Clusters.ToArray();
        if (proportionalTokenWeights is { Count: > 0 } && tokenCount > 0 && clusters.Length > 0)
        {
            // 整行音译没有逐 Word 映射时，按累计 GlyphUnit 比例映射正文时间轴。
            var totalWeight = proportionalTokenWeights.Sum(static weight => Math.Max(1, weight));
            var tokenIndex = 0;
            var cumulative = Math.Max(1, proportionalTokenWeights[0]);
            for (var index = 0; index < clusters.Length; index++)
            {
                var position = (index + 0.5f) * totalWeight / clusters.Length;
                while (tokenIndex < tokenCount - 1 && position >= cumulative)
                    cumulative += Math.Max(1, proportionalTokenWeights[++tokenIndex]);
                clusters[index].TokenStartIndex = tokenIndex;
                clusters[index].TokenEndIndexExclusive = tokenIndex + 1;
            }
        }
        LyricGlyphPlanCollector.FinalizeClusterIndexes(clusters, tokenCount);
        return clusters;
    }

    private static int[] CreateTokenGlyphWeights(
        IReadOnlyList<LyricGlyphCluster> clusters,
        int tokenCount)
    {
        var weights = new int[tokenCount];
        foreach (var cluster in clusters)
        {
            if ((uint)cluster.TokenStartIndex < (uint)weights.Length)
                weights[cluster.TokenStartIndex]++;
        }
        return weights;
    }

    private static float GetScalingCenterX(
        Rect bounds,
        float renderStartX,
        float textPadding,
        TextAlignment alignment)
    {
        return alignment switch
        {
            TextAlignment.Center => (float)(bounds.Left + bounds.Width / 2) - renderStartX + textPadding,
            TextAlignment.Right => (float)bounds.Right - renderStartX + textPadding,
            _ => (float)bounds.Left - renderStartX + textPadding
        };
    }

    private static int[] CreateSourceIndexMap(string layoutText, string sourceText)
    {
        var map = new int[layoutText.Length];
        var sourceIndex = 0;
        for (var i = 0; i < layoutText.Length; i++)
        {
            if (layoutText[i] == '\n')
            {
                map[i] = -1;
                continue;
            }

            while (sourceIndex < sourceText.Length && sourceText[sourceIndex] != layoutText[i])
            {
                sourceIndex++;
            }

            map[i] = sourceIndex < sourceText.Length ? sourceIndex : -1;
            if (sourceIndex < sourceText.Length)
            {
                sourceIndex++;
            }
        }

        return map;
    }

    private static int[] CreateTokenIndexMap(
        IReadOnlyList<LyricTextToken> tokens,
        Func<LyricTextToken, string> textSelector)
    {
        if (tokens.Count == 0) return [];

        var totalLength = 0;
        for (var i = 0; i < tokens.Count; i++)
        {
            totalLength += textSelector(tokens[i]).Length;
        }

        var map = new int[totalLength];
        var position = 0;
        for (var i = 0; i < tokens.Count; i++)
        {
            var text = textSelector(tokens[i]);
            for (var j = 0; j < text.Length && position < map.Length; j++)
            {
                map[position++] = i;
            }
        }

        return map;
    }
}
