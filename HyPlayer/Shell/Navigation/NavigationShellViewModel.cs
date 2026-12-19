using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HyPlayer.Application.Loading;
using HyPlayer.Application.Notifications;
using HyPlayer.Application.State;
using HyPlayer.Domain.Navigation;
using HyPlayer.Features.Account.Services;
using HyPlayer.Features.Radio.Services;
using HyPlayer.NeteaseProvider.Models;
using HyPlayer.PlayCore.Abstraction.Interfaces.ProvidableItem;
using HyPlayer.PlayCore.Abstraction.Interfaces.Provider;
using HyPlayer.PlayCore.Abstraction.Models;
using HyPlayer.Shell.Login;
using ObservableCollections;

namespace HyPlayer.Shell.Navigation;

/// <summary>
///     导航侧边栏 ViewModel — 管理所有导航节点（静态页 + 动态歌单 + 底部项）。
///     替代 PageToNavigationViewIndicatorConverter 的反射方案，NativeAOT 安全。
/// </summary>
public partial class NavigationShellViewModel : ObservableObject
{
    private const string LibrarySectionKey = "library";

    private readonly IAuthService _auth;
    private readonly IProviderKnownTypeIds _knownTypeIds;
    private readonly NavigationNode _libraryStatusNode;
    private readonly INotificationService _notification;
    private readonly NavigationNode _podcastCollectedNode;
    private readonly NavigationNode _podcastCreatedNode;
    private readonly IPodcastLibraryService _podcastLibrary;
    private readonly NavigationNode _podcastLikedNode;
    private readonly NavigationNode _podcastStatusNode;
    private readonly FontIcon _statusLoadingIcon = new() { Glyph = "\uE895" };
    private readonly FontIcon _statusRetryIcon = new() { Glyph = "\uE72C" };
    // AppNavigator clones these templates when it realizes a visible menu item.
    private readonly FontIcon _playlistIcon = new() { Glyph = "\uE142" };
    private readonly FontIcon _podcastIcon = new() { Glyph = "\uE720" };
    private readonly NavigationNode _podcastSubscribedNode;

    private readonly List<NavigationNode> _providerLibraryNodes = [];
    private readonly List<NavigationSection> _sections = [];
    private readonly IUserLibraryNavigationProvidable _userLibraryNavigationProvider;
    private readonly IUserLibraryStateService _userLibraryState;
    private readonly IUserLibraryTypeIds _userLibraryTypeIds;
    private AutoLoginState _autoLoginState;
    private Task? _loadPlaylistsTask;

    public NavigationShellViewModel(
        IAuthService auth,
        INotificationService notification,
        IUserLibraryTypeIds userLibraryTypeIds,
        IUserLibraryNavigationProvidable userLibraryNavigationProvider,
        IUserLibraryStateService userLibraryState,
        IProviderKnownTypeIds knownTypeIds,
        IPlaylistCollectionChangeNotifier playlistCollectionChangeNotifier,
        IPodcastLibraryService podcastLibrary,
        ILoadEnvironment loadEnvironment)
    {
        MenuItemsView = MenuItems.ToNotifyCollectionChanged();
        LibraryLoad = new LoadState("歌单", loadEnvironment);
        PodcastLoad = new LoadState("播客", loadEnvironment);
        _libraryStatusNode = new NavigationNode
        {
            Key = "library-status", IsStatus = true, SelectsOnInvoked = false, IsVisible = false,
            Action = AppNavigationAction.ReloadLibrary
        };
        _podcastStatusNode = new NavigationNode
        {
            Key = "podcast-status", IsStatus = true, SelectsOnInvoked = false, IsVisible = false,
            Action = AppNavigationAction.ReloadPodcasts
        };
        LibraryLoad.PropertyChanged += (_, e) =>
        {
            IsLoading = LibraryLoad.IsLoading;
            UpdateStatusNode(_libraryStatusNode, LibraryLoad);
            if (e.PropertyName == nameof(LoadState.Phase) && LibraryLoad is { IsFailed: true, Failure: { } failure })
                _notification.ShowMessage("获取歌单失败", failure.Reason);
        };
        PodcastLoad.PropertyChanged += (_, _) => UpdateStatusNode(_podcastStatusNode, PodcastLoad);
        _auth = auth;
        _notification = notification;
        _userLibraryTypeIds = userLibraryTypeIds;
        _userLibraryNavigationProvider = userLibraryNavigationProvider;
        _userLibraryState = userLibraryState;
        _knownTypeIds = knownTypeIds;
        _podcastLibrary = podcastLibrary;
        _podcastLikedNode = new NavigationNode
        {
            Key = "podcast-liked", Title = "点赞的单集", Icon = new FontIcon { Glyph = "\uE8E1" },
            Route = new AppRoute.PodcastEpisodes(PodcastEpisodeKinds.Liked), IsVisible = false
        };
        _podcastCollectedNode = new NavigationNode
        {
            Key = "podcast-collected", Title = "收藏的单集", Icon = new FontIcon { Glyph = "\uE734" },
            Route = new AppRoute.PodcastEpisodes(PodcastEpisodeKinds.Collected), IsVisible = false
        };
        _podcastCreatedNode = new NavigationNode
        {
            Key = "podcast-created", Title = "我创建的播客", Icon = new FontIcon { Glyph = "\uE720" },
            SelectsOnInvoked = false, IsVisible = false, IsExpanded = true
        };
        _podcastSubscribedNode = new NavigationNode
        {
            Key = "podcast-subscribed", Title = "收藏的播客", Icon = new FontIcon { Glyph = "\uEC05" },
            SelectsOnInvoked = false, IsVisible = false, IsExpanded = true
        };

        BuildMenuItems();
        UpdateAccountStatus();

        playlistCollectionChangeNotifier.Changed += (_, _) => LoadPlaylistsCommand.Execute(null);
    }

