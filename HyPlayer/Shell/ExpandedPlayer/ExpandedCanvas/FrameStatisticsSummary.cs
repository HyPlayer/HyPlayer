namespace HyPlayer.Shell.ExpandedPlayer.ExpandedCanvas;

public readonly record struct FrameStatisticsSummary(
    double LongestInterval,
    double LongestDraw,
    int LongFrames,
    int Frames,
    double AllocatedPerFrame,
    int Generation0,
    int Generation1,
    int Generation2,
    double PauseMilliseconds,
    FrameMarkers WorstMarkers);
