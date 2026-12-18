using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Windows.ApplicationModel.Core;
using Windows.Storage.Streams;
using HyPlayer.NeteaseProvider.Models;
using HyPlayer.Platform.Xaml;
using HyPlayer.PlayCore.Abstraction.Interfaces.ProvidableItem;
using HyPlayer.PlayCore.Abstraction.Models;
using HyPlayer.PlayCore.Abstraction.Models.Resources;
using HyPlayer.PlayCore.Abstraction.Models.SingleItems;
using HyPlayer.UWP.Chopin.Abstractions.Interfaces;
using HyPlayer.UWP.Chopin.Abstractions.Models;

namespace HyPlayer.Features.Playback.Services;

public sealed class PlaybackNotificationService : IPlaybackNotificationService
{
    private const int CoverPixels = 1024;
    private readonly PlaybackStateService _state;
    private readonly IPlayer _player;
    private readonly Func<Action, Task> _dispatch;

    public PlaybackNotificationService(PlaybackStateService state, IPlayer player)
        : this(state, player, action => CoreApplication.MainView.Dispatcher.RunOnUIThreadAsync(action)) { }

    internal PlaybackNotificationService(PlaybackStateService state, IPlayer player, Func<Action, Task> dispatch)
    {
        _state = state;
        _player = player;
        _dispatch = dispatch;
        _state.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(PlaybackStateService.CoverUri) &&
                _player is AudioGraphPlayer { SMTCManager: not null } graphPlayer)
            {
                try
                {
                    graphPlayer.SMTCManager.UpdateThumbnail(CreateThumbnail(_state.CoverUri));
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"SMTC thumbnail update failed: {ex.Message}");
                }
            }
        };
    }

    internal static RandomAccessStreamReference? CreateThumbnail(Uri? uri) =>
        uri is null ? null : RandomAccessStreamReference.CreateFromUri(uri);

    public async Task OnTrackChangedAsync(SingleSongBase providerItem)
    {
        long track;
        lock (_state.TrackGate)
        {
            if (providerItem is null || !ReferenceEquals(providerItem, _state.NowPlayingProviderItem)) return;
            track = ++_state.TrackVersion;
        }

        bool IsCurrent() => track == _state.TrackVersion && ReferenceEquals(providerItem, _state.NowPlayingProviderItem);
        var current = false;
        await _dispatch(() =>
        {
            lock (_state.TrackGate)
            {
                if (!IsCurrent()) return;
                current = true;
                _state.CoverUri = null;
                UpdateSmtcDisplayInfo(providerItem);
            }
        });

        try
        {
            if (!current) return;
            var uri = await GetCoverUriAsync(providerItem).ConfigureAwait(false);
            if (uri is null) return;
            await _dispatch(() =>
            {
                lock (_state.TrackGate)
                {
                    if (IsCurrent()) _state.CoverUri = uri;
                }
            });
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Cover load failed: {ex.Message}");
        }
    }

    private void UpdateSmtcDisplayInfo(SingleSongBase providerItem)
    {
        if (_player is AudioGraphPlayer { SMTCManager: not null } graphPlayer)
        {
            var title = providerItem.Name;
            var artist = providerItem.CreatorList is { Count: > 0 } creators
                ? string.Join(" / ", creators)
                : string.Empty;
            var album = providerItem.Album?.Name ?? string.Empty;
            var trackIdentity = SmtcTrackIdentity.Create(providerItem.ProviderId, providerItem.ActualId);

            graphPlayer.SMTCManager.UpdateDisplayInfo(
                title,
                artist,
                album,
                trackIdentity);
        }
    }

    private static async Task<Uri?> GetCoverUriAsync(SingleSongBase providerItem)
    {
        if (providerItem is not IHasCover coverProvider) return null;

        var coverResult = await coverProvider.GetCoverAsync(new NeteaseImageResourceQualityTag(CoverPixels, CoverPixels));
        if (coverResult is IResourceResultOf<Uri?> nullableUriResult)
            return await nullableUriResult.GetResourceAsync();
        return null;
    }
}