    public ObservableList<NavigationNode> MenuItems { get; } = [];
    public NotifyCollectionChangedSynchronizedViewList<NavigationNode> MenuItemsView { get; }
    public LoadState LibraryLoad { get; }
    public LoadState PodcastLoad { get; }

    [ObservableProperty] public partial bool IsLoading { get; set; }

    [ObservableProperty] public partial ImageSource? AccountAvatarSource { get; set; }

    [ObservableProperty] public partial string AccountInitials { get; set; } = "HP";

    [ObservableProperty] public partial string AccountName { get; set; } = "未登录";

    [ObservableProperty] public partial string AccountSubtitle { get; set; } = "登录以同步歌单与收藏";

    [ObservableProperty] public partial string AccountProfileButtonText { get; set; } = "登录";

    [ObservableProperty] public partial Visibility AccountSignOutVisibility { get; set; } = Visibility.Collapsed;

    public AutoLoginState AutoLoginState => _auth.IsLoggedIn ? AutoLoginState.None : _autoLoginState;

    public bool IsAutoLoginPending => AutoLoginState == AutoLoginState.Pending;

    public bool IsAutoLoginUnreachable => AutoLoginState == AutoLoginState.Unreachable;

    public void SetAutoLoginState(AutoLoginState state)
    {
        if (_autoLoginState == state) return;
        _autoLoginState = state;
        _ = UpdateAccountStatusAsync();
    }

    private void BuildMenuItems()
    {
        _sections.AddRange((NavigationSection[])[
            new NavigationSection("discover", "发现",
            (NavigationNode[])[
                new NavigationNode
                {
                    Key = "home", Title = "主页", Icon = new FontIcon { Glyph = "\uE80F" },
                    Route = new AppRoute.Home()
                },
                new NavigationNode
                {
                    Key = "daily", Title = "每日推荐", Icon = new FontIcon { Glyph = "\uE787" },
                    Route = new AppRoute.DailyRecommend()
                },
                new NavigationNode
                {
                    Key = "fm", Title = "私人FM", Icon = new FontIcon { Glyph = "\uF12E" },
                    Action = AppNavigationAction.PersonalFM, SelectsOnInvoked = false
                },
                new NavigationNode
                {
                    Key = "heartbeat", Title = "心动模式", Icon = new FontIcon { Glyph = "\uEB51" },
                    Action = AppNavigationAction.HeartBeat, SelectsOnInvoked = false
                }
            ]),
            new NavigationSection("music", "音乐",
            (NavigationNode[])[
                new NavigationNode
                {
                    Key = "favorite", Title = "我的收藏", Icon = new FontIcon { Glyph = "\uE728" },
                    Route = new AppRoute.Favorite()
                },
                new NavigationNode
                {
                    Key = "cloud", Title = "我的云盘", Icon = new FontIcon { Glyph = "\uE753" },
                    Route = new AppRoute.MusicCloud()
                }
            ]),
            new NavigationSection(LibrarySectionKey, "资料库",
            (NavigationNode[])[
                new NavigationNode
                {
                    Key = "create-playlist", Title = "创建歌单", Icon = new SymbolIcon { Symbol = Symbol.Add },
                    Action = AppNavigationAction.CreatePlaylist, SelectsOnInvoked = false
                },
                new NavigationNode
                {
                    Key = _userLibraryTypeIds.LikedSongsTypeId, Title = "我喜欢的音乐",
                    Icon = new FontIcon { Glyph = "\uE006" }, Route = new AppRoute.LikedSongs()
                },
                _libraryStatusNode
            ]),
            new NavigationSection("podcast", "播客",
            (NavigationNode[])[
                _podcastLikedNode,
                _podcastCollectedNode,
                _podcastCreatedNode,
                _podcastSubscribedNode,
                _podcastStatusNode
            ])
        ]);
        RefreshLayout();
    }

