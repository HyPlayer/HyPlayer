using System;
using HyPlayer.PlayCore.Abstraction.Models.SingleItems;
using HyPlayer.UWP.Chopin.Abstractions.Interfaces;

namespace HyPlayer.Features.Playback.Transitions;

public sealed class TrackTransitionContext
{
    public required ITrackTransitionHost Host { get; init; }
    public required IPlaybackSource Source { get; init; }
    public required long Generation { get; init; }
    public required TimeSpan Position { get; init; }
    public required TimeSpan Duration { get; init; }
    public required bool CanPreload { get; init; }
    public required TimeSpan CrossFadeDuration { get; init; }
    public SingleSongBase? Song { get; init; }
}
