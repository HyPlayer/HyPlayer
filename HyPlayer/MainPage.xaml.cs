#region

using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Numerics;
using System.Threading.Tasks;
using Windows.UI;
using Windows.UI.Composition;
using Windows.UI.Core;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Hosting;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Animation;
using Windows.UI.Xaml.Navigation;
using AsyncAwaitBestPractices;
using CommunityToolkit.Mvvm.DependencyInjection;
using CommunityToolkit.WinUI;
using CommunityToolkit.WinUI.Helpers;
using HyPlayer.Application.Notifications;
using HyPlayer.Application.State;
using HyPlayer.Domain.Settings;
using HyPlayer.Features.Library;
using HyPlayer.Features.Playback.Services;
using HyPlayer.Features.Playlist;
using HyPlayer.Features.Search;
using HyPlayer.Features.User;
using HyPlayer.Platform.Runtime;
using HyPlayer.Platform.SystemServices;
using HyPlayer.Platform.Xaml;
using HyPlayer.PlayCore.Abstraction.Interfaces.Provider;
using HyPlayer.Shell;
using HyPlayer.Shell.ExpandedPlayer;
using HyPlayer.Shell.Navigation.Services;
using HyPlayer.Shell.Playback;
using HyPlayer.Shell.Services;
using HyPlayer.UI.Playback.PlayBar;
using Microsoft.Graphics.Canvas.Effects;
using WinRT;
using ColorStop = (float offset, Windows.UI.Color color);

#endregion

// https://go.microsoft.com/fwlink/?LinkId=402352&clcid=0x804 上介绍了“空白页”项模板

namespace HyPlayer;

/// <summary>
///     可用于自身或导航至 Frame 内部的空白页。
/// </summary>
public sealed partial class MainPage : Page
{
    private readonly IPlayBarAutoHideService _playBarAutoHide =
        Ioc.Default.GetRequiredService<IPlayBarAutoHideService>();

    private readonly ApiSettings _apiSettings = Ioc.Default.GetRequiredService<ApiSettings>();
    private readonly IShellHostStateService _shellHost = Ioc.Default.GetRequiredService<IShellHostStateService>();
    private readonly PlaybackSurfaceStore _surfaceStore = Ioc.Default.GetRequiredService<PlaybackSurfaceStore>();
    private bool _playBarAutoHideSubscribed;
    private WeakEventListener<MainPage, object?, PropertyChangedEventArgs>? _surfaceStoreChangedListener;
    private bool _isPlaybarOnShow = true;
    private ConnectedAnimationBatch? _collapseAnimations;
    private int _surfaceTransitionVersion;

    public HyPlayer.Domain.Settings.UISettings UISettings { get; } =
        Ioc.Default.GetRequiredService<HyPlayer.Domain.Settings.UISettings>();

    public MainPage()
    {
        Ioc.Default.GetRequiredService<IProviderNetworkConfigurationProvidable>()
            .ConfigureClientNetwork(_apiSettings.RealIp, _apiSettings.UseHttp);
        NavigationCacheMode = NavigationCacheMode.Required;
        InitializeComponent();
        MainFrame.Navigate(typeof(BasePage));
        AttachPlayBarAutoHideListener();
        AttachSurfaceStoreListener();
        if (UISettings.DisplayMaintain) Ioc.Default.GetRequiredService<IDisplayKeepAwakeService>().RequestActive();
    }

    private void AttachSurfaceStoreListener()
    {
        _surfaceStoreChangedListener?.Detach();
        _surfaceStoreChangedListener = new WeakEventListener<MainPage, object?, PropertyChangedEventArgs>(this)
        {
            OnEventAction = static (instance, _, args) => instance.OnSurfaceStorePropertyChanged(args.PropertyName),
            OnDetachAction = weakEventListener => { _surfaceStore.PropertyChanged -= weakEventListener.OnEvent; }
        };
        _surfaceStore.PropertyChanged += _surfaceStoreChangedListener.OnEvent;
        ApplySurfaceMode(_surfaceStore.SurfaceMode);
    }

