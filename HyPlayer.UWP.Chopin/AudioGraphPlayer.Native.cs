using HyPlayer.UWP.Chopin.Abstractions.Interfaces;
using HyPlayer.UWP.Chopin.Output;
using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Windows.Media.Core;
using Windows.Media.MediaProperties;
using Windows.Media.Playback;

namespace HyPlayer.UWP.Chopin.Abstractions.Models;

public partial class AudioGraphPlayer
{
    // A native track owns the endpoint alone. Never feed its decoded samples into the graph.
    private NativePlayback _native;

    public bool IsNativePlayback => _native != null;
    public event Action<IPlaybackSource, Exception> OnPlaybackSourceFailed;

    private sealed class NativePlayback(AudioGraphPlaybackSource source, MediaPlayer player, PlaybackOptions options)
    {
        public readonly AudioGraphPlaybackSource Source = source;
        public readonly MediaPlayer Player = player;
        public double Volume = options.Volume;
        public double Gain = options.AudioGain;

        public void ApplyVolume(double master, bool muted)
        {
            Player.IsMuted = muted;
            Player.Volume = Math.Clamp(master * Volume * Gain, 0, 1);
        }
    }

    private NativePlayback NativeFor(IPlaybackSource source) =>
        _native is { } native && ReferenceEquals(native.Source, source) ? native : null;

    private static async Task<AudioEncodingProperties> OpenNativeAsync(MediaPlayer player, MediaSource source,
        AudioGraphAudioSetting settings, CancellationToken ct)
    {
        player.AutoPlay = false;
        // HyPlayer already owns the SMTC session, including the queue and seek handlers.
        player.CommandManager.IsEnabled = false;
        var device = (await settings.GetAudioGraphSettingsAsync().WaitAsync(ct).ConfigureAwait(false)).PrimaryRenderDevice;
        if (device != null) player.AudioDevice = device;

        var opened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Opened(MediaPlayer sender, object args) => opened.TrySetResult();
        void Failed(MediaPlayer sender, MediaPlayerFailedEventArgs args) =>
            opened.TrySetException(args.ExtendedErrorCode ?? new InvalidOperationException(args.Error.ToString()));

        var item = new MediaPlaybackItem(source);
        player.MediaOpened += Opened;
        player.MediaFailed += Failed;
        try
        {
            player.Source = item;
            await opened.Task.WaitAsync(TimeSpan.FromSeconds(12), ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (item.AudioTracks.Count == 0) throw new InvalidOperationException("No playable audio track.");
            return item.AudioTracks[0].GetEncodingProperties();
        }
        finally
        {
            player.MediaOpened -= Opened;
            player.MediaFailed -= Failed;
        }
    }

    public static async Task<AudioEncodingProperties> TestNativePlaybackAsync(MediaSource source,
        AudioGraphAudioSetting settings, CancellationToken ct)
    {
        using var player = new MediaPlayer { IsMuted = true, Volume = 0 };
        var track = await OpenNativeAsync(player, source, settings, ct).ConfigureAwait(false);
        var session = player.PlaybackSession;
        player.Play();
        for (var i = 0; i < 50; i++)
        {
            await Task.Delay(100, ct).ConfigureAwait(false);
            if (session.PlaybackState == MediaPlaybackState.Playing && session.Position.TotalMilliseconds >= 200)
                return track;
        }
        throw new InvalidOperationException("Native audio playback did not advance.");
    }

    private async Task ConnectNativeAsync(AudioGraphPlaybackSource source, PlaybackOptions options, CancellationToken ct)
    {
        var player = new MediaPlayer();
        try
        {
            var native = new NativePlayback(source, player, options);
            var track = await OpenNativeAsync(player, source.PlaybackSource, _audioSettings, ct).ConfigureAwait(false);
            ThrowExceptionIfDisposed();
            source.Format = SourceFormat.From(track);
            native.ApplyVolume(_volume, _muted);
            if (options.Speed != 1) player.PlaybackSession.PlaybackRate = options.Speed;
            player.MediaEnded += NativeEnded;
            player.MediaFailed += NativeFailed;
            _native = native;
            source.PlaybackStatus = PlaybackStatus.Paused;
            PrimaryPlaybackSource = source;
            if (options.AutoPlay)
            {
                PlayPlaybackSource(source);
                PlayAll();
            }
        }
        catch
        {
            if (_native?.Player == player) DisconnectNative();
            else player.Dispose();
            throw;
        }
    }

    private void NativeEnded(MediaPlayer sender, object args)
    {
        if (_native is { } native && native.Player == sender)
            OnTrackReachesEnd?.Invoke(native.Source);
    }

    private void NativeFailed(MediaPlayer sender, MediaPlayerFailedEventArgs args)
    {
        if (_native is { } native && native.Player == sender)
            OnPlaybackSourceFailed?.Invoke(native.Source, args.ExtendedErrorCode ?? new InvalidOperationException(args.Error.ToString()));
    }

    private void DisconnectNative()
    {
        var native = Interlocked.Exchange(ref _native, null);
        if (native == null) return;
        native.Player.MediaEnded -= NativeEnded;
        native.Player.MediaFailed -= NativeFailed;
        native.Player.Dispose();
        native.Source.PlaybackStatus = PlaybackStatus.Closed;
    }

    // The UI and the timer can read the clock concurrently with a track being closed.
    public bool TryGetPrimaryClock(out object clock, out TimeSpan position, out double speed)
    {
        if (_native is { } native)
        {
            try
            {
                var session = native.Player.PlaybackSession;
                clock = native.Source;
                position = session.Position;
                speed = session.PlaybackRate;
                return true;
            }
            catch (Exception ex) when (ex is ObjectDisposedException or COMException) { }
        }
        var node = PrimaryAudioInputNode;
        clock = node;
        position = GetPosition(node);
        speed = GetSpeed(node);
        return node != null;
    }

    public TimeSpan PrimaryDuration => _native?.Source.PlaybackSource?.Duration ?? SafeDuration(PrimaryAudioInputNode);
}
