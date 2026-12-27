using AwesomeAssertions;
using HyPlayer.Features.Playback.Services;
using HyPlayer.NeteaseProvider.Models;
using HyPlayer.PlayCore.Abstraction;
using HyPlayer.PlayCore.Abstraction.Interfaces.Provider;
using HyPlayer.PlayCore.Abstraction.Models;
using TUnit.Core;

namespace HyPlayer.Playback.Tests;

public sealed class PlaybackSnapshotTests
{
    [Test]
    public async Task Long_queue_restores_across_service_page_boundaries()
    {
        var queue = Enumerable.Range(1, 1001)
            .Select(i => new PlaybackItemIdentity("ncm", "sg", i.ToString())).ToList();
        var provider = new SongProvider();
        var songs = await PlaybackMemoryService.LoadSnapshotSongsAsync(queue, provider, null!);
        provider.BatchSizes.Should().Equal(500, 500, 1);
        songs.Select(song => song.ActualId).Should().Equal(queue.Select(song => song.ActualId));
    }

    [Test]
    public async Task Restore_keeps_order_and_skips_missing_local_and_remote_songs()
    {
        var queue = Enumerable.Range(1, 501)
            .Select(i => new PlaybackItemIdentity("ncm", "sg", i.ToString())).ToList();
        queue.Insert(1, new PlaybackItemIdentity("lcl", "sg", "missing", string.Empty));
        queue.Add(new PlaybackItemIdentity("ncm", "sg", "500"));
        queue.Add(new PlaybackItemIdentity("ncm", "sg", "1"));
        var provider = new SongProvider { Missing = "sg500" };

        var songs = await PlaybackMemoryService.LoadSnapshotSongsAsync(queue, provider, null!);

        provider.BatchSizes.Should().Equal(500, 1);
        songs.Count.Should().Be(501);
        songs[^2].ActualId.Should().Be("501");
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
}
