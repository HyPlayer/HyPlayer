using HyPlayer.Domain.Settings;
using HyPlayer.Features.Playback.Transitions;
using HyPlayer.Platform.Playback.AudioServices;
using HyPlayer.PlayCore.Abstraction.Models;
using HyPlayer.PlayCore.Abstraction.Models.AudioServiceComponents;
using HyPlayer.PlayCore.Abstraction.Models.SingleItems;
using HyPlayer.PlayCore.Abstraction.Models.Resources;
using HyPlayer.PlayCore.Abstraction.Models.Containers;
using HyPlayer.UWP.Chopin.Abstractions.Interfaces;
using HyPlayer.UWP.Chopin.Abstractions.Models;
using TUnit.Core;

namespace HyPlayer.Playback.Tests;

public sealed class TrackTransitionTests
{
    [Test]
    public async Task Direct_advances_only_after_completion()
    {
        var host = new FakeHost();
        var transition = new DirectTransition();
        var context = CreateContext(host, TimeSpan.FromMinutes(3), TimeSpan.FromMinutes(2));

        await transition.OnPositionChangedAsync(context, CancellationToken.None);
        Ensure(host.AdvanceCount == 0, "Direct must not advance from a position tick.");

        await transition.OnTrackCompletedAsync(context, CancellationToken.None);
        Ensure(host.AdvanceCount == 1, "Direct must advance exactly once on completion.");
    }

    [Test]
    public async Task Gapless_short_track_falls_back_without_preloading()
    {
        var host = new FakeHost();
        var transition = new GaplessTransition();
        var context = CreateContext(host, TimeSpan.FromSeconds(29), TimeSpan.FromSeconds(28));

        await transition.OnPositionChangedAsync(context, CancellationToken.None);
        Ensure(host.PrepareCount == 0, "A short track must not be preloaded.");

        await transition.OnTrackCompletedAsync(context, CancellationToken.None);
        Ensure(host.AdvanceCount == 1, "A short track must use direct completion.");
    }

    [Test]
    public async Task Gapless_promotes_prepared_ticket_and_releases_outgoing()
    {
        var host = new FakeHost();
        var transition = new GaplessTransition();
        var context = CreateContext(host, TimeSpan.FromMinutes(3), TimeSpan.FromSeconds(155));

        await transition.OnPositionChangedAsync(context, CancellationToken.None);
        await transition.OnTrackCompletedAsync(context, CancellationToken.None);

        Ensure(host.PrepareCount == 1, "Gapless must prepare once.");
        Ensure(host.PromoteCount == 1, "Gapless must promote once.");
        Ensure(host.Incoming.PlayCount == 1, "The promoted incoming ticket must start.");
        Ensure(host.Outgoing.DisposeCount == 1, "The old ticket lease must be released.");
        Ensure(host.AdvanceCount == 0, "A successful promotion must not also direct-advance.");
    }

    [Test]
    public async Task Crossfade_requests_player_ramps_and_promotes_at_midpoint()
    {
        var host = new FakeHost();
        var transition = new CrossFadeTransition();
        var context = CreateContext(
            host,
            TimeSpan.FromMinutes(3),
            TimeSpan.FromSeconds(179));

        await transition.OnPositionChangedAsync(context, CancellationToken.None);
        Ensure(host.PromoteCount == 0, "Crossfade must keep the outgoing track current before its midpoint.");
        Ensure(host.IsTransitioning, "Crossfade must publish its active transition state.");
        Ensure(host.Ramps.Count == 2, "Crossfade must request both player volume ramps.");
        Ensure(host.Ramps.Any(ramp => ReferenceEquals(ramp.Source, host.IncomingSource) && ramp.Target == 1d),
            "The incoming source must ramp to its target volume.");
        Ensure(host.Ramps.Any(ramp => ReferenceEquals(ramp.Source, host.Source) && ramp.Target == 0d),
            "The outgoing source must ramp to silence.");
        Ensure(host.Ramps.All(ramp => ramp.Duration == TimeSpan.FromMilliseconds(800)),
            "Ramp duration must account for the playback rate.");
        Ensure(host.Outgoing.LastVolume > 0.9, "Equal-power fade starts with the outgoing track audible.");
        Ensure(host.Incoming.LastVolume < 0.1, "Equal-power fade starts with the incoming track near zero.");

        context = CreateContext(host, TimeSpan.FromMinutes(3), TimeSpan.FromMilliseconds(179_499));
        await transition.OnPositionChangedAsync(context, CancellationToken.None);
        Ensure(host.PromoteCount == 0, "Crossfade must not promote just before its midpoint.");
        context = CreateContext(host, TimeSpan.FromMinutes(3), TimeSpan.FromMilliseconds(179_500));
        await transition.OnPositionChangedAsync(context, CancellationToken.None);
        Ensure(host.PromoteCount == 1, "Crossfade must promote at its midpoint.");
        Ensure(host.Outgoing.DisposeCount == 0, "The outgoing source must remain alive while its ramp is running.");
        await host.CompleteRampsAsync();
        await transition.OnPositionChangedAsync(context, CancellationToken.None);
        Ensure(host.Incoming.LastVolume > 0.99, "Equal-power fade ends at the incoming target.");
        Ensure(host.Outgoing.DisposeCount == 1, "Crossfade must release the outgoing lease.");
        Ensure(!host.IsTransitioning, "A settled crossfade must clear its transition state.");
    }

