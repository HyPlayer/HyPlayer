using Windows.UI.Xaml.Hosting;
using AwesomeAssertions;
using Depository.Core;
using Depository.Extensions;
using HyPlayer.Composition;
using HyPlayer.Domain.Navigation;
using HyPlayer.NeteaseProvider.Models;
using HyPlayer.PlayCore.Abstraction.Models;
using HyPlayer.Shell.Navigation;
using TUnit.Core;

namespace HyPlayer.Playback.Tests;

public sealed class NavigationShellTests
{
    [Test]
    public Task Library_keeps_liked_songs_and_playlist_groups_in_order_across_refreshes()
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                using var manager = WindowsXamlManager.InitializeForCurrentThread();
                using var services = DepositoryFactory.CreateNew();
                HyPlayerComposition.ConfigureServices(services);
                var shell = services.Resolve<NavigationShellViewModel>();
                var liked = shell.FindNode(new AppRoute.LikedSongs());
                liked.Should().NotBeNull();
                ProviderLibraryNavigationGroup[] groups =
                [
                    new() { Id = NeteaseUserLibrarySubContainer.LikedSongsKind, Title = "喜欢", IsPinned = true,
                        Items = new ContainerBase[] { new NeteasePlaylist { ActualId = "1" } } },
                    new() { Id = NeteaseUserPlaylistSubContainer.CreatedKind, Title = "创建",
                        Items = new ContainerBase[] { new NeteasePlaylist { ActualId = "2", Name = "A" } } },
                    new() { Id = NeteaseUserPlaylistSubContainer.SubscribedKind, Title = "收藏",
                        Items = new ContainerBase[] { new NeteasePlaylist { ActualId = "3", Name = "B", Subscribed = true } } }
                ];
                for (var i = 0; i < 2; i++)
                {
                    var attempt = shell.LibraryLoad.Begin(null, out _);
                    shell.ApplyLibraryGroups(groups);
                    shell.LibraryLoad.Complete(attempt, true);
                    var library = shell.MenuItems.SkipWhile(node => node.Title != "资料库").Skip(1).ToList();
                    library.Select(node => node.Title).Should().Equal("创建歌单", "我喜欢的音乐", "歌单列表");
                    library[1].Should().BeSameAs(liked);
                    var playlists = library[2];
                    playlists.IsHeader.Should().BeFalse();
                    playlists.SelectsOnInvoked.Should().BeFalse();
                    playlists.IsExpanded.Should().BeTrue();
                    playlists.Children.Select(node => node.Title).Should().Equal("我的歌单", "收藏歌单");
                    playlists.Children.All(node => !node.SelectsOnInvoked && !node.IsHeader).Should().BeTrue();
                    playlists.Children[0].Children.Single().Route.Should().Be(new AppRoute.Playlist("2"));
                    playlists.Children[1].Children.Single().Route.Should().Be(new AppRoute.Playlist("3"));
                    shell.FindNode(new AppRoute.Playlist("3")).Should().BeSameAs(playlists.Children[1].Children[0]);
                }
                shell.ApplyLibraryGroups(groups[..2]);
                var empty = shell.MenuItems.Single(node => node.Key == "playlists").Children[1].Children.Single();
                empty.Title.Should().Be("暂无歌单");
                empty.Route.Should().BeNull();
                shell.UpdateAfterLogout();
                shell.MenuItems.Any(node => node.Key == "playlists").Should().BeFalse();
                shell.FindNode(new AppRoute.Playlist("2")).Should().BeNull();
                shell.FindNode(new AppRoute.LikedSongs()).Should().BeSameAs(liked);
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
}
