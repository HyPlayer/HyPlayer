using System.Net;
using System.Net.Http;
using Depository.Core;
using Depository.Extensions;
using HyPlayer.Composition;
using HyPlayer.PlayCore.Abstraction.Interfaces.Playback;
using AwesomeAssertions;
using HyPlayer.Domain.Settings;
using HyPlayer.Features.Lyrics.Services.ThirdParty;
using HyPlayer.Features.Playback.Services;
using HyPlayer.NeteaseProvider.Models;
using HyPlayer.Platform.Playback.MediaSources;
using HyPlayer.Platform.Serialization;
using HyPlayer.PlayCore.Abstraction;
using HyPlayer.PlayCore.Abstraction.Interfaces.Provider;
using HyPlayer.PlayCore.Abstraction.Models;
using TUnit.Core;

namespace HyPlayer.Playback.Tests;

public sealed class OnlinePlaybackTests
{
    [Test]
    public async Task Old_queue_restores_only_online_tracks_in_order_and_drops_quality_and_links()
    {
        var state = JsonDefaults.Deserialize<PlaybackMemoryState>("""
            {"version":1,"queue":[
              {"providerId":"local","typeId":"sg","actualId":"123","localPath":"D:/123.mp3"},
              {"providerId":"ncm","typeId":"sg","actualId":"D:/123.mp3"},
              {"providerId":"ncm","typeId":"sg","actualId":"321","quality":"lossless","url":"https://old.invalid"},
              {"providerId":"ncm","typeId":"pr","actualId":"77","mainSongId":"67"},
              {"providerId":"ncm","typeId":"sg","actualId":"321"}],
             "currentItem":{"providerId":"ncm","typeId":"sg","actualId":"321"},
             "currentIndex":2,"positionMilliseconds":12345,"activeStrategyId":"local"}
            """)!;
        var provider = new SongProvider();
        var songs = await PlaybackMemoryService.LoadSnapshotSongsAsync(state.Queue, provider);
        provider.Requested.Should().Equal("sg321", "sg67");
        songs.Select(s => s.ActualId).Should().Equal("321", "77", "321");
        NeteaseTrack.IdOf(songs[1]).Should().Be("67");
        state.PositionMilliseconds.Should().Be(12345);
        var saved = JsonDefaults.Serialize(state);
        saved.Should().NotContain("quality").And.NotContain("old.invalid").And.NotContain("activeStrategyId");
    }

    [Test]
    public async Task Long_queue_restores_across_service_page_boundaries()
    {
        var queue = Enumerable.Range(1, 1001)
            .Select(i => new PlaybackItemIdentity("ncm", "sg", i.ToString())).ToList();
        var provider = new SongProvider();
        var songs = await PlaybackMemoryService.LoadSnapshotSongsAsync(queue, provider);
        provider.BatchSizes.Should().Equal(500, 500, 1);
        songs.Select(song => song.ActualId).Should().Equal(queue.Select(song => song.ActualId));
    }

    [Test]
    public async Task Restore_skips_missing_tracks_and_reuses_songs_across_batches()
    {
        var queue = Enumerable.Range(1, 501)
            .Select(i => new PlaybackItemIdentity("ncm", "sg", i.ToString())).ToList();
        queue.Add(new PlaybackItemIdentity("ncm", "pr", "777", "1"));
        queue.Add(new PlaybackItemIdentity("ncm", "sg", "500"));
        queue.Add(new PlaybackItemIdentity("ncm", "sg", "1"));
        var provider = new SongProvider { Missing = "sg500" };

        var songs = await PlaybackMemoryService.LoadSnapshotSongsAsync(queue, provider);

        provider.BatchSizes.Should().Equal(500, 1);
        songs.Count.Should().Be(502);
        songs[^3].ActualId.Should().Be("501");
        songs[^2].ActualId.Should().Be("777");
        NeteaseTrack.IdOf(songs[^2]).Should().Be("1");
        songs[^1].Should().BeSameAs(songs[0]);
    }

    private sealed class SongProvider : IProvidableItemRangeProvidable
    {
        public string? Missing { get; init; }
        public List<string> Requested { get; } = [];
        public List<int> BatchSizes { get; } = [];
        public string Id => "ncm";
        public string Name => "test";
        public List<ProvidableTypeId> ProvidableTypeIds => [];

        public Task<List<ProvidableItemBase>> GetProvidableItemsRangeAsync(List<string> inProviderIds,
            CancellationToken ctk = default)
        {
            BatchSizes.Add(inProviderIds.Count);
            Requested.AddRange(inProviderIds);
            return Task.FromResult(inProviderIds.Where(id => id != Missing).Reverse()
                .Select(id => (ProvidableItemBase)new NeteaseSong { ActualId = id[2..], Artists = [] }).ToList());
        }
    }

