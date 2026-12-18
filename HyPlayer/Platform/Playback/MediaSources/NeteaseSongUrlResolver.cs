using System;
using System.Threading;
using System.Threading.Tasks;
using HyPlayer.Domain.Settings;
using HyPlayer.NeteaseApi.ApiContracts;
using HyPlayer.NeteaseApi.ApiContracts.Song;
using HyPlayer.Platform.Network;

namespace HyPlayer.Platform.Playback.MediaSources;

public sealed class NeteaseSongUrlResolver
{
    private const string FetchFailedMessage = "下载链接获取失败";

    private readonly ApiSettings _apiSettings;
    private readonly NeteaseProvider.NeteaseProvider _provider;

    public NeteaseSongUrlResolver(
        NeteaseProvider.NeteaseProvider provider,
        ApiSettings apiSettings)
    {
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));
        _apiSettings = apiSettings ?? throw new ArgumentNullException(nameof(apiSettings));
    }

    public async Task<ResolvedSongUrl?> ResolveAsync(string? songId, string level, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(songId))
            return null;

        var songUrl = await RetryPolicies.UrlFetchPolicy
            .ExecuteAsync(token => RequestAsync(songId, level, token), ct)
            .ConfigureAwait(false);
        if (songUrl.FreeTrialInfo is not null && _apiSettings.JumpVipSongPlaying)
            return null;

        var url = songUrl.Url;
        if (string.IsNullOrWhiteSpace(url))
            return null;

        return Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https"
            ? new ResolvedSongUrl(uri, songUrl)
            : null;
    }

    private async Task<SongUrlResponse.SongUrlItem> RequestAsync(string songId, string level, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var result = await _provider
            .RequestAsync(NeteaseApis.SongUrlApi, new SongUrlRequest { Id = songId, Level = level }, ct)
            .ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (result.IsError)
            throw new InvalidOperationException(FetchFailedMessage, result.Error);

        if (result.Value?.SongUrls is not { Length: > 0 } songUrls || songUrls[0].Code != 200)
            throw new InvalidOperationException(FetchFailedMessage);

        return songUrls[0];
    }

}