    [Test]
    public async Task Cancel_releases_an_unadopted_preload()
    {
        var host = new FakeHost();
        var transition = new GaplessTransition();
        var context = CreateContext(host, TimeSpan.FromMinutes(3), TimeSpan.FromSeconds(155));

        await transition.OnPositionChangedAsync(context, CancellationToken.None);
        await transition.CancelAsync(CancellationToken.None);

        Ensure(host.Incoming.DisposeCount == 1, "Cancellation must release a prepared ticket.");
        Ensure(host.PromoteCount == 0, "Cancellation must not promote a prepared ticket.");
    }

    [Test]
    public async Task Promotion_validation_failure_releases_ticket_and_uses_direct_completion()
    {
        var host = new FakeHost { PromoteSucceeds = false };
        var transition = new GaplessTransition();
        var context = CreateContext(host, TimeSpan.FromMinutes(3), TimeSpan.FromSeconds(155));

        await transition.OnPositionChangedAsync(context, CancellationToken.None);
        await transition.OnTrackCompletedAsync(context, CancellationToken.None);

        Ensure(host.Incoming.DisposeCount == 1, "A rejected promotion must release its ticket.");
        Ensure(host.AdvanceCount == 1, "A rejected promotion must fall back to direct completion.");
    }

    [Test]
    public async Task Gapless_play_failure_releases_prepared_and_uses_direct_completion()
    {
        var host = new FakeHost();
        host.Incoming.PlayFailuresRemaining = 1;
        var transition = new GaplessTransition();
        var context = CreateContext(host, TimeSpan.FromMinutes(3), TimeSpan.FromSeconds(155));

        await transition.OnPositionChangedAsync(context, CancellationToken.None);
        await transition.OnTrackCompletedAsync(context, CancellationToken.None);

        Ensure(host.PromoteCount == 0, "A prepared ticket that cannot start must not be promoted.");
        Ensure(host.Incoming.DisposeCount == 1, "A prepared ticket that cannot start must be released.");
        Ensure(host.AdvanceCount == 1, "A prepared start failure must use direct completion.");
    }

    [Test]
    public async Task Gapless_outgoing_release_failure_is_retained_for_the_next_tick()
    {
        var host = new FakeHost();
        host.Outgoing.DisposeFailuresRemaining = 1;
        var transition = new GaplessTransition();
        var context = CreateContext(host, TimeSpan.FromMinutes(3), TimeSpan.FromSeconds(155));

        await transition.OnPositionChangedAsync(context, CancellationToken.None);
        await ExpectFailureAsync(() => transition.OnTrackCompletedAsync(context, CancellationToken.None));

        Ensure(host.Outgoing.DisposeAttempts == 1, "The first outgoing release must be attempted.");
        Ensure(host.Outgoing.DisposeCount == 0, "A failed release must not be marked complete.");

        await transition.OnPositionChangedAsync(context, CancellationToken.None);

        Ensure(host.Outgoing.DisposeAttempts == 2, "The retained promotion must retry outgoing release.");
        Ensure(host.Outgoing.DisposeCount == 1, "The retry must settle the outgoing ticket.");
        Ensure(host.AdvanceCount == 0, "A promoted incoming track must not be advanced again.");
    }

