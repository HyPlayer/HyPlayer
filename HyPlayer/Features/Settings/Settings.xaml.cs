#region

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Windows.ApplicationModel;
using Windows.ApplicationModel.Core;
using Windows.ApplicationModel.DataTransfer;
using Windows.Devices.Enumeration;
using Windows.Foundation;
using Windows.Networking.BackgroundTransfer;
using Windows.Security.ExchangeActiveSyncProvisioning;
using Windows.Storage;
using Windows.Storage.AccessCache;
using Windows.Storage.Pickers;
using Windows.System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Navigation;
using CommunityToolkit.Mvvm.DependencyInjection;
using CommunityToolkit.WinUI;
using HyPlayer.Application.Notifications;
using HyPlayer.Application.Loading;
using HyPlayer.Classes;
using HyPlayer.Domain.Settings;
using HyPlayer.Features.Account.Services;
using HyPlayer.Features.Playback.DynamicCover;
using HyPlayer.Features.History.Services;
using HyPlayer.Features.Lyrics.Effects;
using HyPlayer.Features.Lyrics.Services;
using HyPlayer.Features.Playback.Services;
using HyPlayer.Features.Settings.Services;
using HyPlayer.LyricRenderer.Abstraction;
using HyPlayer.Platform.Playback.MediaSources;
using HyPlayer.Platform.Runtime.Background;
using HyPlayer.Platform.Storage.Cache;
using HyPlayer.Platform.SystemServices;
using HyPlayer.Platform.Tiles;
using HyPlayer.Platform.Xaml;
using HyPlayer.PlayCore.Abstraction.Interfaces.Provider;
using HyPlayer.Shell;
using HyPlayer.Shell.Input;
using HyPlayer.Shell.Navigation;
using HyPlayer.Shell.Navigation.Services;
using HyPlayer.UI.Controls.Primitives;
using HyPlayer.UI.Dialogs;
using HyPlayer.UWP.Chopin.Abstractions.Models;
using Kawazu;
using LiteFM;
using Microsoft.Graphics.Canvas.Text;
using WinRT;
using ItemsRepeater = Microsoft.UI.Xaml.Controls.ItemsRepeater;
using Point = Windows.Foundation.Point;
using SettingsExpander = CommunityToolkit.WinUI.Controls.SettingsExpander;
using StackLayout = Microsoft.UI.Xaml.Controls.StackLayout;

#endregion

// https://go.microsoft.com/fwlink/?LinkId=234238 上介绍了“空白页”项模板

namespace HyPlayer.Features.Settings;

/// <summary>
///     可用于自身或导航至 Frame 内部的空白页。
/// </summary>
public sealed partial class Settings : Page
{
    private static readonly string[] _localeList = ["zh-cn"];
    private readonly IHistoryService _history = Ioc.Default.GetRequiredService<IHistoryService>();
    private readonly INavigationService _navigation = Ioc.Default.GetRequiredService<INavigationService>();
    private readonly INotificationService _notification = Ioc.Default.GetRequiredService<INotificationService>();

    private readonly IPlaybackControlService _playbackControl =
        Ioc.Default.GetRequiredService<IPlaybackControlService>();

    private readonly IPlaybackMemoryService _playbackMemory = Ioc.Default.GetRequiredService<IPlaybackMemoryService>();

    private readonly IProviderNetworkConfigurationProvidable _providerNetworkConfiguration =
        Ioc.Default.GetRequiredService<IProviderNetworkConfigurationProvidable>();

    private readonly IBackgroundTaskRunner _taskRunner = Ioc.Default.GetRequiredService<IBackgroundTaskRunner>();
    private readonly ITileService _tileService = Ioc.Default.GetRequiredService<ITileService>();
    private int _elapse = 10;

    private bool _isUpdatingControls;
    private CancellationTokenSource? _dolbyTest;