    private void AttachPlayBarAutoHideListener()
    {
        if (_playBarAutoHideSubscribed)
            return;

        _playBarAutoHide.VisibilityChanged += PlayBarAutoHide_VisibilityChanged;
        _playBarAutoHideSubscribed = true;
    }

    private void DetachPlayBarAutoHideListener()
    {
        if (!_playBarAutoHideSubscribed)
            return;

        _playBarAutoHide.VisibilityChanged -= PlayBarAutoHide_VisibilityChanged;
        _playBarAutoHideSubscribed = false;
    }

    private void OnSurfaceStorePropertyChanged(string? propertyName)
    {
        switch (propertyName)
        {
            case nameof(PlaybackSurfaceStore.SurfaceMode):
                ApplySurfaceMode(_surfaceStore.SurfaceMode);
                break;
            case nameof(PlaybackSurfaceStore.ExpandedFrameOffsetY):
                ExpandedPlayerPositionOffset.Y = _surfaceStore.ExpandedFrameOffsetY;
                break;
            case nameof(PlaybackSurfaceStore.ExpandedFrameResetRequestId):
                ImageResetPositionAni.Begin();
                break;
            case nameof(PlaybackSurfaceStore.ExpandedSurfaceRestoreRequestId):
                EnsureExpandedPlayerFrame();
                break;
        }
    }

    private void ApplySurfaceMode(PlaybackSurfaceMode mode)
    {
        if (mode == PlaybackSurfaceMode.Expanded)
            PresentExpandedSurface();
        else
            Ioc.Default.GetRequiredService<HyPlayer.Platform.Runtime.Background.IBackgroundTaskRunner>()
                .Forget(RestoreCompactSurfaceAsync(), "restore compact player surface");
    }

    private void PresentExpandedSurface()
    {
        CancelCollapseTransition();
        ImageResetPositionAni.Stop();
        ExpandedPlayerPositionOffset.X = 0;
        ExpandedPlayerPositionOffset.Y = 0;
        ExpandedPlayer.IsHitTestVisible = true;
        ExpandedPlayer.Visibility = Visibility.Visible;
        try
        {
            EnsureExpandedPlayerFrame();
        }
        catch (Exception ex)
        {
            ExpandedPlayer.Content = null;
            ExpandedPlayer.IsHitTestVisible = false;
            ExpandedPlayer.Visibility = Visibility.Collapsed;
            Ioc.Default.GetRequiredService<INotificationService>().ShowMessage("无法打开歌词页面", ex.Message);
            _ = Dispatcher.RunAsync(CoreDispatcherPriority.Normal,
                () => Ioc.Default.GetRequiredService<IPlaybackSurfaceCoordinator>().Collapse());
            return;
        }

        GridPlayBar.BorderThickness = new Thickness(0);
        MainFrame.Visibility = Visibility.Collapsed;
        GridPlayBarMarginBlur.Visibility = Visibility.Collapsed;
        GridPlayBar.Background = null;
    }

