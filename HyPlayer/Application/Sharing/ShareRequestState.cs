namespace HyPlayer.Application.Sharing;

/// <summary>
///     Identifies which share entry point initiated the current system share request.
/// </summary>
public sealed class ShareRequestState
{
    public ShareRequestKind RequestedKind { get; private set; }

    public void Request(ShareRequestKind kind)
    {
        RequestedKind = kind;
    }
}
