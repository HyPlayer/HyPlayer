using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using HyPlayer.PlayCore.Abstraction.Models.SingleItems;

namespace HyPlayer.Features.Playback.Services;

public sealed partial class PlaybackControlService
{
    /// <inheritdoc />
    public async Task SynchronizeQueueAsync(IReadOnlyList<SingleSongBase> songs, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(songs);
        await _transitionGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_playCore.CurrentPlayList is not { } playlist) return;
            var existing = await _playCore.GetPlaylistAsync(ct).ConfigureAwait(false);
            var available = existing.GroupBy(song => (song.ProviderId, song.TypeId, song.ActualId))
                .ToDictionary(group => group.Key, group => new Queue<SingleSongBase>(group));
            var current = _playCore.CurrentSong;
            var replacement = songs.Select(song =>
            {
                if (SameSong(song, current)) return current!;
                return available.TryGetValue((song.ProviderId, song.TypeId, song.ActualId), out var matches)
                       && matches.TryDequeue(out var retained) ? retained : song;
            }).ToList();
            if (existing.SequenceEqual(replacement, ReferenceEqualityComparer.Instance)) return;
            await _activeTransition.CancelAsync(CancellationToken.None).ConfigureAwait(false);
            await playlist.SetSongListAsync(replacement, ct).ConfigureAwait(false);
            if (current is not null && replacement.Contains(current))
                await _playCore.MovePointerToAsync(current, ct).ConfigureAwait(false);
            _playCore.PlaySourceId = string.Empty;
        }
        finally
        {
            _transitionGate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<long?> PrepareSynchronizedTrackAsync(SingleSongBase song, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(song);
        if (!_restriction.Allows(PlaybackRequest.PlayItems, song)) return null;
        var operation = BeginPlaybackOperation();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, operation.Token);
        var token = linked.Token;
        BeginTrackLoading();
        try
        {
            await InitializeAsync().ConfigureAwait(false);
            await _transitionGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                await _activeTransition.CancelAsync(CancellationToken.None).ConfigureAwait(false);
                await StopCoreAsync(token).ConfigureAwait(false);
                await _playCore.MovePointerToAsync(song, token).ConfigureAwait(false);
                await SetCurrentSongAsync(_playCore.CurrentSong ?? song, token).ConfigureAwait(false);
                _mediaSourceService.CancelTransfersExcept(song);
                _state.Position = TimeSpan.Zero;
                var timeout = GetLoadTimeout(song, false);
                if (!await TryLoadWithinAsync(t => _playCore.SeekAsync(0, t), timeout, token).ConfigureAwait(false))
                {
                    await HandleLoadTimeoutAsync(song, timeout, token).ConfigureAwait(false);
                    return null;
                }
                token.ThrowIfCancellationRequested();
                if (_playCore.CurrentPlayingTicket is null) return null;
                CaptureCurrentPlaybackIdentity();
                return _playbackGeneration;
            }
            finally
            {
                _transitionGate.Release();
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await PublishOpenFailureAsync(song, ex, token).ConfigureAwait(false);
            return null;
        }
        finally
        {
            EndTrackLoading();
            CompletePlaybackOperation(operation);
        }
    }

    /// <inheritdoc />
    public async Task<bool> CommitSynchronizedTrackAsync(long preparation, Func<TimeSpan> position, Func<bool> isPlaying,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(position);
        ArgumentNullException.ThrowIfNull(isPlaying);
        if (preparation != _playbackGeneration) return false;
        if (position() > TimeSpan.Zero && !await EnsureSeekableAsync(ct).ConfigureAwait(false)) return false;
        await _transitionGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ct.ThrowIfCancellationRequested();
            if (preparation != _playbackGeneration || _playCore.CurrentPlayingTicket is null) return false;
            var target = position();
            if (_state.Duration > TimeSpan.Zero)
                target = TimeSpan.FromTicks(Math.Clamp(target.Ticks, 0, Math.Max(0, _state.Duration.Ticks - 1)));
            if (FindIdleProgressiveTicket() is not null && target > TimeSpan.Zero)
                await StopCoreAsync(ct).ConfigureAwait(false);
            await _playCore.SeekAsync((long)target.TotalMilliseconds, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (_playCore.CurrentPlayingTicket is null) return false;
            var playing = isPlaying();
            if (playing) await _playCore.PlayAsync(ct).ConfigureAwait(false);
            else await _playCore.PauseAsync(ct).ConfigureAwait(false);
            CaptureCurrentPlaybackIdentity();
            _state.Position = target;
            _state.IsPlaying = playing;
            return true;
        }
        finally
        {
            _transitionGate.Release();
        }
    }
}
