using Windows.UI.Xaml.Input;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.UI;
using Microsoft.Graphics.Canvas.UI.Xaml;

namespace HyPlayer.Shell.ExpandedPlayer.ExpandedCanvas;

/// <summary>
///     A single composable layer in the expanded Win2D canvas pipeline.
/// </summary>
public interface IExpandedCanvasLayer
{
    /// <summary>Human-readable identifier for diagnostics.</summary>
    string LayerName { get; }

    /// <summary>Lower values draw earlier; background layers should use lower indexes than lyric layers.</summary>
    int Order { get; }

    bool NeedsFrames { get; }

    /// <summary>Create or refresh Win2D resources owned by this layer.</summary>
    void CreateResources(CanvasAnimatedControl sender, CanvasCreateResourcesEventArgs args);

    /// <summary>Update time-based state before drawing this frame.</summary>
    void Update(ICanvasAnimatedControl sender, CanvasAnimatedUpdateEventArgs args);

    /// <summary>Draw this layer onto the shared drawing session.</summary>
    void Draw(ICanvasAnimatedControl sender, CanvasDrawingSession session, CanvasTimingInformation timing);

    /// <summary>Optional pointer handling hook. Return true when the event is consumed.</summary>
    bool TryHandlePointer(PointerRoutedEventArgs args)
    {
        return false;
    }
}
