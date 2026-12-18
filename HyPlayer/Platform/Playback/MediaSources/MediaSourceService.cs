using System;
using System.Threading;
using System.Threading.Tasks;
using HyPlayer.Domain.Settings;
using HyPlayer.NeteaseProvider.Models;
using HyPlayer.PlayCore.Abstraction.Interfaces.Playback;
using HyPlayer.PlayCore.Abstraction.Interfaces.Provider;
using HyPlayer.PlayCore.Abstraction.Models.Resources;
using HyPlayer.PlayCore.Abstraction.Models.SingleItems;

namespace HyPlayer.Platform.Playback.MediaSources;

public sealed class MediaSourceService : IPlaybackQualitySelector, IPlaybackResourceResolver
{
    private readonly PlaybackSettings _playbackSettings;
    private readonly NeteaseSongUrlResolver _urlResolver;

    public MediaSourceService(
        NeteaseSongUrlResolver urlResolver,
        PlaybackSettings playbackSettings)
    {
        _urlResolver = urlResolver ?? throw new ArgumentNullException(nameof(urlResolver));
        _playbackSettings = playbackSettings ?? throw new ArgumentNullException(nameof(playbackSettings));
    }

    public ResourceQualityTag? GetPlaybackQualityTag(SingleSongBase song)
    {
        return IsNeteaseSong(song) ? new NeteaseMusicQualityTag(_playbackSettings.AudioRate) : null;
    }

    public Task<MusicResourceBase?> ResolvePlaybackResourceAsync(
        SingleSongBase song,
        IMusicResourceProvidable provider,
        ResourceQualityTag? qualityTag,
        CancellationToken ctk = default)
    {
        return provider is NeteaseProvider.NeteaseProvider
            ? ResolveAsync(song, qualityTag, ctk)
            : provider.GetMusicResourceAsync(song, qualityTag, ctk);
    }

    private async Task<MusicResourceBase?> ResolveAsync(
        SingleSongBase song,
        ResourceQualityTag? qualityTag,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var requestedLevel = qualityTag is NeteaseMusicQualityTag tag && !string.IsNullOrWhiteSpace(tag.Quality)
            ? tag.Quality
            : _playbackSettings.AudioRate;
        var resolved = await _urlResolver
                .ResolveAsync(NeteaseTrack.IdOf(song), requestedLevel, ct)
                .ConfigureAwait(false);
        return resolved is null ? null : CreateResource(song, resolved);
    }

    private static bool IsNeteaseSong(SingleSongBase song)
    {
        return song.ProviderId == "ncm" && !string.IsNullOrWhiteSpace(NeteaseTrack.IdOf(song));
    }

    private static NeteaseMediaResource CreateResource(SingleSongBase song, ResolvedSongUrl resolved)
    {
        var songUrl = resolved.Item;
        return new NeteaseMediaResource(song)
        {
            Md5 = songUrl.Md5,
            Size = songUrl.Size,
            BitRate = songUrl.BitRate,
            EncodeType = songUrl.EncodeType,
            Time = songUrl.Time,
            MusicType = songUrl.Type,
            ExtensionName = string.IsNullOrWhiteSpace(songUrl.Type) ? songUrl.EncodeType : songUrl.Type,
            Level = songUrl.Level,
            GainDb = songUrl.Gain,
            Peak = songUrl.Peak,
            ResourceName = song.Name,
            HasContent = true,
            Uri = resolved.Uri
        };
    }
}
