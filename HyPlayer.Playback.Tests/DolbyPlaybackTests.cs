using System.Buffers.Binary;
using System.Text;
using HyPlayer.Application.Diagnostics;
using HyPlayer.Application.Notifications;
using HyPlayer.Application.Threading;
using HyPlayer.Domain.Settings;
using HyPlayer.Features.Downloads.Services;
using HyPlayer.Features.Playback.Services;
using HyPlayer.NeteaseProvider.LocalMusic;
using HyPlayer.NeteaseProvider.Models;
using HyPlayer.Platform.Playback.AudioServices;
using HyPlayer.Platform.Playback.MediaSources;
using HyPlayer.Platform.Storage.Audio;
using HyPlayer.PlayCore.Abstraction.Interfaces.AudioServices;
using HyPlayer.PlayCore.Abstraction.Interfaces.Provider;
using HyPlayer.PlayCore.Abstraction.Models;
using HyPlayer.PlayCore.Abstraction.Models.Containers;
using HyPlayer.PlayCore.Abstraction.Models.Resources;
using HyPlayer.PlayCore.Abstraction.Models.SingleItems;
using HyPlayer.UI.Playback.PlayBar;
using HyPlayer.UWP.Chopin.Abstractions.Interfaces;
using HyPlayer.UWP.Chopin.Abstractions.Models;
using TagLib;
using TUnit.Core;

namespace HyPlayer.Playback.Tests;

public sealed class DolbyPlaybackTests
{
    [Test]
    [NotInParallel]
    [Arguments(false, "dolby", "mp4", false, "standard", 1)]
    [Arguments(true, "dolby", "mp4", false, "dolby", 1)]
    [Arguments(true, "vivid", "av3a", false, "standard", 2)]
    [Arguments(true, "lossless", "flac", false, "standard", 2)]
    [Arguments(true, "dolby", "mp3", false, "standard", 2)]
    [Arguments(true, "dolby", "mp4", true, "standard", 2)]
    public async Task Dolby_is_optional_and_does_not_change_normal_requests(
        bool enabled, string level, string type, bool trial, string expected, int requestCount)
    {
        var previous = NeteaseProvider.NeteaseProvider.Instance;
        var provider = new NeteaseProvider.NeteaseProvider();
        using var handler = new SongUrlHandler(level, type, trial);
        using var client = new HttpClient(handler);
        try
        {
            provider.Handler.HttpClient.Dispose();
            provider.Handler.HttpClient = client;
            provider.SetRuntimeCookie("os", "android");
            var resolver = new NeteaseSongUrlResolver(provider, new PlaybackSettings(), new ApiSettings());
            var result = await resolver.FetchAsync("42", "standard", enabled, CancellationToken.None);
            if (result.Item.Level != expected || handler.Requests != requestCount ||
                provider.Handler.Option.Cookies["os"] != "android")
                throw new InvalidOperationException($"Received {result.Item.Level} after {handler.Requests} requests.");
        }
        finally
        {
            NeteaseProvider.NeteaseProvider.Instance = previous;
        }
    }

    [Test]
    [NotInParallel]
    [Arguments(false, "dolby", "mp4", false, "hires", "mp3", 1)]
    [Arguments(true, "dolby", "mp4", false, "dolby", "m4a", 1)]
    [Arguments(true, "vivid", "av3a", false, "hires", "mp3", 2)]
    [Arguments(true, "lossless", "flac", false, "hires", "mp3", 2)]
    [Arguments(true, "dolby", "mp3", false, "hires", "mp3", 2)]
    [Arguments(true, "dolby", "mp4", true, "hires", "mp3", 2)]
    public async Task Download_dolby_preference_is_independent_and_falls_back_to_download_quality(
        bool enabled, string level, string type, bool trial, string expectedLevel, string expectedExtension, int requestCount)
    {
        var previous = NeteaseProvider.NeteaseProvider.Instance;
        var provider = new NeteaseProvider.NeteaseProvider();
        using var handler = new SongUrlHandler(level, type, trial, fallbackLevel: "hires");
        using var client = new HttpClient(handler);
        try
        {
            provider.Handler.HttpClient.Dispose();
            provider.Handler.HttpClient = client;
            var resolver = new NeteaseSongUrlResolver(provider, new PlaybackSettings(), new ApiSettings());
            var song = new FakeNeteaseSong { ActualId = "42", Name = "Dolby Download Test" };
            var download = new DownloadObject(
                song,
                new SilentNotification(),
                new NoOpDispatcher(),
                new DownloadSettings(),
                new ApiSettings(),
                new LyricSettings(),
                client,
                null!,
                (IMusicResourceProvidable[])[provider],
                provider,
                new DiagnosticsStateService(),
                resolver);

            var resource = await download.ResolveMusicResourceAsync(
                provider,
                new NeteaseMusicQualityTag("hires"),
                enabled,
                CancellationToken.None) as NeteaseMusicResource;
            if (resource is null)
                throw new InvalidOperationException("Expected a resolved NeteaseMusicResource.");

            var normalizedExtension = DownloadObject.NormalizeAudioExtension(resource.ExtensionName);
            if (resource.Level != expectedLevel || normalizedExtension != expectedExtension || handler.Requests != requestCount)
                throw new InvalidOperationException(
                    $"Expected ({expectedLevel}, {expectedExtension}, {requestCount}) but got ({resource.Level}, {normalizedExtension}, {handler.Requests}).");
        }
        finally
        {
            NeteaseProvider.NeteaseProvider.Instance = previous;
        }
    }

