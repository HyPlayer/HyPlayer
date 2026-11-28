using System;
using System.Threading;
using System.Threading.Tasks;
using HyPlayer.Platform.Runtime.Background;

namespace HyPlayer.Features.ListenTogether;

internal sealed record ListenTogetherPlaybackClock(TimeSpan Position, long SampledAt, bool IsPlaying)
{
    internal TimeSpan At(long now) => Position + (IsPlaying
        ? TimeSpan.FromMilliseconds(Math.Max(0, now - SampledAt)) : TimeSpan.Zero);
}

internal sealed class ListenTogetherHandover : IDisposable
{
    internal const int ConfirmationTimeoutMs = 3000;
    private ListenTogetherPlaybackClock? _clock;
    private readonly TaskCompletionSource _confirmation = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly OwnedCancellation _cancellation = new();
    private readonly CancellationTokenRegistration _registration;

    internal ListenTogetherHandover(object owner, string songId, string entryId, string? previousEntryId,
        ListenTogetherPlaybackClock? clock, bool isPlaying, long startedAt, CancellationToken ct)
    {
        Owner = owner;
        SongId = songId;
        EntryId = entryId;
        PreviousEntryId = previousEntryId;
        StartedAt = startedAt;
        IsPlaying = isPlaying;
        Token = _cancellation.Token;
        _registration = ct.Register(_cancellation.Cancel);
        if (clock is not null) Confirm(clock);
    }

    internal object Owner { get; }
    internal string SongId { get; }
    internal string EntryId { get; }
    internal string? PreviousEntryId { get; }
    internal long StartedAt { get; }
    internal CancellationToken Token { get; }
    internal volatile bool IsPlaying;
    internal volatile bool Started;
    internal volatile bool Finished;
    internal volatile bool UserIntentChanged;
    internal bool IsConfirmed => _confirmation.Task.IsCompletedSuccessfully;

    internal void Confirm(ListenTogetherPlaybackClock clock)
    {
        Volatile.Write(ref _clock, clock);
        if (!UserIntentChanged) IsPlaying = clock.IsPlaying;
        _confirmation.TrySetResult();
    }

    internal TimeSpan PositionAt(long now) => Volatile.Read(ref _clock)?.At(now) ?? TimeSpan.Zero;

    internal int RemainingWait(long now) => (int)Math.Clamp(ConfirmationTimeoutMs - (now - StartedAt), 0, ConfirmationTimeoutMs);

    internal async Task WaitForConfirmationAsync()
    {
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(Token);
        try
        {
            await Task.WhenAny(_confirmation.Task, Task.Delay(RemainingWait(Environment.TickCount64), wait.Token))
                .ConfigureAwait(false);
            Token.ThrowIfCancellationRequested();
        }
        finally { wait.Cancel(); }
    }

    internal void MarkStarted(long now)
    {
        Interlocked.CompareExchange(ref _clock, new ListenTogetherPlaybackClock(TimeSpan.Zero, now, IsPlaying), null);
        Started = true;
    }

    internal void Cancel() => _cancellation.Cancel();

    public void Dispose()
    {
        _registration.Dispose();
        _cancellation.Complete();
    }
}
