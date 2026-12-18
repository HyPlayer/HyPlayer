using Depository.Core;
using HyPlayer.Domain.Settings;
using HyPlayer.Features.ListenTogether;
using HyPlayer.Platform.Playback.AudioServices;
using HyPlayer.NeteaseProvider.Models;
using HyPlayer.PlayCore.Abstraction.Interfaces.Provider;
using HyPlayer.PlayCore.Abstraction.Models.Resources;
using HyPlayer.PlayCore.Abstraction.Models.SingleItems;
using HyPlayer.PlayCore.Abstraction;
using HyPlayer.PlayCore.Abstraction.Models.Notifications;
using HyPlayer.UWP.Chopin;
using HyPlayer.UWP.Chopin.Abstractions.Models;
using TUnit.Core;

namespace HyPlayer.Playback.Tests;

public sealed class ListenTogetherAudioIntegrationTests
{
    [Test]
    public async Task Real_PlayCore_and_Chopin_prepare_paused_seek_before_start_and_retain_ticket_on_confirmation()
    {
        var directory = Path.Combine(AppContext.BaseDirectory, "artifacts", "listen-together");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, $"synchronized-{Guid.NewGuid():N}.wav");
        WriteSilentWave(path);
        using var player = new AudioGraphPlayer();
        using var depository = DepositoryFactory.CreateNew();
        var audio = new ChopinAudioService(player, new PlaybackSettings());
        var core = new HyPlayer.PlayCore.Chopin(new AudioServiceBase[] { audio },
            new ProviderBase[] { new FixtureProvider(path) }, Array.Empty<PlayControllerBase>(), depository);
        try
        {
            var song = new NeteaseSong { Artists = [], ActualId = "123", Name = "Synchronized playback test", Duration = 10000 };
            await core.HandleNotificationAsync(new CurrentSongChangedNotification { CurrentPlayingSong = song });
            await core.SeekAsync(0);
            var ticket = core.CurrentPlayingTicket as ChopinAudioTicket
                ?? throw new InvalidOperationException("Real audio preparation returned no ticket.");
            Check(ticket.PlaybackSource.PlaybackStatus != PlaybackStatus.Playing, "Preparing emitted audio before synchronization.");
            var clock = new ListenTogetherPlaybackClock(TimeSpan.FromSeconds(2), Environment.TickCount64 - 1000, true);
            var expected = clock.At(Environment.TickCount64);
            await core.SeekAsync((long)expected.TotalMilliseconds);
            Check(ticket.PlaybackSource.PlaybackStatus != PlaybackStatus.Playing, "Positioning started playback prematurely.");
            Check((player.PrimaryAudioInputNode.Position - expected).Duration() < TimeSpan.FromMilliseconds(100),
                "The paused source was not positioned at the synchronized progress.");
            await core.PlayAsync();
            Check(ReferenceEquals(ticket, core.CurrentPlayingTicket), "Starting replaced the synchronized source.");
            Check(ticket.PlaybackSource.PlaybackStatus == PlaybackStatus.Playing, "The positioned source did not start.");
            await core.PauseAsync();
            await core.PlayAsync();
            Check(ReferenceEquals(ticket, core.CurrentPlayingTicket), "Playback confirmation recreated the ticket.");
        }
        finally
        {
            await core.StopAsync();
            File.Delete(path);
        }
    }

    private sealed class FixtureProvider(string path) : ProviderBase, IMusicResourceProvidable
    {
        public override string Id => "ncm";
        public override string Name => "Fixture";
        public override List<ProvidableTypeId> ProvidableTypeIds => [];
        public Task<MusicResourceBase?> GetMusicResourceAsync(SingleSongBase song, ResourceQualityTag? qualityTag = null,
            CancellationToken ctk = default) =>
            Task.FromResult<MusicResourceBase?>(new NeteaseMusicResource { Uri = new Uri(path), HasContent = true });
    }

    private static void WriteSilentWave(string path)
    {
        const int bytes = 48000 * 2 * 2 * 10;
        using var stream = File.Create(path);
        using var writer = new BinaryWriter(stream);
        writer.Write("RIFF"u8); writer.Write(36 + bytes); writer.Write("WAVEfmt "u8);
        writer.Write(16); writer.Write((short)1); writer.Write((short)2); writer.Write(48000);
        writer.Write(48000 * 4); writer.Write((short)4); writer.Write((short)16);
        writer.Write("data"u8); writer.Write(bytes); writer.Write(new byte[bytes]);
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