    [Test]
    public void Dolby_m4a_container_detection_survives_taglib_metadata_and_distinguishes_aac()
    {
        using var ec3Stream = new MemoryStream();
        ec3Stream.Write(BuildMinimalM4a("ec-3"));
        ec3Stream.Position = 0;
        using var aacStream = new MemoryStream(BuildMinimalM4a("mp4a"));

        if (!MediaSourceFiles.ContainsDolbyAtmosTrack(ec3Stream))
            throw new InvalidOperationException("Expected ec-3 M4A stream to be detected as Dolby Atmos.");
        if (MediaSourceFiles.ContainsDolbyAtmosTrack(aacStream))
            throw new InvalidOperationException("Expected mp4a M4A stream not to be detected as Dolby Atmos.");

        ec3Stream.Position = 0;
        var song = new FakeNeteaseSong { ActualId = "42", Name = "Dolby Tag Test", CreatorList = ["Artist"] };
        using var abstraction = new UwpStorageFileAbstraction(ec3Stream, ec3Stream, "fixture.m4a");
        using (var file = TagLibHelper.Create(abstraction, ".m4a"))
        {
            file.Tag.Title = "Dolby Tag Test";
            The163KeyHelper.TrySetMusicInfo(file.Tag, song, 768000, "m4a");
            using var coverStream = new MemoryStream([0xff, 0xd8, 0xff, 0xe0, 0, 16, 74, 70, 73, 70, 0, 1, 0xff, 0xd9]);
            TagLibHelper.SetCover(file, TagLibHelper.CreateCoverPicture(coverStream));
            file.Save();
        }

        ec3Stream.Position = 0;
        if (!MediaSourceFiles.ContainsDolbyAtmosTrack(ec3Stream))
            throw new InvalidOperationException("Dolby Atmos detection failed after TagLib metadata save.");

        ec3Stream.Position = 0;
        using var reopened = TagLibHelper.Create(abstraction, ".m4a");
        if (!The163KeyHelper.TryGetTrackId(reopened.Tag, out var trackId) || trackId != 42)
            throw new InvalidOperationException("Expected 163 key track ID 42 to survive TagLib save.");
    }

    [Test]
    public async Task Preloading_native_local_resource_requests_direct_playback_without_consuming_fallback()
    {
        var player = new NoOpPlayer();
        var service = new ChopinAudioService(player, new PlaybackSettings());
        var fallbackCalled = false;
        var resource = new NativePlaybackTestResource
        {
            ResolveFallbackAsync = _ =>
            {
                fallbackCalled = true;
                return Task.FromResult<MusicResourceBase?>(null);
            }
        };

        var threwDirectPlayback = false;
        try
        {
            await service.GetPreparedAudioTicketAsync(resource, CancellationToken.None);
        }
        catch (DirectPlaybackRequiredException)
        {
            threwDirectPlayback = true;
        }

        if (!threwDirectPlayback || fallbackCalled)
            throw new InvalidOperationException(
                $"Expected DirectPlaybackRequiredException without fallback (threw={threwDirectPlayback}, fallbackCalled={fallbackCalled}).");
    }

