using System;

namespace HyPlayer.Features.Playback.Services;

public sealed class SeekRequestedEventArgs(TimeSpan position) : EventArgs
{
    public TimeSpan Position { get; } = position;
}
