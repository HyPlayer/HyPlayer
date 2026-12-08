using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using HyPlayer.Features.Playback.Services;
using HyPlayer.PlayCore.Abstraction.Models;
using HyPlayer.PlayCore.Abstraction.Models.SingleItems;

namespace HyPlayer.Features.ListenTogether;

internal sealed partial class ListenTogetherService
{
    private static readonly TimeSpan HandoverPollInterval = TimeSpan.FromMilliseconds(500);
    private readonly SemaphoreSlim _syncWake = new(0, 1);
    private volatile ListenTogetherHandover? _handover;
    private int _applyingPlayback;

    bool IPlaybackRestrictionPolicy.HandlePlaybackIntent(bool isPlaying)
    {
        if (_multi is { } multi)
        {
            multi.AnnounceResume = isPlaying && multi.UserPaused;
            multi.UserPaused = !isPlaying;
        }
        if (_session is { } session) session.CatchUpPosition = null;
        if (_handover is not { Started: false, Finished: false } pending) return false;
        pending.UserIntentChanged = true;
        pending.IsPlaying = isPlaying;
        return true;
    }

    bool IPlaybackRestrictionPolicy.HandleTrackCompleted(SingleSongBase song)
    {
        var owner = (object?)_multi ?? _session;
        if (owner is null || !IsRoomSong(song)) return false;
        WakeSync();
        _taskRunner.Forget(AdvanceWithRoomAsync(owner, song), "wait for listen together next song");
        return true;
    }

    private void WakeSync()
    {
        lock (_syncWake)
            if (_syncWake.CurrentCount == 0) _syncWake.Release();
    }

    private bool IsCurrent(ListenTogetherHandover handover) => ReferenceEquals(_handover, handover)
        && !handover.Token.IsCancellationRequested
        && (ReferenceEquals(_session, handover.Owner) || ReferenceEquals(_multi, handover.Owner));

    private void CancelHandover()
    {
        var previous = _handover;
        _handover = null;
        previous?.Cancel();
        if (previous is { Finished: true }) previous.Dispose();
    }

    private bool TargetsPreviousHandover(Session session, ProviderListenTogetherRemoteCommand command)
    {
        if (_handover is { } handover && ReferenceEquals(handover.Owner, session))
            return ListenTogetherPlanner.TargetsPreviousHandover(command, handover.PreviousEntryId, handover.SongId);
        return ReadLocal() is { } local &&
            NowMs() - session.AbandonedAtMs < ListenTogetherPlanner.AbandonedSongWindow.TotalMilliseconds &&
            ListenTogetherPlanner.TargetsPreviousHandover(command, session.AbandonedSongId, local.SongId);
    }

    private void BeginHandover(object owner, string songId, string entryId, string? previousEntryId,
        ListenTogetherPlaybackClock? clock, bool isPlaying, CancellationToken ct, bool restart = false)
    {
        if (!restart && _handover is { } current && ReferenceEquals(current.Owner, owner) && current.EntryId == entryId
            && !current.Token.IsCancellationRequested && (!current.Finished || current.Started))
        {
            if (clock is not null) current.Confirm(clock);
            return;
        }
        CancelHandover();
        var handover = new ListenTogetherHandover(owner, songId, entryId, previousEntryId, clock, isPlaying,
            Environment.TickCount64, ct);
        _handover = handover;
        WakeSync();
        _taskRunner.Forget(PlayHandoverAsync(handover), "prepare synchronized listen together playback");
    }

