using HyPlayer.LyricRenderer;
using HyPlayer.LyricRenderer.Abstraction;
using HyPlayer.LyricRenderer.LyricLineRenderers;
using HyPlayer.LyricRenderer.RollingCalculators;
using HyPlayer.LyricRenderer.Text;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.UI;
using TUnit.Core;
using Windows.Foundation;
using Windows.UI;

namespace HyPlayer.Playback.Tests;

public sealed class LyricVirtualizationTests
{
    [Test]
    public void SpringJumpDuringInitialLayout_ShouldNotStackUnmeasuredLinesInTheViewport()
    {
        Win2DTestHost.Initialize();
        using var device = new CanvasDevice();
        using var target = new CanvasRenderTarget(device, 640, 480, 96);
        // Make the jump occur before any discretionary measurements, even on fast machines.
        var view = new LyricRenderView { LayoutBudgetMilliseconds = 0 };
        var context = view.Context;
        context.LineRollingEaseCalculator = new PerLineSpringRollingCalculator();
        context.IsPlaying = true;
        context.LyricWidthRatio = 1;
        context.LyricPaddingTopRatio = 0.3f;
        context.LineSpacing = 10;
        view.ChangeRenderFontSize(32, 16, 14);
        view.Redesign(640, 480, 96);
        var lines = Enumerable.Range(0, 256).Select(i => new TextRenderingLyricLine
        {
            Text = "云和月", Translation = "Moonlight", GroupIndex = i,
            StartTime = i * 2000, GroupStartTime = i * 2000,
            EndTime = (i + 1) * 2000, GroupEndTime = (i + 1) * 2000
        }).ToArray();
        try
        {
            view.SetLyricLines([..lines]);
            using (var session = target.CreateDrawingSession()) view.Draw(session, default);
            if (lines[180].RenderingHeight != 0) throw new Exception("Jump target already measured.");
            context.IsSeek = true;
            context.CurrentLyricTime = 360500;
            using (var session = target.CreateDrawingSession())
                view.Draw(session, new CanvasTimingInformation { TotalTime = TimeSpan.FromMilliseconds(16) });
            var visible = context.RenderingLyricLines;
            if (context.CurrentLyricLineIndex != 180 || visible.Count == 0 ||
                visible.Any(line => !((TextRenderingLyricLine)line).HasLayout) ||
                visible.Count > Math.Ceiling(context.ViewHeight / visible.Min(line => line.RenderingHeight)) + 2)
                throw new Exception("Spring jump realized phantom rows instead of the measured viewport.");
        }
        finally { view.ReleaseResources(); }
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public void LongTrack_ShouldKeepExactMetricsAndRealizeTheMovingViewport(bool spring)
    {
        Win2DTestHost.Initialize();
        using var device = new CanvasDevice();
        using var target = new CanvasRenderTarget(device, 640, 480, 96);
        var view = new LyricRenderView { LayoutBudgetMilliseconds = 10000 };
        var context = view.Context;
        context.LineRollingEaseCalculator = spring
            ? new PerLineSpringRollingCalculator() : new ElasticEaseRollingCalculator();
        context.IsPlaying = true;
        context.LyricWidthRatio = 0.95f;
        context.LyricPaddingTopRatio = 0.3f;
        context.LineSpacing = 10;
        view.ChangeRenderFontSize(32, 18, 14);
        view.Redesign(640, 480, 96);
        var lines = Enumerable.Range(0, LyricLayoutQueue.VirtualizationThreshold + 64)
            .Select(i => new TextRenderingLyricLine
            {
                Text = i % 3 == 0 ? "这是一行需要自动换行的歌词 mixed text العربية" : "月光",
                Translation = "Moonlight", Transliteration = "yue guang",
                StartTime = i * 2000, GroupStartTime = i * 2000, GroupIndex = i,
                EndTime = (i + 1) * 2000, GroupEndTime = (i + 1) * 2000
            }).ToArray();
        var tick = 0;
        view.SetLyricLines([..lines]);
        try
        {
            Draw(500);
            if (lines.Any(line => line.RenderingHeight <= 0 || line.RenderingWidth <= 0) || lines[150].HasLayout)
                throw new Exception("Remote rows must keep measured dimensions without a full layout.");
            var original = target.GetPixelBytes();
            var sizes = lines.Select(line => (line.RenderingHeight, line.RenderingWidth)).ToArray();
            Draw(300500, true);
            for (var frame = 0; frame < 25; frame++) Draw(300500);
            if (lines[0].HasLayout || !lines[150].HasLayout)
                throw new Exception("The old viewport was not evicted or the new anchor is missing.");
            var offset = context.RenderOffsets[150];
            if (view.FindLineAt(new Point(offset.X + 5, offset.Y + 5)) != 150)
                throw new Exception("Lost hit testing after a distant seek.");

            view.ScrollBy(-2400);
            for (var frame = 0; frame < 25; frame++) Draw(300500);
            if (context.RenderingLyricLines.All(line => line.RuntimeIndex < 160))
                throw new Exception("Virtualization followed the playback anchor instead of the scroll preview.");
            if (!sizes.SequenceEqual(lines.Select(line => (line.RenderingHeight, line.RenderingWidth))))
                throw new Exception("Realizing an offscreen line changed its dimensions.");

            // Preview focus uses render time, while ElasticEase blur uses lyric time.
            // Let preview settle before comparing with a frame captured outside preview.
            view.ResetScrolling();
            for (var frame = 1; frame <= 20; frame++) Draw(300500 + frame * 30);
            view.ReflowTime(0);
            Draw(500, true);
            for (var frame = 0; frame < 25; frame++) Draw(500);
            if (!original.SequenceEqual(target.GetPixelBytes())) throw new Exception("Re-entry changed pixels.");
            view.EnableTranslation = false;
            view.Redesign(460, 480, 96);
            for (var frame = 0; frame < 8; frame++) Draw(500);
            if (lines[151].HasLayout || lines[151].RenderingHeight >= sizes[151].RenderingHeight)
                throw new Exception("Offscreen geometry did not follow the translation setting.");
        }
        finally
        {
            view.ReleaseResources();
        }
        if (lines.Any(line => line.HasLayout) || context.GlyphBuffers.RetainedGlyphs != 0)
            throw new Exception("The last window or batch buffers survived shutdown.");

        void Draw(int time, bool seek = false)
        {
            context.IsSeek = seek;
            context.CurrentLyricTime = time;
            using var session = target.CreateDrawingSession();
            session.Clear(Colors.Transparent);
            view.Draw(session, new CanvasTimingInformation { TotalTime = TimeSpan.FromMilliseconds(tick += 100) });
            var visible = context.RenderingLyricLines;
            if (visible.Count == 0 || visible.Cast<TextRenderingLyricLine>().Any(line => !line.HasLayout) ||
                lines.Count(line => line.HasLayout) > visible.Count + 4 * LyricLayoutQueue.BufferLines)
                throw new Exception($"Missing visible content or oversized window at tick {tick}.");
        }
    }

    [Test]
    public void FullPreRender_ShouldStillMaterializeDistantText()
    {
        Win2DTestHost.Initialize();
        using var device = new CanvasDevice();
        using var target = new CanvasRenderTarget(device, 240, 120, 96);
        var view = new LyricRenderView { LayoutBudgetMilliseconds = 10000 };
        view.Context.Effects.CacheRenderTarget = true;
        view.Context.LineRollingEaseCalculator = new ElasticEaseRollingCalculator();
        view.Context.LyricWidthRatio = 1;
        view.Redesign(240, 120, 96);
        view.ChangeRenderFontSize(18, 12, 12);
        var lines = Enumerable.Range(0, LyricLayoutQueue.VirtualizationThreshold)
            .Select(i => new TextRenderingLyricLine { Text = "abc", GroupIndex = i }).ToArray();
        try
        {
            view.SetLyricLines([..lines]);
            using var session = target.CreateDrawingSession();
            view.Draw(session, default);
            if (lines.Any(line => !line.HasLayout)) throw new Exception("Pre-render must include remote rows.");
        }
        finally { view.ReleaseResources(); }
    }

    [Test]
    public void BatchBuffers_ShouldReuseLengthsAndBoundTotalStorage()
    {
        var buffers = new GlyphRunBuffers();
        for (var length = 2; length <= 120; length++) _ = buffers.Get(length);
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 10000; i++)
        {
            var length = i % 119 + 2;
            if (buffers.Get(length).Length != length) throw new Exception("Inexact draw length.");
        }
        if (GC.GetAllocatedBytesForCurrentThread() != before || buffers.RetainedGlyphs != 7259)
            throw new Exception("Repeated run sizes should reuse their buffers.");
        for (var length = 121; length <= 1024; length++)
        {
            if (buffers.Get(length).Length != length || buffers.RetainedGlyphs > GlyphRunBuffers.MaxRetainedGlyphs)
                throw new Exception("Cache budget exceeded.");
        }
        buffers.Clear();
        if (buffers.RetainedGlyphs != 0) throw new Exception("Buffer cache not cleared.");
    }