    [Test]
    public async Task Crossfade_incoming_volume_failure_still_settles_outgoing()
    {
        var host = new FakeHost();
        host.Incoming.FailVolumeOnCall = 2;
        var transition = new CrossFadeTransition();
        var context = CreateContext(host, TimeSpan.FromMinutes(3), TimeSpan.FromSeconds(179));

        await transition.OnPositionChangedAsync(context, CancellationToken.None);
        context = CreateContext(host, TimeSpan.FromMinutes(3), TimeSpan.FromMilliseconds(179_500));
        await transition.OnPositionChangedAsync(context, CancellationToken.None);
        await ExpectFailureAsync(() => transition.OnTrackCompletedAsync(context, CancellationToken.None));

        Ensure(host.Outgoing.LastVolume == 0, "A failed incoming normalization must still mute the outgoing ticket.");
        Ensure(host.Outgoing.PauseCount == 1, "A failed incoming normalization must still pause the outgoing ticket.");
        Ensure(host.Outgoing.DisposeCount == 1, "A failed incoming normalization must still release the outgoing ticket.");
    }

    [Test]
    public async Task Crossfade_outgoing_release_failure_is_retained_until_cancel()
    {
        var host = new FakeHost();
        host.Outgoing.DisposeFailuresRemaining = 1;
        var transition = new CrossFadeTransition();
        var context = CreateContext(host, TimeSpan.FromMinutes(3), TimeSpan.FromSeconds(179));

        await transition.OnPositionChangedAsync(context, CancellationToken.None);
        context = CreateContext(host, TimeSpan.FromMinutes(3), TimeSpan.FromMilliseconds(179_500));
        await transition.OnPositionChangedAsync(context, CancellationToken.None);
        await ExpectFailureAsync(() => transition.OnTrackCompletedAsync(context, CancellationToken.None));

        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await transition.CancelAsync(cancellation.Token);

        Ensure(host.Outgoing.DisposeAttempts == 2, "Cancellation must retry a retained outgoing lease.");
        Ensure(host.Outgoing.DisposeCount == 1, "The retained outgoing lease must eventually be released.");
        Ensure(!host.Outgoing.LastPauseToken.IsCancellationRequested, "Outgoing settlement must not inherit caller cancellation.");
    }

    [Test]
    public async Task Crossfade_cancel_with_cancelled_token_hard_cuts_the_outgoing_ticket()
    {
        var host = new FakeHost();
        var transition = new CrossFadeTransition();
        var context = CreateContext(
            host,
            TimeSpan.FromMinutes(3),
            TimeSpan.FromSeconds(179),
            TimeSpan.FromSeconds(5));

        await transition.OnPositionChangedAsync(context, CancellationToken.None);
        context = CreateContext(host, TimeSpan.FromMinutes(3), TimeSpan.FromMilliseconds(179_500), TimeSpan.FromSeconds(5));
        await transition.OnPositionChangedAsync(context, CancellationToken.None);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await transition.CancelAsync(cancellation.Token);

        Ensure(host.PromoteCount == 1, "The test must enter an active crossfade.");
        Ensure(host.Outgoing.LastVolume == 0, "Cancellation must mute the outgoing ticket.");
        Ensure(host.Outgoing.PauseCount == 1, "Cancellation must pause the outgoing ticket.");
        Ensure(host.Outgoing.DisposeCount == 1, "Cancellation must release the outgoing ticket.");
    }

    [Test]
    public async Task Decoder_failure_detaches_the_failed_source_and_preserves_preload_volume()
    {
        var player = new DisposalTrackingPlayer { FailNextConnection = true };
        var service = new ChopinAudioService(player, new PlaybackSettings());
        var fallback = new GainResource(null);
        var resource = new GainResource(null)
        {
            ResolveFallbackAsync = _ => Task.FromResult<MusicResourceBase?>(fallback)
        };
        var ticket = await service.CreateAudioTicketAsync(resource, false, 0.2);
        Ensure(player.DisconnectCount == 1, "Failed source was not detached.");
        Ensure(ticket.MusicResource == fallback && ticket.Volume == 0.2, "Incorrect fallback ticket.");
        Ensure(player.PrimarySource is null, "Preloading unexpectedly replaced the primary source.");
        await service.DisposeAudioTicketAsync(ticket);
    }

