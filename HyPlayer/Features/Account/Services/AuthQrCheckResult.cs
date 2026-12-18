namespace HyPlayer.Features.Account.Services;

public sealed record AuthQrCheckResult(int Code = 0, string? ErrorMessage = null);
