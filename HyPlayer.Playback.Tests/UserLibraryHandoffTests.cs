using AwesomeAssertions;
using HyPlayer.Application.State;
using HyPlayer.NeteaseProvider.Constants;
using HyPlayer.NeteaseProvider.Models;
using HyPlayer.PlayCore.Abstraction;
using HyPlayer.PlayCore.Abstraction.Interfaces.Provider;
using HyPlayer.PlayCore.Abstraction.Models;
using TUnit.Core;

namespace HyPlayer.Playback.Tests;

public sealed class UserLibraryHandoffTests
{
    private readonly TypeIds _ids = new();

    [Test]
    public void Only_the_matching_profile_can_consume_the_navigation_result_once()
    {
        var library = new UserLibraryStateService(_ids, _ids);
        var playlist = new NeteasePlaylist { ActualId = "42" };
        library.UpdateFromNavigationGroups(
            new[] { new ProviderLibraryNavigationGroup { Id = "liked", Title = "Liked", Items = new[] { playlist } } }, "owner");

        library.TakeRecentPlaylists("another").Should().BeNull();
        library.TakeRecentPlaylists("owner")!.Single().Should().BeSameAs(playlist);
        library.TakeRecentPlaylists("owner").Should().BeNull();
        library.LikedSongsPlaylist.Should().BeSameAs(playlist);
    }

    [Test]
    public void Logout_and_empty_refresh_discard_pending_playlists()
    {
        var library = new UserLibraryStateService(_ids, _ids);
        ProviderLibraryNavigationGroup[] groups =
            [new() { Id = "liked", Title = "Liked", Items = new[] { new NeteasePlaylist { ActualId = "42" } } }];
        library.UpdateFromNavigationGroups(groups, "owner");
        library.Clear();
        library.TakeRecentPlaylists("owner").Should().BeNull();
        library.UpdateFromNavigationGroups(groups, "owner");
        library.UpdateFromNavigationGroups([], "owner");
        library.TakeRecentPlaylists("owner").Should().BeNull();
    }

    private sealed class TypeIds : IUserLibraryTypeIds, IProviderKnownTypeIds
    {
        public string PlaylistTypeId => NeteaseTypeIds.Playlist;
        public string LikedSongsTypeId => "liked";
        public string Name => "test";
        public string Id => "test";
        public List<ProvidableTypeId> ProvidableTypeIds => [];
        public string CloudLibraryTypeId => "cloud";
        public string RecentListeningHistoryTypeId => "recent";
        public string AllListeningHistoryTypeId => "all";
        public string SingleSongTypeId => "song";
        public string ArtistTypeId => "artist";
        public string AlbumTypeId => "album";
        public string UserTypeId => "user";
        public string? RadioChannelTypeId => null;
        public string? RichMediaTypeId => null;
    }
}