    private async Task RestoreCompactSurfaceAsync()
    {
        CancelCollapseTransition();
        var version = _surfaceTransitionVersion;
        var source = ExpandedPlayer.Content as ExpandedPlayer;
        var animations = UISettings.ExpandAnimation && source != null
            ? source.PrepareCollapseAnimations(PlaybackBar)
            : null;
        _collapseAnimations = animations;

        _shellHost.AppTitleBar?.ReleasePointerCaptures();
        ExpandedPlayer.IsHitTestVisible = false;
        MainFrame.Visibility = Visibility.Visible;

        if (_shellHost.AppTitleBar is { } titleBar)
        {
            var dragRegion = titleBar.FindDescendant("PART_DragRegion")?.As<Grid>();
            Window.Current.SetTitleBar(dragRegion);
        }

        ShowCompactPlaybar();
        HideExpandedPlayer();
        if (animations != null)
        {
            try
            {
                // Let all SurfaceMode subscribers reveal the PlayBar targets before layout.
                // Keep the source attached while DWM consumes the queued snapshots:
                // clearing Content here can fail-fast in CVisual::GetWorldTransform.
                await Dispatcher.RunAsync(CoreDispatcherPriority.Low, () => { });
                if (version != _surfaceTransitionVersion) return;
                PlaybackBar.UpdateLayout();
                if (GridPlayBar.Visibility == Visibility.Visible && PlaybackBar.CanShowCollapseAnimations)
                    await animations.StartAsync();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Playback collapse transition failed: {ex}");
            }
            finally
            {
                animations.Cancel();
            }
        }
        if (version != _surfaceTransitionVersion || _surfaceStore.IsExpanded ||
            !ReferenceEquals(ExpandedPlayer.Content, source)) return;
        _collapseAnimations = null;
        if (source != null) await WaitForRenderedFrameAsync();
        ReleaseExpandedPlayer(version, source);
    }

    private void ShowCompactPlaybar()
    {
        GridPlayBarMarginBlur.Visibility = Visibility.Visible;
        GridPlayBar.BorderThickness = new Thickness(1);
        GridPlayBar.Background = GetCompactPlayBarBackground();
        _playBarAutoHide.SecondCounter = 0;
        _playBarAutoHide.IsVisible = true;
        ShowBar();
    }

    private void HideExpandedPlayer()
    {
        ExpandedPlayer.Visibility = Visibility.Collapsed;
        ImageResetPositionAni.Stop();
        ExpandedPlayerPositionOffset.X = 0;
        ExpandedPlayerPositionOffset.Y = 0;
    }

    private void ReleaseExpandedPlayer(int version, ExpandedPlayer? source)
    {
        if (version != _surfaceTransitionVersion || _surfaceStore.IsExpanded ||
            !ReferenceEquals(ExpandedPlayer.Content, source)) return;
        ExpandedPlayer.Content = null;
        if (source != null) _ = ReclaimDetachedCanvasAsync(version);
    }

    private async Task ReclaimDetachedCanvasAsync(int version)
    {
        // Win2D wrappers can keep an entire D3D device alive while compact playback
        // allocates too little managed memory to trigger a collection. Let Unloaded
        // and the transition unwind first, and skip rapid reopen or a natural GC.
        var collections = GC.CollectionCount(GC.MaxGeneration);
        await Task.Delay(TimeSpan.FromSeconds(1));
        if (version != _surfaceTransitionVersion || _surfaceStore.IsExpanded ||
            ExpandedPlayer.Content != null || GC.CollectionCount(GC.MaxGeneration) != collections) return;

        GC.Collect(GC.MaxGeneration, GCCollectionMode.Default, blocking: false);
    }

    private static async Task WaitForRenderedFrameAsync()
    {
        var rendered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnRendered(object sender, RenderedEventArgs args) => rendered.TrySetResult();
        Windows.UI.Xaml.Media.CompositionTarget.Rendered += OnRendered;
        try
        {
            await Task.WhenAny(rendered.Task, Task.Delay(TimeSpan.FromMilliseconds(250)));
        }
        finally
        {
            Windows.UI.Xaml.Media.CompositionTarget.Rendered -= OnRendered;
        }
    }

    private Brush? GetCompactPlayBarBackground()
    {
                return Windows.UI.Xaml.Application.Current.Resources["SystemControlAcrylicElementMediumHighBrush"].As<Brush>();
    }

    private void CancelCollapseTransition()
    {
        // Invalidate the continuation before Cancel completes its pending task.
        _surfaceTransitionVersion++;
        var animations = _collapseAnimations;
        _collapseAnimations = null;
        animations?.Cancel();
    }

