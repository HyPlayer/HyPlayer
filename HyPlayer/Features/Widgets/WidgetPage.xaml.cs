using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using Windows.System;
using Windows.UI;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Navigation;
using CommunityToolkit.Mvvm.DependencyInjection;
using CommunityToolkit.WinUI.Helpers;
using HyPlayer.Domain;
using HyPlayer.Domain.Lyrics;
using HyPlayer.Domain.Settings;
using HyPlayer.Features.Lyrics.Effects;
using HyPlayer.Features.Lyrics.Services;
using HyPlayer.Features.Playback.Services;
using HyPlayer.Features.Widgets.Services;
using HyPlayer.LyricRenderer;
using HyPlayer.LyricRenderer.Abstraction.Render;
using HyPlayer.LyricRenderer.RollingCalculators;
using HyPlayer.PlayCore.Abstraction;
using HyPlayer.PlayCore.Abstraction.Models.SingleItems;
using HyPlayer.UI.Playback.PlayBar;
using HyPlayer.UWP.Chopin.Abstractions.Models;
using Microsoft.Gaming.XboxGameBar;
using Microsoft.Gaming.XboxGameBar.Input;
using Microsoft.Graphics.Canvas.UI.Xaml;
using WinRT;

// https://go.microsoft.com/fwlink/?LinkId=234238 上介绍了“空白页”项模板

namespace HyPlayer.Features.Widgets;

public sealed partial class WidgetPage : Page
{
    private XboxGameBarWidget _widget;
    private XboxGameBarHotkeyWatcher _hotkeyWatcher;
    private readonly GameBarSettings _gameBarSettings;
    private readonly LyricRenderView _lyricBox = new();

    private readonly LyricSettings _setting = Ioc.Default.GetRequiredService<LyricSettings>();
    private readonly PlayCoreBase _playCore = Ioc.Default.GetRequiredService<PlayCoreBase>();
    private readonly IPlaybackControlService _control = Ioc.Default.GetRequiredService<IPlaybackControlService>();
    private readonly PlaybackStateService _state = Ioc.Default.GetRequiredService<PlaybackStateService>();
    private readonly AudioGraphPlayer _player = Ioc.Default.GetRequiredService<AudioGraphPlayer>();

    private readonly ILyricRenderSettingsService _lyricRenderSettings =
        Ioc.Default.GetRequiredService<ILyricRenderSettingsService>();

    private bool _eventsRegistered;
    private bool _windowClosedRegistered;
    private bool _lyricEventsRegistered;
    private bool _positionChangedBySeeking;
    private long _lastProgressBucket = -1;
    private long _lastSecond = -1;
    private double _lastDuration;
    private readonly WeakEventListener<WidgetPage, object?, PropertyChangedEventArgs> _stateChangedListener;
    private readonly WeakEventListener<WidgetPage, object?, SeekRequestedEventArgs> _seekRequestedListener;


    public WidgetPage()
    {
        this.InitializeComponent();
        _stateChangedListener = new WeakEventListener<WidgetPage, object?, PropertyChangedEventArgs>(this)
        {
            OnEventAction = static (instance, _, args) => instance.OnPlaybackStatePropertyChanged(args.PropertyName),
            OnDetachAction = weakEventListener => { _state.PropertyChanged -= weakEventListener.OnEvent; }
        };
        _seekRequestedListener = new WeakEventListener<WidgetPage, object?, SeekRequestedEventArgs>(this)
        {
            OnEventAction = static (instance, _, args) => instance.HyPlayList_OnManualSeek(args.Position),
            OnDetachAction = weakEventListener => { _control.SeekRequested -= weakEventListener.OnEvent; }
        };
        _gameBarSettings = new GameBarSettings(Dispatcher);
        _lyricBox.SetRenderSettings(_lyricRenderSettings.Current);
        _lyricRenderSettings.SettingsChanged += OnLyricEffectSettingsChanged;
        Instance = this;
        Window.Current.Closed += WidgetPage_Closed;
        _windowClosedRegistered = true;
    }

