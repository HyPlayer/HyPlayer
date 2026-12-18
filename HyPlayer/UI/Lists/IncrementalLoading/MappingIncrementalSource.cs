using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ObservableCollections;

namespace HyPlayer.UI.Lists.IncrementalLoading;

public sealed class MappingIncrementalSource<TSource, TTarget>(
    IIncrementalSource<TSource> source,
    Func<TSource, int, CancellationToken, Task<TTarget>> mapAsync) : IIncrementalSource<TTarget>
{
    private int _mappedCount;
    private TSource[]? _pendingPage;
    private int _pendingPageIndex;

    public async Task<IEnumerable<TTarget>> GetPagedItemsAsync(
        int pageIndex,
        int pageSize,
        CancellationToken cancellationToken = default)
    {
        if (_pendingPage is null || _pendingPageIndex != pageIndex)
        {
            _pendingPage = (await source.GetPagedItemsAsync(pageIndex, pageSize, cancellationToken)).ToArray();
            _pendingPageIndex = pageIndex;
        }
        var mapped = new List<TTarget>();
        foreach (var item in _pendingPage)
        {
            cancellationToken.ThrowIfCancellationRequested();
            mapped.Add(await mapAsync(item, _mappedCount + mapped.Count, cancellationToken));
        }

        cancellationToken.ThrowIfCancellationRequested();
        _mappedCount += mapped.Count;
        _pendingPage = null;
        return mapped;
    }
}