    private void RefreshLayout()
    {
        var desired = new List<NavigationNode>();
        foreach (var section in _sections)
        {
            var nodes = section.Nodes.Where(node => node.IsVisible).ToList();
            if (nodes.Count == 0) continue;

            if (desired.Count > 0)
                desired.Add(section.Separator);
            desired.Add(section.Header);
            desired.AddRange(nodes);
        }

        for (var i = MenuItems.Count - 1; i >= 0; i--)
            if (!desired.Contains(MenuItems[i]))
                MenuItems.RemoveAt(i);

        for (var i = 0; i < desired.Count; i++)
        {
            if (i < MenuItems.Count && ReferenceEquals(MenuItems[i], desired[i])) continue;

            var currentIndex = MenuItems.IndexOf(desired[i]);
            if (currentIndex >= 0)
                MenuItems.Move(currentIndex, i);
            else
                MenuItems.Insert(i, desired[i]);
        }
    }

    /// <summary>根据导航后的页面类型和参数找到对应的 NavigationNode</summary>
    public NavigationNode? FindNode(AppRoute route)
    {
        foreach (var item in MenuItems)
        {
            if (item.Route == route) return item;

            var found = FindInChildren(item, route);
            if (found is not null) return found;
        }

        return null;
    }

    private static NavigationNode? FindInChildren(NavigationNode parent, AppRoute route)
    {
        foreach (var child in parent.Children)
        {
            if (child.Route == route) return child;
            var found = FindInChildren(child, route);
            if (found is not null) return found;
        }

        return null;
    }

    /// <summary>登录后更新用户相关节点</summary>
    public void UpdateAfterLogin()
    {
        if (_auth.CurrentUser is null) return;

        _ = UpdateAccountStatusAsync();
        _ = LoadPodcastsAsync();
    }

    public Task RefreshPlaylistsAsync()
    {
        return LoadPlaylistsAsync();
    }

    public Task RefreshPodcastsAsync()
    {
        return _auth.CurrentUser is null || PodcastLoad.IsLoading ? Task.CompletedTask : LoadPodcastsAsync();
    }

    private void UpdateStatusNode(NavigationNode node, LoadState load)
    {
        var visible = load.IsLoading || load.CanRetry;
        if (visible)
        {
            node.Title = load.IsFailed
                ? $"{load.Subject}加载失败，点击重试"
                : $"正在加载{load.Subject}…";
            var icon = load.IsFailed ? _statusRetryIcon : _statusLoadingIcon;
            if (!ReferenceEquals(node.Icon, icon))
                node.Icon = icon;
        }

        if (node.IsVisible == visible) return;
        node.IsVisible = visible;
        RefreshLayout();
    }

    public void UpdateAfterLogout()
    {
        ClearProviderLibraryNodes();
        ClearPodcastNodes();
        _userLibraryState.Clear();

        LibraryLoad.Cancel();
        _ = UpdateAccountStatusAsync();
    }

    public void UpdateAccountStatus()
    {
        _ = UpdateAccountStatusAsync();
    }