    private void WidgetPage_Closed(object sender, CoreWindowEventArgs e)
    {
        UnregisterEvents();
    }
#nullable enable
    public static WidgetPage? Instance { get; private set; }
#nullable restore


    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);

        _widget = e.Parameter?.As<XboxGameBarWidget>();
        if (!HasCurrentPlayItem()) return;
        Initialize();
    }

    private async void OnSettingsChecked(XboxGameBarWidget sender, object args)
    {
        await sender.ActivateSettingsAsync();
    }

    private void FindLyricButton_Click(object sender, RoutedEventArgs e)
    {
        if (!HasCurrentPlayItem()) return;
        Initialize();
    }

    public void Initialize()
    {
        if (_eventsRegistered)
        {
            LoadLyrics();
            return;
        }

        _hotkeyWatcher = XboxGameBarHotkeyWatcher.CreateWatcher(_widget,
            (List<VirtualKey>)[VirtualKey.Control, VirtualKey.LeftMenu, VirtualKey.A]); //全局热键
        _hotkeyWatcher.Start();
        _widget.CloseRequested += Widget_CloseRequested;
        _widget.SettingsClicked += OnSettingsChecked;
        _widget.WindowBoundsChanged += OnResized;
        _widget.RequestedThemeChanged += RequestedThemeChanged;
        _hotkeyWatcher.HotkeySetStateChanged += OnHotkeySetStateChanged;
        _state.PropertyChanged += _stateChangedListener.OnEvent;
        _control.SeekRequested += _seekRequestedListener.OnEvent;
        _eventsRegistered = true;
        HyPlayList_OnPlayPositionChange(_state.Position, true);
        TipContent.Visibility = Visibility.Collapsed;
        _lyricBox.Context.Debug = _setting.LyricRendererDebugMode;
        PlayStateIcon.Glyph = _state.IsPlaying ? "\uF8AE" : "\uF5B0";
        UpdateLyricViewSettings();
        LoadLyrics();
    }

    private void HyPlayList_OnPlaybackStatusChanged()
    {
        _ = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
        {
            PlayStateIcon.Glyph = _state.IsPlaying ? "\uF8AE" : "\uF5B0";
            _lyricBox.Context.IsPlaying = _state.IsPlaying;
        });
    }

    private void RequestedThemeChanged(XboxGameBarWidget sender, object args)
    {
        _ = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
        {
            RequestedTheme = _widget.RequestedTheme;
            _lyricBox.ChangeRenderColor(GetIdleBrush().Color, GetAccentBrush().Color, Colors.Black);
        });
    }

    private void Widget_CloseRequested(XboxGameBarWidget sender, XboxGameBarWidgetCloseRequestedEventArgs args)
    {
        UnregisterEvents();
    }

    private void UnregisterEvents()
    {
        if (_eventsRegistered)
        {
            _hotkeyWatcher?.Stop();
            if (_widget is not null)
            {
                _widget.CloseRequested -= Widget_CloseRequested;
                _widget.SettingsClicked -= OnSettingsChecked;
                _widget.WindowBoundsChanged -= OnResized;
                _widget.RequestedThemeChanged -= RequestedThemeChanged;
            }

            if (_hotkeyWatcher is not null)
                _hotkeyWatcher.HotkeySetStateChanged -= OnHotkeySetStateChanged;
            _stateChangedListener.Detach();
            _seekRequestedListener.Detach();
            _eventsRegistered = false;
        }

        if (_widget is not null)
            Ioc.Default.GetRequiredService<IGameBarWidgetService>().ClearReference(_widget);
        if (_windowClosedRegistered)
        {
            Window.Current.Closed -= WidgetPage_Closed;
            _windowClosedRegistered = false;
        }

        if (ReferenceEquals(Instance, this))
            Instance = null;
        DetachLyricEvents();
        _lyricBox.Clear();
        _lyricRenderSettings.SettingsChanged -= OnLyricEffectSettingsChanged;
        _ = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, LyricView.RemoveFromVisualTree);
    }

    private void OnPlaybackStatePropertyChanged(string? propertyName)
    {
        switch (propertyName)
        {
            case nameof(PlaybackStateService.NowPlayingSnapshot):
                HyPlayList_OnPlayPositionChange(_state.Position, true);
                HyPlayList_OnPlayItemChange(_state.NowPlayingProviderItem, _state.NowPlayingSnapshot);
                break;
            case nameof(PlaybackStateService.Position):
                HyPlayList_OnPlayPositionChange(_state.Position);
                break;
            case nameof(PlaybackStateService.IsPlaying):
                HyPlayList_OnPlaybackStatusChanged();
                HyPlayList_OnPlayPositionChange(_state.Position, true);
                break;
            case nameof(PlaybackStateService.Duration):
                HyPlayList_OnPlayPositionChange(_state.Position, true);
                break;
            case nameof(PlaybackStateService.LyricInfo):
                LoadLyrics();
                break;
        }
    }

    private void HyPlayList_OnPlayPositionChange(TimeSpan position, bool force = false)
    {
        var durationMs = _state.Duration.TotalMilliseconds;
        if (durationMs <= 0) durationMs = _state.NowPlayingSnapshot?.Duration ?? 0;
        var bucket = position.Ticks / (250 * TimeSpan.TicksPerMillisecond);
        if (!force && position.TotalMilliseconds < durationMs &&
            System.Threading.Interlocked.Exchange(ref _lastProgressBucket, bucket) == bucket) return;
        var progress = durationMs > 0 ? position.TotalMilliseconds / durationMs * 100 : 0;
        try
        {
            _ = Dispatcher.RunAsync(
                CoreDispatcherPriority.Normal,
                () =>
                {
                    PositionProgressBar.Value = progress;
                    var second = position.Ticks / TimeSpan.TicksPerSecond;
                    if (second == _lastSecond && durationMs == _lastDuration) return;
                    _lastSecond = second;
                    _lastDuration = durationMs;
                    CurrentPositionText.Text = $"{position:mm\\:ss}/{TimeSpan.FromMilliseconds(durationMs):mm\\:ss}";
                });
        }
        catch
        {
            //Ignore
        }
    }

    private void HyPlayList_OnPlayItemChange(SingleSongBase? providerItem, PlaybackCurrentItemSnapshot? snapshot)
    {
        providerItem ??= _state.NowPlayingProviderItem;
        snapshot ??= _state.NowPlayingSnapshot;
        var playItemName = providerItem?.Name ?? snapshot?.Name ?? string.Empty;
        var artistName = providerItem?.CreatorList is { Count: > 0 } creators
            ? string.Join(" / ", creators)
            : snapshot?.ArtistText ?? string.Empty;
        _ = Dispatcher.RunAsync(
            CoreDispatcherPriority.Normal,
            () =>
            {
                SongNameText.Text = playItemName;
                ArtistText.Text = artistName;
            });
    }

    private async void MovePreviousButton_Click(object sender, RoutedEventArgs e)
    {
        await _control.MovePreviousAndPlayAsync();
    }

    private async void MoveNextButton_Click(object sender, RoutedEventArgs e)
    {
        await _control.MoveNextAndPlayAsync(true);
    }

    private void ChangePlayStateButton_Click(object sender, RoutedEventArgs e)
    {
        _control.TogglePlayPause();
    }

    private void WidgetPage_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        BorderBackground.Visibility = Visibility.Collapsed;
        PlayBar.Visibility = Visibility.Collapsed;
    }

    private void WidgetPage_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        BorderBackground.Visibility = Visibility.Visible;
        PlayBar.Visibility = Visibility.Visible;
    }

    private void HyPlayList_OnManualSeek(TimeSpan position)
    {
        HyPlayList_OnPlayPositionChange(position, true);
        _positionChangedBySeeking = true;
    }

    private void OnResized(XboxGameBarWidget sender, object args)
    {
        UpdateLyricSize();
    }

    private void OnHotkeySetStateChanged(XboxGameBarHotkeyWatcher sender, HotkeySetStateChangedArgs args)
    {
        if (args.HotkeySetDown) _control.TogglePlayPause();
    }

    private void OnLyricEffectSettingsChanged(object? sender, LyricRenderSettingsChangedEventArgs args)
    {
        _lyricBox.SetRenderSettings(args.Settings);
    }

    public void UpdateLyricViewSettings()
    {
        _lyricBox.Context.LineRollingEaseCalculator = new ElasticEaseRollingCalculator();
        AttachLyricEvents();
        _lyricBox.Context.LyricPaddingTopRatio = _setting.LyricPaddingTopRatio / 100f;
        _lyricBox.Context.Debug = _setting.LyricRendererDebugMode;
        _lyricBox.Context.LineRollingEaseCalculator = _setting.LineRollingCalculator switch
        {
            RollingCalculator.SinRollingCalculator => new SinRollingCalculator(),
            RollingCalculator.LyricifyRollingCalculator => new LyricifyRollingCalculator(),
            RollingCalculator.SyncRollingCalculator => new SyncRollingCalculator(),
            RollingCalculator.CircleEaseRollingCalculator => new CircleEaseRollingCalculator(),
            RollingCalculator.PerLineSpringRollingCalculator => new PerLineSpringRollingCalculator(),
            _ => new ElasticEaseRollingCalculator()
        };
        _lyricBox.Context.Effects.TransliterationScanning = _setting.LyricRenderTransliterationScanning;
        _lyricBox.Context.Effects.SimpleLineScanning = _setting.LyricRenderSimpleLineScanning;
        _lyricBox.Context.Effects.ScanStyle = _setting.LyricRenderScanStyle;
        _lyricBox.Context.PreferTypography.Font = _gameBarSettings.LyricFontFamily;
        _lyricBox.Context.LineSpacing = _gameBarSettings.LyricLineSpacing;
        _lyricBox.EnableTranslation = _gameBarSettings.EnableTranslation;
        _lyricBox.EnableTransliteration = _gameBarSettings.EnableTransliteration;
        _lyricBox.Context.CurrentLyricTime = 0;
        _lyricBox.Context.LyricWidthRatio = 1;
        _lyricBox.ChangeRenderColor(GetIdleBrush().Color, GetAccentBrush().Color, Colors.Black);
        UpdateLyricSize();
    }

    private void AttachLyricEvents()
    {
        if (_lyricEventsRegistered)
            return;

        _lyricBox.OnBeforeRender += LyricBox_OnBeforeRender;
        _lyricBox.OnLyricLineClicked += LyricView_OnRequestSeek;
        _lyricEventsRegistered = true;
    }

    private void DetachLyricEvents()
    {
        if (!_lyricEventsRegistered)
            return;

        _lyricBox.OnBeforeRender -= LyricBox_OnBeforeRender;
        _lyricBox.OnLyricLineClicked -= LyricView_OnRequestSeek;
        _lyricEventsRegistered = false;
    }

    private readonly LyricClock _lyricClock = new();
    private readonly LyricTrackGuard _lyricTrackGuard = new();

    private void LyricBox_OnBeforeRender(LyricRenderView view)
    {
        _lyricBox.Context.IsPlaying = _state.IsPlaying;
        if (_lyricTrackGuard.Holds(_state.NowPlayingProviderItem, Stopwatch.GetTimestamp())) return;
        var node = _player.PrimaryAudioInputNode;
        if (node == null) return;
        var seek = _positionChangedBySeeking;
        var position = _lyricClock.Next(node, node.Position.TotalMilliseconds,
            _player.GlobalPlaybackStatus == PlaybackStatus.Playing, 1, seek);
        if (position < _lyricBox.Context.CurrentLyricTime)
        {
            _lyricBox.Context.CurrentLyricTime = position;
            _lyricBox.ReflowTime(0);
        }
        else
        {
            _lyricBox.Context.CurrentLyricTime = position;
        }

        _lyricBox.Context.IsSeek = seek;
        _positionChangedBySeeking = false;
    }

    private void UpdateLyricSize()
    {
        if (!HasCurrentPlayItem()) return;
        var lyricSize = _gameBarSettings.LyricSize <= 0
            ? Math.Max(_widget.WindowBounds.Width / 20, 40)
            : _gameBarSettings.LyricSize;
        var translationSize = _gameBarSettings.TranslationSize > 0 ? _gameBarSettings.TranslationSize : lyricSize / 1.8;
        var romajiSize = _gameBarSettings.RomajiSize > 0 ? _gameBarSettings.RomajiSize : lyricSize / 2;

        _lyricBox.ChangeRenderFontSize((float)lyricSize, (float)translationSize, (float)romajiSize);
        _lyricBox.ChangeAlignment(_gameBarSettings.LyricAlignment switch
        {
            1 => TextAlignment.Center,
            2 => TextAlignment.Right,
            _ => TextAlignment.Left
        });
    }

    private async void LyricView_OnRequestSeek(RenderingLyricLine line)
    {
        await _control.SeekAsync(TimeSpan.FromMilliseconds(line.StartTime));
    }

    private void LoadLyrics()
    {
        if (_state.LyricInfo.PureLyricInfo is not HyALRCLyricInfo alrcLyricInfo)
            _lyricBox.SetLyricLines(LrcConverter.Convert(
                Utils.ConvertToALRC(_state.LyricInfo.Lyrics,
                    _player.PrimaryAudioInputNode?.Duration.TotalMilliseconds ?? 0),
                _state.LyricInfo.LyricMetadata,
                _state.LyricInfo.SongMetadata,
                _setting.OptimizeLyric,
                _setting.GetInterludeBarThresholdMs()));
        else
            _lyricBox.SetLyricLines(LrcConverter.Convert(
                alrcLyricInfo.ALRC,
                alrcLyricInfo.LyricMetadata,
                alrcLyricInfo.SongMetadata,
                _setting.OptimizeLyric,
                _setting.GetInterludeBarThresholdMs()));
        _lyricBox.ReflowTime(0);
        _lyricTrackGuard.Adopt(_state.NowPlayingProviderItem);
        _ = Dispatcher.RunAsync(
            CoreDispatcherPriority.Normal,
            () => { _lyricBox.Redesign((float)LyricView.ActualWidth, (float)LyricView.ActualHeight, LyricView.Dpi); });
    }

    private bool HasCurrentPlayItem()
    {
        return _state.NowPlayingProviderItem is not null
               || _state.NowPlayingSnapshot is not null
               || _playCore.CurrentSong is not null;
    }

    private SolidColorBrush GetAccentBrush()
    {
        return Resources["AccentBrush"]?.As<SolidColorBrush>();
    }

    private SolidColorBrush GetIdleBrush()
    {
        return Resources["IdleBrush"]?.As<SolidColorBrush>();
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        _widget.Close();
    }

    private void LyricView_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        _lyricBox.OnDoubleTapped(sender, e);
    }

    private void LyricView_Draw(ICanvasAnimatedControl sender, CanvasAnimatedDrawEventArgs args)
    {
        using var lyricSession = args.DrawingSession;
        _lyricBox.Draw(lyricSession, args.Timing);
    }

    private void LyricView_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        _lyricBox.LyricView_OnPointerExited(sender, e);
    }

    private void LyricView_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        _lyricBox.LyricView_OnPointerMoved(sender, e);
    }

    private void LyricView_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        _lyricBox.LyricView_OnPointerPressed(sender, e);
    }

    private void LyricView_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        _lyricBox.LyricView_PointerReleased(sender, e);
    }

    private void LyricView_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        _lyricBox.LyricView_OnPointerWheelChanged(sender, e);
    }

    private void LyricView_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        _lyricBox.Redesign((float)e.NewSize.Width, (float)e.NewSize.Height, LyricView.Dpi);
    }

    private void Page_Unloaded(object sender, RoutedEventArgs e)
    {
        UnregisterEvents();
    }
}
