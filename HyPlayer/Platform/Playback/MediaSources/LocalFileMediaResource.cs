using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Windows.Media.Core;
using Windows.Storage;
using HyPlayer.NeteaseProvider.Models;
using HyPlayer.Platform.Playback.AudioServices;
using HyPlayer.PlayCore.Abstraction.Models;
using HyPlayer.PlayCore.Abstraction.Models.Resources;
using HyPlayer.PlayCore.Abstraction.Models.SingleItems;
using HyPlayer.UWP.Chopin.Abstractions.Models;

namespace HyPlayer.Platform.Playback.MediaSources;

public sealed class LocalFileMediaResource : MusicResourceBase, IChopinPlaybackSourceResource
{
    public LocalFileMediaResource(SingleSongBase song, StorageFile file)
    {
        Song = song ?? throw new ArgumentNullException(nameof(song));
        File = file ?? throw new ArgumentNullException(nameof(file));
        Uri = new Uri(file.Path);
        ResourceName = song.Name;
        HasContent = true;
        ExtensionName = file.FileType.TrimStart('.').ToLowerInvariant();
    }

    public SingleSongBase Song { get; }

    public StorageFile File { get; }

    public bool IsDolbyAtmos { get; private set; }

    public Func<CancellationToken, Task<MusicResourceBase?>>? ResolveFallbackAsync { get; init; }

    public double? SuggestedVolume => null;

    public async Task<AudioGraphPlaybackSource?> CreatePlaybackSourceAsync(CancellationToken ctk = default)
    {
        ctk.ThrowIfCancellationRequested();
        IsDolbyAtmos = await MediaSourceFiles.IsDolbyAtmosFileAsync(File, ExtensionName, ctk).ConfigureAwait(false);
        return new AudioGraphPlaybackSource(await MediaSourceFiles.CreateAsync(File, ExtensionName).ConfigureAwait(false))
        {
            UseNativeMediaPlayer = IsDolbyAtmos
        };
    }

    public override Task<ResourceResultBase> GetResourceAsync(
        ResourceQualityTag? qualityTag = null,
        CancellationToken ctk = default)
    {
        return Task.FromResult<ResourceResultBase>(new NeteaseMusicResourceResult
        {
            ExternalException = null,
            ResourceStatus = ResourceStatus.Success
        });
    }
}

internal static class MediaSourceFiles
{
    public static async Task<MediaSource> CreateAsync(StorageFile file, string? extension)
    {
        return string.Equals(extension?.TrimStart('.'), "flac", StringComparison.OrdinalIgnoreCase)
            ? await RechunkedAudioSource.FromFileAsync(file)
            : MediaSource.CreateFromStorageFile(file);
    }

    internal static async Task<bool> IsDolbyAtmosFileAsync(StorageFile file, string? extension, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var normalized = extension?.TrimStart('.');
        if (!string.Equals(normalized, "m4a", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(normalized, "mp4", StringComparison.OrdinalIgnoreCase))
            return false;

        try
        {
            using var stream = await file.OpenStreamForReadAsync().ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            return ContainsDolbyAtmosTrack(stream);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return false;
        }
    }

    internal static bool ContainsDolbyAtmosTrack(Stream stream)
    {
        if (!stream.CanRead || !stream.CanSeek)
            return false;

        var start = stream.Position;
        return FindEc3InContainer(stream, start, stream.Length, 0);
    }

    private static bool FindEc3InContainer(Stream stream, long offset, long end, int depth)
    {
        if (depth > 8)
            return false;

        Span<byte> header = stackalloc byte[8];
        Span<byte> extSize = stackalloc byte[8];

        var pos = offset;
        while (pos + 8 <= end)
        {
            stream.Position = pos;
            if (!ReadExactly(stream, header))
                return false;

            var size32 = BinaryPrimitives.ReadUInt32BigEndian(header[..4]);
            var type = BinaryPrimitives.ReadUInt32BigEndian(header[4..]);
            long headerSize = 8;
            long boxSize;

            if (size32 == 1)
            {
                if (pos + 16 > end || !ReadExactly(stream, extSize))
                    return false;
                var size64 = BinaryPrimitives.ReadUInt64BigEndian(extSize);
                if (size64 < 16 || size64 > (ulong)(end - pos))
                    return false;
                boxSize = (long)size64;
                headerSize = 16;
            }
            else if (size32 == 0)
            {
                boxSize = end - pos;
            }
            else if (size32 < 8)
            {
                return false;
            }
            else
            {
                boxSize = size32;
            }

            var boxEnd = pos + boxSize;
            if (boxEnd > end)
                return false;

            var payloadStart = pos + headerSize;

            // Container fourCCs: moov, trak, mdia, minf, stbl
            if (type is 0x6D6F6F76 or 0x7472616B or 0x6D646961 or 0x6D696E66 or 0x7374626C)
            {
                if (FindEc3InContainer(stream, payloadStart, boxEnd, depth + 1))
                    return true;
            }
            // stsd: 4-byte version/flags + 4-byte entry_count + sample entry boxes
            else if (type == 0x73747364 && payloadStart + 8 <= boxEnd)
            {
                stream.Position = payloadStart;
                if (ReadExactly(stream, header))
                {
                    var entryCount = BinaryPrimitives.ReadUInt32BigEndian(header[4..]);
                    if (ContainsEc3SampleEntry(stream, payloadStart + 8, boxEnd, entryCount))
                        return true;
                }
            }

            pos = boxEnd;
        }

        return false;
    }

    private static bool ContainsEc3SampleEntry(Stream stream, long offset, long end, uint entryCount)
    {
        Span<byte> header = stackalloc byte[8];
        Span<byte> extSize = stackalloc byte[8];

        var pos = offset;
        for (uint i = 0; i < entryCount && pos + 8 <= end; i++)
        {
            stream.Position = pos;
            if (!ReadExactly(stream, header))
                return false;

            var size32 = BinaryPrimitives.ReadUInt32BigEndian(header[..4]);
            var type = BinaryPrimitives.ReadUInt32BigEndian(header[4..]);
            long boxSize;

            if (size32 == 1)
            {
                if (pos + 16 > end || !ReadExactly(stream, extSize))
                    return false;
                var size64 = BinaryPrimitives.ReadUInt64BigEndian(extSize);
                if (size64 < 16 || size64 > (ulong)(end - pos))
                    return false;
                boxSize = (long)size64;
            }
            else if (size32 == 0)
            {
                boxSize = end - pos;
            }
            else if (size32 < 8)
            {
                return false;
            }
            else
            {
                boxSize = size32;
            }

            var boxEnd = pos + boxSize;
            if (boxEnd > end)
                return false;

            // ec-3
            if (type == 0x65632D33)
                return true;

            pos = boxEnd;
        }

        return false;
    }

    private static bool ReadExactly(Stream stream, Span<byte> buffer)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var read = stream.Read(buffer[total..]);
            if (read <= 0)
                return false;
            total += read;
        }
        return true;
    }
}
