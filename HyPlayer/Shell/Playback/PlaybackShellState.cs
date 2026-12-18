namespace HyPlayer.Shell.Playback;

/// <summary>
///     Shell-level playback states.
///     Idle states (Compact, Expanded) represent terminal / settled states.
///     Transient states (ExpandAnimating, CollapseAnimating) represent mid-animation phases
///     during which further expand/collapse requests are rejected.
/// </summary>
public enum PlaybackShellState
{
    /// <summary>Compact PlayBar mode — the settled idle state when collapsed.</summary>
    Compact,

    /// <summary>Expanded player is animating open. Rejects further expand/collapse.</summary>
    ExpandAnimating,

    /// <summary>Expanded player is fully visible — the settled idle state when expanded.</summary>
    Expanded,

    /// <summary>Expanded player is animating closed. Rejects further expand/collapse.</summary>
    CollapseAnimating
}