    [Test]
    public async Task Missing_gain_survives_disposal_and_consecutive_track_changes()
    {
        var player = new DisposalTrackingPlayer();
        var service = new ChopinAudioService(player, new PlaybackSettings());
        service.SetAudioGainEnabled(true);
        var previous = await service.CreateAudioTicketAsync(new GainResource(-9), true);
        await service.PlayAudioTicketAsync(previous);
        await service.ChangeVolumeAsync(previous, 0.2);
        await service.DisposeAudioTicketAsync(previous);

        for (var i = 0; i < 2; i++)
        {
            var next = await service.CreateAudioTicketAsync(new GainResource(null), true);
            Ensure(Math.Abs(player.ConnectedGain - Math.Pow(10, -9d / 20)) < 0.000001,
                "The next source must inherit normalization, not the outgoing fade volume.");
            await service.PlayAudioTicketAsync(next);
            await service.DisposeAudioTicketAsync(next);
        }
    }

    [Test]
    public async Task Only_promoted_tracks_replace_the_gain_used_for_preloading()
    {
        var player = new DisposalTrackingPlayer();
        var service = new ChopinAudioService(player, new PlaybackSettings());
        service.SetAudioGainEnabled(true);
        var current = await service.CreateAudioTicketAsync(new GainResource(-9), true);
        await service.PlayAudioTicketAsync(current);
        var incoming = (ChopinAudioTicket)await service.GetPreparedAudioTicketAsync(new GainResource(-4));
        await service.PlayAudioTicketAsync(incoming);
        var before = await service.GetPreparedAudioTicketAsync(new GainResource(null));
        Ensure(player.ConnectedGain == current.AudioGain, "A secondary source changed the fallback too early.");
        await service.DisposeAudioTicketAsync(before);

        await service.SetPrimaryAudioTicketAsync(incoming);
        await service.DisposeAudioTicketAsync(current);
        var after = (ChopinAudioTicket)await service.GetPreparedAudioTicketAsync(new GainResource(null));
        Ensure(Math.Abs(player.ConnectedGain - Math.Pow(10, -4d / 20)) < 0.000001,
            "The promoted track must become the new fallback.");
        service.SetAudioGainEnabled(false);
        Ensure(after.AudioGain == 1d, "Disabling normalization must restore unity.");
        service.SetAudioGainEnabled(true);
        Ensure(after.AudioGain == incoming.AudioGain && after.AudioGain < 1d,
            "Re-enabling must refresh the prepared source.");
        await service.DisposeAudioTicketAsync(after);
        await service.DisposeAudioTicketAsync(incoming);
    }

    [Test]
    public async Task Chopin_adapter_disposal_ignores_cancellation_and_is_idempotent()
    {
        var player = new DisposalTrackingPlayer();
        var source = new DisposablePlaybackSource();
        var service = new ChopinAudioService(player, new PlaybackSettings());
        var ticket = new ChopinAudioTicket
        {
            AudioServiceId = service.Id,
            MusicResource = new FakeMusicResource(),
            PlaybackSource = source,
            Status = AudioTicketStatus.Playing
        };
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await service.DisposeAudioTicketAsync(ticket, cancellation.Token);
        await service.DisposeAudioTicketAsync(ticket, cancellation.Token);

        Ensure(player.PauseCount == 1, "Disposal must stop the playback source once.");
        Ensure(player.DisconnectCount == 1, "Disposal must disconnect the playback source once.");
        Ensure(source.DisposeCount == 1, "Disposal must release the source once.");
        Ensure(ticket.Status == AudioTicketStatus.Stopped, "Disposal must mark the ticket stopped.");
    }