    private void EnsureExpandedPlayerFrame()
    {
        ExpandedPlayer.Visibility = Visibility.Visible;
        ExpandedPlayer.Content ??= new ExpandedPlayer();
        if (ExpandedPlayer.Content is ExpandedPlayer { IsLoaded: true } page)
            page.RestoreTitleBar();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        CancelCollapseTransition();
        if (!_surfaceStore.IsExpanded)
        {
            ExpandedPlayer.Content = null;
            ExpandedPlayer.Visibility = Visibility.Collapsed;
        }
        base.OnNavigatedFrom(e);
        _surfaceStoreChangedListener?.Detach();
        _surfaceStoreChangedListener = null;
        DetachPlayBarAutoHideListener();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        AttachSurfaceStoreListener();
        if (ApplicationView.GetForCurrentView().IsFullScreenMode)
            ApplicationView.GetForCurrentView().ExitFullScreenMode();
        var navigation = Ioc.Default.GetRequiredService<INavigationService>();
        switch (e.Parameter)
        {
            case "search":
                navigation.Navigate(typeof(Search));
                break;
            case "account":
                navigation.Navigate(typeof(Me));
                break;
            case "likedsongs":
                var userLibrary = Ioc.Default.GetRequiredService<IUserLibraryStateService>();
                if (userLibrary.LikedSongsPlaylist is { ActualId: { Length: > 0 } likedSongs })
                    navigation.Navigate(typeof(SongListDetail), likedSongs);
                break;
        }
    }

    internal void OnPlaybarVisibilityChanged(bool isActivated)
    {
        if (!isActivated && !_playBarAutoHide.IsActive) return;
        _ = this.RunOnUIThreadAsync(() =>
        {
            if (isActivated)
                ShowBar();
            else
                CollapseBar().SafeFireAndForget();
        });
    }

    private void PlayBarAutoHide_VisibilityChanged(object? sender, PlayBarVisibilityChangedEventArgs e)
    {
        OnPlaybarVisibilityChanged(e.IsActivated);
    }

    private void ShowBar()
    {
        if (!_isPlaybarOnShow)
        {
            PointerInAni.Begin();
            _isPlaybarOnShow = true;
        }
    }

    private Task CollapseBar()
    {
        _isPlaybarOnShow = false;
        var playBarAni = new DoubleAnimation
        {
            To = 0,
            EnableDependentAnimation = true,
            EasingFunction = new PowerEase { EasingMode = EasingMode.EaseInOut }
        };
        var playBarTransAni = new DoubleAnimation
        {
            To = 20,
            EnableDependentAnimation = true,
            EasingFunction = new PowerEase { EasingMode = EasingMode.EaseInOut }
        };
        var playBarBlurTransAni = new DoubleAnimation
        {
            To = 0,
            EnableDependentAnimation = true,
            EasingFunction = new PowerEase { EasingMode = EasingMode.EaseInOut }
        };
        var pointerOutAni = new Storyboard();
        Storyboard.SetTarget(playBarAni, GridPlayBar);
        Storyboard.SetTarget(playBarTransAni, PlayBarTrans);
        Storyboard.SetTarget(playBarBlurTransAni, GridPlayBarMarginBlur);
        Storyboard.SetTargetProperty(playBarAni, "Opacity");
        Storyboard.SetTargetProperty(playBarBlurTransAni, "Opacity");
        Storyboard.SetTargetProperty(playBarTransAni, "Y");
        pointerOutAni.Children.Add(playBarAni);
        pointerOutAni.Children.Add(playBarTransAni);
        pointerOutAni.Children.Add(playBarBlurTransAni);
        pointerOutAni.Begin();
        return Task.CompletedTask;
    }

    private void Page_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (e.IsGenerated) return;
        Ioc.Default.GetRequiredService<IPlayBarAutoHideService>().Show();
    }
}