    private readonly AudioGraphPlayer _audioPlayer = Ioc.Default.GetRequiredService<AudioGraphPlayer>();
    public PlaybackSettings Playback { get; } = Ioc.Default.GetRequiredService<PlaybackSettings>();
    public IDynamicCoverService DynamicCover { get; } = Ioc.Default.GetRequiredService<IDynamicCoverService>();
    public UISettings UI { get; } = Ioc.Default.GetRequiredService<UISettings>();
    public ApiSettings Api { get; } = Ioc.Default.GetRequiredService<ApiSettings>();
    public LyricSettings Lyric { get; } = Ioc.Default.GetRequiredService<LyricSettings>();
    public LastFMSettings LastFM { get; } = Ioc.Default.GetRequiredService<LastFMSettings>();
    public DownloadSettings Download { get; } = Ioc.Default.GetRequiredService<DownloadSettings>();
    public LocalLibrarySettings LocalLibrary { get; } = Ioc.Default.GetRequiredService<LocalLibrarySettings>();

    private readonly ILyricRenderSettingsService _lyricRenderSettings =
        Ioc.Default.GetRequiredService<ILyricRenderSettingsService>();

    public Settings()
    {
        _isUpdatingControls = true;
        InitializeComponent();
    }

    private readonly IKeyboardShortcutService _keyboardShortcuts =
        Ioc.Default.GetRequiredService<IKeyboardShortcutService>();

    public System.Collections.ObjectModel.ObservableCollection<KeyboardShortcutEntry> Shortcuts =>
        _keyboardShortcuts.Entries;

