using HyPlayer.Features.ListenTogether;
using HyPlayer.PlayCore.Abstraction.Models;
using HyPlayer.NeteaseProvider.Models;
using TUnit.Core;

namespace HyPlayer.Playback.Tests;

public sealed class ListenTogetherHandoverTests
{
    [Test]
    public void Preparation_time_is_included_in_position_and_paused_clock_does_not_advance()
    {
        var clock = new ListenTogetherPlaybackClock(TimeSpan.FromSeconds(8), 1000, true);
        Check(clock.At(6500) == TimeSpan.FromSeconds(13.5), "Source preparation time was omitted.");
        Check((clock with { IsPlaying = false }).At(6500) == TimeSpan.FromSeconds(8), "Paused position advanced.");
        Check(clock.At(500) == TimeSpan.FromSeconds(8), "A time sample produced a negative elapsed interval.");
    }

    [Test]
    public async Task Confirmation_completes_wait_and_uses_latest_state_without_restarting_preparation()
    {
        using var handover = Create(Environment.TickCount64);
        var waiting = handover.WaitForConfirmationAsync();
        Check(!waiting.IsCompleted, "Unconfirmed playback did not wait.");
        handover.Confirm(new ListenTogetherPlaybackClock(TimeSpan.FromSeconds(4), 1000, true));
        await waiting.WaitAsync(TimeSpan.FromSeconds(1));
        handover.Confirm(new ListenTogetherPlaybackClock(TimeSpan.FromSeconds(7), 4000, true));
        Check(handover.PositionAt(6500) == TimeSpan.FromSeconds(9.5), "Commit did not use the latest clock.");
        Check(handover.IsConfirmed, "Confirmation was not remembered.");
    }

    [Test]
    public async Task Expired_wait_starts_from_zero_and_only_then_advances_local_clock()
    {
        using var handover = Create(Environment.TickCount64 - ListenTogetherHandover.ConfirmationTimeoutMs);
        Check(handover.RemainingWait(Environment.TickCount64) == 0, "The confirmation deadline was extended.");
        await handover.WaitForConfirmationAsync();
        Check(!handover.IsConfirmed && handover.PositionAt(9000) == TimeSpan.Zero, "Unconfirmed preparation advanced progress.");
        handover.MarkStarted(10000);
        Check(handover.PositionAt(12500) == TimeSpan.FromSeconds(2.5), "Local progress did not begin at playback start.");
    }

    [Test]
    public async Task Cancellation_stops_waiting_and_survives_concurrent_completion()
    {
        using var session = new CancellationTokenSource();
        using var handover = Create(Environment.TickCount64, session.Token);
        var waiting = handover.WaitForConfirmationAsync();
        session.Cancel();
        try
        {
            await waiting;
            throw new InvalidOperationException("Cancelled preparation continued to playback.");
        }
        catch (OperationCanceledException) { }
        handover.Cancel();
        Check(handover.Token.IsCancellationRequested, "Cancellation was not propagated.");
    }

    [Test]
    public void User_pause_during_preparation_survives_later_playing_confirmation()
    {
        using var handover = Create(1000);
        handover.UserIntentChanged = true;
        handover.IsPlaying = false;
        handover.Confirm(new ListenTogetherPlaybackClock(TimeSpan.FromSeconds(2), 2000, true));
        Check(!handover.IsPlaying, "A heartbeat overrode the user's pause.");
    }

    [Test]
    public void Sequence_without_timestamp_uses_a_monotonic_clock_instead_of_replaying_zero()
    {
        var command = new ProviderListenTogetherRemoteCommand
            { CommandId = "goto", TargetItemId = "song", IsPlaying = true, Position = TimeSpan.Zero, ServerSeq = 42 };
        var anchor = new ListenTogetherPlaybackClock(ListenTogetherPlanner.ExpectedPosition(command, 1_800_000_000_000),
            1000, command.IsPlaying);
        Check(anchor.At(11000) == TimeSpan.FromSeconds(10), "A non-timestamp sequence reset playback progress.");
        Check(!ListenTogetherPlanner.IsStaleRoomPlayback(5, 5) && ListenTogetherPlanner.IsStaleRoomPlayback(5, 4),
            "Room versions were not ordered correctly.");
    }

