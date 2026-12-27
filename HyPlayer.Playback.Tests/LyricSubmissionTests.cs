using System.Numerics;
using HyPlayer.LyricRenderer.Abstraction;
using HyPlayer.LyricRenderer.Native;
using HyPlayer.LyricRenderer.Text;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Brushes;
using Microsoft.Graphics.Canvas.Text;
using TUnit.Core;
using Windows.Foundation;
using Windows.UI;

namespace HyPlayer.Playback.Tests;

public sealed class LyricSubmissionTests
{
    [Test]
    public void ScratchBuffers_ShouldRetainOnlyTheSelectedSizes()
    {
        var buffers = new GlyphRunBuffers();
        for (var n = 2; n <= 120; n++)
        {
            var glyphs = buffers.GetForDraw(n);
            if (glyphs.Length < n || !GlyphSubmission.Available && glyphs.Length != n)
                throw new Exception("Incompatible buffer length for the selected submission path.");
        }
        var expected = GlyphSubmission.Available ? 254 : 7259;
        if (buffers.RetainedGlyphs != expected) throw new Exception("Unexpected scratch storage.");
    }

    [Test]
    public void Recording_ShouldPreserveClipTransformAndGlyphCountAfterBufferReuse()
    {
        Win2DTestHost.Initialize();
        using var device = new CanvasDevice();
        using var target = new CanvasRenderTarget(device, 360, 150, 144);
        using var brush = new CanvasSolidColorBrush(device, Colors.White);
        var context = new RenderContext { ItemWidth = 350, Dpi = 144 };
        using var parent = target.CreateDrawingSession();
        using var layout = Layout(parent, context);
        var state = layout.LyricGlyphClusters[0].BaseState;
        var exact = Enumerable.Repeat(state.Glyphs[0], 5).ToArray();
        var scratch = context.GlyphBuffers.GetForDraw(exact.Length);
        Array.Fill(scratch, exact[0]); // Any extra glyphs would be visible.
        var origin = new Vector2(20.5f, 65);
        var transform = Matrix3x2.CreateTranslation(3.75f, 5.5f);
        var clip = new Rect(27, 0, 300, 120);
        using var reference = new CanvasCommandList(device);
        using (var drawing = reference.CreateDrawingSession())
        {
            drawing.TextRenderingParameters = context.TextParameters;
            drawing.Transform = transform;
            using var layer = drawing.CreateLayer(0.75f, clip);
            drawing.DrawGlyphRun(origin, state.FontFace, state.FontSize, exact,
                state.IsSideways, state.BidiLevel, brush, state.MeasuringMode);
        }

        using var recorded = new CanvasCommandList(device);
        using (var pass = new GlyphRecording(parent, recorded, context.TextParameters))
        {
            var destination = pass.Target;
            if ((destination.Recording != 0) != GlyphSubmission.Available)
                throw new Exception("Unexpected session backend.");
            destination.SetTransform(transform);
            using var layer = destination.PushLayer(0.75f, clip);
            GlyphSubmission.Draw(destination, state.FontFace, state.FontSize, scratch, exact.Length,
                origin, state.IsSideways, state.BidiLevel, brush, state.MeasuringMode);
            Array.Clear(scratch);
        }
        if (parent.Transform != Matrix3x2.Identity) throw new Exception("Changed the parent session.");
        var expected = Pixels(reference);
        if (!expected.Any(b => b != 0) || !expected.SequenceEqual(Pixels(recorded)))
            throw new Exception("Glyph count, clip or recorded pixels changed.");

        byte[] Pixels(CanvasCommandList content)
        {
            using var surface = new CanvasRenderTarget(device, 360, 150, 144);
            using (var session = surface.CreateDrawingSession())
            {
                session.Clear(Colors.Transparent);
                session.DrawImage(content);
            }
            return surface.GetPixelBytes();
        }
    }

    [Test]
    public void RepeatedSubmission_ShouldNotBoxNativeGlyphArrays()
    {
        Win2DTestHost.Initialize();
        using var device = new CanvasDevice();
        using var list = new CanvasCommandList(device);
        using var drawing = list.CreateDrawingSession();
        using var brush = new CanvasSolidColorBrush(device, Colors.White);
        using var layout = Layout(drawing, new RenderContext { ItemWidth = 350 });
        var state = layout.LyricGlyphClusters[0].BaseState;
        for (var i = 0; i < 100; i++) Draw();
        var start = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 1000; i++) Draw();
        var bytes = GC.GetAllocatedBytesForCurrentThread() - start;
        if (GlyphSubmission.Available && bytes != 0)
            throw new Exception($"Native glyph calls allocated {bytes} bytes.");

        void Draw() => GlyphSubmission.Draw(drawing, state.FontFace, state.FontSize,
            state.Glyphs, state.Glyphs.Length, state.Origin, state.IsSideways, state.BidiLevel, brush, state.MeasuringMode);
    }

    private static LyricTextLayoutSnapshot Layout(CanvasDrawingSession drawing, RenderContext context) =>
        new Win2DLyricTextLayouter().CreateLayout(new()
        {
            Session = drawing, Context = context, Typography = RenderTypography.Default, Text = "月",
            Tokens = Array.Empty<LyricTextToken>(), LineStartTime = 0, LineEndTime = 1000,
            TextPadding = 16, CanvasHeight = 150, LyricFontSize = 32, FontFamily = "Microsoft YaHei UI"
        });
}
