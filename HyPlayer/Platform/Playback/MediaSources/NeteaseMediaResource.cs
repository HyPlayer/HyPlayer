using HyPlayer.NeteaseProvider.Models;
using HyPlayer.PlayCore.Abstraction.Models.SingleItems;

namespace HyPlayer.Platform.Playback.MediaSources;

public sealed class NeteaseMediaResource(SingleSongBase song) : NeteaseMusicResource
{
    public SingleSongBase Song { get; } = song;
}
