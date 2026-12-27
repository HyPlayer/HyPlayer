using HyPlayer.Domain;
using HyPlayer.Shell.ExpandedPlayer;
using TUnit.Core;

namespace HyPlayer.Playback.Tests;

public sealed class BoundlessLayoutTests
{
    [Test]
    public void CompactAndExpandedControlsNeverShowTwoProgressBars()
    {
        if (BoundlessLayout.Controls(true, true, false, false) != (true, true, false) ||
            BoundlessLayout.Controls(true, true, true, false) != (false, false, true) ||
            BoundlessLayout.Controls(true, true, true, true) != (true, false, false))
            throw new InvalidOperationException("Wrong controls for compact, expanded or immersive mode.");
    }

    [Test]
    public void LeavingBoundlessCoverRestoresTheSelectedControls()
    {
        if (BoundlessLayout.Controls(false, true, false, false) != (false, false, true) ||
            BoundlessLayout.Controls(false, false, false, false) != (false, false, false))
            throw new InvalidOperationException("Compact controls leaked into a different layout.");
    }

    [Test]
    [Arguments(1920, 1080, ExpandedWindowMode.Both, 960)]
    [Arguments(2560, 1080, ExpandedWindowMode.Both, 1080)]
    [Arguments(900, 1200, ExpandedWindowMode.Both, 450)]
    [Arguments(320, 640, ExpandedWindowMode.CoverOnly, 320)]
    [Arguments(1280, 720, ExpandedWindowMode.CoverOnly, 720)]
    public void ArtworkAndControlsFitTheVisibleColumn(int width, int height, ExpandedWindowMode mode, int expectedWidth)
    {
        var layout = BoundlessLayout.Measure(width, height, mode);
        var column = mode == ExpandedWindowMode.Both ? width / 2.0 : width;
        if (layout.ColumnWidth != column || layout.CoverWidth != expectedWidth || layout.InfoWidth < 280 ||
            layout.InfoWidth + 2 * layout.Inset > column + 0.01)
            throw new InvalidOperationException($"Unexpected layout at {width}x{height}: {layout}");
    }

    [Test]
    public void StaticBackgroundsOnlyUseIsolationWhileBoundlessIsActive()
    {
        foreach (var selected in Enum.GetValues<BackgroundType>())
        {
            var expected = selected is BackgroundType.CoverBlur or BackgroundType.CoverTheme
                ? BackgroundType.Isolation : selected;
            if (BoundlessLayout.ResolveBackground(selected, true) != expected ||
                BoundlessLayout.ResolveBackground(selected, false) != selected)
                throw new InvalidOperationException($"Background did not switch and restore correctly for {selected}.");
        }
    }
}
