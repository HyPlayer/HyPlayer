using System;

namespace HyPlayer.Shell.ExpandedPlayer.ExpandedCanvas;

[Flags]
public enum FrameMarkers
{
    None = 0,
    LineChange = 1,
    Layout = 2,
    Seek = 4,
    TrackChange = 8,
    Transition = 16
}
