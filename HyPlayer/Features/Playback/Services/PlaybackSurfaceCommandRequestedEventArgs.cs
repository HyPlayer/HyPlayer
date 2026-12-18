using System;

namespace HyPlayer.Features.Playback.Services;

public sealed class PlaybackSurfaceCommandRequestedEventArgs(PlaybackSurfaceCommand command, object? anchor) : EventArgs
{
    public PlaybackSurfaceCommand Command { get; } = command;
    public object? Anchor { get; } = anchor;
}
