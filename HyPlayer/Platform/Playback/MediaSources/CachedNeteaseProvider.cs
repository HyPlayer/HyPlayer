using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Windows.Media.Core;
using Windows.Networking.BackgroundTransfer;
using Windows.Storage;
using HyPlayer.Domain.Settings;
using HyPlayer.NeteaseProvider.Models;
using HyPlayer.Platform.Network;
using HyPlayer.Platform.Runtime.Background;
using HyPlayer.Platform.Storage.Cache;
using HyPlayer.PlayCore.Abstraction.Models.Resources;
using HyPlayer.PlayCore.Abstraction.Models.SingleItems;

namespace HyPlayer.Platform.Playback.MediaSources;

public sealed class CachedNeteaseProvider : IMediaSourceProvider, IMediaPrefetchProvider, IMediaTransferProvider,
    IMediaOfflineProvider
{
    public const string ProviderId = "nca";
    private const string CacheFileNameFormat = "{0}.{1}";
    private const string StreamBufferFolderName = "StreamBuffer";

    private static readonly ConcurrentDictionary<string, bool> _randomAccessSupportByHost =
        new(StringComparer.OrdinalIgnoreCase);

    private static readonly string[] _offlineExtensions = ["flac", "mp3", "m4a", "ogg", "mp4"];

    private readonly BackgroundDownloader _downloader = new();
    private readonly ConcurrentDictionary<string, DownloadOperation> _downloadOperations = new();
    private readonly HttpClient _httpClient;
    private readonly IBackgroundTaskRunner _taskRunner;
    private readonly PlaybackSettings _playbackSettings;
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _transferCancellations = new();

    public CachedNeteaseProvider(
        HttpClient httpClient,
        IBackgroundTaskRunner taskRunner,
        PlaybackSettings playbackSettings)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _taskRunner = taskRunner ?? throw new ArgumentNullException(nameof(taskRunner));
        _playbackSettings = playbackSettings ?? throw new ArgumentNullException(nameof(playbackSettings));
    }

    private bool UsesStreamBuffer => !_playbackSettings.EnableCache;

    public string Id => ProviderId;

    public async Task<MediaSource?> CreateAsync(SingleSongBase song, MusicResourceBase resource, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var playUri = resource.Uri;
        if (_downloadOperations.TryGetValue(NeteaseTrack.IdOf(song), out var pendingOperation))
        {
            if (playUri is not null && !MatchesContainer(pendingOperation, resource))
                return MediaSource.CreateFromUri(playUri);
            Prioritize(pendingOperation);
            return pendingOperation.IsRandomAccessRequired || playUri is null
                ? await CreateFromDownloadAsync(resource, pendingOperation)
                : MediaSource.CreateFromUri(playUri);
        }

        var cacheFile = await GetCacheFileAsync(song, resource, ct);
        if (cacheFile is not null)
            return await MediaSourceFiles.CreateAsync(cacheFile, GetExtension(resource));

        if (playUri is null)
            return null;

        var result = await RetryPolicies.FastFailPolicy.ExecuteAndCaptureAsync(
            () => DownloadAndCreateMediaSourceAsync(song, resource, playUri, ct));
        ct.ThrowIfCancellationRequested();
        return result.Result ?? MediaSource.CreateFromUri(playUri);
    }

    public async Task PrefetchAsync(SingleSongBase song, MusicResourceBase resource, CancellationToken ct)
    {
        if (resource.Uri is not { } playUri || _downloadOperations.ContainsKey(NeteaseTrack.IdOf(song)))
            return;
        if (await GetCacheFileAsync(song, resource, ct) is not null)
            return;

        var supportsRandomAccess = await SupportsRandomAccessAsync(playUri, ct);
        var destinationFile = await CreateCacheFileAsync(song, resource);
        var operation = _downloader.CreateDownload(playUri, destinationFile);
        operation.IsRandomAccessRequired = supportsRandomAccess;
        operation.Priority = BackgroundTransferPriority.Low;
        if (!_downloadOperations.TryAdd(NeteaseTrack.IdOf(song), operation))
            return;

        StartTransfer(NeteaseTrack.IdOf(song), operation);
    }

    public bool IsTransferring(SingleSongBase song)
    {
        return _downloadOperations.ContainsKey(NeteaseTrack.IdOf(song));
    }

    public void CancelTransfersExcept(SingleSongBase keep)
    {
        foreach (var pair in _transferCancellations)
        {
            if (pair.Key == NeteaseTrack.IdOf(keep))
                continue;

            try
            {
                pair.Value.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        _taskRunner.Forget(ClearStreamBufferAsync(NeteaseTrack.IdOf(keep)), "clear streaming buffer");
    }

    private async Task ClearStreamBufferAsync(string keepId)
    {
        if (await ApplicationData.Current.TemporaryFolder.TryGetItemAsync(StreamBufferFolderName) is not StorageFolder
            folder)
            return;

        foreach (var file in await folder.GetFilesAsync())
        {
            if (!ShouldClearBufferFile(file.Name, keepId, _downloadOperations.Keys))
                continue;

            try
            {
                await file.DeleteAsync(StorageDeleteOption.PermanentDelete);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Debug.WriteLine($"Streaming buffer file {file.Name} kept for now: {ex.Message}");
            }
        }
    }

    internal static bool ShouldClearBufferFile(string fileName, string keepId, IEnumerable<string> activeIds)
    {
        var id = Path.GetFileNameWithoutExtension(fileName);
        return id != keepId && !activeIds.Contains(id);
    }

    private async Task<StorageFolder> GetStorageFolderAsync()
    {
        return UsesStreamBuffer
            ? await ApplicationData.Current.TemporaryFolder.CreateFolderAsync(StreamBufferFolderName,
                CreationCollisionOption.OpenIfExists)
            : await StorageMaintenance.GetCacheFolderAsync();
    }

    public async Task<bool> IsCachedAsync(SingleSongBase song, MusicResourceBase resource, CancellationToken ct)
    {
        return !_downloadOperations.ContainsKey(NeteaseTrack.IdOf(song))
               && await GetCacheFileAsync(song, resource, ct) is not null;
    }

    public Task<StorageFile?> FindCachedFileAsync(SingleSongBase song, MusicResourceBase resource, CancellationToken ct)
    {
        return GetCacheFileAsync(song, resource, ct);
    }

    public async Task<StorageFile?> FindOfflineFileAsync(SingleSongBase song)
    {
        try
        {
            if (_downloadOperations.ContainsKey(NeteaseTrack.IdOf(song)))
                return null;

            var cacheFolder = await StorageMaintenance.GetCacheFolderAsync();
            foreach (var extension in _offlineExtensions)
            {
                var fileName = string.Format(CacheFileNameFormat, NeteaseTrack.IdOf(song), extension);
                if (await cacheFolder.TryGetItemAsync(fileName) is not StorageFile file)
                    continue;
                if ((await file.GetBasicPropertiesAsync()).Size == 0)
                    continue;

                return file;
            }
        }
        catch
        {
        }

        return null;
    }

    private void StartTransfer(string id, DownloadOperation operation)
    {
        var cancellation = new CancellationTokenSource();
        _transferCancellations[id] = cancellation;
        _taskRunner.Forget(
            RunTransferAsync(id, operation, cancellation),
            "download and cache NetEase media");
    }

    private async Task RunTransferAsync(string id, DownloadOperation operation, CancellationTokenSource cancellation)
    {
        try
        {
            await operation.StartAsync().AsTask(cancellation.Token);
        }
        finally
        {
            _downloadOperations.TryRemove(new KeyValuePair<string, DownloadOperation>(id, operation));
            _transferCancellations.TryRemove(new KeyValuePair<string, CancellationTokenSource>(id, cancellation));
            cancellation.Dispose();
            StorageMaintenance.ScheduleTrim();
        }
    }

    private static void Prioritize(DownloadOperation operation)
    {
        try
        {
            if (operation.Priority != BackgroundTransferPriority.High)
                operation.Priority = BackgroundTransferPriority.High;
        }
        catch
        {
        }
    }

    private static string GetExtension(MusicResourceBase resource)
    {
        return string.IsNullOrWhiteSpace(resource.ExtensionName)
            ? "mp3"
            : resource.ExtensionName.TrimStart('.').ToLowerInvariant();
    }

    // A Dolby transfer may still be running when the decoder requests a FLAC fallback.
    private static bool MatchesContainer(DownloadOperation operation, MusicResourceBase resource) =>
        string.Equals(Path.GetExtension(operation.ResultFile.Name), "." + GetExtension(resource),
            StringComparison.OrdinalIgnoreCase);

    private static async Task<MediaSource> CreateFromDownloadAsync(
        MusicResourceBase resource,
        DownloadOperation operation)
    {
        var source = GetExtension(resource) == "flac"
            ? await RechunkedAudioSource.FromDownloadAsync(operation)
            : MediaSource.CreateFromDownloadOperation(operation);
        source.CustomProperties[MediaSourceTraits.Progressive] = true;
        return source;
    }

    private async Task<StorageFile> CreateCacheFileAsync(SingleSongBase song, MusicResourceBase resource)
    {
        var cacheFolder = await GetStorageFolderAsync();
        var fileName = string.Format(CacheFileNameFormat, NeteaseTrack.IdOf(song), GetExtension(resource));
        return await cacheFolder.CreateFileAsync(fileName, CreationCollisionOption.ReplaceExisting);
    }

    private async Task<StorageFile?> GetCacheFileAsync(
        SingleSongBase song,
        MusicResourceBase resource,
        CancellationToken ct)
    {
        try
        {
            ct.ThrowIfCancellationRequested();
            if (_downloadOperations.ContainsKey(NeteaseTrack.IdOf(song)))
                return null;

            var cacheFolder = await GetStorageFolderAsync();
            var fileName = string.Format(CacheFileNameFormat, NeteaseTrack.IdOf(song), GetExtension(resource));
            if (await cacheFolder.TryGetItemAsync(fileName) is not StorageFile cacheFile)
                return null;

            var properties = await cacheFile.GetBasicPropertiesAsync();
            var expectedSize = resource is NeteaseMusicResource neteaseResource ? neteaseResource.Size : 0;
            if (expectedSize > 0 && properties.Size == (ulong)expectedSize)
                return cacheFile;

            await cacheFile.DeleteAsync();
            return null;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    private async Task<bool> SupportsRandomAccessAsync(Uri playUri, CancellationToken ct)
    {
        if (_randomAccessSupportByHost.TryGetValue(playUri.Host, out var cached))
            return cached;

        using var message = new HttpRequestMessage(HttpMethod.Head, playUri);
        using var preflightResponse = await _httpClient.SendAsync(message, ct);
        var supported = preflightResponse.Content.Headers.LastModified is not null;
        if (preflightResponse.IsSuccessStatusCode)
            _randomAccessSupportByHost[playUri.Host] = supported;
        return supported;
    }

    private async Task<MediaSource?> DownloadAndCreateMediaSourceAsync(
        SingleSongBase song,
        MusicResourceBase resource,
        Uri playUri,
        CancellationToken ct)
    {
        if (_downloadOperations.TryGetValue(NeteaseTrack.IdOf(song), out var existingOperation))
        {
            if (!MatchesContainer(existingOperation, resource))
                return MediaSource.CreateFromUri(playUri);
            Prioritize(existingOperation);
            return await CreateFromDownloadAsync(resource, existingOperation);
        }

        var supportsRandomAccess = await SupportsRandomAccessAsync(playUri, ct);
        var destinationFile = await CreateCacheFileAsync(song, resource);
        var operation = _downloader.CreateDownload(playUri, destinationFile);
        operation.IsRandomAccessRequired = supportsRandomAccess;
        operation.Priority = BackgroundTransferPriority.High;
        _downloadOperations[NeteaseTrack.IdOf(song)] = operation;
        StartTransfer(NeteaseTrack.IdOf(song), operation);

        return supportsRandomAccess
            ? await CreateFromDownloadAsync(resource, operation)
            : MediaSource.CreateFromUri(playUri);
    }
}
