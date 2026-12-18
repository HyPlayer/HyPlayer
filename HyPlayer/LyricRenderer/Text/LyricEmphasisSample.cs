#nullable enable

namespace HyPlayer.LyricRenderer.Text;

internal readonly record struct LyricEmphasisSample(
    float Scale,
    float OffsetX,
    float OffsetY,
    float GlowOpacity,
    float GlowRadius);
