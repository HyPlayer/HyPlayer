using HyPlayer.Domain;
using Windows.UI;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.UI;
using Microsoft.Graphics.Canvas.UI.Xaml;
using System.Numerics;

namespace HyPlayer.Shell.ExpandedPlayer.ExpandedCanvas;

/// <summary>
///     Win2D composable layer that renders lyrics through the shared LyricRenderView.
/// </summary>
public sealed class LyricsLayer : IExpandedCanvasLayer
{
    private readonly ExpandedCanvasState _state;

    public LyricsLayer(ExpandedCanvasState state)
    {
        _state = state;
    }

    public string LayerName => "Lyrics";
    public int Order => 20;

    public bool NeedsFrames
    {
        get
        {
            var box = _state.LyricBox;
            if (box is null || _state.WindowMode == ExpandedWindowMode.CoverOnly) return false;
            var opacity = _state.LyricOpacity;
            if (opacity <= 0.001f) return false;
            return opacity < 0.999f || box.NeedsFrames;
        }
    }

    /// <inheritdoc />
    public void CreateResources(CanvasAnimatedControl sender, CanvasCreateResourcesEventArgs args)
    {
    }

    /// <inheritdoc />
    public void Update(ICanvasAnimatedControl sender, CanvasAnimatedUpdateEventArgs args)
    {
    }

    /// <inheritdoc />
    public void Draw(ICanvasAnimatedControl sender, CanvasDrawingSession session, CanvasTimingInformation timing)
    {
        // Tint the background before drawing text, including during lyric fades.
        if (_state.BoundlessMode)
        {
            var size = sender.Size;
            var tint = _state.IsBrightTheme ? Color.FromArgb(56, 255, 255, 255) : Color.FromArgb(56, 0, 0, 0);
            session.FillRectangle(0, 0, (float)size.Width, (float)size.Height, tint);
        }

        var box = _state.LyricBox;
        if (box is null) return;

        if (_state.WindowMode == ExpandedWindowMode.CoverOnly)
        {
            box.CancelScrolling();
            return;
        }

        box.RenderOriginX = _state.LyricRenderXOffset;
        box.RenderOriginY = _state.LyricRenderYOffset;
        var opacity = _state.LyricOpacity;
        if (opacity <= 0.001f) return;
        using var fadeLayer = opacity < 0.999f ? session.CreateLayer(opacity) : null;
        var originalTransform = session.Transform;
        try
        {
            session.Transform = Matrix3x2.CreateTranslation(
                _state.LyricRenderXOffset,
                _state.LyricRenderYOffset) * originalTransform;
            box.Draw(session, timing);
        }
        finally
        {
            session.Transform = originalTransform;
        }
    }
}
