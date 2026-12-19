using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Windows.Storage;
using HyPlayer.Application.Notifications;
using HyPlayer.NeteaseProvider.Constants;
using HyPlayer.NeteaseProvider.Models;
using HyPlayer.Platform.Serialization;
using HyPlayer.PlayCore.Abstraction;
using HyPlayer.PlayCore.Abstraction.Interfaces.Provider;
using HyPlayer.PlayCore.Abstraction.Models.SingleItems;

namespace HyPlayer.Features.Playback.Services;

public sealed partial class PlaybackMemoryService : IPlaybackMemoryService, IDisposable
{
    private const int StateVersion = 1;
    private const string MemorySettingsKey = "playbackMemoryState";
    private const string MemoryFileName = "playbackMemoryState";
    private const int SaveDebounceMilliseconds = 1500;
    private const int SavePositionStepMilliseconds = 5000;
    private const int EndPositionResetThresholdMilliseconds = 5000;
    private readonly IPlaybackControlService _control;
    private readonly SemaphoreSlim _ioLock = new(1, 1);
    private readonly IProvidableItemRangeProvidable _itemRangeProvider;
    private readonly INotificationService _notification;

    private readonly PlayCoreBase _playCore;
    private readonly PlaybackStateService _state;
    private bool _initialized;
    private int _lastSavedPositionBucket = -1;
    private bool _restoring;
    // Suspension may precede the first RestoreAsync call. An empty in-memory
    // queue is not a request to erase the saved one during startup.
    private bool _restorePending = true;
    private CancellationTokenSource? _saveDebounceCts;

    public PlaybackMemoryService(
        PlayCoreBase playCore,
        PlaybackStateService state,
        IPlaybackControlService control,
        IProvidableItemRangeProvidable itemRangeProvider,
        INotificationService notification)
    {
        _playCore = playCore;
        _state = state;
        _control = control;
        _itemRangeProvider = itemRangeProvider;
        _notification = notification;
    }

    public void Dispose()
    {
        _state.PropertyChanged -= State_PropertyChanged;
        _saveDebounceCts?.Cancel();
        _saveDebounceCts?.Dispose();
        _ioLock.Dispose();
    }

    public Task InitializeAsync()
    {
        if (_initialized)
            return Task.CompletedTask;

        _initialized = true;
        _state.PropertyChanged += State_PropertyChanged;
        return Task.CompletedTask;
    }

    public async Task RestoreAsync()
    {
        if (_restoring)
            return;

        _restoring = true;
        try
        {
            var memory = await ReadStateAsync().ConfigureAwait(false);
            if (memory is null)
                return;

            _restorePending = true;
            await RestoreStateAsync(memory).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _notification.ShowMessage("恢复播放列表失败", ex.Message);
        }
        finally
        {
            _restoring = false;
        }
    }

    public async Task SaveNowAsync()
    {
        if (_restoring)
            return;

        _saveDebounceCts?.Cancel();
        await WriteCurrentStateAsync().ConfigureAwait(false);
    }

    public Task ClearAsync()
    {
        _saveDebounceCts?.Cancel();
        _restorePending = false;
        // An explicit empty queue prevents the legacy snapshot from being imported again.
        return WriteStateAsync(new PlaybackMemoryState(StateVersion, [], null, -1, 0));
    }

    private async Task RestoreStateAsync(PlaybackMemoryState memory)
    {
        var songs = await LoadSnapshotSongsAsync(memory.Queue, _itemRangeProvider).ConfigureAwait(false);
        if (songs.Count == 0 || (await _playCore.GetPlaylistAsync().ConfigureAwait(false)).Count != 0)
            return;

        await _playCore.InsertSongRangeAsync(songs).ConfigureAwait(false);
        var playbackQueue = await _playCore.GetOrderedPlaylistAsync().ConfigureAwait(false);
        if (playbackQueue.Count == 0)
            playbackQueue = await _playCore.GetPlaylistAsync().ConfigureAwait(false);
        if (playbackQueue.Count == 0)
            return;
        _restorePending = false;

        var index = FindQueueIndex(playbackQueue, memory.CurrentItem);
        if (index < 0 && memory.CurrentIndex >= 0 && memory.CurrentIndex < playbackQueue.Count)
            index = memory.CurrentIndex;
        if (index < 0)
            index = 0;

        await _playCore.MovePointerToIndexAsync(index).ConfigureAwait(false);
        if (_playCore.CurrentSong is not { } currentSong)
            currentSong = playbackQueue[index];

        await _control.LoadAndPlayAsync(currentSong, false, false).ConfigureAwait(false);
        await _playCore.MovePointerToIndexAsync(index).ConfigureAwait(false);

        var restorePosition = GetRestorePosition(memory.PositionMilliseconds, currentSong.Duration);
        _state.Position = memory.CurrentItem is null || Matches(currentSong, memory.CurrentItem)
            ? restorePosition : TimeSpan.Zero;
    }

