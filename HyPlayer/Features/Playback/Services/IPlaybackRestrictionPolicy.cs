using System.Collections.Generic;
using HyPlayer.PlayCore.Abstraction.Models.SingleItems;

namespace HyPlayer.Features.Playback.Services;

public interface IPlaybackRestrictionPolicy
{
    PlaybackDenial? Deny(PlaybackRequest request, IReadOnlyList<SingleSongBase>? songs);

    bool HandlePlaybackFailure(SingleSongBase? song);

    /// <summary>Schedules room-controlled advancement and returns whether the normal transition was handled.</summary>
    /// <param name="song">The song whose playback completed.</param>
    /// <returns>True when the policy owns advancement.</returns>
    bool HandleTrackCompleted(SingleSongBase song);

    /// <summary>Records an explicit play/pause request and optionally handles it while preparing a room track.</summary>
    /// <param name="isPlaying">The requested playback state.</param>
    /// <returns>True when the policy will apply the request after preparation.</returns>
    bool HandlePlaybackIntent(bool isPlaying);
}
