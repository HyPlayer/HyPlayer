namespace HyPlayer.Features.Account.Services;

public sealed record AuthQrKeyResult(bool IsSuccess, string? Key = null, string? ErrorMessage = null);
