using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using HyPlayer.Application.Loading;
using HyPlayer.Application.Notifications;
using HyPlayer.Domain.Music;
using HyPlayer.PlayCore.Abstraction.Interfaces.PlayListContainer;
using HyPlayer.PlayCore.Abstraction.Interfaces.Provider;
using HyPlayer.PlayCore.Abstraction.Models.SingleItems;

namespace HyPlayer.Features.Playback.QueueProviders;

/// <summary>
///     电台源提供者 — 加载 provider 电台/播客全部节目。
///     Prefix: "rd", Kind: <see cref="SongListQueueScopeKind.Radio" />
/// </summary>
internal sealed class RadioQueueSourceProvider : IQueueSourceProvider
{
    private const int PageSize = 100;

    private readonly IProviderKnownTypeIds _knownTypeIds;
    private readonly INotificationService _notification;
    private readonly IProvidableItemProvidable _provider;

    public RadioQueueSourceProvider(IProvidableItemProvidable provider, IProviderKnownTypeIds knownTypeIds,
        INotificationService notification)
    {
        _provider = provider;
        _knownTypeIds = knownTypeIds;
        _notification = notification;
    }

    public SongListQueueScopeKind Kind => SongListQueueScopeKind.Radio;
    public string Prefix => QueueSourcePrefixes.Radio;
    public bool SupportCompleteLoad => true;

    public async Task<ProviderQueueSourceLoadResult> LoadAsync(string id, CancellationToken cancellationToken = default)
    {
        return await LoadAsync(id, false, cancellationToken);
    }

    /// <summary>内部重载 — 支持 asc 排序方向。</summary>
    internal async Task<ProviderQueueSourceLoadResult> LoadAsync(string id, bool asc,
        CancellationToken cancellationToken = default)
    {
        try
        {
            if (_knownTypeIds.RadioChannelTypeId is null)
                return ProviderQueueSourceLoadResult.Failed;

            var radio = await _provider.GetProvidableItemByIdAsync(_knownTypeIds.RadioChannelTypeId + id,
                cancellationToken);
            if (radio is not IProgressiveLoadingContainer container)
                return ProviderQueueSourceLoadResult.Failed;

            var batches = new List<IList<SingleSongBase>>();
            foreach (var page in await ContainerItemLoader.LoadProgressivePagesAsync(container, PageSize,
                         cancellationToken))
            {
                var songs = page.OfType<SingleSongBase>().ToList();
                if (songs.Count > 0)
                    batches.Add(songs);
            }

            if (asc)
            {
                foreach (var batch in batches)
                    if (batch is List<SingleSongBase> songs)
                        songs.Reverse();

                batches.Reverse();
            }

            return ProviderQueueSourceLoadResult.FromBatches(batches);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _notification.ShowFailure("加载电台节目失败", ex);
        }

        return ProviderQueueSourceLoadResult.Failed;
    }
}