    [Test]
    public async Task Chopin_adapter_pausing_outgoing_ticket_does_not_pause_promoted_source()
    {
        var player = new DisposalTrackingPlayer();
        var promotedSource = new DisposablePlaybackSource();
        var outgoingSource = new DisposablePlaybackSource();
        player.PrimarySource = promotedSource;
        var service = new ChopinAudioService(player, new PlaybackSettings());
        var outgoingTicket = new ChopinAudioTicket
        {
            AudioServiceId = service.Id,
            MusicResource = new FakeMusicResource(),
            PlaybackSource = outgoingSource,
            Status = AudioTicketStatus.Playing
        };

        await service.PauseAudioTicketAsync(outgoingTicket);

        Ensure(player.PauseCount == 1, "The outgoing source must be paused.");
        Ensure(player.PauseAllCount == 0, "Pausing an outgoing source must not pause the promoted source.");
        Ensure(outgoingTicket.Status == AudioTicketStatus.Paused, "The outgoing ticket must be marked paused.");
    }

    [Test]
    public async Task Chopin_adapter_pausing_primary_ticket_still_pauses_graph()
    {
        var player = new DisposalTrackingPlayer();
        var primarySource = new DisposablePlaybackSource();
        player.PrimarySource = primarySource;
        var service = new ChopinAudioService(player, new PlaybackSettings());
        var primaryTicket = new ChopinAudioTicket
        {
            AudioServiceId = service.Id,
            MusicResource = new FakeMusicResource(),
            PlaybackSource = primarySource,
            Status = AudioTicketStatus.Playing
        };

        await service.PauseAudioTicketAsync(primaryTicket);

        Ensure(player.PauseCount == 1, "The primary source must be paused.");
        Ensure(player.PauseAllCount == 1, "Pausing the primary source must pause the graph.");
        Ensure(primaryTicket.Status == AudioTicketStatus.Paused, "The primary ticket must be marked paused.");
    }

    private static TrackTransitionContext CreateContext(
        FakeHost host,
        TimeSpan duration,
        TimeSpan position,
        TimeSpan? crossFade = null) =>
        new()
        {
            Host = host,
            Source = host.Source,
            Generation = 7,
            Position = position,
            Duration = duration,
            CanPreload = duration >= TimeSpan.FromSeconds(30),
            PlaybackRate = 1.25,
            CrossFadeDuration = crossFade ?? TimeSpan.FromSeconds(3)
        };

    private static async Task ExpectFailureAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch
        {
            return;
        }

