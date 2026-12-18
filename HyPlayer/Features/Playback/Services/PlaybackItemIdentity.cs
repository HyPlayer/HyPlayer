namespace HyPlayer.Features.Playback.Services;

public sealed record PlaybackItemIdentity(
    string ProviderId,
    string TypeId,
    string ActualId,
    string? MainSongId = null);
