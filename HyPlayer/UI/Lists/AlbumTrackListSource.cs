using Windows.UI.Xaml.Data;

namespace HyPlayer.UI.Lists;

internal static class AlbumTrackListSource
{
    internal static object Resolve(ContainerItemsViewState state, CollectionViewSource source, bool refresh = false)
    {
        if (!state.IsGrouped || state.GroupedItems.Count < 2)
        {
            if (source.Source is not null)
                source.Source = null;
            return state.RowsView;
        }

        var view = source.View;
        if (refresh || view is null || view.Count != state.RowsView.Count ||
            view.CollectionGroups.Count != state.GroupedItems.Count)
        {
            source.Source = null;
            source.Source = state.GroupedItemsView;
        }

        return source.View;
    }
}