    internal static async Task<List<SingleSongBase>> LoadSnapshotSongsAsync(
        IReadOnlyList<PlaybackItemIdentity> identities, IProvidableItemRangeProvidable provider)
    {
        // A null entry marks an ID already requested but not returned by the provider.
        const int batchSize = 500;
        var songs = new Dictionary<string, NeteaseSong?>(identities.Count, StringComparer.Ordinal);
        var batch = new List<string>(Math.Min(batchSize, identities.Count));
        foreach (var item in identities)
        {
            var id = TrackId(item);
            if (id is null || !songs.TryAdd(id, null)) continue;
            batch.Add(NeteaseTypeIds.SingleSong + id);
            if (batch.Count < batchSize) continue;
            await LoadBatchAsync(batch).ConfigureAwait(false);
            batch = new List<string>(Math.Min(batchSize, identities.Count - songs.Count));
        }
        if (batch.Count > 0) await LoadBatchAsync(batch).ConfigureAwait(false);

        // Replay the original order, including duplicate tracks and programs sharing a song.
        var result = new List<SingleSongBase>(songs.Count);
        foreach (var item in identities)
        {
            if (TrackId(item) is not { } id || songs[id] is not { } song) continue;
            result.Add(item.TypeId == NeteaseTypeIds.RadioProgram
                ? new NeteaseRadioProgram
                {
                    ActualId = item.ActualId, Name = song.Name, MainSong = song, CoverUrl = song.CoverUrl,
                    Duration = song.Duration, CreatorList = song.CreatorList, Available = song.Available
                }
                : song);
        }
        return result;

        async Task LoadBatchAsync(List<string> ids)
        {
            var items = await provider.GetProvidableItemsRangeAsync(ids).ConfigureAwait(false);
            foreach (var returned in items)
                if (returned is NeteaseSong { ActualId: { } id } song &&
                    songs.TryGetValue(id, out var existing) && existing is null)
                    songs[id] = song;
        }

        static string? TrackId(PlaybackItemIdentity item)
        {
            if (item is not { ProviderId: "ncm" } || !IsOnlineId(item.ActualId)) return null;
            return item.TypeId switch
            {
                NeteaseTypeIds.SingleSong => item.ActualId,
                NeteaseTypeIds.RadioProgram when IsOnlineId(item.MainSongId) => item.MainSongId,
                _ => null
            };
        }

        static bool IsOnlineId(string? id) =>
            long.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value > 0;
    }

    private async Task WriteCurrentStateAsync()
    {
        var state = await CaptureStateAsync().ConfigureAwait(false);
        if (state is not null) await WriteStateAsync(state).ConfigureAwait(false);
    }

    internal async Task<PlaybackMemoryState?> CaptureStateAsync()
    {
        var queue = await _playCore.GetPlaylistAsync().ConfigureAwait(false);
        if (queue.Count == 0)
            return _restorePending ? null : new PlaybackMemoryState(StateVersion, [], null, -1, 0);

        _restorePending = false;
        var currentItem = _state.NowPlayingProviderItem ?? _playCore.CurrentSong;
        var currentIndex = _state.NowPlayingIndex >= 0
            ? _state.NowPlayingIndex
            : await _playCore.GetCurrentIndexAsync().ConfigureAwait(false);
        return new PlaybackMemoryState(
            StateVersion,
            queue.Select(CreateIdentity).ToList(),
            currentItem is null ? null : CreateIdentity(currentItem),
            currentIndex,
            Math.Max(0, (long)_state.Position.TotalMilliseconds));
    }

    private async Task WriteStateAsync(PlaybackMemoryState state)
    {
        var text = JsonSerializer.Serialize(state, JsonDefaults.Options);

        await _ioLock.WaitAsync().ConfigureAwait(false);
        try
        {
            var file = await ApplicationData.Current.LocalCacheFolder.CreateFileAsync(
                MemoryFileName,
                CreationCollisionOption.OpenIfExists);
            await FileIO.WriteTextAsync(file, text);
        }
        finally
        {
            _ioLock.Release();
        }
    }

