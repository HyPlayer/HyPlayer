using System;

namespace HyPlayer.UI.Playback.PlayBar;

public sealed class PlayBarVisibilityChangedEventArgs(bool isActivated) : EventArgs
{
    public bool IsActivated { get; } = isActivated;
}
