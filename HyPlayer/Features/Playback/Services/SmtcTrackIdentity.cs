namespace HyPlayer.Features.Playback.Services;

internal static class SmtcTrackIdentity
{
    public static string? Create(string? providerId, string? actualId)
    {
        if (string.IsNullOrWhiteSpace(providerId) || string.IsNullOrWhiteSpace(actualId))
            return null;

        return $"{providerId.ToUpperInvariant()}-{actualId}";
    }
}
