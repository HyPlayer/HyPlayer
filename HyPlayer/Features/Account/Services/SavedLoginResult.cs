namespace HyPlayer.Features.Account.Services;

public sealed record SavedLoginResult(SavedLoginStatus Status, string? ErrorMessage = null);