    [Test]
    public void Legacy_queue_accepts_old_song_ids_and_preserves_the_current_item()
    {
        var memory = PlaybackMemoryService.ParseLegacyQueue("""{"songIds":["sg123","321"],"currentIndex":1}""");
        memory!.Queue[0].ActualId.Should().Be("123");
        memory.CurrentItem!.ActualId.Should().Be("321");
    }

    [Test]
    public async Task Repeated_requests_resolve_fresh_online_urls_and_reject_file_links()
    {
        using var services = DepositoryFactory.CreateNew();
        HyPlayerComposition.ConfigureServices(services);
        services.Resolve<IPlaybackMemoryService>().Should().NotBeNull();
        var provider = services.Resolve<NeteaseProvider.NeteaseProvider>();
        var handler = new SongUrlHandler();
        using var http = new HttpClient(handler);
        provider.Handler.HttpClient = http;
        var resolver = services.Resolve<IPlaybackResourceResolver>();
        var selector = services.Resolve<IPlaybackQualitySelector>();
        var song = new NeteaseSong { ActualId = "123", Artists = [] };
        var quality = selector.GetPlaybackQualityTag(song);
        handler.Requests.Should().Be(0);
        var first = await resolver.ResolvePlaybackResourceAsync(song, provider, quality);
        var second = await resolver.ResolvePlaybackResourceAsync(song, provider, quality);
        var local = await resolver.ResolvePlaybackResourceAsync(song, provider, quality);
        var unavailable = await resolver.ResolvePlaybackResourceAsync(song, provider, quality);
        first!.Uri!.AbsoluteUri.Should().Be("https://audio.invalid/1");
        second!.Uri!.AbsoluteUri.Should().Be("https://audio.invalid/2");
        local.Should().BeNull();
        unavailable.Should().BeNull();
        handler.Requests.Should().Be(4);
    }

    private sealed class SongUrlHandler : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var url = ++Requests switch
            {
                3 => "file:///D:/123.mp3",
                4 => "",
                _ => $"https://audio.invalid/{Requests}"
            };
            var json = $$"""{"code":200,"data":[{"id":"123","code":200,"url":"{{url}}","level":"exhigh"}]}""";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) });
        }
    }

    [Test]
    public void Podcast_quality_uses_actual_bitrate_and_songs_use_the_returned_level()
    {
        PlaybackQualityLevel.Resolve("lossless", "128000", true).Should().Be("standard");
        PlaybackQualityLevel.Resolve("exhigh", "128000", false).Should().Be("exhigh");
        PlaybackQualityLevel.Resolve(null, "320000", false).Should().Be("exhigh");
    }

    [Test]
    public void Failed_queue_stops_after_one_pass_even_when_more_songs_are_added()
    {
        new PlaybackFailureSkipLimit(1).CanSkip(1).Should().BeFalse();
        var failures = new PlaybackFailureSkipLimit(2);
        failures.CanSkip(2).Should().BeTrue();
        failures.RecordFailure();
        failures.CanSkip(3).Should().BeFalse();
    }

    [Test]
    public async Task Amll_rejects_error_pages_and_invalid_xml_before_accepting_a_valid_mirror()
    {
        var handler = new MirrorHandler();
        using var http = new HttpClient(handler);
        var client = new AmllLyricClient(http, new LyricSettings());
        var info = await client.FetchByNcmIdAsync("123", CancellationToken.None);
        handler.Requests.Should().Be(3);
        info.Should().NotBeNull();
        info!.Lyrics.Should().Contain(line => line.LyricLine.CurrentLyric.Trim() == "hello");
    }

    private sealed class MirrorHandler : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var content = ++Requests switch
            {
                1 => "<html>not lyrics</html>",
                2 => "<tt>",
                _ => """
                    <tt xmlns="http://www.w3.org/ns/ttml" xmlns:ttm="http://www.w3.org/ns/ttml#metadata"
                        xmlns:itunes="http://music.apple.com/lyric-ttml-internal" itunes:timing="Word">
                    <head><metadata><ttm:agent type="person" xml:id="v1"/></metadata></head>
                    <body dur="00:05.000"><div begin="00:01.000" end="00:04.000">
                    <p begin="00:01.000" end="00:04.000" ttm:agent="v1" itunes:key="L1">
                    <span begin="00:01.000" end="00:04.000">hello</span></p></div></body></tt>
                    """
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(content) });
        }
    }
}
