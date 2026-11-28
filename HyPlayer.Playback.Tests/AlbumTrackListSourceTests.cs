using HyPlayer.NeteaseProvider.Models;
using HyPlayer.UI.Lists;
using ObservableCollections;
using TUnit.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Data;
using Windows.UI.Xaml.Hosting;

namespace HyPlayer.Playback.Tests;

public sealed class AlbumTrackListSourceTests
{
    [Test]
    public Task Album_tracks_remain_visible_after_loading_more_discs_and_filtering()
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                VerifyAlbumTracks();
                completion.SetResult();
            }
            catch (Exception error)
            {
                completion.SetException(error);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }

    private static void VerifyAlbumTracks()
    {
        using var manager = WindowsXamlManager.InitializeForCurrentThread();
        using var state = new ContainerItemsViewState([]) { IsGrouped = true };
        var source = new CollectionViewSource { IsSourceGrouped = true, ItemsPath = new PropertyPath("Items") };
        var list = new ListView();
        void Verify(bool refresh, params string[] expected)
        {
            list.ItemsSource = AlbumTrackListSource.Resolve(state, source, refresh);
            var titles = list.Items.Cast<ProvidableItemRowViewModel>().Select(row => row.Title).ToList();
            if (!titles.SequenceEqual(expected))
                throw new InvalidOperationException($"Expected [{string.Join(", ", expected)}], got [{string.Join(", ", titles)}].");
        }

        Verify(false);
        state.Rows.Add(Row("first A", "01"));
        Verify(false, "first A");
        state.Rows.Add(Row("second B", "02"));
        Verify(false, "first A", "second B");
        state.Rows.Add(Row("first B", "01"));
        Verify(false, "first A", "first B", "second B");
        state.Rows.Add(Row("second A", "02"));
        state.Rows.Add(Row("unknown", ""));
        Verify(false, "unknown", "first A", "first B", "second B", "second A");
        Verify(state.ApplyFilter(" A"), "first A", "second A");
        Verify(state.ApplyFilter(" B"), "first B", "second B");
        Verify(state.ApplyFilter("unknown"), "unknown");
        Verify(state.ApplyFilter("no match"));
        Verify(state.ApplyFilter(""), "unknown", "first A", "first B", "second B", "second A");
        state.Rows.Clear();
        Verify(false);
        state.Rows.Add(Row("no disc", ""));
        Verify(false, "no disc");
    }

    private static ProvidableItemRowViewModel Row(string title, string disc) => new()
    {
        Item = new NeteaseSong { Artists = [], ActualId = title, Name = title },
        Order = 0, Title = title, Translation = "", LineOne = "", LineTwo = "", LineThree = "",
        CoverUrl = null, RichMediaId = null, CanOpenComments = false, CanOpenRichMedia = false,
        CanOpenCreators = false, CanDownload = false, CanCollect = false, IsAvailable = true,
        Creators = [], Album = null, GroupKey = disc
    };
}