    private async Task UpdateAccountStatusAsync()
    {
        OnPropertyChanged(nameof(AutoLoginState));
        OnPropertyChanged(nameof(IsAutoLoginPending));
        OnPropertyChanged(nameof(IsAutoLoginUnreachable));
        if (_auth.IsLoggedIn && _auth.CurrentUser is { } user)
        {
            AccountAvatarSource = await TryCreateAvatarSourceAsync(user);
            AccountInitials = GetUserInitials(user.Name);
            AccountName = string.IsNullOrEmpty(user.Name) ? "已登录" : user.Name;
            AccountSubtitle = user is IHasDescription { Description: { Length: > 0 } description }
                ? description
                : "查看个人主页";
            AccountProfileButtonText = "个人资料";
            AccountSignOutVisibility = Visibility.Visible;
            return;
        }

        AccountAvatarSource = null;
        AccountInitials = "HP";
        AccountName = AutoLoginState switch
        {
            AutoLoginState.Pending => "正在登录…",
            AutoLoginState.Unreachable => "自动登录未完成",
            _ => "未登录"
        };
        AccountSubtitle = AutoLoginState switch
        {
            AutoLoginState.Pending => "正在连接至网易云",
            AutoLoginState.Unreachable => "暂时无法确认登录状态，网络恢复后会自动重试",
            _ => "登录以同步歌单与收藏"
        };
        AccountProfileButtonText = AutoLoginState switch
        {
            AutoLoginState.Pending => "正在登录…",
            AutoLoginState.Unreachable => "重试登录",
            _ => "登录"
        };
        AccountSignOutVisibility = Visibility.Collapsed;
    }

    private static async Task<ImageSource?> TryCreateAvatarSourceAsync(ProvidableItemBase user)
    {
        if (user is not IHasCover coverProvider)
            return null;

        var result = await coverProvider.GetCoverAsync();
        if (result is not IResourceResultOf<Uri?> typedResult || result.ResourceStatus != ResourceStatus.Success)
            return null;

        var uri = await typedResult.GetResourceAsync();
        if (uri is null)
            return null;

        return new BitmapImage { DecodePixelWidth = 96, UriSource = uri };
    }

    private static string GetUserInitials(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "HP";
        return name.Trim()[0].ToString().ToUpperInvariant();
    }

    [RelayCommand]
    private Task LoadPlaylistsAsync()
    {
        if (LibraryLoad.IsLoading && _loadPlaylistsTask is not null && !_loadPlaylistsTask.IsCompleted)
            return _loadPlaylistsTask;

        if (_auth.CurrentUser?.ActualId is not { } ownerId)
            return Task.CompletedTask;

        _loadPlaylistsTask = LibraryLoad.RunAsync(
            cancellationToken =>
                _userLibraryNavigationProvider.GetCurrentUserLibraryNavigationGroupsAsync(cancellationToken),
            groups =>
            {
                if (_auth.CurrentUser?.ActualId == ownerId) ApplyLibraryGroups(groups);
            },
            static groups => groups.Count == 0,
            LoadPlaylistsAsync);
        return _loadPlaylistsTask;
    }

    private Task LoadPodcastsAsync()
    {
        _podcastLikedNode.IsVisible = true;
        _podcastCollectedNode.IsVisible = true;
        RefreshLayout();

        return PodcastLoad.RunAsync(async cancellationToken =>
        {
            var created = await _podcastLibrary.GetCreatedChannelsAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            FillPodcastGroup(_podcastCreatedNode, created);

            var subscribed = await _podcastLibrary.GetSubscribedChannelsAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            FillPodcastGroup(_podcastSubscribedNode, subscribed);
            return true;
        });
    }

    private void FillPodcastGroup(NavigationNode group, IReadOnlyList<ContainerBase> channels)
    {
        group.Children.Clear();
        group.Children.AddRange(channels
            .Where(channel => !string.IsNullOrEmpty(channel.ActualId) && !string.IsNullOrEmpty(channel.Name))
            .Select(channel => new NavigationNode
            {
                Title = channel.Name,
                Route = new AppRoute.Radio(channel.ActualId!),
                Icon = _podcastIcon
            }));
        group.IsVisible = group.Children.Count > 0;
        RefreshLayout();
    }

    private void ClearPodcastNodes()
    {
        PodcastLoad.Cancel();
        _podcastLikedNode.IsVisible = false;
        _podcastCollectedNode.IsVisible = false;
        _podcastCreatedNode.IsVisible = false;
        _podcastSubscribedNode.IsVisible = false;
        _podcastCreatedNode.Children.Clear();
        _podcastSubscribedNode.Children.Clear();
        RefreshLayout();
    }

    private void ClearProviderLibraryNodes()
    {
        if (_providerLibraryNodes.Count == 0) return;

        var library = _sections.First(section => section.Key == LibrarySectionKey);
        foreach (var node in _providerLibraryNodes)
            library.Nodes.Remove(node);

        _providerLibraryNodes.Clear();
        RefreshLayout();
    }

