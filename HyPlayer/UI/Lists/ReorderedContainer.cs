using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using HyPlayer.Features.Playback.QueueProviders;
using HyPlayer.PlayCore.Abstraction.Interfaces.PlayListContainer;
using HyPlayer.PlayCore.Abstraction.Models;
using HyPlayer.PlayCore.Abstraction.Models.Containers;

namespace HyPlayer.UI.Lists;

public sealed class ReorderedContainer : LinerContainerBase
{
    private readonly bool _reverse;
    private readonly ContainerBase _source;

    public ReorderedContainer(ContainerBase source, bool reverse)
    {
        _source = source;
        _reverse = reverse;
        Name = source.Name;
        ActualId = source.ActualId;
    }

    public override string ProviderId => _source.ProviderId;
    public override string TypeId => _source.TypeId;

    public override async Task<List<ProvidableItemBase>> GetAllItemsAsync(CancellationToken ctk = default)
    {
        var items = await LoadAllAsync(_source, ctk);
        if (_reverse)
            items.Reverse();
        return items;
    }

    private static async Task<List<ProvidableItemBase>> LoadAllAsync(ContainerBase source, CancellationToken ctk)
    {
        return source switch
        {
            IProgressiveLoadingContainer progressive => (await ContainerItemLoader.LoadProgressivePagesAsync(
                progressive, progressive.MaxProgressiveCount, ctk)).SelectMany(page => page).ToList(),
            LinerContainerBase liner => await liner.GetAllItemsAsync(ctk),
            UndeterminedContainerBase undetermined => await undetermined.GetNextItemsRangeAsync(ctk),
            _ => []
        };
    }
}
