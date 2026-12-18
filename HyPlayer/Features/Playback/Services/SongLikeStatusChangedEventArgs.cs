using System;

namespace HyPlayer.Features.Playback.Services;

public sealed class SongLikeStatusChangedEventArgs(bool isLiked) : EventArgs
{
    public bool IsLiked { get; } = isLiked;
}
