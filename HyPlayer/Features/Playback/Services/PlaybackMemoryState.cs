using System.Collections.Generic;

namespace HyPlayer.Features.Playback.Services;

public sealed record PlaybackMemoryState(
    int Version,
    List<PlaybackItemIdentity> Queue,
    PlaybackItemIdentity? CurrentItem,
    int CurrentIndex,
    long PositionMilliseconds);