    [Test]
    public void PausedRecording_ShouldInvalidateOnlyWhenTheContentChanges()
    {
        Win2DTestHost.Initialize();
        using var device = new CanvasDevice();
        using var target = new CanvasRenderTarget(device, 640, 300, 96);
        var context = new RenderContext
        {
            ItemWidth = 500, ViewHeight = 300, ViewWidth = 640, PreciseLyricTime = 450.75,
            PreferTypography = new() { TransliterationFontSize = 15 }
        };
        using var line = new CountingLine { Text = "月光", EndTime = 2000, Translation = "Moonlight" };
        using var session = target.CreateDrawingSession();
        line.OnTypographyChanged(session, context);
        line.OnKeyFrame(session, context);
        Draw(1);
        Draw(1);
        context.PreciseLyricTime += 0.125;
        Draw(2);
        context.PreferTypography.FocusingColor = Colors.Red;
        Draw(3);
        context.EnableTranslation = false;
        Draw(4);
        context.Settings = context.Settings with { Focused = new() { LiftHeight = 7 } };
        Draw(5);
        context.IsPlaying = true;
        Draw(6);
        Draw(7);
        context.IsPlaying = false;
        Draw(8);

        void Draw(int expected)
        {
            line.Render(session, new() { Y = expected * 2 }, context);
            if (line.Draws != expected) throw new Exception($"Expected {expected} recordings, got {line.Draws}.");
        }
    }

    private sealed class CountingLine : TextRenderingLyricLine
    {
        public int Draws;
        protected override bool RenderCore(CanvasDrawingSession session, RenderContext context)
        {
            Draws++;
            return base.RenderCore(session, context);
        }
    }
}
