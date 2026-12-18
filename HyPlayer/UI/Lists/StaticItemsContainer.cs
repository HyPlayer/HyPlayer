using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using HyPlayer.PlayCore.Abstraction.Models;
using HyPlayer.PlayCore.Abstraction.Models.Containers;

namespace HyPlayer.UI.Lists;

public sealed class StaticItemsContainer : LinerContainerBase
{
    private readonly IReadOnlyList<ProvidableItemBase> _items;

    public StaticItemsContainer(IEnumerable<ProvidableItemBase> items, string name = "", string actualId = "static",
        string typeId = "static")
    {
        _items = items.ToList();
        Name = name;
        ActualId = actualId;
        TypeIdValue = typeId;
    }

    public string TypeIdValue { get; }
    public override string ProviderId => string.Empty;
    public override string TypeId => TypeIdValue;

    public override Task<List<ProvidableItemBase>> GetAllItemsAsync(CancellationToken ctk = default)
    {
        return Task.FromResult(_items.ToList());
    }
}
