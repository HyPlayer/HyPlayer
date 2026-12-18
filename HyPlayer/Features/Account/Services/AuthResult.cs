namespace HyPlayer.Features.Account.Services;

public sealed record AuthResult(bool IsSuccess, string? ErrorMessage = null);