    [Test]
    public void Old_song_updates_are_ignored_but_explicit_previous_is_accepted()
    {
        var old = new ProviderListenTogetherRemoteCommand
            { CommandId = "play", TargetItemId = "a", FormerItemId = "a", IsPlaying = true };
        Check(ListenTogetherPlanner.TargetsPreviousHandover(old, "a", "b"), "A delayed old-song command caused a rollback.");
        var oldGoto = new ProviderListenTogetherRemoteCommand
            { CommandId = "goto", TargetItemId = "a", FormerItemId = "earlier", IsPlaying = true };
        Check(ListenTogetherPlanner.TargetsPreviousHandover(oldGoto, "a", "b"),
            "A delayed goto undid a local song change before it could be published.");
        var previous = new ProviderListenTogetherRemoteCommand
            { CommandId = "goto", TargetItemId = "a", FormerItemId = "b", IsPlaying = true };
        Check(!ListenTogetherPlanner.TargetsPreviousHandover(previous, "a", "b"), "Explicit previous was rejected.");
    }

    [Test]
    public void Repeated_and_regressing_samples_do_not_reset_clock_but_new_occurrences_are_accepted()
    {
        var known = Playback("first", 5, 10);
        Check(ListenTogetherPlanner.IsRepeatedRoomSample(known, Playback("first", 5, 10)), "Repeated progress reset the anchor.");
        Check(ListenTogetherPlanner.IsRepeatedRoomSample(known, Playback("first", 5, 0)), "Regressing progress restarted the song.");
        Check(!ListenTogetherPlanner.IsRepeatedRoomSample(known, Playback("second", 5, 0)), "A repeated song lost its new occurrence.");
        Check(!ListenTogetherPlanner.IsRepeatedRoomSample(known, Playback("first", 6, 0)), "A new authoritative version was ignored.");
    }

    [Test]
    public void Automatic_correction_waits_instead_of_replaying_the_intro_and_explicit_seek_can_rewind()
    {
        var local = TimeSpan.FromSeconds(8);
        var remote = TimeSpan.FromSeconds(1);
        var tolerance = ListenTogetherPlanner.DriftTolerance;
        Check(ListenTogetherPlanner.PlanCorrection(local, remote, tolerance) == ListenTogetherCorrection.Wait,
            "A late confirmation replayed the already-heard introduction.");
        Check(ListenTogetherPlanner.PlanCorrection(local, remote, tolerance, true) == ListenTogetherCorrection.Seek,
            "An explicit backward seek was suppressed.");
        Check(ListenTogetherPlanner.PlanCorrection(remote, local, tolerance) == ListenTogetherCorrection.Seek,
            "A follower behind the room did not advance.");
        Check(ListenTogetherPlanner.PlanCorrection(local, local - TimeSpan.FromMilliseconds(100), tolerance)
            == ListenTogetherCorrection.None, "Small progress differences caused audible corrections.");
    }

    [Test]
    public void Automatic_next_uses_room_order_repeats_single_and_handles_a_removed_current_song()
    {
        var a = new NeteaseSong { Artists = [], ActualId = "a" };
        var b = new NeteaseSong { Artists = [], ActualId = "b" };
        var c = new NeteaseSong { Artists = [], ActualId = "c" };
        Check(ReferenceEquals(ListenTogetherPlanner.NextSong(new[] { a, b, c }, a, 0, "seq"), b),
            "Sequential playback skipped the next song.");
        Check(ReferenceEquals(ListenTogetherPlanner.NextSong(new[] { c, a, b }, a, 1, "shn"), b),
            "Shuffle did not follow the room's ordered queue.");
        Check(ReferenceEquals(ListenTogetherPlanner.NextSong(new[] { a, b, c }, c, 2, "seq"), a),
            "End-of-queue playback did not wrap.");
        Check(ReferenceEquals(ListenTogetherPlanner.NextSong(new[] { a, b }, a, 0, "sgl"), a),
            "Single repeat advanced to another song.");
        Check(ReferenceEquals(ListenTogetherPlanner.NextSong(new[] { b, c }, a, 0, "seq"), b),
            "Removing the current song caused the first queued song to be skipped.");
        Check(ListenTogetherPlanner.NextSong(Array.Empty<NeteaseSong>(), a, -1, "seq") is null,
            "An empty room queue restarted the completed song.");
    }

    private static ProviderMultiListenTogetherPlayback Playback(string entry, long version, int seconds) => new()
        { ItemId = "same-song", EntryId = entry, Version = version, Position = TimeSpan.FromSeconds(seconds) };

    private static ListenTogetherHandover Create(long startedAt, CancellationToken ct = default) =>
        new(new object(), "song", "next-entry", "previous-entry", null, true, startedAt, ct);

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