    [Test]
    public void Quality_badge_uses_the_delivered_level()
    {
        var level = PlaybackQualityLevel.Resolve("dolby", "768000", false);
        if (PlayBarViewModel.GetQualityTagText(null, level, "standard") != "Dolby Atmos" ||
            PlayBarViewModel.GetQualityTagText(null, "lossless", "standard") != "无损")
            throw new InvalidOperationException("Expected the actual stream quality.");
    }

    private static byte[] BuildMinimalM4a(string sampleEntryFourCc)
    {
        static byte[] U32(uint v)
        {
            var b = new byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(b, v);
            return b;
        }

        static byte[] U16(ushort v)
        {
            var b = new byte[2];
            BinaryPrimitives.WriteUInt16BigEndian(b, v);
            return b;
        }

        static byte[] Cat(params byte[][] parts)
        {
            using var ms = new MemoryStream();
            foreach (var part in parts) ms.Write(part, 0, part.Length);
            return ms.ToArray();
        }

        static byte[] Box(string type, params byte[][] parts)
        {
            var body = Cat(parts);
            return Cat(U32((uint)(8 + body.Length)), Encoding.ASCII.GetBytes(type), body);
        }

        static byte[] Full(string type, byte version, uint flags, params byte[][] parts) =>
            Box(type, U32(((uint)version << 24) | flags), Cat(parts));

        var ftyp = Box("ftyp", Encoding.ASCII.GetBytes("mp42"), U32(0), Encoding.ASCII.GetBytes("mp42isom"));
        var mvhd = new byte[96];
        BinaryPrimitives.WriteUInt32BigEndian(mvhd.AsSpan(8), 48000);
        BinaryPrimitives.WriteUInt32BigEndian(mvhd.AsSpan(12), 96000);
        BinaryPrimitives.WriteUInt32BigEndian(mvhd.AsSpan(16), 0x00010000);
        BinaryPrimitives.WriteUInt16BigEndian(mvhd.AsSpan(20), 0x0100);
        BinaryPrimitives.WriteUInt32BigEndian(mvhd.AsSpan(92), 2);
        var tkhd = new byte[80];
        BinaryPrimitives.WriteUInt32BigEndian(tkhd.AsSpan(8), 1);
        BinaryPrimitives.WriteUInt32BigEndian(tkhd.AsSpan(16), 96000);
        BinaryPrimitives.WriteUInt16BigEndian(tkhd.AsSpan(32), 0x0100);
        var mdhd = new byte[20];
        BinaryPrimitives.WriteUInt32BigEndian(mdhd.AsSpan(8), 48000);
        BinaryPrimitives.WriteUInt32BigEndian(mdhd.AsSpan(12), 96000);
        var hdlr = Full("hdlr", 0, 0, U32(0), Encoding.ASCII.GetBytes("soun"), new byte[13]);
        var entryChild = sampleEntryFourCc == "ec-3"
            ? Box("dec3", [0x0C, 0x00, 0x20, 0x0F, 0x00])
            : [];
        var sampleEntry = Box(sampleEntryFourCc, new byte[6], U16(1), new byte[8], U16(6), U16(16), U32(0), U32(48000u << 16), entryChild);
        var stsd = Full("stsd", 0, 0, U32(1), sampleEntry);
        var stts = Full("stts", 0, 0, U32(1), U32(1), U32(96000));
        var stsc = Full("stsc", 0, 0, U32(1), U32(1), U32(1), U32(1));
        var stsz = Full("stsz", 0, 0, U32(16), U32(1));
        var stco = Full("stco", 0, 0, U32(1), U32(0));
        var stbl = Box("stbl", stsd, stts, stsc, stsz, stco);
        var minf = Box("minf", Full("smhd", 0, 0, new byte[4]), Box("dinf", Full("dref", 0, 0, U32(1), Full("url ", 0, 1))), stbl);
        var moov = Box("moov", Full("mvhd", 0, 0, mvhd), Box("trak", Full("tkhd", 0, 3, tkhd), Box("mdia", Full("mdhd", 0, 0, mdhd), hdlr, minf)));
        BinaryPrimitives.WriteUInt32BigEndian(moov.AsSpan(moov.Length - 4), (uint)(ftyp.Length + moov.Length + 8));
        return Cat(ftyp, moov, Box("mdat", new byte[16]));
    }

