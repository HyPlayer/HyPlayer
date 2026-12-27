#nullable enable
using System;
using System.Collections.Generic;
using Microsoft.Graphics.Canvas;

namespace HyPlayer.LyricRenderer.Text;

/// <summary>A visual line prepared during layout rather than rediscovered on each frame.</summary>
internal sealed record DirectLyricVisualLine(int Start, int End, FocusedLineRevealTimeline Timeline, int[] SpanIndexes);

public sealed partial class LyricTextLayoutSnapshot
{
    internal DirectLyricVisualLine[] LyricVisualLines { get; private set; } = [];
    internal DirectLyricVisualLine[] TransliterationVisualLines { get; private set; } = [];
    internal long StartTimeMs { get; private set; }
    internal long EndTimeMs { get; private set; }
    internal LyricEmphasisPlan? Emphasis { get; private set; }

    // Retain only source strings, never a frame's drawing session or request.
    private string? _wrapped;
    private string? _phonetic;
    private bool _hasTokenPhonetics;
    internal bool NeedsAnimationPlan => _wrapped is not null;

    internal void InitializeTiming(long start, long end, string wrapped, string? phonetic, bool hasTokenPhonetics)
    {
        StartTimeMs = start;
        EndTimeMs = end;
        Emphasis = HasRealWords ? LyricEmphasisPlan.CreateTiming(Tokens) : null;
        _wrapped = wrapped;
        _phonetic = phonetic;
        _hasTokenPhonetics = hasTokenPhonetics;
    }

    internal void EnsureAnimationPlan(CanvasDrawingSession session)
    {
        if (_wrapped is null) return;
        var (main, phonetic) = Win2DLyricTextLayouter.PrepareAnimatedLayers(session, this,
            _wrapped, _phonetic, _hasTokenPhonetics);
        var lines = PrepareLines(main, StartTimeMs, EndTimeMs);
        var phoneticLines = PrepareLines(phonetic, StartTimeMs, EndTimeMs);
        LinkRuns(main);
        LinkRuns(phonetic);
        Emphasis?.BindClusters(main);
        // Inferred token times are corrected from glyph coverage during preparation.
        if (_tokenStartTimes is not null)
            for (var i = 0; i < Tokens.Count; i++) _tokenStartTimes[i] = Tokens[i].StartTime;
        _sortedTimes = null;
        _mainClusters = main;
        _phoneticClusters = phonetic;
        LyricVisualLines = lines;
        TransliterationVisualLines = phoneticLines;
        _wrapped = _phonetic = null;
    }

    private static void LinkRuns(IReadOnlyList<LyricGlyphCluster> clusters)
    {
        for (var index = 1; index < clusters.Count; index++)
        {
            var previous = clusters[index - 1];
            var current = clusters[index];
            var from = previous.BaseState;
            var to = current.BaseState;
            current.ContinuesRun = current.VisualLineIndex == previous.VisualLineIndex &&
                                   ReferenceEquals(from.FontFace, to.FontFace) && from.FontSize == to.FontSize &&
                                   !from.IsSideways && !to.IsSideways && from.BidiLevel == to.BidiLevel &&
                                   (to.BidiLevel & 1) == 0 && from.MeasuringMode == to.MeasuringMode &&
                                   from.Origin.Y == to.Origin.Y &&
                                   Math.Abs(from.Origin.X + previous.AdvanceWidth - to.Origin.X) < 0.01f;
        }
    }

    private struct TokenBounds
    {
        public float Left, Right, TotalWidth, Consumed;
        public bool Present, Rtl;
        public int SpanIndex;

        public readonly float Width => Math.Max(Right - Left, 0.001f);
    }