    private async Task<PlaybackMemoryState?> ReadStateAsync()
    {
        try
        {
            var data = ApplicationData.Current;
            var file = await data.LocalCacheFolder.TryGetItemAsync(MemoryFileName);
            var text = file is StorageFile storageFile
                ? await FileIO.ReadTextAsync(storageFile)
                : data.LocalSettings.Values[MemorySettingsKey] as string;
            if (!string.IsNullOrWhiteSpace(text))
                return JsonDefaults.Deserialize<PlaybackMemoryState>(text);

            var legacy = await data.LocalCacheFolder.TryGetItemAsync("songPlayHistory");
            return ParseLegacyQueue(legacy is StorageFile snapshot
                ? await FileIO.ReadTextAsync(snapshot)
                : data.LocalSettings.Values["curPlayingListHistory"] as string);
        }
        catch
        {
            return null;
        }
    }

    internal static PlaybackMemoryState? ParseLegacyQueue(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var index = 0;
        IEnumerable<string> ids;
        if (text.TrimStart() is [ '[' or '{', .. ])
        {
            using var document = JsonDocument.Parse(text);
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Object)
            {
                if (root.TryGetProperty("currentIndex", out var position))
                    position.TryGetInt32(out index);
                if (!root.TryGetProperty("songIds", out root)) return null;
            }
            ids = root.EnumerateArray().Select(id => id.ToString()).ToArray();
        }
        else ids = text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);

        var items = ids.Select(id => new PlaybackItemIdentity("ncm", NeteaseTypeIds.SingleSong,
            id.StartsWith(NeteaseTypeIds.SingleSong, StringComparison.Ordinal) ? id[2..] : id)).ToList();
        return new PlaybackMemoryState(StateVersion, items, items.ElementAtOrDefault(index), index, 0);
    }

    private void State_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_restoring)
            return;

        if (e.PropertyName == nameof(PlaybackStateService.Position))
        {
            var bucket = (int)(_state.Position.TotalMilliseconds / SavePositionStepMilliseconds);
            if (bucket == _lastSavedPositionBucket)
                return;

            _lastSavedPositionBucket = bucket;
        }
        else if (e.PropertyName is not nameof(PlaybackStateService.NowPlayingProviderItem)
                 and not nameof(PlaybackStateService.NowPlayingIndex)
                 and not nameof(PlaybackStateService.QueueRevision))
        {
            return;
        }

        ScheduleSave();
    }

    private void ScheduleSave()
    {
        _saveDebounceCts?.Cancel();
        _saveDebounceCts?.Dispose();
        var cts = new CancellationTokenSource();
        _saveDebounceCts = cts;
        _ = SaveAfterDelayAsync(cts);
    }

    private async Task SaveAfterDelayAsync(CancellationTokenSource cts)
    {
        try
        {
            await Task.Delay(SaveDebounceMilliseconds, cts.Token).ConfigureAwait(false);
            await WriteCurrentStateAsync().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (ReferenceEquals(_saveDebounceCts, cts))
                _saveDebounceCts = null;

            cts.Dispose();
        }
    }

    private static PlaybackItemIdentity CreateIdentity(SingleSongBase song)
    {
        return new PlaybackItemIdentity(
            song.ProviderId ?? string.Empty,
            song.TypeId ?? string.Empty,
            song.ActualId ?? string.Empty,
            (song as NeteaseRadioProgram)?.MainSong?.ActualId);
    }

    private static int FindQueueIndex(IReadOnlyList<SingleSongBase> queue, PlaybackItemIdentity? identity)
    {
        if (identity is null)
            return -1;

        for (var i = 0; i < queue.Count; i++)
        {
            var song = queue[i];
            if (Matches(song, identity))
                return i;
        }

        return -1;
    }

    private static bool Matches(SingleSongBase song, PlaybackItemIdentity identity)
    {
        return string.Equals(song.ProviderId, identity.ProviderId, StringComparison.Ordinal)
               && string.Equals(song.TypeId, identity.TypeId, StringComparison.Ordinal)
               && string.Equals(song.ActualId, identity.ActualId, StringComparison.Ordinal);
    }

    private static TimeSpan GetRestorePosition(long positionMilliseconds, long durationMilliseconds)
    {
        if (positionMilliseconds <= 0)
            return TimeSpan.Zero;

        if (durationMilliseconds > 0
            && durationMilliseconds - positionMilliseconds <= EndPositionResetThresholdMilliseconds)
            return TimeSpan.Zero;

        return TimeSpan.FromMilliseconds(positionMilliseconds);
    }
}
