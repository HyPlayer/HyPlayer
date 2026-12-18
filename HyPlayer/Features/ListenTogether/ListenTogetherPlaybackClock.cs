using System;

namespace HyPlayer.Features.ListenTogether;

internal sealed record ListenTogetherPlaybackClock(TimeSpan Position, long SampledAt, bool IsPlaying)
{
    internal TimeSpan At(long now) => Position + (IsPlaying
        ? TimeSpan.FromMilliseconds(Math.Max(0, now - SampledAt)) : TimeSpan.Zero);
}