    internal void ApplyLibraryGroups(IReadOnlyList<ProviderLibraryNavigationGroup> groups)
    {
        ClearProviderLibraryNodes();
        _userLibraryState.UpdateFromNavigationGroups(groups, _auth.CurrentUser?.ActualId);
        var playlists = new NavigationNode
        {
            Key = "playlists", Title = "歌单列表", Icon = new SymbolIcon { Symbol = Symbol.List },
            SelectsOnInvoked = false
        };
        var created = new NavigationNode
        {
            Key = NeteaseUserPlaylistSubContainer.CreatedKind, Title = "我的歌单",
            Icon = new SymbolIcon { Symbol = Symbol.List }, SelectsOnInvoked = false
        };
        var subscribed = new NavigationNode
        {
            Key = NeteaseUserPlaylistSubContainer.SubscribedKind, Title = "收藏歌单",
            Icon = new SymbolIcon { Symbol = Symbol.Favorite }, SelectsOnInvoked = false
        };
        foreach (var group in groups.OrderBy(group => group.DisplayOrder))
        {
            if (group.Id == _userLibraryTypeIds.LikedSongsTypeId) continue;

            var items = group.Items.Select(item => CreateProviderLibraryItemNode(item, group.IsPinned ? group.Id : null))
                .OfType<NavigationNode>().ToList();
            if (items.Count == 0) continue;

            if (group.IsPinned)
            {
                AddProviderLibraryNodes(items);
                continue;
            }

            var groupNode = group.Id switch
            {
                NeteaseUserPlaylistSubContainer.CreatedKind => created,
                NeteaseUserPlaylistSubContainer.SubscribedKind => subscribed,
                _ => new NavigationNode
                {
                    Key = group.Id, Title = group.Title, SelectsOnInvoked = false,
                    Icon = new SymbolIcon { Symbol = Symbol.List }
                }
            };
            groupNode.Children.AddRange(items);
            if (groupNode != created && groupNode != subscribed)
                AddProviderLibraryNodes((NavigationNode[])[groupNode]);
        }
        playlists.Children.Add(created);
        playlists.Children.Add(subscribed);
        foreach (var category in playlists.Children)
            if (category.Children.Count == 0)
                category.Children.Add(new NavigationNode { Title = "暂无歌单", SelectsOnInvoked = false });

        AddProviderLibraryNodes((NavigationNode[])[playlists]);
        RefreshLayout();
    }

    private void AddProviderLibraryNodes(IEnumerable<NavigationNode> nodes)
    {
        var materializedNodes = nodes.ToList();
        _providerLibraryNodes.AddRange(materializedNodes);
        var library = _sections.First(section => section.Key == LibrarySectionKey);
        library.Nodes.InsertRange(library.Nodes.IndexOf(_libraryStatusNode), materializedNodes);
    }

    private NavigationNode? CreateProviderLibraryItemNode(ContainerBase item, string? key)
    {
        if (string.IsNullOrEmpty(item.ActualId) || string.IsNullOrEmpty(item.Name))
            return null;

        var route = TryCreateContainerRoute(item);
        if (route is null)
            return null;

        return new NavigationNode
        {
            Key = key,
            Title = item.Name,
            Route = route,
            Icon = _playlistIcon
        };
    }

    private AppRoute? TryCreateContainerRoute(ContainerBase item)
    {
        if (item.TypeId == _knownTypeIds.PlaylistTypeId)
            return new AppRoute.Playlist(item.ActualId);
        if (item.TypeId == _knownTypeIds.AlbumTypeId)
            return new AppRoute.Album(item.ActualId);
        if (item.TypeId == _knownTypeIds.ArtistTypeId)
            return new AppRoute.Artist(item.ActualId);
        if (_knownTypeIds.RadioChannelTypeId is not null && item.TypeId == _knownTypeIds.RadioChannelTypeId)
            return new AppRoute.Radio(item.ActualId);

        return null;
    }

    private sealed class NavigationSection
    {
        public NavigationSection(string key, string title, IEnumerable<NavigationNode> nodes)
        {
            Key = key;
            Header = new NavigationNode { Title = title, IsHeader = true };
            Nodes.AddRange(nodes);
        }

        public string Key { get; }
        public NavigationNode Header { get; }
        public NavigationNode Separator { get; } = new() { IsSeparator = true };
        public List<NavigationNode> Nodes { get; } = [];
    }
}
