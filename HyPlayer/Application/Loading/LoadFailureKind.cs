namespace HyPlayer.Application.Loading;

public enum LoadFailureKind
{
    Cancelled,
    Offline,
    Timeout,
    Interrupted,
    Server,
    Rejected,
    NotLoggedIn,
    Unknown
}
