#nullable enable

namespace HyPlayer.LyricRenderer.Text;

internal readonly record struct FocusedLineRevealSpan(
    long StartTimeMs,
    long EndTimeMs,
    float Leading,
    float Trailing);
