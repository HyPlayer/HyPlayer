namespace HyPlayer.Features.Account.Services;

public sealed record AuthDeviceRegisterResult(
    bool IsSuccess,
    string? TemporaryUserId = null,
    string? ErrorMessage = null);
