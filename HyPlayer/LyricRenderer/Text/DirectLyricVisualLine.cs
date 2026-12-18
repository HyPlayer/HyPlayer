#nullable enable

namespace HyPlayer.LyricRenderer.Text;

/// <summary>A visual line prepared during layout rather than rediscovered on each frame.</summary>
internal sealed record DirectLyricVisualLine(int Start, int End, FocusedLineRevealTimeline Timeline, int[] SpanIndexes);