    private async Task PlayHandoverAsync(ListenTogetherHandover handover)
    {
        await Task.Yield();
        using var exemption = _restriction.Exemption();
        Interlocked.Increment(ref _applyingPlayback);
        try
        {
            var ct = handover.Token;
            var access = await CheckAccessAsync(handover.SongId, ct).ConfigureAwait(false);
            if (!IsCurrent(handover)) return;
            if (access != SongAccess.Full)
            {
                await HoldHandoverAsync(handover, access).ConfigureAwait(false);
                return;
            }
            var song = await FindQueuedSongAsync(handover.SongId, ct).ConfigureAwait(false);
            if (song is null)
            {
                song = (await _provider.GetListenTogetherQueueSongsAsync(new[] { handover.SongId }, ct).ConfigureAwait(false))
                    .FirstOrDefault();
                if (song is null)
                {
                    await HoldHandoverAsync(handover, SongAccess.Unavailable).ConfigureAwait(false);
                    return;
                }
                await _playCore.InsertSongAsync(song, ctk: ct).ConfigureAwait(false);
            }
            if (!IsCurrent(handover)) return;
            var preparation = await _control.PrepareSynchronizedTrackAsync(song, ct).ConfigureAwait(false);
            if (!IsCurrent(handover)) return;
            if (preparation is null)
            {
                await HoldHandoverAsync(handover, SongAccess.Unavailable).ConfigureAwait(false);
                return;
            }
            await handover.WaitForConfirmationAsync().ConfigureAwait(false);
            if (!IsCurrent(handover)) return;
            if (!await _control.CommitSynchronizedTrackAsync(preparation.Value,
                    () => handover.PositionAt(Environment.TickCount64),
                    () => handover.IsPlaying && (handover.Owner is not MultiSession multi || !multi.UserPaused), ct)
                    .ConfigureAwait(false)) return;
            handover.MarkStarted(Environment.TickCount64);
            if (handover.Owner is Session session && !handover.IsConfirmed)
                await PublishHandoverAsync(session, handover, ct).ConfigureAwait(false);
            await _gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (!IsCurrent(handover)) return;
                if (handover.Owner is Session dual)
                {
                    if (!handover.UserIntentChanged) dual.Published = ReadLocal();
                    dual.PendingRemote = null;
                }
                else if (handover.Owner is MultiSession room)
                    room.AppliedEntryId = handover.EntryId;
            }
            finally { _gate.Release(); }
        }
        catch (OperationCanceledException)
        {
            if (ReferenceEquals(_handover, handover)) handover.Cancel();
        }
        catch (Exception ex)
        {
            if (IsCurrent(handover))
            {
                System.Diagnostics.Debug.WriteLine($"Listen together track preparation failed: {ex}");
                await HoldHandoverAsync(handover, SongAccess.Unavailable).ConfigureAwait(false);
            }
        }
        finally
        {
            handover.Finished = true;
            Interlocked.Decrement(ref _applyingPlayback);
            if (!ReferenceEquals(_handover, handover)) handover.Dispose();
        }
    }

    private async Task HoldHandoverAsync(ListenTogetherHandover handover, SongAccess access)
    {
        await _gate.WaitAsync(handover.Token).ConfigureAwait(false);
        try
        {
            if (!IsCurrent(handover)) return;
            if (handover.Owner is Session session)
                await HoldAsync(session, handover.SongId, access, true).ConfigureAwait(false);
            else if (handover.Owner is MultiSession multi)
                await HoldMultiAsync(multi, handover.SongId, access).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    private async Task AdvanceWithRoomAsync(object owner, SingleSongBase completed)
    {
        // Track completion already runs under the playback gate; a slow room request must not delay this deadline.
        if (!ReferenceEquals(owner, _session) && !ReferenceEquals(owner, _multi)) return;
        if (ReadLocal()?.SongId != completed.ActualId) return;
        if (_handover is { Started: false, Finished: false }) return;
        if (owner is MultiSession multi)
        {
            if (multi.Playback is not { } playback) return;
            multi.CompletedEntryId = multi.AppliedEntryId ?? playback.EntryId;
            if (playback.NextItemIds.FirstOrDefault() is not { } nextId) return;
            var nextEntry = playback.NextEntryId ?? _multiQueue.FirstOrDefault(item =>
                item.EntryId != playback.EntryId && item.ItemId == nextId)?.EntryId;
            if (nextEntry is null) return;
            BeginHandover(multi, nextId, nextEntry, playback.EntryId, null, !multi.UserPaused, multi.Cts.Token);
        }
        else if (owner is Session session)
        {
            var queue = await _playCore.GetOrderedPlaylistAsync(session.Cts.Token).ConfigureAwait(false);
            if (queue.Count == 0) return;
            var index = await _playCore.GetCurrentIndexAsync(session.Cts.Token).ConfigureAwait(false);
            if (!ReferenceEquals(owner, _session) || ReadLocal()?.SongId != completed.ActualId) return;
            var next = ListenTogetherPlanner.NextSong(queue, completed, index, _state.ActiveStrategyId);
            if (next is null || !IsRoomSong(next)) return;
            session.AbandonedSongId = completed.ActualId;
            session.AbandonedAtMs = NowMs();
            BeginHandover(session, next.ActualId!, next.ActualId!, completed.ActualId, null, true, session.Cts.Token, true);
        }
    }

    private async Task PublishHandoverAsync(Session session, ListenTogetherHandover handover, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!IsCurrent(handover) || handover.IsConfirmed) return;
            var clientSeq = ++session.ClientSeq;
            var sentAt = NowMs();
            await _provider.SendListenTogetherPlaybackCommandAsync(session.RoomId,
                new ProviderListenTogetherPlaybackCommand
                {
                    CommandId = ListenTogetherCommands.Goto, IsPlaying = handover.IsPlaying,
                    Position = handover.PositionAt(Environment.TickCount64),
                    FormerItemId = handover.PreviousEntryId ?? "-1", TargetItemId = handover.SongId, ClientSeq = clientSeq
                }, ct).ConfigureAwait(false);
            session.RememberSent(clientSeq);
            session.LastSentAtMs = sentAt;
            session.Published = new ListenTogetherPlaybackSnapshot(handover.SongId, handover.IsPlaying,
                handover.PositionAt(Environment.TickCount64), Interlocked.Read(ref _seekVersion));
            session.LastRemoteCommand = null;
        }
        finally { _gate.Release(); }
    }
}