    private void ShortcutCapture_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: KeyboardShortcutEntry entry }) _keyboardShortcuts.BeginCapture(entry);
    }

    private void ShortcutClear_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: KeyboardShortcutEntry entry }) _keyboardShortcuts.Clear(entry);
    }

    private void ShortcutResetAll_Click(object sender, RoutedEventArgs e)
    {
        _keyboardShortcuts.ResetAll();
    }

    private readonly SidebarLayout _sidebarLayout = Ioc.Default.GetRequiredService<SidebarLayout>();

    public System.Collections.ObjectModel.ObservableCollection<SidebarSection> SidebarSections =>
        _sidebarLayout.Sections;

    private void SidebarReset_Click(object sender, RoutedEventArgs e)
    {
        _sidebarLayout.ResetToDefault();
    }

    private readonly AppearanceCustomizer _appearance = Ioc.Default.GetRequiredService<AppearanceCustomizer>();

    private async void PickBackgroundImage_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await _appearance.PickBackgroundAsync();
        }
        catch (Exception ex)
        {
            _notification.ShowMessage("设置背景图失败", ex.Message);
        }
    }

    private async void RemoveBackgroundImage_Click(object sender, RoutedEventArgs e)
    {
        await _appearance.RemoveBackgroundAsync();
    }

    private void TransitionMode_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (TransitionMode.SelectedValue is not string transitionId
            || transitionId is not ("dir" or "gap" or "xfd" or "fde" or "mix")
            || transitionId == Playback.TransitionId)
            return;

        Playback.TransitionId = transitionId;
        _taskRunner.Forget(
            _playbackControl.SetTransitionAsync(transitionId),
            "change track transition");
    }

    private async Task RefreshCacheUsageAsync()
    {
        try
        {
            var used = await StorageMaintenance.GetCacheUsageAsync();
            CacheLimitCard.Description = $"当前已使用 {StorageMaintenance.FormatSize(used)}";
        }
        catch
        {
        }
    }

    private void DynamicCoverToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleSwitch { IsOn: true }) CheckAppleMusicDynamicCover();
    }

    private void CheckAppleMusicDynamicCover()
    {
        _taskRunner.Forget(DynamicCover.CheckAppleMusicAsync(), "check apple music dynamic cover");
    }

        private void CacheLimitCard_Loaded(object sender, RoutedEventArgs e)
    {
        _ = RefreshCacheUsageAsync();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        _audioPlayer.OutputChanged += OnOutputChanged;
        RefreshOutputStatus();
        var kawazu = Ioc.Default.GetRequiredService<IKawazuStateService>();
        RomajiStatus.Header = kawazu.Converter == null ? "请下载Kawazu资源文件" : "可以转换";
        ButtonDownloadRomaji.Visibility = kawazu.Converter == null ? Visibility.Visible : Visibility.Collapsed;
        if (Playback.AudioRate.EndsWith('0') || Download.DownloadAudioRate.EndsWith('0'))
        {
            Playback.AudioRate = "exhigh";
            Download.DownloadAudioRate = "hires";
        }
        else
        {
            ComboBoxSongBr.SelectedIndex = ComboBoxSongBr.Items.IndexOf(ComboBoxSongBr.Items.First(t =>
                t?.As<ComboBoxItem>().Tag.ToString() == Playback.AudioRate));
            ComboBoxSongDownloadBr.SelectedIndex = ComboBoxSongDownloadBr.Items.IndexOf(
                ComboBoxSongDownloadBr.Items.First(t =>
                    t?.As<ComboBoxItem>().Tag.ToString() == Download.DownloadAudioRate));
        }

        if (Playback.DynamicCoverEnabled) CheckAppleMusicDynamicCover();
        TextBoxXREALIP.Text = Api.RealIp ?? "";
        var package = Package.Current;
        var packageId = package.Id;
        var version = packageId.Version;
        VersionCode.Text =
            $"Version {version.Major}.{version.Minor}.{version.Build}.{version.Revision}  (#{BuildInfo.CommitSha[..7]}@{BuildInfo.BuildBranchId})";
        var deviceInfo = new EasClientDeviceInformation();
        DeviceInfo.Text = deviceInfo.Id.ToString();
        UntimedSweepToggle.IsOn = IsUntimedSweepDisabled();
        _isUpdatingControls = false;
#if DEBUG
        VersionCode.Text += " Debug";
#endif
        _taskRunner.Forget(LoadFontsAsync(), "enumerate system fonts");
    }

    private async Task LoadFontsAsync()
    {
        var fonts = await Task.Run(() => SystemFonts.Value);
        if (!ReferenceEquals(Frame?.Content, this)) return;
        FontBox.ItemsSource = fonts;
        UiFontBox.ItemsSource = UiFonts.Value;
    }

    public static readonly Lazy<List<FontInfo>> SystemFonts =
        new(GetAllFonts, System.Threading.LazyThreadSafetyMode.ExecutionAndPublication);

    private static readonly Lazy<List<FontInfo>> UiFonts =
        new(() => [new FontInfo { Name = "默认", Value = string.Empty }, .. SystemFonts.Value]);

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        _dolbyTest?.Cancel();
        _audioPlayer.OutputChanged -= OnOutputChanged;
        base.OnNavigatedFrom(e);

        // This page binds to singleton settings objects. The generated x:Bind
        // listeners otherwise stay registered until their weak targets are
        // observed as dead by a later settings change.
        Bindings.StopTracking();
        FontBox.ItemsSource = null;
        UiFontBox.ItemsSource = null;
        _keyboardShortcuts.CancelCapture();
    }

    private void Pivot_OnPivotItemLoaded(Pivot sender, PivotItemEventArgs args)
    {
        var item = args.Item;
        _ = Dispatcher.RunIdleAsync(_ =>
        {
            foreach (var expander in item.FindDescendants().OfType<SettingsExpander>())
            {
                expander.Expanded -= SettingsExpander_OnExpanded;
                expander.Expanded += SettingsExpander_OnExpanded;
                UseNonVirtualizingLayout(expander);
            }
        });
    }

    private void SettingsExpander_OnExpanded(object sender, EventArgs e)
    {
        UseNonVirtualizingLayout((DependencyObject)sender);
    }

    private static void UseNonVirtualizingLayout(DependencyObject root)
    {
        foreach (var repeater in root.FindDescendants().OfType<ItemsRepeater>())
            if (repeater.Layout is StackLayout stackLayout)
                repeater.Layout = new NonVirtualizingStackLayout { Spacing = stackLayout.Spacing };
    }

    private static List<FontInfo> GetAllFonts()
    {
        var names = CanvasTextFormat.GetSystemFontFamilies();
        var displayNames = CanvasTextFormat.GetSystemFontFamilies(_localeList);
        var models = new List<FontInfo>();
        for (var i = 0; i < names.Length; i++)
            models.Add(new FontInfo
            {
                Name = displayNames[i],
                Value = names[i]
            });

        return [.. models.OrderBy(t => t.Name)];
    }

    private async Task GetRomaji()
    {
        RomajiStatus.Header = "正在下载资源文件 请稍等";
        try
        {
            var undeletedRomajiFile = await ApplicationData.Current.LocalCacheFolder.TryGetItemAsync("RomajiData.zip");
            if (undeletedRomajiFile != null) await undeletedRomajiFile.DeleteAsync();
        }
        catch
        {
            // ignored
        }

        var sf = await ApplicationData.Current.LocalCacheFolder.CreateFileAsync("RomajiData.zip");
        var downloader = new BackgroundDownloader();
        var dl = downloader.CreateDownload(new Uri("https://api.kengwang.com.cn/hyplayer/getromaji.php"),
            sf);
        _ = HandleDownloadAsync(dl);
    }

    private async Task HandleDownloadAsync(DownloadOperation dl)
    {
        var process = new Progress<DownloadOperation>(ProgressCallback);
        try
        {
            await dl.StartAsync().AsTask(process);
            if (dl.Progress.TotalBytesToReceive > 5000) _ = OnRomajiDownloadDone(dl);
        }
        catch (Exception e)
        {
            RomajiStatus.Header = "下载错误 " + e.Message;
        }
    }

    private void ProgressCallback(DownloadOperation obj)
    {
        if (obj.Progress.TotalBytesToReceive == 0)
        {
            RomajiStatus.Header = "下载错误 " + obj.CurrentWebErrorStatus;
            return;
        }

        RomajiStatus.Header = $"正在下载资源文件 ({obj.Progress.BytesReceived * 100 / obj.Progress.TotalBytesToReceive:D}%)";
    }

    private async Task OnRomajiDownloadDone(DownloadOperation obj)
    {
        try
        {
            //下载完成
            //unzip
            RomajiStatus.Header = "正在解压,请稍等......";
            var path =
                (await ApplicationData.Current.LocalFolder.CreateFolderAsync("Romaji",
                    CreationCollisionOption.OpenIfExists)).Path;
            //Read the file stream
            var a = await obj.ResultFile.OpenStreamForReadAsync();

            //unzip
            var archive = new ZipArchive(a);
            archive.ExtractToDirectory(path);
            _ = obj.ResultFile.DeleteAsync();

            Ioc.Default.GetRequiredService<IKawazuStateService>().Converter = new KawazuConverter(path);
        }
        catch (Exception e)
        {
            RomajiStatus.Header = "罗马字文件解压错误: " + e.Message;
        }
        finally
        {
            var kawazu = Ioc.Default.GetRequiredService<IKawazuStateService>();
            RomajiStatus.Header =
                kawazu.Converter == null ? "请重新下载资源文件" : "可以转换";
            ButtonDownloadRomaji.Visibility = kawazu.Converter == null ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void ButtonBase_OnClick(object sender, RoutedEventArgs e)
    {
        _ = GetRomaji();
    }

    private void ButtonXREALIPSave_OnClick(object sender, RoutedEventArgs e)
    {
        var xRealIp = string.IsNullOrEmpty(TextBoxXREALIP.Text) ? null : TextBoxXREALIP.Text;
        Api.RealIp = xRealIp;
        _providerNetworkConfiguration.ConfigureClientNetwork(xRealIp, Api.UseHttp);
    }

    private async void ButtonDownloadSelect_OnClick(object sender, RoutedEventArgs e)
    {
        var folderPicker = new FolderPicker
        {
            SuggestedStartLocation = PickerLocationId.Desktop
        };
        folderPicker.FileTypeFilter.Add("*");
        var folder = await folderPicker.PickSingleFolderAsync();
        if (folder != null && await FolderAccessGuard.EnsureWritableAsync(folder, "下载的歌曲")
            && await StorageMigrationPrompt.OfferAsync("下载的歌曲", await Download.GetDownloadDirectoryAsync(), folder,
                StorageContentKind.Music))
        {
            StorageApplicationPermissions.FutureAccessList.AddOrReplace("downloadFolder", folder);
            Download.DownloadDirectory = folder.Path;
            LocalLibrary.NotifyDownloadDirectoryChanged();
        }
    }

    private async void ButtonDownloadReset_OnClick(object sender, RoutedEventArgs e)
    {
        StorageFolder target;
        try
        {
            target = await StorageFolder.GetFolderFromPathAsync(await Download.GetDefaultDownloadDirectoryAsync());
        }
        catch (Exception ex)
        {
            _notification.ShowMessage("无法恢复默认下载路径", ex.Message);
            return;
        }

        if (!await StorageMigrationPrompt.OfferAsync("下载的歌曲", await Download.GetDownloadDirectoryAsync(), target,
                StorageContentKind.Music))
            return;
        Download.ResetDownloadDirectory();
        LocalLibrary.NotifyDownloadDirectoryChanged();
    }

    private async void ButtonSearchingSelect_OnClick(object sender, RoutedEventArgs e)
    {
        var folderPicker = new FolderPicker
        {
            SuggestedStartLocation = PickerLocationId.Desktop
        };
        folderPicker.FileTypeFilter.Add("*");
        var folder = await folderPicker.PickSingleFolderAsync();
        if (folder != null && await FolderAccessGuard.EnsureWritableAsync(folder, "本地音乐索引")
            && await StorageMigrationPrompt.OfferAsync("本地音乐", LocalLibrary.SearchDirectory, folder,
                StorageContentKind.Music))
        {
            StorageApplicationPermissions.FutureAccessList.AddOrReplace("searchingFolder", folder);
            LocalLibrary.SearchDirectory = folder.Path;
        }
    }

    private async void ButtonSearchingReset_OnClick(object sender, RoutedEventArgs e)
    {
        StorageFolder target;
        try
        {
            target = await StorageFolder.GetFolderFromPathAsync(await Download.GetDownloadDirectoryAsync());
        }
        catch (Exception ex)
        {
            _notification.ShowMessage("无法恢复默认搜索路径", ex.Message);
            return;
        }

        if (!await StorageMigrationPrompt.OfferAsync("本地音乐", LocalLibrary.SearchDirectory, target,
                StorageContentKind.Music))
            return;
        LocalLibrary.ResetSearchDirectory();
    }


    private void UIElement_OnTapped(object sender, TappedRoutedEventArgs tappedRoutedEventArgs)
    {
        if (_elapse-- <= 0) _navigation.Navigate(typeof(TestPage));
    }


    private void ControlSoundChecked(object sender, RoutedEventArgs e)
    {
        if (_isUpdatingControls) return;
        UI.UISound = true;
        ElementSoundPlayer.State = ElementSoundPlayerState.On;
        ElementSoundPlayer.SpatialAudioMode = ElementSpatialAudioMode.On;
    }

    private void ControlSoundUnChecked(object sender, RoutedEventArgs e)
    {
        if (_isUpdatingControls) return;
        UI.UISound = false;
        ElementSoundPlayer.State = ElementSoundPlayerState.Off;
        ElementSoundPlayer.SpatialAudioMode = ElementSpatialAudioMode.Off;
    }

    private async void ClearHistory_Click(object sender, RoutedEventArgs e)
    {
        await _history.ClearHistoryAsync();
        await _playbackMemory.ClearAsync();
    }


    private void CopyDeviceCode_Click(object sender, RoutedEventArgs e)
    {
        var deviceInfo = new EasClientDeviceInformation();
        var dp = new DataPackage();
        dp.SetText(deviceInfo.Id.ToString());
        Clipboard.SetContent(dp);
    }

    private void NBShadowDepth_OnValueChanged(object o, RangeBaseValueChangedEventArgs rangeBaseValueChangedEventArgs)
    {
        if (_isUpdatingControls) return;
        var size = (int)SliderAlbumShadowDepth.Value;
        UI.ExpandedCoverShadowDepth = Math.Max(0, size);
    }


    private async void ButtonCacheSelect_OnClick(object sender, RoutedEventArgs e)
    {
        var folderPicker = new FolderPicker
        {
            SuggestedStartLocation = PickerLocationId.Desktop
        };
        folderPicker.FileTypeFilter.Add("*");
        var folder = await folderPicker.PickSingleFolderAsync();
        if (folder != null && await FolderAccessGuard.EnsureWritableAsync(folder, "缓存")
            && await StorageMigrationPrompt.OfferAsync("缓存", Playback.CacheDirectory, folder,
                StorageContentKind.Cache))
        {
            StorageApplicationPermissions.FutureAccessList.AddOrReplace("cacheFolder", folder);
            Playback.CacheDirectory = folder.Path;
            _ = RefreshCacheUsageAsync();
        }
    }

    private async void ButtonCacheReset_OnClick(object sender, RoutedEventArgs e)
    {
        if (!await StorageMigrationPrompt.OfferAsync("缓存", Playback.CacheDirectory,
                ApplicationData.Current.LocalCacheFolder, StorageContentKind.Cache))
            return;
        Playback.ResetCacheDirectory();
        _ = RefreshCacheUsageAsync();
    }

    private void StackPanel_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        _elapse -= 2;
        if (_elapse <= 0) ApplicationData.Current.RoamingSettings.Values["CanDownload"] = true;
    }

    private void DeviceInfo_RightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        DeviceInfo.ContextFlyout.ShowAt(DeviceInfo);
    }

    private async void RestartBtn_Click(object sender, RoutedEventArgs e)
    {
        await CoreApplication.RequestRestartAsync("ChangeThemeRestart");
    }

    private async void HotLyricOnStartUp_Checked(object sender, RoutedEventArgs e)
    {
        try
        {
            var uri = new Uri($"hot-lyric:///?from={Package.Current.Id.FamilyName}");
            if (await Launcher.QueryUriSupportAsync(uri, LaunchQuerySupportType.Uri) !=
                LaunchQuerySupportStatus.Available)
            {
                var dlg = new ContentDialog
                {
                    Title = "当前未安装 「热词」",
                    Content = "是否前往商店安装 「热词」",
                    CloseButtonText = "否",
                    PrimaryButtonText = "安装「热词」"
                };

                var res = await dlg.ShowAsync(ContentDialogPlacement.Popup);
                if (res == ContentDialogResult.Primary)
                {
                    await Launcher.LaunchUriAsync(new Uri("ms-windows-store://pdp?productId=9MXFFHVQVBV9"));
                    return;
                }

                Lyric.HotLyricOnStartup = false;
            }
            else
            {
                await Launcher.LaunchUriAsync(uri);
            }
        }
        catch
        {
        }
    }

    private void OnOutputChanged()
    {
        _ = Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, RefreshOutputStatus);
    }

    private void RefreshOutputStatus()
    {
        if (!_audioPlayer.PlayerCreated)
            AudioOutputStatus.Text = "尚未初始化";
        else if (_audioPlayer.IsNativePlayback)
            AudioOutputStatus.Text = "系统 MediaPlayer · 杜比全景声";
        else if (_audioPlayer.IsExclusiveActive)
        {
            var format = _audioPlayer.ExclusiveFloat ? "浮点" : "PCM";
            var detail = OutputDetail();
            AudioOutputStatus.Text = $"WASAPI 独占 · {_audioPlayer.SampleRate} Hz · {_audioPlayer.ExclusiveBitDepth} 位 {format} · 双声道{detail}";
        }
        else if (_audioPlayer.ExclusiveFailure is { } error)
        {
            var reason = error switch
            {
                unchecked((int)0x8889000E) => "设备未允许独占",
                unchecked((int)0x8889000A) => "设备被占用",
                unchecked((int)0x88890008) => "设备不支持当前格式",
                _ => $"独占失败 0x{error:X8}"
            };
            var source = _audioPlayer.SourceSampleRate;
            AudioOutputStatus.Text = source == 0 ? $"共享模式（{reason}）" : $"共享模式（{reason}） · 音源 {source} Hz";
        }
        else if (_audioPlayer.ExclusiveRequested)
            AudioOutputStatus.Text = _audioPlayer.GlobalPlaybackStatus == PlaybackStatus.Playing
                ? "正在申请独占…" : "等待播放，未占用设备";
        else
            AudioOutputStatus.Text = "共享模式";

        string OutputDetail()
        {
            var muted = _audioPlayer.IsMuted || _audioPlayer.Volume == 0 ? " · 已静音" : "";
            if (_audioPlayer.IsBitPerfectActive) return " · Bit-perfect";
            if (!Playback.MatchSourceRate) return muted;
            var rate = _audioPlayer.SourceSampleRate;
            if (rate == 0) return $" · 未识别源采样率{muted}";
            if (rate != _audioPlayer.SampleRate) return $" · 音源 {rate} Hz，已重采样{muted}";
            if (muted.Length != 0) return $" · 已跟随音源{muted}";
            return _audioPlayer.BitPerfectRequested ? " · 当前格式不支持原样输出" : " · 已跟随音源";
        }
    }

    private async void BtnChangeAudioRenderDevice_Click(object sender, RoutedEventArgs e)
    {
        var devicePicker = new DevicePicker();
        devicePicker.Filter.SupportedDeviceClasses.Add(DeviceClass.AudioRender);
        var ge = BtnChangeAudioRenderDevice.TransformToVisual(null);
        var point = ge.TransformPoint(new Point());
        var rect = new Rect(point,
            new Point(point.X + BtnChangeAudioRenderDevice.ActualWidth,
                point.Y + BtnChangeAudioRenderDevice.ActualHeight));
        var device = await devicePicker.PickSingleDeviceAsync(rect);
        if (device != null) Playback.AudioRenderDevice = device.Id;
    }

    private void BtnChangeToDefaultAudioRenderDevice_Click(object sender, RoutedEventArgs e)
    {
        Playback.AudioRenderDevice = "";
    }

    private async void CheckUpdate_Click(object sender, RoutedEventArgs e)
    {
        await UpdateManager.PopupVersionCheck();
    }

    private async void TestDolbyButton_Click(object sender, RoutedEventArgs e)
    {
        if (_dolbyTest is not null) return;
        if (!Ioc.Default.GetRequiredService<IAuthService>().IsLoggedIn)
        {
            DolbyAtmosCard.Description = "账号未登录";
            return;
        }
        if (_audioPlayer.IsExclusiveActive)
        {
            _notification.ShowMessage("请先暂停播放", "独占输出正在使用音频设备，暂时无法测试解码。");
            return;
        }

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        _dolbyTest = timeout;
        TestDolbyButton.IsEnabled = false;
        TestDolbyButton.Content = "测试中…";
        try
        {
            var resolver = Ioc.Default.GetRequiredService<NeteaseSongUrlResolver>();
            var message = await DolbyDecodeTest.RunAsync(resolver, Playback.AudioRenderDevice, timeout.Token);
            timeout.Token.ThrowIfCancellationRequested();
            DolbyAtmosCard.Description = message;
        }
        catch (OperationCanceledException)
        {
            if (IsLoaded) DolbyAtmosCard.Description = "测试超时，请检查网络和音频设备后重试。";
        }
        catch (Exception ex)
        {
            DolbyAtmosCard.Description = $"无法完成解码测试，请检查系统解码器和音频设备（0x{ex.HResult:X8}）。";
        }
        finally
        {
            _dolbyTest = null;
            TestDolbyButton.IsEnabled = true;
            TestDolbyButton.Content = "测试解码";
        }
    }

    private void ComboBoxSongBr_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isUpdatingControls) return;
        var selectedItem = sender?.As<ComboBox>().SelectedItem?.As<ComboBoxItem>();
        Playback.AudioRate = selectedItem.Tag.ToString();
    }

    private void ComboBoxSongDownloadBr_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isUpdatingControls) return;
        var selectedItem = sender?.As<ComboBox>().SelectedItem?.As<ComboBoxItem>();
        Download.DownloadAudioRate = selectedItem.Tag.ToString();
    }

    private void CheckCanaryChannelButton_Click(object sender, RoutedEventArgs e)
    {
        _ = UpdateManager.GetUserCanaryChannelAvailability(canaryEmail.Text);
    }

    private void ResetPureLyricIdleColor(object sender, RoutedEventArgs e)
    {
        Lyric.PureLyricIdleColor = null;
    }

    private void ConfirmPureLyricIdleColor(object sender, RoutedEventArgs e)
    {
        Lyric.PureLyricIdleColor = PureLyricIdle.SelectedColor;
    }

    private void ResetPureLyricFocusingColor(object sender, RoutedEventArgs e)
    {
        Lyric.PureLyricFocusingColor = null;
    }

    private void ConfirmPureLyricFocusingColor(object sender, RoutedEventArgs e)
    {
        Lyric.PureLyricFocusingColor = PureLyricFocusing.SelectedColor;
    }

    private void ResetKaraokLyricFocusingColor(object sender, RoutedEventArgs e)
    {
        Lyric.KaraokeLyricFocusingColor = null;
    }

    private void ConfirmKaraokLyricFocusingColor(object sender, RoutedEventArgs e)
    {
        Lyric.KaraokeLyricFocusingColor = KaraokLyricFocusing.SelectedColor;
    }

    private void ApplyNewAcrylic()
    {
        if (PreviewAcrylic is null || TintOpacitySlider is null || TintOpacityLuminositySlider is null) return;
        var tintColor = (Windows.UI.Color)Windows.UI.Xaml.Application.Current.Resources["SystemRevealAltHighColor"];
        PreviewAcrylic.Fill = new Microsoft.UI.Xaml.Media.AcrylicBrush
        {
            BackgroundSource = Microsoft.UI.Xaml.Media.AcrylicBackgroundSource.HostBackdrop,
            TintColor = tintColor,
            TintOpacity = TintOpacitySlider.Value,
            TintLuminosityOpacity = TintOpacityLuminositySlider.Value,
            FallbackColor = tintColor
        };
    }

    private void TintOpacity_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        ApplyNewAcrylic();
    }

    private void TintOpacityLuminosity_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        ApplyNewAcrylic();
    }

    private async void AboutRomaji_Click(object sender, RoutedEventArgs e)
    {
        await AboutRomajiDialog.ShowAsync();
    }

    private void DisplayMaintain_OnChecked(object sender, RoutedEventArgs e)
    {
        Ioc.Default.GetRequiredService<IDisplayKeepAwakeService>().RequestActive();
    }

    private void DisplayMaintain_OnUnchecked(object sender, RoutedEventArgs e)
    {
        Ioc.Default.GetRequiredService<IDisplayKeepAwakeService>().RequestRelease();
    }

    private async void BtnClearCache_Click(object sender, RoutedEventArgs e)
    {
        await SimpleCacher.ClearAllCacheAsync();
        await StorageMaintenance.ClearAudioCacheAsync();
        _ = RefreshCacheUsageAsync();
    }

    private void LogoffLastFMAccount_Click(object sender, RoutedEventArgs e)
    {
        LastFM.LastFMSession = null;
    }

    private void LoginLastFMAccount_Click(object sender, RoutedEventArgs e)
    {
        _ = Launcher.LaunchUriAsync(new Uri(
            $"https://www.last.fm/api/auth?api_key={Ioc.Default.GetRequiredService<LastFMClient>().Options.ApiKey}&cb=hyplayer://link.last.fm"));
    }

    private void BtnClearTileCache_Click(object sender, RoutedEventArgs e)
    {
        _tileService.ClearAllTiles();
    }

    private async void OpenLyricEffectSettings_Click(object sender, RoutedEventArgs e)
    {
        await new LyricEffectSettingsDialog().ShowAsync();
    }

    private async void OpenAutoMixSettings_Click(object sender, RoutedEventArgs e)
    {
        await new AutoMixSettingsDialog().ShowAsync();
    }

    private async void OpenThirdPartyLyricSources_Click(object sender, RoutedEventArgs e)
    {
        await new ThirdPartyLyricSourcesDialog().ShowAsync();
    }

    [GeneratedBindableCustomProperty]
    public partial class FontInfo
    {
        public string Name { get; set; }
        public string Value { get; set; }
    }

    private async void OpenFocusedLyricEffectSettings_Click(object sender, RoutedEventArgs e)
    {
        await new HyPlayer.UI.Dialogs.FocusedLyricEffectSettingsDialog().ShowAsync();
        _isUpdatingControls = true;
        UntimedSweepToggle.IsOn = IsUntimedSweepDisabled();
        _isUpdatingControls = false;
    }

    private bool IsUntimedSweepDisabled()
    {
        var focused = _lyricRenderSettings.Current.Focused;
        return focused.UntimedHighlight != UntimedHighlightMode.InferWords &&
               focused.UntimedLift != UntimedLiftMode.InferWords;
    }

    private void UntimedSweepToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_isUpdatingControls || UntimedSweepToggle.IsOn == IsUntimedSweepDisabled()) return;
        var current = _lyricRenderSettings.Current;
        var disabled = UntimedSweepToggle.IsOn;
        _lyricRenderSettings.Commit(current with
        {
            Focused = current.Focused with
            {
                UntimedHighlight = disabled ? UntimedHighlightMode.WholeLine : UntimedHighlightMode.InferWords,
                UntimedLift = disabled ? UntimedLiftMode.DoNotLift : UntimedLiftMode.InferWords
            }
        });
    }

}
