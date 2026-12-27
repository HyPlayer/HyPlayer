using System;
using System.Linq;
using Windows.Devices.Input;
using Windows.Foundation;
using Windows.UI.Text;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Animation;
using HyPlayer.Domain;

namespace HyPlayer.Shell.ExpandedPlayer;

public sealed partial class ExpandedPlayer
{
    private readonly DispatcherTimer _boundlessHideTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private bool _boundlessExpanded;
    private bool _overSongInfo;
    private bool _overProgress;

    private bool HasBoundlessCover => _canvasState.BoundlessMode && _windowMode != ExpandedWindowMode.LyricOnly;

    private void InitializeBoundlessControls()
    {
        _boundlessHideTimer.Tick += OnBoundlessHideTick;
        EdgeProgress.DockToBottom();
        EdgeProgress.AddHandler(PointerMovedEvent, new PointerEventHandler(EdgeProgress_PointerMoved), true);
        EdgeProgress.ValueDragging += ShowSeekPreview;
        EdgeProgress.ValueCommitted += value =>
        {
            ViewModel.SeekToFraction(value);
            if (!_overProgress) SeekPreview.Visibility = Visibility.Collapsed;
        };
    }

    private string DetailSeparator(string? artist, string? album) =>
        string.IsNullOrWhiteSpace(artist) || string.IsNullOrWhiteSpace(album) ? string.Empty : "·";

    private void ApplyControlVisibility()
    {
        var (compact, showEdge, showInline) = BoundlessLayout.Controls(
            HasBoundlessCover, _appleControlsActive, _boundlessExpanded, _isImmersive);
        ApplePlaybackControls?.Visibility = showInline ? Visibility.Visible : Visibility.Collapsed;
        BoundlessSeek.Visibility = ExpandControlsHint.Visibility = showEdge
            ? Visibility.Visible : Visibility.Collapsed;
        if (BoundlessSeek.Visibility == Visibility.Collapsed)
        {
            _overProgress = false;
            SeekPreview.Visibility = Visibility.Collapsed;
        }

        TextBlockSongTitle.FontSize = compact ? 28 : 46;
        TextBlockSongTitle.FontWeight = compact ? FontWeights.SemiBold : FontWeights.Bold;
        TextBlockSongTitle.IsTextSelectionEnabled = !HasBoundlessCover;
        SongTitleScrollView.Margin = new Thickness(0, 0, compact ? 36 : 0, 0);
        SingerHyperlinkBtn.FontSize = AlbumHyperlinkBtn.FontSize = compact ? 15 : 20;
        SongDetails.Opacity = compact ? 0.7 : 1;
        SongDetails.HorizontalSpacing = compact ? 6 : 12;
        SongDetailsSeparator.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;
        UpdateExpandHint();
    }

    private void ResetBoundlessControls()
    {
        _boundlessHideTimer.Stop();
        _boundlessExpanded = false;
        _overSongInfo = false;
    }

    private void SetBoundlessControlsExpanded(bool expanded)
    {
        if (!HasBoundlessCover || _isImmersive || _boundlessExpanded == expanded || EdgeProgress.IsDragging) return;
        var before = SongInfo.TransformToVisual(PageContainer).TransformPoint(new Point());
        var oldSize = TextBlockSongTitle.FontSize;
        var shadeStart = CoverShadeStart.Offset;
        var shadeMiddle = CoverShadeMiddle.Offset;
        _leftPanelShiftStoryboard?.Stop();
        _boundlessExpanded = expanded;
        ApplyControlVisibility();
        RestartBoundlessTimer();
        UpdateLayout();
        UpdateMoreButtonPlacement();
        if (expanded) FadeTo(ApplePlaybackControls, 1, _uiSettings.ExpandAnimation ? 320 : 0);
        if (!_uiSettings.ExpandAnimation) return;

        // Keep the cover and lyrics fixed while the metadata moves to its new baseline.
        var after = SongInfo.TransformToVisual(PageContainer).TransformPoint(new Point());
        var storyboard = new Storyboard();
        AddTransition(CoverShadeStart, "Offset", shadeStart, CoverShadeStart.Offset);
        AddTransition(CoverShadeMiddle, "Offset", shadeMiddle, CoverShadeMiddle.Offset);
        AddTransition(LeftPanelTransform, "TranslateY", before.Y - after.Y, 0);
        AddTransition(BoundlessTitleScale, "ScaleX", oldSize / TextBlockSongTitle.FontSize, 1);
        AddTransition(BoundlessTitleScale, "ScaleY", oldSize / TextBlockSongTitle.FontSize, 1);
        _leftPanelShiftStoryboard = storyboard;
        storyboard.Begin();

        void AddTransition(DependencyObject target, string property, double from, double to)
        {
            var animation = new DoubleAnimation
            {
                From = from,
                To = to,
                FillBehavior = FillBehavior.Stop,
                EnableDependentAnimation = target is GradientStop,
                Duration = TimeSpan.FromMilliseconds(350),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            Storyboard.SetTarget(animation, target);
            Storyboard.SetTargetProperty(animation, property);
            storyboard.Children.Add(animation);
        }
    }

    private void RestartBoundlessTimer()
    {
        _boundlessHideTimer.Stop();
        if (_boundlessExpanded && !_overSongInfo) _boundlessHideTimer.Start();
    }

    private void OnBoundlessHideTick(object sender, object e)
    {
        if (_overSongInfo || ApplePlaybackControls?.IsInteracting == true || MoreBtn.Flyout.IsOpen ||
            VisualTreeHelper.GetOpenPopups(Window.Current).Any(popup => popup.IsLightDismissEnabled)) return;
        SetBoundlessControlsExpanded(false);
    }

    private void SongInfo_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (!HasBoundlessCover || e.Pointer.PointerDeviceType != PointerDeviceType.Mouse) return;
        _overSongInfo = true;
        RestartBoundlessTimer();
        UpdateExpandHint();
    }

    private void SongInfo_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (e.Pointer.PointerDeviceType == PointerDeviceType.Mouse) _overSongInfo = false;
        RestartBoundlessTimer();
        UpdateExpandHint();
    }

    private void SongInfo_KeyDown(object sender, KeyRoutedEventArgs e) => RestartBoundlessTimer();

    private void UpdateExpandHint() => ExpandControlsHint.Opacity = _overSongInfo ? 1 : 0;

    private void EdgeProgress_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        _overProgress = true;
        EdgeProgress_PointerMoved(sender, e);
    }

    private void EdgeProgress_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (EdgeProgress.IsDragging || EdgeProgress.ActualWidth <= 0) return;
        ShowSeekPreview(Math.Clamp(e.GetCurrentPoint(EdgeProgress).Position.X / EdgeProgress.ActualWidth, 0, 1));
    }

    private void EdgeProgress_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        _overProgress = false;
        if (!EdgeProgress.IsDragging) SeekPreview.Visibility = Visibility.Collapsed;
    }

    private void ShowSeekPreview(double fraction)
    {
        SeekPreviewTime.Text = ExpandedPlaybackControls.FormatTime((long)(fraction * ViewModel.DurationMilliseconds / 1000));
        SeekPreview.Visibility = Visibility.Visible;
        var width = EdgeProgress.ActualWidth;
        var label = SeekPreview.ActualWidth > 0 ? SeekPreview.ActualWidth : 70;
        SeekPreviewOffset.X = Math.Clamp(fraction * width - label / 2, 0, Math.Max(0, width - label));
    }
}
