#nullable enable

namespace HyPlayer.LyricRenderer.Text;

internal readonly record struct LyricEmphasisGroup(long Start, float Duration, float Amount, float Blur, int Count)
{
    public long ActiveFrom => Start - LyricEmphasisPlan.FloatLead;
    public long ActiveUntil => Start + (long)(Duration / 2.5f + Duration * LyricEmphasisPlan.FloatDurationScale);
}
