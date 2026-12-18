using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ObservableCollections;

namespace HyPlayer.UI.Lists.IncrementalLoading;

/// <summary>
/// Keeps the CommunityToolkit collection instance stable while HyPlayer switches
/// the application-specific source behind it.
/// </summary>
public sealed partial class SwitchingIncrementalSource<T> : IIncrementalSource<T>, IDisposable
{
    private readonly Lock _gate = new();
    private CancellationTokenSource _sourceCancellation = new();
    private IIncrementalSource<T>? _source;
    private long _generation;

    public void Reset(IIncrementalSource<T>? source)
    {
        lock (_gate)
        {
            _generation++;
            _sourceCancellation.Cancel();
            _sourceCancellation.Dispose();
            _sourceCancellation = new CancellationTokenSource();
            _source = source;
        }
    }

    public async Task<IEnumerable<T>> GetPagedItemsAsync(
        int pageIndex,
        int pageSize,
        CancellationToken cancellationToken = default)
    {
        IIncrementalSource<T>? source;
        CancellationToken sourceCancellation;
        long generation;
        lock (_gate)
        {
            source = _source;
            sourceCancellation = _sourceCancellation.Token;
            generation = _generation;
        }

        if (source is null)
            return [];

        using var linkedCancellation = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            sourceCancellation);
        T[] items;
        try
        {
            items = (await source.GetPagedItemsAsync(pageIndex, pageSize, linkedCancellation.Token)).ToArray();
        }
        catch (OperationCanceledException exception) when (!linkedCancellation.IsCancellationRequested)
        {
            throw new TimeoutException(exception.Message, exception);
        }
        catch (Exception) when (linkedCancellation.IsCancellationRequested)
        {
            throw new OperationCanceledException(linkedCancellation.Token);
        }

        linkedCancellation.Token.ThrowIfCancellationRequested();

        lock (_gate)
            return generation == _generation ? items : [];
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _sourceCancellation.Cancel();
            _sourceCancellation.Dispose();
            _source = null;
        }
    }
}
