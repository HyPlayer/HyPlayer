namespace HyPlayer.Application.Loading;

public sealed record LoadFailure(LoadFailureKind Kind, string Reason, string Detail)
{
    public bool IsSilent => Kind == LoadFailureKind.Cancelled;
    public bool CanRetry => Kind is not (LoadFailureKind.Cancelled or LoadFailureKind.NotLoggedIn);
}
