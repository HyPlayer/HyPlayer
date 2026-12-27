using HyPlayer.LyricRenderer;
using HyPlayer.LyricRenderer.Abstraction;
using HyPlayer.LyricRenderer.Abstraction.Render;
using HyPlayer.LyricRenderer.LyricLineRenderers;
using HyPlayer.LyricRenderer.RollingCalculators;
using HyPlayer.LyricRenderer.Text;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.UI;
using TUnit.Core;
using Windows.UI;

namespace HyPlayer.Playback.Tests;

public sealed class LyricPresentationTests
{
    [Test]
    public void GlyphSampling_ShouldShareTimingAndKeepReleaseAndTransliterationDistinct()
    {
        Win2DTestHost.Initialize();
        using var device = new CanvasDevice();
        using var target = new CanvasRenderTarget(device, 640, 480, 96);
        using var session = target.CreateDrawingSession();
        using var layout = new Win2DLyricTextLayouter().CreateLayout(new()
        {
            Session = session, Context = new RenderContext { ItemWidth = 640 },
            Typography = RenderTypography.Default, Text = "星空", Transliteration = "xing kong",
            Tokens = new[] { new LyricTextToken("星空", 0, 1600, "xing kong") },
            LineStartTime = 0, LineEndTime = 1600, CanvasHeight = 480, TextPadding = 16,
            LyricFontSize = 32, TransliterationFontSize = 14, FontFamily = "Microsoft YaHei UI"
        });
        var settings = new FocusedTextSettings { LiftOverlap = 0, LiftFinishDurationMs = 0, LiftHeight = 4 };
        var context = new RenderContext { PreciseLyricTime = 800, Settings = new(new(), settings) };
        context.Effects.TransliterationScanning = false;
        var main = new LyricGlyphAnimation(layout, context, LyricTextLayer.Lyric);
        var first = layout.LyricGlyphClusters[0];
        var last = layout.LyricGlyphClusters[^1];
        var active = main.Sample(first, out var paint);
        var tail = new LyricGlyphAnimation(layout, context, LyricTextLayer.Lyric, 0.25f).Sample(first, out var tailPaint);
        var phonetic = new LyricGlyphAnimation(layout, context, LyricTextLayer.Transliteration)
            .Sample(layout.TransliterationGlyphClusters[0], out var phoneticPaint);
        if (paint.Fill != LyricGlyphFill.Sweep || active.Lift != 4 || main.Sample(last, out _).Lift != 0 ||
            active.Transform.IsIdentity || !active.HasGlow || tail.Transform != active.Transform ||
            tail.GlowRadius != active.GlowRadius || tail.GlowOpacity != active.GlowOpacity ||
            tailPaint.Fill != LyricGlyphFill.Blend || tail.Lift != 1 || tailPaint.Highlight != 0.125f ||
            phonetic.Lift != 0 || phoneticPaint.Highlight != 1 || !phonetic.Transform.IsIdentity || layout.HasStaticContent)
            throw new InvalidOperationException("Word timing, release, emphasis or transliteration changed.");

        var total = 0f;
        for (var i = 0; i < 1000; i++) total += main.Sample(first, out _).Lift;
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 10000; i++) total += main.Sample(first, out _).Lift;
        if (GC.GetAllocatedBytesForCurrentThread() != before || total != 44000)
            throw new InvalidOperationException("Glyph sampling must not allocate after warmup.");
    }

    [Test]
    public void Timeline_ShouldDeduplicatePerLineAndKeepCustomEventsWhenRewound()
    {
        using var first = Line(0, 0, 500);
        using var second = Line(1, 500, 1000);
        second.KeyFrames = [500, 750, 750, 1000];
        var timeline = new LyricTimeline();
        timeline.Initialize([first, second]);
        Expect(0, first, second);
        Expect(500, first, second);
        Expect(750, second);
        timeline.Reflow(501);
        Expect(750, second);
        Expect(1000, second);
        timeline.Reflow(500);
        Expect(500, first, second);
        timeline.Clear();
        if (timeline.TryTake(long.MaxValue, out _, out _)) throw new Exception("Stale events after clearing.");

        void Expect(long time, params RenderingLyricLine[] expected)
        {
            if (time > 0 && timeline.TryTake(time - 1, out _, out _) ||
                !timeline.TryTake(time, out var key, out var lines) || key != time ||
                !lines.SequenceEqual(expected))
                throw new Exception($"Wrong events at {time} ms.");
        }
    }

    [Test]
    public void HighlightChange_ShouldReuseLayoutAndFailedReplacementShouldRetry()
    {
        Win2DTestHost.Initialize();
        using var device = new CanvasDevice();
        using var target = new CanvasRenderTarget(device, 640, 480, 96);
        var layouter = new CountingLayouter();
        var view = new LyricRenderView();
        view.Context.LineRollingEaseCalculator = new ElasticEaseRollingCalculator();
        view.Context.LyricWidthRatio = 1;
        view.Context.LyricPaddingTopRatio = 0.3f;
        view.Context.CurrentLyricTime = 1200;
        view.SetRenderSettings(new(LyricLineEffectSettings.ForPreset(LyricLinePreset.None),
            new() { UntimedHighlight = UntimedHighlightMode.WholeLine, UntimedLift = UntimedLiftMode.DoNotLift }));
        view.Redesign(640, 480, 96);
        view.ChangeRenderFontSize(32, 16, 14);
        view.ChangeRenderColor(Colors.Gray, Colors.Red);
        view.SetLyricLines([new TextRenderingLyricLine(layouter) { Text = "明天", EndTime = 3000, GroupEndTime = 3000 }]);
        try
        {
            var red = Frame();
            view.ChangeRenderColor(Colors.Gray, Colors.Red);
            if (!Frame().SequenceEqual(red)) throw new Exception("Same color changed the frame.");
            view.ChangeRenderColor(Colors.Gray, Colors.Blue);
            var blue = Frame();
            if (layouter.Attempts != 1 || blue.SequenceEqual(red)) throw new Exception("Highlight invalidation failed.");

            layouter.FailNext = true;
            view.ChangeRenderFontSize(40, 16, 14);
            if (!Frame().SequenceEqual(blue) || !view.NeedsFrames) throw new Exception("Lost the previous layout.");
            if (Frame().SequenceEqual(blue) || layouter.Attempts != 3) throw new Exception("Layout was not retried.");
        }
        finally
        {
            view.ReleaseResources();
        }

        byte[] Frame()
        {
            using (var session = target.CreateDrawingSession())
            {
                session.Clear(Colors.Transparent);
                view.Draw(session, new CanvasTimingInformation { TotalTime = TimeSpan.FromSeconds(layouter.Attempts) });
            }
            var pixels = target.GetPixelBytes();
            if (!pixels.Any(b => b != 0)) throw new Exception("Empty frame.");
            return pixels;
        }
    }

    private sealed class CountingLayouter : ILyricTextLayouter
    {
        private readonly Win2DLyricTextLayouter _inner = new();
        public int Attempts;
        public bool FailNext;

        public LyricTextLayoutSnapshot CreateLayout(LyricTextLayoutRequest request)
        {
            Attempts++;
            if (!FailNext) return _inner.CreateLayout(request);
            FailNext = false;
            throw new InvalidOperationException("Simulated layout failure.");
        }
    }

    [Test]
    public void OverlapAndRewind_ShouldPreserveIndependentVoicesAndGroupAnchor()
    {
        Win2DTestHost.Initialize();
        using var device = new CanvasDevice();
        using var target = new CanvasRenderTarget(device, 640, 480, 96);
        foreach (var calculator in new LineRollingCalculator[]
                 { new ElasticEaseRollingCalculator(), new PerLineSpringRollingCalculator() })
        {
            var view = new LyricRenderView();
            var context = view.Context;
            context.LineRollingEaseCalculator = calculator;
            context.LyricWidthRatio = 1;
            context.LyricPaddingTopRatio = 0.3f;
            context.IsPlaying = true;
            view.Redesign(640, 480, 96);
            view.ChangeRenderFontSize(30, 16, 14);
            var lead = Line(0, 0, 2000);
            var backing = Line(0, 400, 1700);
            backing.GroupStartTime = 0;
            backing.GroupEndTime = 2000;
            backing.HiddenOnBlur = true;
            var next = Line(1, 1500, 2400);
            next.KeyFrames = [1500, 1910, 2400];
            var last = Line(2, 3000, 4000);
            view.SetLyricLines([lead, backing, next, last]);
            var tick = 0;
            try
            {
                Check(0, lead, false, false, 0);
                Check(400, lead, true, false, 400);
                Check(1500, lead, true, true, 1500);
                Check(1700, lead, false, true, 1700);
                Check(1915, lead, false, true, 1910);
                Check(2000, next, false, true, 2000);
                Check(2500, last, false, false, 2400);
                Check(3500, last, false, false, 3000);
                Check(1650, lead, true, true, 1500);
                Check(50, lead, false, false, 0);
            }
            finally
            {
                view.ReleaseResources();
            }

            void Check(int time, RenderingLyricLine anchor, bool subActive, bool nextActive, long key)
            {
                context.IsSeek = time < context.CurrentLyricTime;
                if (context.IsSeek) view.ReflowTime(0);
                context.PreciseLyricTime = time + 0.25;
                using (var session = target.CreateDrawingSession())
                {
                    session.Clear(Colors.Transparent);
                    view.Draw(session, new CanvasTimingInformation { TotalTime = TimeSpan.FromMilliseconds(tick += 100) });
                }
                if (context.CurrentLyricLine != anchor || context.CurrentKeyframe != key ||
                    backing.IsActive != subActive || backing.Hidden == subActive || next.IsActive != nextActive ||
                    lead.IsFinished != (time >= 2000) || last.IsStarted != (time >= 3000) ||
                    context.RenderingLyricLines.Count == 0 || context.RenderingLyricLines.Any(l => l.Hidden) ||
                    !target.GetPixelBytes().Any(b => b != 0))
                    throw new InvalidOperationException($"Incorrect frame at {time} ms with {calculator.GetType().Name}.");
            }
        }
    }

    private static TextRenderingLyricLine Line(int group, int start, int end) => new()
    {
        Text = "测试歌词", GroupIndex = group, GroupStartTime = start, GroupEndTime = end,
        StartTime = start, EndTime = end, KeyFrames = [start, end]
    };
}
