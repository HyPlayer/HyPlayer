using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using HyPlayer.PlayCore.Abstraction.Interfaces.PlayListContainer;
using HyPlayer.PlayCore.Abstraction.Models;
using HyPlayer.PlayCore.Abstraction.Models.Containers;
using ObservableCollections;

namespace HyPlayer.UI.Lists.IncrementalLoading;

public static class ContainerIncrementalPageSource
{
    public static IIncrementalSource<ProvidableItemBase>? Create(
        ContainerBase? container,
        int maximumPageSize)
    {
        return container switch
        {
            IProgressiveLoadingContainer progressive => new ProgressiveSource(progressive, maximumPageSize),
            UndeterminedContainerBase undetermined => new UndeterminedSource(undetermined),
            LinerContainerBase liner => new LinerSource(liner),
            _ => null
        };
    }

    private sealed class ProgressiveSource(
        IProgressiveLoadingContainer container,
        int maximumPageSize) : IIncrementalSource<ProvidableItemBase>
    {
        private int _offset;
        private bool _hasMore = true;

        public async Task<IEnumerable<ProvidableItemBase>> GetPagedItemsAsync(
            int pageIndex,
            int pageSize,
            CancellationToken cancellationToken = default)
        {
            if (!_hasMore)
                return [];

            var requestedCount = Math.Clamp(container.MaxProgressiveCount, 1, maximumPageSize);
            var (hasMore, items) = await container.GetProgressiveItemsListAsync(_offset, requestedCount, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            items ??= [];
            _offset += items.Count;
            _hasMore = hasMore && items.Count > 0;
            return items;
        }
    }

    private sealed class UndeterminedSource(UndeterminedContainerBase container)
        : IIncrementalSource<ProvidableItemBase>
    {
        private bool _hasMore = true;

        public async Task<IEnumerable<ProvidableItemBase>> GetPagedItemsAsync(
            int pageIndex,
            int pageSize,
            CancellationToken cancellationToken = default)
        {
            if (!_hasMore)
                return [];

            var items = await container.GetNextItemsRangeAsync(cancellationToken) ?? [];
            cancellationToken.ThrowIfCancellationRequested();
            _hasMore = items.Count > 0;
            return items;
        }
    }

    private sealed class LinerSource(LinerContainerBase container) : IIncrementalSource<ProvidableItemBase>
    {
        public async Task<IEnumerable<ProvidableItemBase>> GetPagedItemsAsync(
            int pageIndex,
            int pageSize,
            CancellationToken cancellationToken = default)
        {
            return pageIndex == 0
                ? await container.GetAllItemsAsync(cancellationToken) ?? []
                : [];
        }
    }
}