        throw new InvalidOperationException("The operation was expected to fail.");
    }

    private static void Ensure(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }

    private sealed class FakeHost : ITrackTransitionHost
    {
        public FakeSource Source { get; } = new();
        public FakeSource IncomingSource { get; } = new();
        public FakeTicket Incoming { get; } = new(new FakeSong("next"));
        public FakeTicket Outgoing { get; } = new(new FakeSong("current"));
        public bool PromoteSucceeds { get; init; } = true;
        public int PrepareCount { get; private set; }
        public int PromoteCount { get; private set; }
        public int AdvanceCount { get; private set; }
        public bool IsTransitioning { get; private set; }
        public List<(IPlaybackSource Source, double Target, TimeSpan Duration, TaskCompletionSource<bool> Completion)> Ramps { get; } = [];

        public Task<bool> RampVolumeAsync(IPlaybackSource source, double targetVolume, TimeSpan duration)
        {
            var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Ramps.Add((source, targetVolume, duration, completion));
            return completion.Task;
        }

        public double GetVolume(IPlaybackSource source) =>
            ReferenceEquals(source, Source) ? Outgoing.LastVolume : Incoming.LastVolume;

        public Task<SingleSongBase?> PeekNextAsync(TrackTransitionContext context, CancellationToken ct) =>
            Task.FromResult<SingleSongBase?>(Incoming.Song);

        public void SetTransitioning(bool transitioning) => IsTransitioning = transitioning;

        public async Task<bool> TryRunExclusiveAsync(Func<Task> work)
        {
            await work();
            return true;
        }

        public async Task CompleteRampsAsync()
        {
            foreach (var ramp in Ramps.Where(ramp => !ramp.Completion.Task.IsCompleted))
            {
                var ticket = ReferenceEquals(ramp.Source, Source) ? Outgoing : Incoming;
                await ticket.SetVolumeAsync(ramp.Target);
                ramp.Completion.SetResult(true);
            }
        }

        public Task<TransitionPreparedTrack?> PrepareNextAsync(
            TrackTransitionContext context,
            CancellationToken ct)
        {
            PrepareCount++;
            return Task.FromResult<TransitionPreparedTrack?>(new TransitionPreparedTrack
            {
                Song = Incoming.Song,
                Ticket = Incoming,
                Generation = context.Generation,
                Source = context.Source,
                IncomingSource = IncomingSource,
                CurrentIndex = 0,
                QueueRevision = 0
            });
        }

        public Task<PreparedPlaybackPromotion?> PromoteAsync(
            TransitionPreparedTrack prepared,
            CancellationToken ct)
        {
            PromoteCount++;
            if (!PromoteSucceeds)
                return Task.FromResult<PreparedPlaybackPromotion?>(null);

            return Task.FromResult<PreparedPlaybackPromotion?>(
                new PreparedPlaybackPromotion(Incoming, Outgoing));
        }

        public Task AdvanceDirectAsync(TrackTransitionContext context, CancellationToken ct)
        {
            AdvanceCount++;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeTicket : PreparedPlaybackTicket
    {
        public FakeTicket(SingleSongBase song)
        {
            Song = song;
        }

        public override SingleSongBase Song { get; }
        public override double TargetVolume => 1d;
        public int PlayCount { get; private set; }
        public int PauseCount { get; private set; }
        public int VolumeCallCount { get; private set; }
        public int DisposeAttempts { get; private set; }
        public int DisposeCount { get; private set; }
        public int PlayFailuresRemaining { get; set; }
        public int DisposeFailuresRemaining { get; set; }
        public int FailVolumeOnCall { get; set; } = -1;
        public double LastVolume { get; private set; } = 1d;
        public double LastPlaybackRate { get; private set; } = 1d;
        public CancellationToken LastPauseToken { get; private set; }

        public override Task PlayAsync(CancellationToken ctk = default)
        {
            PlayCount++;
            if (PlayFailuresRemaining > 0)
            {
                PlayFailuresRemaining--;
                throw new InvalidOperationException("Injected play failure.");
            }

            return Task.CompletedTask;
        }

        public override Task PauseAsync(CancellationToken ctk = default)
        {
            PauseCount++;
            LastPauseToken = ctk;
            return Task.CompletedTask;
        }

        public override Task SetVolumeAsync(double volume, CancellationToken ctk = default)
        {
            VolumeCallCount++;
            if (VolumeCallCount == FailVolumeOnCall)
                throw new InvalidOperationException("Injected volume failure.");

            LastVolume = volume;
            return Task.CompletedTask;
        }

        public override Task SetPlaybackRateAsync(double playbackRate, CancellationToken ctk = default)
        {
            LastPlaybackRate = playbackRate;
            return Task.CompletedTask;
        }

        public override Task DisposeAsync()
        {
            DisposeAttempts++;
            if (DisposeFailuresRemaining > 0)
            {
                DisposeFailuresRemaining--;
                throw new InvalidOperationException("Injected dispose failure.");
            }

            DisposeCount++;
            return Task.CompletedTask;
        }
    }

    private sealed class DisposalTrackingPlayer : IPlayer
    {
        public int PauseCount { get; private set; }
        public int PauseAllCount { get; private set; }
        public int DisconnectCount { get; private set; }
        public IPlaybackSource PrimarySource { get; set; } = null!;
        public double Volume => 1d;
        public ISMTCManager SMTCManager { get; set; } = null!;
        public int ConnectedPlaybackSourceCount => 0;
        public PlaybackStatus GlobalPlaybackStatus => PlaybackStatus.Paused;
        public IPlaybackSource PrimaryPlaybackSource => PrimarySource;
        public Task InitializePlayer(IAudioSettings settings) => Task.CompletedTask;
        public double ConnectedGain { get; private set; }
        public bool FailNextConnection { get; set; }
        public Task ConnectPlaybackSourceAsync(IPlaybackSource playbackSource, PlaybackOptions options, CancellationToken cancellationToken = default)
        {
            if (FailNextConnection)
            {
                FailNextConnection = false;
                throw new NotSupportedException("Decoder unavailable.");
            }
            ConnectedGain = options.AudioGain;
            if (options.SetAsPrimarySource) PrimarySource = playbackSource;
            return Task.CompletedTask;
        }
        public void DisconnectPlaybackSource(IPlaybackSource playbackSource) => DisconnectCount++;
        public void RemoveAllPlaybackSource() { }
        public void PlayAll() { }
        public void PlayAll(TimeSpan fadeIn) => PlayAll();
        public void PauseAll() => PauseAllCount++;
        public Task PauseAllAsync(TimeSpan fadeOut)
        {
            PauseAll();
            return Task.CompletedTask;
        }
        public void SeekPlaybackSource(TimeSpan target, IPlaybackSource playbackSource) { }
        public void PausePlaybackSource(IPlaybackSource playbackSource) => PauseCount++;
        public void PlayPlaybackSource(IPlaybackSource playbackSource) { }
        public void SetPlaybackSourceSpeed(double speed, IPlaybackSource playbackSource) { }
        public double GetPlaybackSourceSpeed(IPlaybackSource playbackSource) => 1d;
        public void SetPrimaryPlaybackSource(IPlaybackSource playbackSource) => PrimarySource = playbackSource;
        public void SetOutputVolume(double volume) { }
        public void SetPlaybackSourceOutputVolume(double volume, IPlaybackSource playbackSource) { }
        public double GetPlaybackSourceOutputVolume(IPlaybackSource playbackSource) => 1d;
        public Task<bool> RampPlaybackSourceVolumeAsync(IPlaybackSource playbackSource, double target, TimeSpan duration, FadeCurve curve = FadeCurve.EqualPower) =>
            Task.FromResult(false);
        public void SetPlaybackSourceAudioGain(double audioGain, IPlaybackSource playbackSource) { }
        public Task ChangePlayerServiceImplementation(IAudioSettings settings) => Task.CompletedTask;
    }

    private sealed class DisposablePlaybackSource : IPlaybackSource, IDisposable
    {
        public int DisposeCount { get; private set; }
        public string Name { get; set; } = "disposable";
        public PlaybackSourceType PlaybackSourceType => PlaybackSourceType.Local;
        public Uri Path { get; set; } = new("file:///disposable.mp3");
        public PlaybackStatus PlaybackStatus => PlaybackStatus.Paused;
        public Task CreatePlaybackSource() => Task.CompletedTask;
        public void Dispose() => DisposeCount++;
    }

    private sealed class GainResource(double? gainDb) : FakeMusicResource, IChopinPlaybackSourceResource, IAudioGainMetadata
    {
        public Func<CancellationToken, Task<MusicResourceBase?>>? ResolveFallbackAsync { get; init; }
        public double? SuggestedVolume => null;
        public bool SupportsAudioGain => true;
        public double? GainDb => gainDb;
        public double? Peak => 1d;

        public Task<AudioGraphPlaybackSource?> CreatePlaybackSourceAsync(CancellationToken ctk = default) =>
            Task.FromResult<AudioGraphPlaybackSource?>(new AudioGraphPlaybackSource(new Uri("file:///gain.mp3")));
    }

    private class FakeMusicResource : MusicResourceBase
    {
        public override Task<ResourceResultBase> GetResourceAsync(
            ResourceQualityTag? qualityTag = null,
            CancellationToken ctk = default) =>
            throw new NotSupportedException();
    }

    private sealed class FakeSource : IPlaybackSource
    {
        public string Name { get; set; } = "fake";
        public PlaybackSourceType PlaybackSourceType => PlaybackSourceType.Local;
        public Uri Path { get; set; } = new("file:///fake.mp3");
        public PlaybackStatus PlaybackStatus => PlaybackStatus.Paused;
        public Task CreatePlaybackSource() => Task.CompletedTask;
    }

    private sealed class FakeSong : SingleSongBase
    {
        public FakeSong(string id)
        {
            ActualId = id;
            Name = id;
        }

        public override string ProviderId => "test";
        public override string TypeId => "song";
        public override Task<List<PersonBase>?> GetCreatorsAsync(CancellationToken ctk = default) =>
            Task.FromResult<List<PersonBase>?>([]);
    }
}
