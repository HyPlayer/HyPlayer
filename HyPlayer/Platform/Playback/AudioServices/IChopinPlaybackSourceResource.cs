using System;
using System.Threading;
using System.Threading.Tasks;
using HyPlayer.PlayCore.Abstraction.Models.Resources;
using HyPlayer.UWP.Chopin.Abstractions.Models;

namespace HyPlayer.Platform.Playback.AudioServices;

public interface IChopinPlaybackSourceResource
{
    double? SuggestedVolume { get; }

    Func<CancellationToken, Task<MusicResourceBase?>>? ResolveFallbackAsync => null;

    Task<AudioGraphPlaybackSource?> CreatePlaybackSourceAsync(CancellationToken ctk = default);
}