    private sealed class SongUrlHandler(string level, string type, bool trial, string fallbackLevel = "standard") : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests++;
            var desktop = request.Headers.UserAgent.ToString().Contains("NeteaseMusicDesktop/");
            var sample = desktop && trial ? """{"start":0,"end":30}""" : "null";
            var json = $$"""
                {"code":200,"data":[{"id":42,"code":200,"url":"https://example.com/audio",
                "level":"{{(desktop ? level : fallbackLevel)}}","type":"{{(desktop ? type : "mp3")}}",
                "encodeType":"mp3","freeTrialInfo":{{sample}}}]}
                """;
            return Task.FromResult(new HttpResponseMessage { Content = new StringContent(json) });
        }
    }

    private sealed class FakeNeteaseSong : SingleSongBase
    {
        public override string ProviderId => "ncm";
        public override string TypeId => "sg";
        public override Task<List<PersonBase>?> GetCreatorsAsync(CancellationToken ctk = default) =>
            Task.FromResult<List<PersonBase>?>(null);
    }

    private sealed class SilentNotification : INotificationService
    {
        public void ShowMessage(string title, string? message = null) { }
        public void ShowAction(string title, string? message, string actionText, Action action) { }
    }

    private sealed class NoOpDispatcher : IUIThreadDispatcher
    {
        public Task<bool> TryRunAsync(Action action) => Task.FromResult(true);
        public Task<bool> TryRunAsync(Func<Task> action) => Task.FromResult(true);
    }

    private sealed class NativePlaybackTestResource : MusicResourceBase, IChopinPlaybackSourceResource
    {
        public Func<CancellationToken, Task<MusicResourceBase?>>? ResolveFallbackAsync { get; init; }
        public double? SuggestedVolume => null;

        public Task<AudioGraphPlaybackSource?> CreatePlaybackSourceAsync(CancellationToken ctk = default) =>
            Task.FromResult<AudioGraphPlaybackSource?>(new AudioGraphPlaybackSource(new Uri("file:///dolby.m4a"))
            {
                UseNativeMediaPlayer = true
            });

        public override Task<ResourceResultBase> GetResourceAsync(ResourceQualityTag? qualityTag = null, CancellationToken ctk = default) =>
            Task.FromResult<ResourceResultBase>(new NeteaseMusicResourceResult
            {
                ExternalException = null,
                ResourceStatus = ResourceStatus.Success
            });
    }

    private sealed class NoOpPlayer : IPlayer
    {
        public double Volume => 1d;
        public ISMTCManager SMTCManager { get; set; } = null!;
        public int ConnectedPlaybackSourceCount => 0;
        public PlaybackStatus GlobalPlaybackStatus => PlaybackStatus.Paused;
        public IPlaybackSource PrimaryPlaybackSource => null!;
        public Task InitializePlayer(IAudioSettings settings) => Task.CompletedTask;
        public Task ConnectPlaybackSourceAsync(IPlaybackSource playbackSource, PlaybackOptions options, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("ConnectPlaybackSourceAsync should not be called when preloading native playback.");
        public void DisconnectPlaybackSource(IPlaybackSource playbackSource) { }
        public void RemoveAllPlaybackSource() { }
        public void PlayAll() { }
        public void PlayAll(TimeSpan fadeIn) { }
        public void PauseAll() { }
        public Task PauseAllAsync(TimeSpan fadeOut) => Task.CompletedTask;
        public void SeekPlaybackSource(TimeSpan target, IPlaybackSource playbackSource) { }
        public void PausePlaybackSource(IPlaybackSource playbackSource) { }
        public void PlayPlaybackSource(IPlaybackSource playbackSource) { }
        public void SetPlaybackSourceSpeed(double speed, IPlaybackSource playbackSource) { }
        public double GetPlaybackSourceSpeed(IPlaybackSource playbackSource) => 1d;
        public void SetPrimaryPlaybackSource(IPlaybackSource playbackSource) { }
        public void SetOutputVolume(double volume) { }
        public void SetPlaybackSourceOutputVolume(double volume, IPlaybackSource playbackSource) { }
        public double GetPlaybackSourceOutputVolume(IPlaybackSource playbackSource) => 1d;
        public Task<bool> RampPlaybackSourceVolumeAsync(IPlaybackSource playbackSource, double target, TimeSpan duration, FadeCurve curve = FadeCurve.EqualPower) =>
            Task.FromResult(false);
        public void SetPlaybackSourceAudioGain(double audioGain, IPlaybackSource playbackSource) { }
        public Task ChangePlayerServiceImplementation(IAudioSettings settings) => Task.CompletedTask;
    }
}
