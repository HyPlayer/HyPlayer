using HyPlayer.LyricRenderer.Abstraction;
using HyPlayer.LyricRenderer.LyricLineRenderers;
using HyPlayer.LyricRenderer.Text;
using Microsoft.Graphics.Canvas;
using TUnit.Core;
using Windows.UI;

namespace HyPlayer.Playback.Tests;

public sealed class LyricResourceTests
{
    [Test]
    [Arguments(false, 96)]
    [Arguments(true, 96)]
    [Arguments(false, 144)]
    [Arguments(true, 144)]
    public void StaticLayers_ShouldReusePreparedImagesAndReleaseTransientOnExit(bool bitmap, int dpi)
    {
        Win2DTestHost.Initialize();
        using var device = new CanvasDevice();
        using var target = new CanvasRenderTarget(device, 640, 480, dpi);
        var context = new RenderContext
        {
            ItemWidth = 600, ViewWidth = 640, ViewHeight = 480, IsSeek = true, Dpi = dpi,
            PreferTypography = new() { LyricFontSize = 37, TransliterationFontSize = 14 },
            Settings = new(LyricLineEffectSettings.ForPreset(LyricLinePreset.None), new())
        };
        context.Effects.CacheRenderTarget = bitmap;
        var tracker = new TrackingLayouter();
        using var line = new TextRenderingLyricLine(tracker)
        {
            Text = "云和月", Translation = "Clouds and moon", Transliteration = "yun he yue",
            StartTime = 500, EndTime = 3000
        };
        using (var session = target.CreateDrawingSession())
        {
            var origin = System.Numerics.Matrix3x2.CreateTranslation(4.25f, 2.5f);
            session.Transform = origin;
            line.OnTypographyChanged(session, context);
            if (session.Transform != origin) throw new Exception("Measurement changed the canvas transform.");
        }
        var layout = tracker.Layout!;
        var prepared = layout.DefaultTranslationPersistCache;
        if (bitmap)
        {
            if (prepared is not CanvasRenderTarget || layout.DefaultTextPersistCache is not CanvasRenderTarget ||
                layout.DefaultTransliterationPersistCache is not CanvasRenderTarget)
                throw new Exception("Explicit pre-render must prepare all three bitmaps before display.");
        }
        else if (prepared is not CanvasCommandList || layout.DefaultTransliterationPersistCache is not null ||
                 (layout.DefaultTextPersistCache is null) != layout.CanFlatten(layout.TextRenderActualTop))
            throw new Exception("An integral idle layer was unnecessarily recorded.");

        line.Rendering = true;
        var active = Draw(1450);
        var translation = layout.DefaultTranslationPersistCache;
        if (!ReferenceEquals(prepared, translation))
            throw new Exception("The active line lost its prepared translation.");
        var idle = Draw(3200);
        if (!ReferenceEquals(translation, layout.DefaultTranslationPersistCache) ||
            bitmap && (layout.DefaultTextPersistCache is not CanvasRenderTarget ||
                       layout.DefaultTransliterationPersistCache is not CanvasRenderTarget))
            throw new Exception("Idle layer reuse or bitmap mode changed.");

        // A fading line may draw the phonetic layer independently from the main text.
        using (var session = target.CreateDrawingSession())
            _ = layout.GetLayerImage(session, LyricTextLayer.Transliteration);
        line.Rendering = false;
        if (!ReferenceEquals(prepared, layout.DefaultTranslationPersistCache) ||
            (bitmap ? layout.DefaultTransliterationPersistCache is not CanvasRenderTarget
                    : layout.DefaultTransliterationPersistCache is not null))
            throw new Exception("Offscreen line retained a transient image or lost its prepared cache.");

        line.Rendering = true;
        if (!Draw(3200).SequenceEqual(idle) || !Draw(1450).SequenceEqual(active) || tracker.Calls != 1 ||
            !ReferenceEquals(translation, layout.DefaultTranslationPersistCache))
            throw new Exception("Re-entry must preserve prepared images, geometry and pixels.");
        line.Dispose();
        if (layout.DefaultTextPersistCache is not null || layout.DefaultTranslationPersistCache is not null ||
            layout.DefaultTransliterationPersistCache is not null)
            throw new Exception("Disposed layout retained a text image.");

        byte[] Draw(long time)
        {
            context.CurrentLyricTime = context.CurrentKeyframe = time;
            using (var session = target.CreateDrawingSession())
            {
                session.Clear(Colors.Transparent);
                line.OnKeyFrame(session, context);
                line.Render(session, new(), context);
            }
            var pixels = target.GetPixelBytes();
            if (!pixels.Any(value => value != 0)) throw new Exception("Empty text layer.");
            return pixels;
        }
    }

    [Test]
    public void InferredTiming_ShouldMatchSourceOverlapCountsWithLigaturesAndReorderedRuns()
    {
        var random = new Random(4082);
        for (var iteration = 0; iteration < 500; iteration++)
        {
            var tokens = Enumerable.Range(0, random.Next(1, 25))
                .Select(_ => new LyricTextToken(new string('a', random.Next(1, 5)), 0, 0, null, true)).ToArray();
            var length = tokens.Sum(t => t.Text.Length);
            var clusters = Enumerable.Range(0, random.Next(0, 55)).Select(_ =>
            {
                var start = random.Next(-1, length);
                return new LyricGlyphCluster
                {
                    Layer = LyricTextLayer.Lyric, BaseState = default, SourceStart = start,
                    VisualLeft = 0, VisualTop = 0, VisualRight = 1, VisualBottom = 1, AdvanceWidth = 1,
                    SourceEnd = random.Next(start + 1, length + 1), TokenStartIndex = -1, TokenEndIndexExclusive = -1
                };
            }).ToArray();
            var source = 0;
            var weights = tokens.Select(t =>
            {
                var end = source + t.Text.Length;
                var count = clusters.Count(c => c.SourceStart >= 0 && c.SourceStart < end && c.SourceEnd > source);
                source = end;
                return Math.Max(1, count);
            }).ToArray();

            Win2DLyricTextLayouter.RepairTokenMappings(clusters, tokens, 100, 4100);
            var total = weights.Sum();
            var offset = 0;
            for (var i = 0; i < tokens.Length; i++)
            {
                var start = 100 + 4000L * offset / total;
                offset += weights[i];
                var end = 100 + 4000L * offset / total;
                if (tokens[i].StartTime != start || tokens[i].EndTime != end || tokens[i].Duration != end - start)
                    throw new Exception($"Token timing changed in case {iteration} at {i}.");
            }
        }
    }

    private sealed class TrackingLayouter : ILyricTextLayouter
    {
        public LyricTextLayoutSnapshot? Layout;
        public int Calls;

        public LyricTextLayoutSnapshot CreateLayout(LyricTextLayoutRequest request)
        {
            Calls++;
            return Layout = new Win2DLyricTextLayouter().CreateLayout(request);
        }
    }
}