    // Token IDs are dense. Reuse one scratch table across visual lines rather than
    // allocating three dictionaries plus a sorted tree for each line.
    private DirectLyricVisualLine[] PrepareLines(IReadOnlyList<LyricGlyphCluster> clusters, long start, long end)
    {
        if (clusters.Count == 0) return [];
        var count = Tokens.Count;
        Span<TokenBounds> bounds = count <= 128 ? stackalloc TokenBounds[count] : new TokenBounds[count];
        Span<int> used = count <= 128 ? stackalloc int[count] : new int[count];
        bounds.Clear();
        var result = new DirectLyricVisualLine[clusters[0].LayerVisualLineCount];

        // A token split by wrapping shares its duration in proportion to each part's width.
        if (result.Length > 1)
        {
            for (var first = 0; first < clusters.Count;)
            {
                var last = clusters[first].VisualLineEndClusterIndexExclusive;
                var n = GatherBounds(clusters, first, last, bounds, used, out _, out _);
                foreach (var token in used[..n])
                {
                    ref var b = ref bounds[token];
                    b.TotalWidth += b.Width;
                    b.Present = false;
                }
                first = last;
            }
        }

        for (var first = 0; first < clusters.Count;)
        {
            var last = clusters[first].VisualLineEndClusterIndexExclusive;
            var n = GatherBounds(clusters, first, last, bounds, used, out var left, out var right);
            var keys = used[..n];
            keys.Sort();
            var rtl = (clusters[first].BaseState.BidiLevel & 1) != 0;
            if (n > 1)
            {
                var a = bounds[keys[0]];
                var b = bounds[keys[^1]];
                rtl = (b.Left + b.Right) / 2 < (a.Left + a.Right) / 2;
            }

            var spans = new FocusedLineRevealSpan[Math.Max(n, 1)];
            if (n == 0) spans[0] = new(start, end, rtl ? right : left, rtl ? left : right);
            for (var i = 0; i < n; i++)
            {
                var token = Tokens[keys[i]];
                ref var b = ref bounds[keys[i]];
                var total = result.Length == 1 ? b.Width : b.TotalWidth;
                var before = b.Consumed;
                b.Consumed += b.Width;
                var duration = Math.Max(token.EndTime - token.StartTime, 0);
                var spanStart = token.StartTime + (long)Math.Round(duration * Math.Clamp(before / total, 0, 1));
                var spanEnd = token.StartTime + (long)Math.Round(duration * Math.Clamp(b.Consumed / total, 0, 1));
                b.SpanIndex = i;
                b.Present = false;
                spans[i] = new(spanStart, spanEnd, b.Rtl ? b.Right : b.Left, b.Rtl ? b.Left : b.Right);
            }

            var timeline = FocusedLineRevealTimeline.Create(spans, left, right, rtl);
            // Only mixed-direction lines look up individual spans at draw time.
            var indexes = timeline.IsSpatiallyMonotone ? Array.Empty<int>() : new int[last - first];
            for (var i = 0; i < indexes.Length; i++)
            {
                var token = clusters[first + i].TokenStartIndex;
                if ((uint)token < (uint)count) indexes[i] = bounds[token].SpanIndex;
            }
            result[clusters[first].VisualLineIndex] = new(first, last, timeline, indexes);
            first = last;
        }
        return result;
    }

    private static int GatherBounds(IReadOnlyList<LyricGlyphCluster> clusters, int first, int last,
        Span<TokenBounds> bounds, Span<int> used, out float left, out float right)
    {
        left = float.MaxValue;
        right = float.MinValue;
        var n = 0;
        for (var i = first; i < last; i++)
        {
            var cluster = clusters[i];
            left = Math.Min(left, cluster.VisualLeft);
            right = Math.Max(right, cluster.VisualRight);
            var index = cluster.TokenStartIndex;
            if ((uint)index >= (uint)bounds.Length) continue;
            ref var b = ref bounds[index];
            if (!b.Present)
            {
                used[n++] = index;
                b.Left = cluster.VisualLeft;
                b.Right = cluster.VisualRight;
                b.Rtl = (cluster.BaseState.BidiLevel & 1) != 0;
                b.Present = true;
            }
            else
            {
                b.Left = Math.Min(b.Left, cluster.VisualLeft);
                b.Right = Math.Max(b.Right, cluster.VisualRight);
            }
        }
        return n;
    }
}
