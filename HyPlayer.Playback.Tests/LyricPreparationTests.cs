using HyPlayer.LyricRenderer.Abstraction;
using HyPlayer.LyricRenderer.LyricLineRenderers;
using HyPlayer.LyricRenderer.Text;
using Microsoft.Graphics.Canvas;
using TUnit.Core;
using Windows.UI;

namespace HyPlayer.Playback.Tests;

public sealed class LyricPreparationTests
{
    [Test]
    public void DeferredPlan_ShouldMatchEagerTimingAndShapingAfterTheOriginalSessionEnds()
    {
        Win2DTestHost.Initialize();
        using var device = new CanvasDevice();
        using var target = new CanvasRenderTarget(device, 600, 450, 144);
        var context = new RenderContext { ItemWidth = 230, ViewHeight = 450, Dpi = 144 };
        using var deferred = Layout(true);
        using var eager = Layout(false);
        if (!deferred.NeedsAnimationPlan || deferred.LyricGlyphClusters.Count != 0 ||
            deferred.TransliterationGlyphClusters.Count != 0 || deferred.LyricVisualLines.Length != 0 ||
            deferred.RenderingHeight != eager.RenderingHeight || deferred.RenderingWidth != eager.RenderingWidth)
            throw new Exception("An idle line needs accurate bounds without a glyph plan.");
        var starts = deferred.TokenStartTimes;
        using (var session = target.CreateDrawingSession()) deferred.EnsureAnimationPlan(session);
        var clusters = deferred.LyricGlyphClusters;
        using (var session = target.CreateDrawingSession()) deferred.EnsureAnimationPlan(session);
        if (deferred.NeedsAnimationPlan || !ReferenceEquals(clusters, deferred.LyricGlyphClusters) ||
            !starts.SequenceEqual(eager.TokenStartTimes) ||
            !deferred.TokenSourceStarts.SequenceEqual(eager.TokenSourceStarts) ||
            !deferred.TransliterationSourceStarts.SequenceEqual(eager.TransliterationSourceStarts) ||
            clusters.Count != eager.LyricGlyphClusters.Count || deferred.LyricVisualLines.Length < 2 ||
            deferred.TransliterationGlyphClusters.Count != eager.TransliterationGlyphClusters.Count)
            throw new Exception("Deferred shaping changed token lookup, wrapping or cluster count.");

        foreach (var time in new[] { 0, 340, 1580, 2600, 3999 })
        {
            context.PreciseLyricTime = time + 0.125;
            if (!Draw(eager).SequenceEqual(Draw(deferred)))
                throw new Exception($"Deferred pixels differ at {time}.");
        }

        LyricTextLayoutSnapshot Layout(bool defer)
        {
            using var session = target.CreateDrawingSession();
            return new Win2DLyricTextLayouter().CreateLayout(new()
            {
                Session = session, Context = context, Typography = RenderTypography.Default,
                Text = "云和月 office العربية 一起落在远方", Transliteration = "yun he yue office",
                Translation = "Moonlight", Tokens = Array.Empty<LyricTextToken>(), LineStartTime = 0,
                LineEndTime = 4000, LyricFontSize = 32, TranslationFontSize = 18, TransliterationFontSize = 14,
                TextPadding = 16, CanvasHeight = 450, FontFamily = "Microsoft YaHei UI",
                IdleColor = Colors.Gray, FocusingColor = Colors.White, DeferAnimation = defer
            });
        }

        byte[] Draw(LyricTextLayoutSnapshot layout)
        {
            using var renderer = new FocusedLyricTextRenderer();
            using (var session = target.CreateDrawingSession())
            {
                session.Clear(Colors.Transparent);
                renderer.Render(session, layout, context);
            }
            return target.GetPixelBytes();
        }
    }

    [Test]
    public void LongNotes_ShouldWakeBeforeTheFirstWordAndSeparateOverlappingReleaseIntervals()
    {
        var tokens = new[] { new LyricTextToken("月", 1000, 3000, null), new LyricTextToken("光", 1500, 2500, null) };
        var plan = LyricEmphasisPlan.CreateTiming(tokens)!;
        if (plan.IsActiveAt(599) || !plan.IsActiveAt(600) || plan.TryGetSettledPhase(600, out _))
            throw new Exception("Timing must wake a deferred line before onset without treating it as settled.");
        plan.BindClusters(tokens.Select((_, index) => new LyricGlyphCluster
        {
            Layer = LyricTextLayer.Lyric, BaseState = default, SourceStart = index, SourceEnd = index + 1,
            TokenStartIndex = index, TokenEndIndexExclusive = index + 1,
            VisualLeft = 0, VisualTop = 0, VisualRight = 10, VisualBottom = 10, AdvanceWidth = 10
        }).ToArray());
        if (plan.TryGetSettledPhase(3100, out _) ||
            !plan.TryGetSettledPhase(3500, out var both) || !plan.TryGetSettledPhase(3501, out var same) ||
            !plan.TryGetSettledPhase(3700, out var one) || both != same || both == one ||
            !plan.TryGetSettledPhase(3500, out var back) || back != both)
            throw new Exception("A seek or group boundary reused the wrong long-note recording.");
    }

    [Test]
    public void Playing_ShouldOnlyReuseRecordingsForInvariantContent()
    {
        Win2DTestHost.Initialize();
        using var device = new CanvasDevice();
        using var target = new CanvasRenderTarget(device, 500, 300, 96);
        using var session = target.CreateDrawingSession();
        var context = new RenderContext
        {
            ItemWidth = 480, ViewWidth = 500, ViewHeight = 300, IsPlaying = true,
            PreferTypography = new() { TransliterationFontSize = 14 },
            Settings = new(new(), new()
            {
                UntimedLift = UntimedLiftMode.DoNotLift, UntimedHighlight = UntimedHighlightMode.WholeLine
            })
        };
        using var line = new CountingLine { Text = "月光", EndTime = 3000 };
        line.OnTypographyChanged(session, context);
        line.OnKeyFrame(session, context);
        Draw(300, 1);
        Draw(600, 1);
        context.PreferTypography.FocusingColor = Colors.Red;
        Draw(700, 2);
        context.GlyphEffects = new LyricGlyphEffects(LyricGlyphEffects.Lift);
        Draw(800, 3);
        Draw(900, 4);
        context.GlyphEffects = LyricGlyphEffects.Default;
        context.Settings = context.Settings with
        {
            Focused = context.Settings.Focused with { UntimedLift = UntimedLiftMode.WholeLine }
        };
        Draw(1000, 5);
        Draw(1100, 6);

        void Draw(int time, int expected)
        {
            context.CurrentLyricTime = time;
            line.Render(session, new() { Y = time / 10f }, context);
            if (line.Draws != expected) throw new Exception($"Wrong content reuse at {time}.");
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
