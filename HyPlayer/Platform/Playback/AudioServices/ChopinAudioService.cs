using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using HyPlayer.Domain.Settings;
using HyPlayer.Platform.Playback.MediaSources;
using HyPlayer.PlayCore.Abstraction;
using HyPlayer.PlayCore.Abstraction.Interfaces.AudioServices;
using HyPlayer.PlayCore.Abstraction.Models.AudioServiceComponents;
using HyPlayer.PlayCore.Abstraction.Models.Resources;
using HyPlayer.UWP.Chopin.Abstractions.Interfaces;
using HyPlayer.UWP.Chopin.Abstractions.Models;
using static HyPlayer.PlayCore.Abstraction.Interfaces.AudioServices.IPlaybackSpeedChangeable;

namespace HyPlayer.Platform.Playback.AudioServices;

public sealed class ChopinAudioService :
    AudioServiceBase,
    IPlayAudioTicketService,
    IPauseAudioTicketService,
    IStopAudioTicketService,
    IAudioTicketSeekableService,
    IOutgoingVolumeChangeable,
    IAudioTicketVolumeChangeable,
    IPlaybackRateChangeableService,
    IPreparedAudioTicketService,
    IAudioTicketListProvidable
{
    private readonly SemaphoreSlim _initializeLock = new(1, 1);
    private readonly IPlayer _player;
    private readonly PlaybackSettings _setting;
    private readonly List<ChopinAudioTicket> _tickets = [];
    private readonly object _ticketSyncRoot = new();
    private bool _audioGainEnabled;
    private double _lastPrimaryGain = 1d;
    private ChopinAudioTicket? _lastPreparedTicket;
    private long _pendingFadeInTicks;

    public ChopinAudioService(IPlayer player, PlaybackSettings setting)
    {
        _player = player;
        _setting = setting;
        _audioGainEnabled = setting.EnableAudioGain;
    }

    public override string Id => "hyplayer.chopin";

    public double PlaybackSpeed { get; set; } = 1d;

    public override string Name => "HyPlayer Chopin AudioService";

    public Task<List<AudioTicketBase>> GetAudioTicketListAsync(CancellationToken ctk = default)
    {
        return GetCreatedAudioTicketsAsync(ctk);
    }

    public Task SeekAudioTicketAsync(AudioTicketBase audioTicket, double position, CancellationToken ctk = default)
    {
        ctk.ThrowIfCancellationRequested();
        if (audioTicket is ChopinAudioTicket chopinTicket)
            _player.SeekPlaybackSource(TimeSpan.FromMilliseconds(position), chopinTicket.PlaybackSource);

        return Task.CompletedTask;
    }

    public Task ChangeVolumeAsync(AudioTicketBase ticket, double volume, CancellationToken ctk = default)
    {
        ctk.ThrowIfCancellationRequested();
        if (ticket is ChopinAudioTicket chopinTicket)
        {
            _player.SetPlaybackSourceOutputVolume(volume, chopinTicket.PlaybackSource);
            chopinTicket.Volume = volume;
        }

        return Task.CompletedTask;
    }

    public Task ChangeOutgoingVolumeAsync(double volume, CancellationToken ctk = default)
    {
        ctk.ThrowIfCancellationRequested();
        _player.SetOutputVolume(volume);
        return Task.CompletedTask;
    }

    public void SetAudioGainEnabled(bool enabled)
    {
        lock (_ticketSyncRoot)
        {
            _audioGainEnabled = enabled;
            if (!enabled) _lastPrimaryGain = 1d;

            // An already prepared track may need the primary track's newly enabled gain.
            var primary = _tickets.Find(t => ReferenceEquals(t.PlaybackSource, _player.PrimaryPlaybackSource));
            if (primary is not null)
                _lastPrimaryGain = ResolveAudioGain(primary.MusicResource);

            foreach (var ticket in _tickets)
            {
                try
                {
                    RefreshAudioGain(ticket);
                }
                catch (ArgumentException)
                {
                    // The source may already be disconnected during disposal.
                }
                catch (ObjectDisposedException)
                {
                    // The player is shutting down.
                }
            }
        }
    }

    private double ResolveAudioGain(MusicResourceBase resource) =>
        AudioGainCalculator.Calculate(resource as IAudioGainMetadata, _audioGainEnabled, _lastPrimaryGain);

    private void RefreshAudioGain(ChopinAudioTicket ticket)
    {
        var gain = ResolveAudioGain(ticket.MusicResource);
        if (gain == ticket.AudioGain) return;
        _player.SetPlaybackSourceAudioGain(gain, ticket.PlaybackSource);
        ticket.AudioGain = gain;
    }

    private void RememberPrimaryGain(ChopinAudioTicket ticket)
    {
        // Preloading or playing a secondary source during a fade must not change the fallback.
        lock (_ticketSyncRoot)
        {
            if (ReferenceEquals(_player.PrimaryPlaybackSource, ticket.PlaybackSource))
                _lastPrimaryGain = ticket.AudioGain;
        }
    }

    public Task PauseAudioTicketAsync(AudioTicketBase ticket, CancellationToken ctk = default)
    {
        ctk.ThrowIfCancellationRequested();
        if (ticket is ChopinAudioTicket chopinTicket)
        {
            // Stop the graph before touching its primary input. Offline rendering
            // can hold the graph's processing lock while waiting for WASAPI.
            if (ReferenceEquals(_player.PrimaryPlaybackSource, chopinTicket.PlaybackSource))
                _player.PauseAll();
            _player.PausePlaybackSource(chopinTicket.PlaybackSource);
            chopinTicket.Status = AudioTicketStatus.Paused;
        }

        return Task.CompletedTask;
    }

    public Task PlayAudioTicketAsync(AudioTicketBase ticket, CancellationToken ctk = default)
    {
        ctk.ThrowIfCancellationRequested();
        if (ticket is ChopinAudioTicket chopinTicket)
        {
            _player.PlayPlaybackSource(chopinTicket.PlaybackSource);
            _player.PlayAll(TimeSpan.FromTicks(Interlocked.Exchange(ref _pendingFadeInTicks, 0)));
            chopinTicket.Status = AudioTicketStatus.Playing;
            RememberPrimaryGain(chopinTicket);
        }

        return Task.CompletedTask;
    }

    public Task ChangePlaybackSpeedAsync(AudioTicketBase ticket, double playbackSpeed, CancellationToken ctk = default)
    {
        ctk.ThrowIfCancellationRequested();
        if (ticket is ChopinAudioTicket chopinTicket)
            ApplyPlaybackSpeed(chopinTicket.PlaybackSource, playbackSpeed);

        return Task.CompletedTask;
    }

    public void ApplyPlaybackSpeed(IPlaybackSource source, double playbackSpeed)
    {
        if (_player is AudioGraphPlayer graphPlayer)
            graphPlayer.SetUserPlaybackSpeed(playbackSpeed, source, !_setting.SpeedChangesPitch);
        else
            _player.SetPlaybackSourceSpeed(playbackSpeed, source);
    }

    public void ApplyPlaybackSpeedToAll(double playbackSpeed)
    {
        List<IPlaybackSource> sources;
        lock (_ticketSyncRoot)
        {
            sources = new List<IPlaybackSource>(_tickets.Count + 1);
            foreach (var ticket in _tickets)
                sources.Add(ticket.PlaybackSource);
        }

        if (_player.PrimaryPlaybackSource is { } primary && !sources.Contains(primary))
            sources.Add(primary);

        foreach (var source in sources)
        {
            try
            {
                ApplyPlaybackSpeed(source, playbackSpeed);
            }
            catch (ArgumentException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    public async Task<AudioTicketBase> GetPreparedAudioTicketAsync(
        MusicResourceBase musicResource,
        CancellationToken ctk = default)
    {
        // Native playback must wait until the outgoing graph releases the device.
        if (musicResource is NeteaseMediaResource { Level: "dolby" })
            throw new DirectPlaybackRequiredException();

        var ticket = await CreateAudioTicketAsync(
            musicResource,
            false,
            ctk: ctk).ConfigureAwait(false);
        if (!ctk.IsCancellationRequested)
            Volatile.Write(ref _lastPreparedTicket, ticket);
        return ticket;
    }

    public IPlaybackSource? TakeLastPreparedSource()
    {
        return Interlocked.Exchange(ref _lastPreparedTicket, null)?.PlaybackSource;
    }

    public void FadeInNextPlay(TimeSpan duration)
    {
        Interlocked.Exchange(ref _pendingFadeInTicks, Math.Max(0, duration.Ticks));
    }

    public Task<bool> RampVolumeAsync(IPlaybackSource source, double volume, TimeSpan duration)
    {
        try
        {
            var ramp = _player.RampPlaybackSourceVolumeAsync(source, volume, duration);
            lock (_ticketSyncRoot)
            {
                foreach (var ticket in _tickets)
                    if (ReferenceEquals(ticket.PlaybackSource, source))
                        ticket.Volume = volume;
            }

            return ramp;
        }
        catch (ArgumentException)
        {
            return Task.FromResult(false);
        }
        catch (ObjectDisposedException)
        {
            return Task.FromResult(false);
        }
    }

    public double GetVolume(IPlaybackSource source)
    {
        try
        {
            return _player.GetPlaybackSourceOutputVolume(source);
        }
        catch (ArgumentException)
        {
            return 1d;
        }
        catch (ObjectDisposedException)
        {
            return 1d;
        }
    }

    public Task SetPrimaryAudioTicketAsync(AudioTicketBase ticket, CancellationToken ctk = default)
    {
        ctk.ThrowIfCancellationRequested();
        if (ticket is not ChopinAudioTicket chopinTicket)
            throw new ArgumentException("Ticket does not belong to Chopin.", nameof(ticket));

        _player.SetPrimaryPlaybackSource(chopinTicket.PlaybackSource);
        RememberPrimaryGain(chopinTicket);
        return Task.CompletedTask;
    }

    public Task StopTicketAsync(AudioTicketBase ticket, CancellationToken ctk = default)
    {
        ctk.ThrowIfCancellationRequested();
        if (ticket is ChopinAudioTicket chopinTicket)
        {
            if (_player is AudioGraphPlayer { ExclusiveRequested: true, ConnectedPlaybackSourceCount: 1 }
                && ReferenceEquals(_player.PrimaryPlaybackSource, chopinTicket.PlaybackSource))
                _player.PauseAll();
            _player.PausePlaybackSource(chopinTicket.PlaybackSource);
            chopinTicket.Status = AudioTicketStatus.Stopped;
        }

        return Task.CompletedTask;
    }

    public override async Task<AudioTicketBase> GetAudioTicketAsync(MusicResourceBase musicResource,
        CancellationToken ctk = default)
    {
        return await CreateAudioTicketAsync(musicResource, true, ctk: ctk);
    }

    public async Task<ChopinAudioTicket> CreateAudioTicketAsync(
        MusicResourceBase musicResource,
        bool setAsPrimarySource,
        double? initialVolume = null,
        CancellationToken ctk = default)
    {
        ctk.ThrowIfCancellationRequested();
        await EnsurePlayerInitializedAsync(ctk).ConfigureAwait(false);
        try
        {
            return await ConnectTicketAsync(musicResource, setAsPrimarySource, initialVolume, ctk);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not DirectPlaybackRequiredException &&
                                   musicResource is IChopinPlaybackSourceResource { ResolveFallbackAsync: { } fallback })
        {
            // Windows can reject a valid stream on systems without its decoder.
            // The failed source has been detached. Retry once with the new resource's metadata.
            ctk.ThrowIfCancellationRequested();
            var alternative = await fallback(ctk).ConfigureAwait(false);
            if (alternative is null) throw;
            return await ConnectTicketAsync(alternative, setAsPrimarySource, initialVolume, ctk);
        }
    }

    private async Task<ChopinAudioTicket> ConnectTicketAsync(
        MusicResourceBase musicResource, bool setAsPrimarySource, double? initialVolume, CancellationToken ctk)
    {
        ctk.ThrowIfCancellationRequested();
        if (musicResource is not IChopinPlaybackSourceResource && musicResource.Uri is null)
            throw new ArgumentException("Music resource must have a Uri.", nameof(musicResource));

        AudioGraphPlaybackSource? source = null;
        try
        {
            var targetVolume = initialVolume ?? 1d;
            if (musicResource is IChopinPlaybackSourceResource chopinResource)
            {
                source = await chopinResource.CreatePlaybackSourceAsync(ctk);
                if (source is null)
                    throw new ArgumentException("Music resource did not create a playback source.",
                        nameof(musicResource));

                targetVolume = initialVolume ?? chopinResource.SuggestedVolume ?? 1d;
            }
            else
            {
                source = new AudioGraphPlaybackSource(musicResource.Uri);
                await source.CreatePlaybackSource();
            }

            ctk.ThrowIfCancellationRequested();
            if (!setAsPrimarySource && source.UseNativeMediaPlayer)
                throw new DirectPlaybackRequiredException();
            double audioGain;
            lock (_ticketSyncRoot)
                audioGain = ResolveAudioGain(musicResource);
            await _player.ConnectPlaybackSourceAsync(source, new PlaybackOptions
            {
                AutoPlay = false,
                SetAsPrimarySource = setAsPrimarySource,
                Volume = targetVolume,
                AudioGain = audioGain,
                Speed = PlaybackSpeed,
                PreservePitch = !_setting.SpeedChangesPitch
            }, ctk);

            var ticket = new ChopinAudioTicket
            {
                Status = AudioTicketStatus.Paused,
                AudioServiceId = Id,
                MusicResource = musicResource,
                PlaybackSource = source,
                Volume = targetVolume,
                AudioGain = audioGain
            };

            lock (_ticketSyncRoot)
            {
                // The setting or the primary source can change while the graph connects.
                RefreshAudioGain(ticket);
                _tickets.Add(ticket);
            }

            return ticket;
        }
        catch
        {
            if (source is not null)
            {
                try
                {
                    _player.DisconnectPlaybackSource(source);
                }
                catch
                {
                }

                source.Dispose();
            }

            throw;
        }
    }

    public override Task DisposeAudioTicketAsync(AudioTicketBase audioTicket, CancellationToken ctk = default)
    {
        if (audioTicket is not ChopinAudioTicket ticket || !ticket.TryBeginDispose())
            return Task.CompletedTask;

        try
        {
            try
            {
                _player.PausePlaybackSource(ticket.PlaybackSource);
            }
            catch
            {
                // Disconnect performs its own non-cancellable stop and remains the authority
                // for whether the graph node was actually detached.
            }

            ticket.Status = AudioTicketStatus.Stopped;
            _player.DisconnectPlaybackSource(ticket.PlaybackSource);
            if (ticket.PlaybackSource is IDisposable disposable)
                disposable.Dispose();

            lock (_ticketSyncRoot)
            {
                _tickets.Remove(ticket);
            }

            ticket.CompleteDispose();
            return Task.CompletedTask;
        }
        catch
        {
            ticket.CancelDispose();
            throw;
        }
    }

    public override Task<List<AudioTicketBase>> GetCreatedAudioTicketsAsync(CancellationToken ctk = default)
    {
        ctk.ThrowIfCancellationRequested();
        lock (_ticketSyncRoot)
        {
            var tickets = new List<AudioTicketBase>(_tickets.Count);
            foreach (var ticket in _tickets)
                tickets.Add(ticket);
            return Task.FromResult(tickets);
        }
    }

    private async Task EnsurePlayerInitializedAsync(CancellationToken ctk)
    {
        if (_player is AudioGraphPlayer { PlayerCreated: true })
            return;

        await _initializeLock.WaitAsync(ctk).ConfigureAwait(false);
        try
        {
            if (_player is AudioGraphPlayer { PlayerCreated: true })
                return;

            await _player.InitializePlayer(new AudioGraphAudioSetting
            {
                DefaultDeviceId = _setting.AudioRenderDevice,
                ExclusiveMode = _setting.WasapiExclusive,
                FollowSourceRate = _setting.FollowSourceRate,
                BitPerfect = _setting.BitPerfect,
                OutputVolume = _setting.Volume / 100d,
                AutoFallback = true,
                EnableFFTProcessing = _setting.EnableFFT || _setting.ShowSpectrum
            }).ConfigureAwait(false);
        }
        finally
        {
            _initializeLock.Release();
        }
    }
}

internal sealed class DirectPlaybackRequiredException : NotSupportedException;
