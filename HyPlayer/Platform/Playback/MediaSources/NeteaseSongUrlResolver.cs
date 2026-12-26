using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using HyPlayer.Domain.Settings;
using HyPlayer.NeteaseApi.ApiContracts;
using HyPlayer.NeteaseApi.ApiContracts.Song;
using HyPlayer.Platform.Network;
using HyPlayer.Platform.Storage.Cache;

namespace HyPlayer.Platform.Playback.MediaSources;

public sealed class NeteaseSongUrlResolver
{
    private const string FetchFailedMessage = "下载链接获取失败";
    private static readonly TimeSpan _cacheLifetime = TimeSpan.FromMinutes(20);

    private readonly ApiSettings _apiSettings;
    private readonly ConcurrentDictionary<string, CachedSongUrl> _cache = new();
    private readonly PlaybackSettings _playbackSettings;
    private readonly NeteaseProvider.NeteaseProvider _provider;

    public NeteaseSongUrlResolver(
        NeteaseProvider.NeteaseProvider provider,
        PlaybackSettings playbackSettings,
        ApiSettings apiSettings)
    {
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));
        _playbackSettings = playbackSettings ?? throw new ArgumentNullException(nameof(playbackSettings));
        _apiSettings = apiSettings ?? throw new ArgumentNullException(nameof(apiSettings));
    }

    public Task<ResolvedSongUrl?> ResolveAsync(string songId, CancellationToken ct)
    {
        return ResolveAsync(songId, _playbackSettings.AudioRate, ct);
    }

    public async Task<ResolvedSongUrl?> ResolveAsync(string songId, string level, CancellationToken ct,
        bool allowDolby = true)
    {
        ct.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(songId))
            return null;

        var preferDolby = allowDolby && _playbackSettings.PreferDolbyAtmos;
        var cacheKey = preferDolby ? $"{songId}_dolby_{level}" : $"{songId}_{level}";
        if (!_cache.TryGetValue(cacheKey, out var cached) || DateTime.UtcNow - cached.FetchedAt >= _cacheLifetime)
        {
            cached = await SimpleCacher
                .GetOrCreateCacheOrThrowAsync<CachedSongUrl>(
                    CacheType.SongUrl,
                    cacheKey,
                    () => FetchAsync(songId, level, preferDolby, ct),
                    _cacheLifetime,
                    cancellationToken: ct)
                .ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (cached is null)
                throw new SongUrlException(songId, level, "未获取到音源数据");

            _cache[cacheKey] = cached;
            PruneExpired();
        }

        var songUrl = cached.Item;
        if (songUrl.FreeTrialInfo is not null && _apiSettings.JumpVipSongPlaying)
            return null;

        var url = songUrl.Url;
        if (string.IsNullOrWhiteSpace(url))
            throw new SongUrlException(songId, level, $"单曲 code={songUrl.Code}，播放地址为空");

        if (_apiSettings.UseHttpWhenGettingSongs && url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            url = "http://" + url["https://".Length..];

        return Uri.TryCreate(url, UriKind.Absolute, out var uri)
            ? new ResolvedSongUrl(uri, songUrl)
            : throw new SongUrlException(songId, level, $"单曲 code={songUrl.Code}，播放地址无效");
    }

    internal async Task<CachedSongUrl> FetchAsync(string songId, string level, bool preferDolby, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (preferDolby && await TryRequestDolbyAsync(songId, ct).ConfigureAwait(false) is { } dolby)
            return new CachedSongUrl(dolby.Item, DateTime.UtcNow);

        var (item, message) = await RetryPolicies.UrlFetch
            .ExecuteAsync(() => RequestAsync(songId, level, ct))
            .ConfigureAwait(false);
        if (item.FreeTrialInfo is null && !Uri.TryCreate(item.Url, UriKind.Absolute, out _))
        {
            var reason = string.IsNullOrWhiteSpace(item.Url) ? "播放地址为空" : "播放地址无效";
            throw new SongUrlException(songId, level, $"单曲 code={item.Code}，{reason}，message={message}");
        }

        return new CachedSongUrl(item, DateTime.UtcNow);
    }

    internal async Task<ResolvedSongUrl?> TryRequestDolbyAsync(string songId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var result = await _provider.RequestAsync(new DesktopSongUrlApi(),
            new SongUrlRequest { Id = songId, Level = "dolby" }, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        // A 200 response can be AV3A or a lower quality unrelated to the user's preference.
        // The API also reports encodeType=mp3 on DD+ tracks. Check the actual container.
        if (result.IsSuccess && result.Value?.SongUrls is
            [{ Code: 200, Level: "dolby", Type: "mp4" or "m4a", FreeTrialInfo: null } dolby]
            && dolby.Id == songId && Uri.TryCreate(dolby.Url, UriKind.Absolute, out var uri)
            && uri.Scheme is "https" or "http")
            return new ResolvedSongUrl(uri, dolby);

        return null;
    }

    private async Task<(SongUrlResponse.SongUrlItem Item, string? Message)> RequestAsync(
        string songId, string level, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var result = await _provider
            .RequestAsync(NeteaseApis.SongUrlApi, new SongUrlRequest { Id = songId, Level = level }, ct)
            .ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (result.IsError)
            throw new SongUrlException(songId, level, "接口请求失败", result.Error);

        var response = result.Value;
        var item = response?.SongUrls is [var first, ..] ? first : null;
        if (item is null || item.Code != 200)
        {
            var reason = item is null ? "歌曲数据为空" : $"单曲 code={item.Code}";
            throw new SongUrlException(songId, level,
                $"接口 code={response?.Code}，{reason}，message={response?.Message}");
        }

        return (item, response.Message);
    }

    internal sealed class SongUrlException(string songId, string level, string reason, Exception? inner = null)
        : InvalidOperationException(
            $"{FetchFailedMessage}（网易云音乐 SongUrl，歌曲 ID={songId}，请求音质={level}，{reason}）", inner) { }

    private void PruneExpired()
    {
        var now = DateTime.UtcNow;
        foreach (var pair in _cache)
            if (now - pair.Value.FetchedAt >= _cacheLifetime)
                _cache.TryRemove(pair);
    }

}

public sealed record CachedSongUrl(SongUrlResponse.SongUrlItem Item, DateTime FetchedAt);

public sealed record ResolvedSongUrl(Uri Uri, SongUrlResponse.SongUrlItem Item);
