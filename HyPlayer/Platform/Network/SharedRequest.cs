using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace HyPlayer.Platform.Network;

internal sealed class SharedRequest<T>
{
    private sealed class Flight
    {
        internal readonly CancellationTokenSource Stop = new();
        internal readonly TaskCompletionSource<T> Result = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Task Cancellation = Task.CompletedTask;
        internal int Users;
    }

    private readonly Dictionary<string, Flight> _pending = new();
    private readonly object _gate = new();

    internal async Task<T> RunAsync(string key, Func<CancellationToken, Task<T>> fetch, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Flight flight;
        bool start;
        lock (_gate)
        {
            start = !_pending.TryGetValue(key, out var existing);
            flight = existing ?? (_pending[key] = new Flight());
            flight.Users++;
        }
        if (start) _ = CompleteAsync(key, flight, fetch);
        try
        {
            return await flight.Result.Task.WaitAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            lock (_gate)
            {
                if (--flight.Users == 0 && _pending.TryGetValue(key, out var current) && current == flight)
                {
                    _pending.Remove(key);
                    flight.Cancellation = flight.Stop.CancelAsync();
                }
            }
        }
    }

    private async Task CompleteAsync(string key, Flight flight, Func<CancellationToken, Task<T>> fetch)
    {
        try
        {
            var value = await fetch(flight.Stop.Token).ConfigureAwait(false);
            lock (_gate) { RemoveCurrent(); flight.Result.TrySetResult(value); }
        }
        catch (OperationCanceledException ex)
        {
            lock (_gate) { RemoveCurrent(); flight.Result.TrySetCanceled(ex.CancellationToken); }
        }
        catch (Exception ex)
        {
            lock (_gate) { RemoveCurrent(); flight.Result.TrySetException(ex); _ = flight.Result.Task.Exception; }
        }
        finally
        {
            await flight.Cancellation.ConfigureAwait(false);
            flight.Stop.Dispose();
        }

        void RemoveCurrent()
        {
            if (_pending.TryGetValue(key, out var current) && current == flight) _pending.Remove(key);
        }
    }
}
