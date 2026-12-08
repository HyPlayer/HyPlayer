using System;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using HyPlayer.NeteaseApi.Bases;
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

    private readonly SharedRequest<CachedSongUrl?> _requests = new();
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

    public async Task<ResolvedSongUrl?> ResolveAsync(string songId, string level, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(songId))
            return null;

        var cacheKey = Key(songId, level);
        if (!TryFresh(cacheKey, out var cached))
        {
            cached = await _requests.RunAsync(cacheKey, async token =>
            {
                if (TryFresh(cacheKey, out var existing)) return existing;
                var value = await SimpleCacher.GetOrCreateCacheAsync<CachedSongUrl>(CacheType.SongUrl, cacheKey,
                    () => FetchAsync(songId, level, token), _cacheLifetime, cancellationToken: token,
                    propagateCreatorErrors: true).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                if (value is null) throw new InvalidOperationException(FetchFailedMessage);
                _cache[cacheKey] = value;
                PruneExpired();
                return value;
            }, ct).ConfigureAwait(false);
        }
        return ToResolved(cached!);
    }

    private string Key(string songId, string level) => $"{_provider.LoginedUser?.ActualId ?? "guest"}_{songId}_{level}";

    private bool TryFresh(string key, out CachedSongUrl? value) =>
        _cache.TryGetValue(key, out value) && DateTime.UtcNow - value.FetchedAt < _cacheLifetime;

    internal async Task<ResolvedSongUrl?> ReadCachedOnlyAsync(string songId, string level, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var key = Key(songId, level);
        if (!_cache.TryGetValue(key, out var value))
            value = await SimpleCacher.ReadOnlyAsync<CachedSongUrl>(CacheType.SongUrl, key, ct)
                .ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return value is null ? null : ToResolved(value);
    }

    private ResolvedSongUrl? ToResolved(CachedSongUrl cached)
    {
        var songUrl = cached.Item;
        if (songUrl.FreeTrialInfo is not null && _apiSettings.JumpVipSongPlaying)
            return null;

        var url = songUrl.Url;
        if (string.IsNullOrWhiteSpace(url))
            return null;

        if (_apiSettings.UseHttpWhenGettingSongs && url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            url = "http://" + url["https://".Length..];

        return Uri.TryCreate(url, UriKind.Absolute, out var uri)
            ? new ResolvedSongUrl(uri, songUrl)
            : null;
    }

    private async Task<CachedSongUrl?> FetchAsync(string songId, string level, CancellationToken ct)
    {
        var item = await RetryPolicies.UrlFetch
            .ExecuteAsync(token => RequestAsync(songId, level, token), ct)
            .ConfigureAwait(false);
        return new CachedSongUrl(item, DateTime.UtcNow);
    }

    private async Task<SongUrlResponse.SongUrlItem> RequestAsync(string songId, string level, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var result = await _provider
            .RequestAsync(NeteaseApis.SongUrlApi, new SongUrlRequest { Id = songId, Level = level }, ct)
            .ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (result.IsError)
        {
            if (result.Error is ExceptionedErrorBase { InnerException: HttpRequestException network })
                throw new HttpRequestException(network.Message, network, network.StatusCode);
            if (result.Error is ExceptionedErrorBase { InnerException: OperationCanceledException or TimeoutException })
                throw new TimeoutException("歌曲地址请求超时", result.Error);
            if (result.Error.ErrorCode is >= 400 and <= 599)
                throw new HttpRequestException($"歌曲地址请求失败（HTTP {result.Error.ErrorCode}）", result.Error,
                    (HttpStatusCode)result.Error.ErrorCode);
            throw new InvalidOperationException(FetchFailedMessage, result.Error);
        }

        if (result.Value?.SongUrls is not { Length: > 0 } songUrls || songUrls[0].Code != 200)
            throw new InvalidOperationException(FetchFailedMessage);

        return songUrls[0];
    }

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
