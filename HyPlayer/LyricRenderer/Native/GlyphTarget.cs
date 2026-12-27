#nullable enable
using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Text;
using Windows.Foundation;
using WinRT;

namespace HyPlayer.LyricRenderer.Native;

/// <summary>Owns one recording until the end of the using scope. Never close the parent.</summary>
internal readonly ref struct GlyphRecording
{
    internal GlyphTarget Target { get; }

    internal GlyphRecording(CanvasDrawingSession parent, CanvasCommandList list,
        CanvasTextRenderingParameters? parameters)
    {
        if (GlyphSubmission.Available && parameters is not null)
        {
            Target = new(parent, GlyphSubmission.Open(list, parameters));
            return;
        }

        var session = list.CreateDrawingSession();
        try
        {
            session.TextRenderingParameters = parameters;
            Target = new(session);
        }
        catch
        {
            session.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        if (Target.Recording != 0) GlyphSubmission.End(Target.Recording);
        else Target.Resources.Dispose();
    }
}

/// <summary>
/// A borrowed target for a synchronous text pass. Resources is always the original
/// managed session. For a native recording, it is only used as a resource creator.
/// </summary>
internal readonly ref struct GlyphTarget(CanvasDrawingSession resources, nint recording = 0)
{
    internal CanvasDrawingSession Resources { get; } = resources;
    internal nint Recording { get; } = recording;

    public static implicit operator GlyphTarget(CanvasDrawingSession session) => new(session);

    // Each layer starts at the original transform. A new recording starts at identity.
    internal Matrix3x2 BaseTransform => Recording == 0 ? Resources.Transform : Matrix3x2.Identity;

    internal unsafe void SetTransform(Matrix3x2 transform)
    {
        if (Recording == 0) Resources.Transform = transform;
        else ExceptionHelpers.ThrowExceptionForHR(GlyphSubmission.SetTransform(Recording, &transform));
    }

    internal unsafe void DrawImage(ICanvasImage image, float x, float y, Rect? source = null)
    {
        if (Recording == 0)
        {
            if (source is { } rect) Resources.DrawImage(image, x, y, rect, 1);
            else Resources.DrawImage(image, x, y);
            return;
        }

        var area = source.GetValueOrDefault();
        var hr = GlyphSubmission.DrawImage(Recording, GlyphSubmission.Borrow(image), x, y, source.HasValue ? &area : null);
        System.GC.KeepAlive(image);
        ExceptionHelpers.ThrowExceptionForHR(hr);
    }

    internal unsafe Layer PushLayer(float opacity, Rect? clip = null)
    {
        if (Recording == 0)
            return new(clip is { } rect ? Resources.CreateLayer(opacity, rect) : Resources.CreateLayer(opacity), 0);

        var area = clip.GetValueOrDefault();
        ExceptionHelpers.ThrowExceptionForHR(GlyphSubmission.PushLayer(Recording, opacity,
            clip.HasValue ? &area : null, out var layer));
        return new(null, layer);
    }

    internal readonly ref struct Layer(CanvasActiveLayer? managed, nint native)
    {
        public void Dispose()
        {
            if (native != 0) GlyphSubmission.End(native);
            else managed?.Dispose();
        }
    }
}
