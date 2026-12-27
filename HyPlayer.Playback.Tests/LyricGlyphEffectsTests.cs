using System.Numerics;
using HyPlayer.LyricRenderer.Abstraction;
using HyPlayer.LyricRenderer.Text;
using Microsoft.Graphics.Canvas;
using TUnit.Core;
using Windows.UI;

namespace HyPlayer.Playback.Tests;

public sealed class LyricGlyphEffectsTests
{
    [Test]
    public void Progress_ShouldSupportWordAndStaggeredGlyphWindowsAtFractionalTimes()
    {
        var glyph = new LyricGlyphSample(1, 2, 0, 1, 2, 100, 102, Vector2.Zero, 32);
        if (glyph.ProgressAt(100.5) != 0.25f || glyph.ProgressAt(100.5, 0) != 0 ||
            glyph.ProgressAt(101.5, 0) != 0.5f || Math.Abs(glyph.ProgressAt(101, 0.5f) - 0.25f) > 0.00001f ||
            glyph.ProgressAt(500) != 1 || glyph.ProgressAt(0) != 0)
            throw new Exception("Unexpected word or glyph window.");
        var instant = glyph with { EndMs = 100 };
        if (instant.ProgressAt(99.9) != 0 || instant.ProgressAt(100) != 1)
            throw new Exception("A zero-duration token must step at its start.");
    }

    [Test]
    public void Composition_ShouldPreserveTransformOrderAndCombineIndependentChannels()
    {
        var frame = new LyricGlyphFrame(new(), 500, 0, 1000, true, LyricTextLayer.Lyric, null, null);
        var glyph = new LyricGlyphSample(0, 1, 0, 0, 1, 0, 1000, new(10, 20), 32);
        var move = new Move();
        var turn = new Turn();
        LyricGlyphEffect[] steps = [move, turn];
        var effects = new LyricGlyphEffects(steps);
        // Reusing a preset's source array must not mutate an existing view.
        steps[0] = turn;
        var pose = effects.Sample(frame, glyph);
        var reverse = new LyricGlyphEffects(turn, move).Sample(frame, glyph);
        if (pose.Transform == reverse.Transform || pose.Lift != 5 || pose.Opacity != 0.25f ||
            pose.GlowOpacity != 0.8f || pose.GlowRadius != 6)
            throw new Exception("Effect order or channel composition changed.");

        var translated = Vector2.Transform(glyph.Center, Matrix3x2.CreateTranslation(12, 0));
        var expected = Vector2.Transform(translated, Matrix3x2.CreateRotation(0.25f, glyph.Center));
        if (Vector2.Distance(expected, Vector2.Transform(glyph.Center, pose.Transform)) > 0.0001f)
            throw new Exception("Rotation must use the glyph pivot after the earlier translation.");

        var inactive = frame with { Layer = LyricTextLayer.Transliteration };
        var neutral = effects.Sample(inactive, glyph);
        if (neutral.Lift != 0 || neutral.Opacity != 1 || !neutral.Transform.IsIdentity || neutral.HasGlow)
            throw new Exception("An earlier layer leaked into the next sample.");
        var release = frame with { TimeMs = 1100, TailFocus = 0 };
        if (!effects.KeepsTailAlive(release) || effects.KeepsTailAlive(release with { TimeMs = 1200 }) ||
            LyricGlyphEffects.Default.KeepsTailAlive(release))
            throw new Exception("Only the effect requesting extra time may extend the release.");
    }

    [Test]
    public void ComposedDrawing_ShouldBeSeekableAndLeaveOtherViewsAndTheSessionUntouched()
    {
        Win2DTestHost.Initialize();
        using var device = new CanvasDevice();
        using var target = new CanvasRenderTarget(device, 480, 200, 96);
        using var renderer = new FocusedLyricTextRenderer();
        var normal = new RenderContext { ItemWidth = 480 };
        var custom = new RenderContext
        {
            ItemWidth = 480,
            GlyphEffects = new(LyricGlyphEffects.Lift, new Move(), new Turn())
        };
        LyricTextLayoutSnapshot layout;
        using (var session = target.CreateDrawingSession())
            layout = new Win2DLyricTextLayouter().CreateLayout(new()
            {
                Session = session, Context = normal, Typography = RenderTypography.Default,
                Text = "星空", Tokens = new[] { new LyricTextToken("星空", 0, 900, null) },
                LineStartTime = 0, LineEndTime = 900, CanvasHeight = 200, TextPadding = 16,
                LyricFontSize = 48, FontFamily = "Microsoft YaHei UI",
                IdleColor = Colors.Gray, FocusingColor = Colors.White
            });

        using (layout)
        {
            var baseline = Draw(normal, 450);
            var composed = Draw(custom, 450);
            if (!composed.Any(b => b != 0) || composed.SequenceEqual(baseline) ||
                composed.SequenceEqual(Draw(custom, 820)) || !composed.SequenceEqual(Draw(custom, 450)) ||
                !baseline.SequenceEqual(Draw(normal, 450)))
                throw new Exception("Effects leaked across frames, seeks or views.");
        }

        byte[] Draw(RenderContext context, double time)
        {
            context.PreciseLyricTime = time;
            using (var session = target.CreateDrawingSession())
            {
                session.Clear(Colors.Transparent);
                var origin = Matrix3x2.CreateTranslation(40, 50);
                session.Transform = origin;
                renderer.Render(session, layout, context);
                if (session.Transform != origin) throw new Exception("Local transform escaped the glyph.");
            }
            return target.GetPixelBytes();
        }
    }

    private sealed class Move : LyricGlyphEffect
    {
        internal override void Apply(in LyricGlyphFrame frame, in LyricGlyphSample glyph, ref LyricGlyphPose pose)
        {
            if (frame.Layer != LyricTextLayer.Lyric) return;
            pose.Then(Matrix3x2.CreateTranslation(12, 0));
            pose.LiftBy(2);
            pose.Fade(0.5f);
            pose.AddGlow(0.8f, 3);
        }
    }

    private sealed class Turn : LyricGlyphEffect
    {
        internal override bool KeepsTailAlive(in LyricGlyphFrame frame) =>
            frame.TimeMs >= frame.LineEndMs && frame.TimeMs < frame.LineEndMs + 200;

        internal override void Apply(in LyricGlyphFrame frame, in LyricGlyphSample glyph, ref LyricGlyphPose pose)
        {
            if (frame.Layer != LyricTextLayer.Lyric) return;
            var progress = glyph.ProgressAt(frame.TimeMs, overlap: 0.7f);
            pose.Then(Matrix3x2.CreateRotation(progress * 0.5f, glyph.Center));
            pose.LiftBy(3);
            pose.Fade(0.5f);
            pose.AddGlow(0.4f, 6);
        }
    }
}
