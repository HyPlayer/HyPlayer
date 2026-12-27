using HyPlayer.LyricRenderer.Abstraction;
using HyPlayer.LyricRenderer.Abstraction.Render;
using HyPlayer.LyricRenderer.Animator;
using HyPlayer.LyricRenderer.Animator.EaseFunctions;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.UI;
using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Linq;
using Windows.Foundation;
using Windows.UI;
using System.Threading;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media.Animation;

//https://go.microsoft.com/fwlink/?LinkId=234236 上介绍了“用户控件”项模板

namespace HyPlayer.LyricRenderer
{
    [Flags]
    public enum LyricFrameActivity
    {
        None = 0,
        LineChange = 1,
        Layout = 2,
        BlurCache = 4,
        Seek = 8
    }

    public sealed class LyricRenderView
    {
        private const int BlurCacheBuildsPerFrame = 3;
        private readonly LyricTimeline _timeline = new();
        private readonly LyricLayoutQueue _layouts;
        private readonly ScrollingLyricPresentation _presentation;

        public RenderContext Context { get; } = new();

        public LyricRenderView()
        {
            _layouts = new LyricLayoutQueue(Context);
            _presentation = new ScrollingLyricPresentation(Context);
        }

        public LyricFrameActivity LastFrameActivity { get; private set; }
        private readonly object _frameGate = new();
        private readonly object _mutationGate = new();
        private readonly ConcurrentQueue<Action> _pendingMutations = new();
        private volatile bool _queueRenderUpdates;
        private bool _resourcesReleased;
        private int _renderThreadId;

        public void EnableRenderThreadUpdates() => _queueRenderUpdates = true;

        private void Mutate(Action action)
        {
            var onRenderThread = Volatile.Read(ref _renderThreadId) == Environment.CurrentManagedThreadId;
            var queued = false;
            lock (_mutationGate)
            {
                if (_resourcesReleased) return;
                if (_queueRenderUpdates && !onRenderThread)
                {
                    _pendingMutations.Enqueue(action);
                    queued = true;
                }
            }
            if (!queued)
            {
                lock (_frameGate)
                {
                    if (!_resourcesReleased) action();
                }
            }
            if (!onRenderThread) OnChanged?.Invoke();
        }

        // Called after the canvas stops; also serializes against a final in-flight frame.
        public void ReleaseResources()
        {
            lock (_frameGate)
            {
                lock (_mutationGate)
                {
                    if (_resourcesReleased) return;
                    _resourcesReleased = true;
                    while (_pendingMutations.TryDequeue(out var mutation)) mutation();
                    ClearCore();
                    _pendingSettings = null;
                }
            }
        }

        private const float Epsilon = 0.001f;

        public delegate void BeforeRenderDelegate(LyricRenderView view);

        public event BeforeRenderDelegate OnBeforeRender;

        public delegate void LyricLineClickedDelegate(RenderingLyricLine line);

        public event LyricLineClickedDelegate OnLyricLineClicked;

        public event Action OnChanged;

        public bool NeedsFrames
        {
            get
            {
                if (!_pendingMutations.IsEmpty) return true;
                if (_initializing || Context.ViewHeight == 0 || Context.ViewWidth == 0) return false;
                return Volatile.Read(ref _pendingSettings) is not null || _isTypographyChanged ||
                       _needRecalculateSize || _forceScrollReset || _presentation.NeedsFrames || _previewSettling ||
                       _layouts.HasPending || _layoutRequestPending || _needRealign ||
                       _layoutRequestSerial != _layoutSeenSerial;
            }
        }

        private readonly CustomCircleEase _circleEase = new() { EasingMode = EasingMode.EaseOut };

        private LyricRenderSettings? _pendingSettings;

        /// <summary>Queues immutable numeric settings for the next render frame.</summary>
        /// <param name="settings">The line and highlight settings snapshots.</param>
        public void SetRenderSettings(LyricRenderSettings settings)
        {
            ArgumentNullException.ThrowIfNull(settings);
            Interlocked.Exchange(ref _pendingSettings, settings);
            OnChanged?.Invoke();
        }

        private bool _pointerPressed;
        private bool _jumpedLyrics = false;
        private double? _lastPointerPressedYValue;

        public bool EnableTranslation
        {
            get => Context.EnableTranslation;
            set
            {
                Mutate(() =>
                {
                    if (Context.EnableTranslation == value) return;
                    Context.EnableTranslation = value;
                    _isTypographyChanged = true;
                    _needRecalculate = true;
                });
            }
        }

        public bool EnableTransliteration
        {
            get => Context.EnableTransliteration;
            set
            {
                Mutate(() =>
                {
                    if (Context.EnableTransliteration == value) return;
                    Context.EnableTransliteration = value;
                    _isTypographyChanged = true;
                    _needRecalculate = true;
                });
            }
        }

        public bool HasJumpedLyrics
        {
            get => _jumpedLyrics;
        }


        private bool _isTypographyChanged = true;

        public void ChangeRenderColor(Color idleColor, Color focusingColor, Color? shadowColor = null)
        {
            Mutate(() => ChangeRenderColorCore(idleColor, focusingColor, shadowColor));
        }

        private void ChangeRenderColorCore(Color idleColor, Color focusingColor, Color? shadowColor = null)
        {
            // Only idle layers bake their color into the text layout's images.
            _isTypographyChanged |= Context.PreferTypography.IdleColor != idleColor;
            Context.PreferTypography.IdleColor = idleColor;
            Context.PreferTypography.FocusingColor = focusingColor;
            Context.PreferTypography.ShadowColor = shadowColor ?? focusingColor;
        }

        public void ChangeRenderFontSize(
            float lyricSize,
            float translationSize,
            float transliterationSize,
            float sublineLyricSize = 0,
            float sublineTranslationSize = 0,
            float sublineTransliterationSize = 0)
        {
            Mutate(() => ChangeRenderFontSizeCore(lyricSize, translationSize, transliterationSize, sublineLyricSize, sublineTranslationSize, sublineTransliterationSize));
        }

        private void ChangeRenderFontSizeCore(
            float lyricSize,
            float translationSize,
            float transliterationSize,
            float sublineLyricSize = 0,
            float sublineTranslationSize = 0,
            float sublineTransliterationSize = 0)
        {
            if (sublineLyricSize <= 0) sublineLyricSize = lyricSize / 2;
            if (sublineTranslationSize <= 0) sublineTranslationSize = translationSize / 2;
            if (sublineTransliterationSize <= 0) sublineTransliterationSize = transliterationSize / 2;
            var sizes = new LyricFontSizes(lyricSize, translationSize, transliterationSize, sublineLyricSize,
                sublineTranslationSize, sublineTransliterationSize);
            if (sizes == (_requestedFontSizes ?? AppliedFontSizes())) return;
            _requestedFontSizes = sizes;
            if (_layoutEverApplied)
            {
                _layoutRequestSerial++;
                return;
            }

            ApplyFontSizes(sizes);
            _isTypographyChanged = true;
        }

        private void ApplyFontSizes(LyricFontSizes sizes)
        {
            Context.PreferTypography.LyricFontSize = sizes.Lyric;
            Context.PreferTypography.TranslationFontSize = sizes.Translation;
            Context.PreferTypography.TransliterationFontSize = sizes.Transliteration;
            Context.SublineTypography.LyricFontSize = sizes.SublineLyric;
            Context.SublineTypography.TranslationFontSize = sizes.SublineTranslation;
            Context.SublineTypography.TransliterationFontSize = sizes.SublineTransliteration;
        }

        private readonly record struct LyricFontSizes(float? Lyric, float? Translation, float? Transliteration,
            float? SublineLyric, float? SublineTranslation, float? SublineTransliteration);

        private LyricFontSizes AppliedFontSizes() => new(
            Context.PreferTypography.LyricFontSize,
            Context.PreferTypography.TranslationFontSize,
            Context.PreferTypography.TransliterationFontSize,
            Context.SublineTypography.LyricFontSize,
            Context.SublineTypography.TranslationFontSize,
            Context.SublineTypography.TransliterationFontSize);

        public void ChangeAlignment(TextAlignment alignment)
        {
            Mutate(() => ChangeAlignmentCore(alignment));
        }

        private void ChangeAlignmentCore(TextAlignment alignment)
        {
            if (Context.PreferTypography.Alignment == alignment) return;
            Context.PreferTypography.Alignment = alignment;
            _isTypographyChanged = true;
            _needRecalculateSize = true;
        }

        public void ChangeLineSpacing(int spacing)
        {
            Mutate(() =>
            {
                if (Context.LineSpacing == spacing) return;
                Context.LineSpacing = spacing;
                _needRecalculate = true;
                _presentation.InvalidateLayout();
            });
        }

        public void ChangeBeatPerMinute(float beatPerMinute)
        {
            Mutate(() => ChangeBeatPerMinuteCore(beatPerMinute));
        }

        private void ChangeBeatPerMinuteCore(float beatPerMinute)
        {
            Context.BeatPerMinute = beatPerMinute;
            _isTypographyChanged = true;
        }

        public void ReflowTime(long time)
        {
            Mutate(() => ReflowTimeCore(time));
        }

        private void ReflowTimeCore(long time)
        {
            _timeline.Reflow(time);
            _needRecalculate = true;
        }

        private bool _needRecalculate = false;
        private bool _needRecalculateSize = false;
        private bool _initializing = true;

        public void SetLyricLines(List<RenderingLyricLine> lines)
        {
            Mutate(() => SetLyricLinesCore(lines));
        }

        private void SetLyricLinesCore(List<RenderingLyricLine> lines)
        {
            _initializing = true;
            ClearCore();
            Context.LyricLines.AddRange(lines);
            for (var i = 0; i < lines.Count; i++) lines[i].RuntimeIndex = i;
            _timeline.Initialize(Context.LyricLines);
            _presentation.InitializeOffsets();

            _isTypographyChanged = true;
            _initializing = false;
        }

        public void Clear()
        {
            Mutate(() => ClearCore());
        }

        private void ClearCore()
        {
            foreach (var line in Context.LyricLines)
            {
                line.Dispose();
            }

            Context.LyricLines.Clear();
            Context.RenderingLyricLines.Clear();
            Context.RenderOffsets.Clear();
            Context.SnapshotRenderOffsets.Clear();
            Context.GlyphBuffers.Clear();
            _timeline.Clear();
            _presentation.Reset();
            Context.CurrentLyricLine = default!;
            Context.CurrentLyricLineIndex = 0;
            Context.PointerFocusingIndex = -1;
            Context.ScrollingDelta = 0;
            Context.IsScrolling = false;
            _previewSettling = false;
            _previewFocus = default;
            Context.PreviewFocus = 0;
            _needRecalculate = false;
            _needRecalculateSize = false;
            _isTypographyChanged = true;
            _layouts.Clear();
        }

        private const long LayoutQuietTicks = 120 * TimeSpan.TicksPerMillisecond;
        private const long LayoutRepeatTicks = 250 * TimeSpan.TicksPerMillisecond;

        private float _requestedWidth;
        private float _requestedDpi = 96;
        private LyricFontSizes? _requestedFontSizes;
        private int _layoutRequestSerial;
        private int _layoutSeenSerial;
        private bool _layoutRequestPending;
        private bool _layoutEverApplied;
        private bool _needRealign;
        private long _layoutRequestTick;
        private long _layoutAppliedTick;

        internal double LayoutBudgetMilliseconds { get; set; } = 8;

        internal int LayoutPassCount { get; private set; }

        private void UpdateLayoutRequest(bool force)
        {
            var tick = Context.RenderTick;
            if (_layoutRequestSerial != _layoutSeenSerial)
            {
                _layoutSeenSerial = _layoutRequestSerial;
                _layoutRequestTick = tick;
                _layoutRequestPending = true;
            }

            if (!_layoutRequestPending) return;
            if (!force && _layoutEverApplied && tick >= _layoutAppliedTick &&
                tick - _layoutRequestTick < LayoutQuietTicks &&
                tick - _layoutAppliedTick < LayoutRepeatTicks) return;
            _layoutRequestPending = false;
            _layoutEverApplied = true;
            _layoutAppliedTick = tick;
            var itemWidth = _requestedWidth * Context.LyricWidthRatio;
            var widthChanged = Context.ItemWidth != itemWidth;
            var typographyChanged = Context.Dpi != _requestedDpi;
            Context.ItemWidth = itemWidth;
            Context.Dpi = _requestedDpi;
            if (_requestedFontSizes is { } sizes && sizes != AppliedFontSizes())
            {
                ApplyFontSizes(sizes);
                typographyChanged = true;
            }

            if (!widthChanged && !typographyChanged) return;
            LayoutPassCount++;
            _layouts.Invalidate(typographyChanged);
        }

        public void Draw(CanvasDrawingSession session, CanvasTimingInformation timing)
        {
            lock (_frameGate)
            {
                if (_resourcesReleased) return;
                Volatile.Write(ref _renderThreadId, Environment.CurrentManagedThreadId);
                try
                {
                    while (_pendingMutations.TryDequeue(out var mutation)) mutation();
                    DrawCore(session, timing);
                }
                finally
                {
                    Volatile.Write(ref _renderThreadId, 0);
                }
            }
            RaiseScrollPreviewChanged();
        }

        private void DrawCore(CanvasDrawingSession session, CanvasTimingInformation timing)
        {
            try
            {
                Context.RenderTick = timing.TotalTime.Ticks;
                LastFrameActivity = LyricFrameActivity.None;
                if (_initializing || Context.ViewHeight == 0 || Context.ViewWidth == 0) return;
                OnBeforeRender?.Invoke(this);
                var prefetchStart = _layouts.HasPrefetch ? Stopwatch.GetTimestamp() : 0;
                if (Context.IsSeek) LastFrameActivity |= LyricFrameActivity.Seek;
                _presentation.BeginFrame();
                Context.BlurCacheBudget = BlurCacheBuildsPerFrame;
                if (Interlocked.Exchange(ref _pendingSettings, null) is { } pendingSettings)
                {
                    var inferChanged = Context.Settings.Focused.InferWords != pendingSettings.Focused.InferWords;
                    Context.Settings = pendingSettings;
                    // Only token inference changes the layout; numeric changes retain GPU resources.
                    _isTypographyChanged |= inferChanged;
                    _needRecalculate |= inferChanged;
                }
                // 鼠标滚轮时间 5 s 清零
                if ((Context.ScrollingDelta != 0 || (Context.IsScrolling && !_pointerPressed)) &&
                    Context.RenderTick - _lastWheelTime > 50000000 && (Context.IsPlaying || _forceScrollReset) || Context.IsSeek)
                {
                    // 缓动来一下吧
                    // 0.5 秒缓动到 0
                    Context.IsScrolling = false;
                    var progress = Context.PerLineMotion
                        ? 1
                        : Math.Clamp((Context.RenderTick - _lastWheelTime - 50000000) / 5000000.0, 0, 1);
                    Context.ScrollingDelta = (int)(Context.ScrollingDelta * _circleEase.Ease(1 - progress));
                    if (Math.Abs(progress - 1) < Epsilon || Context.IsSeek || Context.ScrollingDelta == 0)
                    {
                        _lastWheelTime = 0;
                        Context.ScrollingDelta = 0;
                        _forceScrollReset = false;
                        _scrollPreviewing = false;
                    }

                    _needRecalculate = true;
                }

                if (_scrollPreviewing && Context.ScrollingDelta == 0 && !Context.IsScrolling)
                {
                    _forceScrollReset = false;
                    _scrollPreviewing = false;
                }

                var previewTarget = _scrollPreviewing ? 1 : 0;
                Context.PreviewFocus = _previewFocus.Update(previewTarget, Context.RenderTick / TimeSpan.TicksPerMillisecond,
                    PreviewFadeMilliseconds, false);
                _previewSettling = Math.Abs(Context.PreviewFocus - previewTarget) > 0.001f;

                var keyframeProcessed = false;
                while (_timeline.TryTake(Context.CurrentLyricTime, out var key, out var targets))
                {
                    Context.CurrentKeyframe = key;
                    foreach (var line in targets) line.OnKeyFrame(session, Context);
                    keyframeProcessed = true;
                }

                if (keyframeProcessed) LastFrameActivity |= LyricFrameActivity.LineChange;

                var typographyChanged = _isTypographyChanged;
                UpdateLayoutRequest(typographyChanged);
                if (typographyChanged)
                {
                    _isTypographyChanged = false;
                    _layouts.Invalidate(typographyChanged: true);
                }

                if (_needRecalculateSize)
                {
                    _needRecalculateSize = false;
                    _layouts.Invalidate(typographyChanged: false);
                }

                if (_layouts.HasPending)
                {
                    LastFrameActivity |= LyricFrameActivity.Layout;
                    _presentation.PrepareLayouts(session, _layouts, LayoutBudgetMilliseconds);
                    _needRecalculate = true;
                }
                if (_needRealign)
                {
                    _needRealign = false;
                    _layouts.Realign();
                }

                if (_needRecalculate || keyframeProcessed)
                {
                    _needRecalculate = _presentation.Arrange(session, keyframeProcessed);
                    if (_layouts.UpdateWindow(session)) LastFrameActivity |= LyricFrameActivity.Layout;
                }

                foreach (var renderingLyricLine in Context.RenderingLyricLines)
                {
                    var offset = Context.RenderOffsets[renderingLyricLine.RuntimeIndex];
                    var doRender = renderingLyricLine.Render(session, offset, Context);
                    if (doRender == false) break;
                }

                if (Context.BlurCacheBudget < BlurCacheBuildsPerFrame) LastFrameActivity |= LyricFrameActivity.BlurCache;

                // Submit visible content first. Only spend spare layout time on one neighbour.
                if (prefetchStart != 0 && _layouts.HasPrefetch && LastFrameActivity == LyricFrameActivity.None &&
                    Context.IsPlaying && !Context.IsScrolling &&
                    Stopwatch.GetElapsedTime(prefetchStart).TotalMilliseconds < LayoutBudgetMilliseconds &&
                    _layouts.Prefetch(session))
                    LastFrameActivity |= LyricFrameActivity.Layout;

                if (Context.Debug)
                {
                    session.DrawText($"绘制时间: {timing.ElapsedTime}", 0, 0, Colors.Yellow);
                    session.DrawText($"滚动偏移: {Context.ScrollingDelta}", 0, 15, Colors.Yellow);
                    session.DrawText($"歌词时间: {Context.CurrentLyricTime}", 0, 30, Colors.Yellow);
                    session.DrawText($"绘制行数: {Context.RenderingLyricLines.Count}", 0, 45, Colors.Yellow);
                    session.DrawText($"英寸点数: {Context.Dpi}", 0, 60, Colors.Yellow);
                    // 绘制绘制边框
                    session.DrawRectangle(0, 0, Context.ViewWidth, Context.ViewHeight, Colors.Red, 5);
                }

            }
            catch (Exception error)
            {
                System.Diagnostics.Debug.WriteLine($"Lyric frame failed (0x{error.HResult:X8}).");
            }
        }

        public void Redesign(float width, float height, float dpi)
        {
            Mutate(() => RedesignCore(width, height, dpi));
        }

        private void RedesignCore(float width, float height, float dpi)
        {
            if (Context.ViewHeight != height)
            {
                Context.ViewHeight = height;
                _needRecalculate = true;
                _presentation.InvalidateLayout();
            }

            if (Context.ViewWidth != width)
            {
                Context.ViewWidth = width;
                _needRealign = true;
            }

            if (_requestedWidth == width && _requestedDpi == dpi &&
                Context.ItemWidth == width * Context.LyricWidthRatio && Context.Dpi == dpi) return;
            _requestedWidth = width;
            _requestedDpi = dpi;
            _layoutRequestSerial++;
        }


        private long _lastWheelTime;
        private bool _forceScrollReset;
        private bool _previewSettling;
        private LyricScalarTransition _previewFocus;
        private const float PreviewFadeMilliseconds = 250;
        private volatile bool _scrollPreviewing;
        private int _scrollPreviewNotified;

        public event Action ScrollPreviewChanged;

        public bool IsScrollPreviewing => _scrollPreviewing;

        public float RenderOriginX { get; set; }

        public float RenderOriginY { get; set; }

        private void RaiseScrollPreviewChanged()
        {
            var previewing = _scrollPreviewing ? 1 : 0;
            if (Interlocked.Exchange(ref _scrollPreviewNotified, previewing) != previewing)
                ScrollPreviewChanged?.Invoke();
        }

        public void ResetScrolling()
        {
            lock (_frameGate)
            {
                if (_resourcesReleased || !_scrollPreviewing) return;
                _pointerPressed = false;
                _lastPointerPressedYValue = null;
                _lastWheelTime = Context.RenderTick - 50000000;
                _forceScrollReset = true;
                _needRecalculate = true;
            }
            OnChanged?.Invoke();
        }

        public void CancelScrolling()
        {
            if (!_scrollPreviewing) return;
            lock (_frameGate)
            {
                if (_resourcesReleased) return;
                Context.ScrollingDelta = 0;
                Context.IsScrolling = false;
                _lastWheelTime = 0;
                _forceScrollReset = false;
                _scrollPreviewing = false;
                _needRecalculate = true;
            }
            RaiseScrollPreviewChanged();
        }

        private bool IsPointInLine(int index, Point point)
        {
            if ((uint)index >= (uint)Context.RenderOffsets.Count || index >= Context.LyricLines.Count) return false;
            var offset = Context.RenderOffsets[index];
            var line = Context.LyricLines[index];
            var x = point.X - RenderOriginX;
            var y = point.Y - RenderOriginY;
            return y >= offset.Y && y <= offset.Y + line.RenderingHeight &&
                   x >= offset.X && x <= offset.X + line.RenderingWidth;
        }

        internal int FindLineAt(Point point)
        {
            var y = point.Y - RenderOriginY;
            var low = 0;
            var high = Math.Min(Context.RenderOffsets.Count, Context.LyricLines.Count) - 1;
            while (low <= high)
            {
                var mid = (low + high) / 2;
                var top = Context.RenderOffsets[mid].Y;
                if (y < top) high = mid - 1;
                else if (y > top + Context.LyricLines[mid].RenderingHeight) low = mid + 1;
                else return IsPointInLine(mid, point) ? mid : -1;
            }

            return -1;
        }

        public void LyricView_OnPointerWheelChanged(object sender, PointerRoutedEventArgs e)
        {
            ScrollBy(e.GetCurrentPoint((UIElement)sender).Properties.MouseWheelDelta);
        }

        internal void ScrollBy(int delta)
        {
            lock (_frameGate)
            {
                if (!_resourcesReleased) ScrollByCore(delta);
            }
            RaiseScrollPreviewChanged();
            OnChanged?.Invoke();
        }

        private void ScrollByCore(int delta)
        {
            double before = 0;
            double after = 0;
            for (var index = 0; index < Context.LyricLines.Count; index++)
            {
                var height = Context.LyricLines[index].RenderingHeight + Context.LineSpacing;
                if (index < Context.CurrentLyricLineIndex) before += height;
                else after += height;
            }
            var min = -(long)after;
            var max = (long)before;
            Context.ScrollingDelta = Math.Clamp(Context.ScrollingDelta + delta, min, max); //限制滚动范围
            Context.IsScrolling = true;
            _lastWheelTime = Context.RenderTick;
            _forceScrollReset = false;
            _needRecalculate = true;
            _scrollPreviewing = true;
        }


        public void LyricView_OnPointerMoved(object sender, PointerRoutedEventArgs e)
        {
            lock (_frameGate)
            {
                if (!_resourcesReleased) LyricView_OnPointerMovedCore(sender, e);
            }
            RaiseScrollPreviewChanged();
            OnChanged?.Invoke();
        }

        private void LyricView_OnPointerMovedCore(object sender, PointerRoutedEventArgs e)
        {
            // 指针事件
            // 获取在指针范围的行（二分法查找）
            if (e.Pointer.PointerDeviceType == Windows.Devices.Input.PointerDeviceType.Mouse)
            {
                var focusingLine = FindLineAt(e.GetCurrentPoint((UIElement)sender).Position);
                if (Context.PointerFocusingIndex == focusingLine) return;
                if (Context.PointerFocusingIndex != -1 && Context.LyricLines.Count > Context.PointerFocusingIndex)
                    Context.LyricLines[Context.PointerFocusingIndex].GoToReactionState(ReactionState.Leave, Context);
                if (focusingLine != -1)
                    Context.LyricLines[focusingLine].GoToReactionState(ReactionState.Enter, Context);
                Context.PointerFocusingIndex = focusingLine;
            }
            else if (_pointerPressed == true && _lastPointerPressedYValue != null)
            {
                var yValue = e.GetCurrentPoint((UIElement)sender).Position.Y;
                var delta = (long)(yValue - _lastPointerPressedYValue);
                if (Math.Abs(delta) > 20)
                {
                    _lastPointerPressedYValue = yValue;
                    return;
                }

                var min = -(long)Context.LyricLines.Where(p => p.StartTime > Context.CurrentLyricTime)
                    .Sum(p => p.RenderingHeight);
                var max = (long)Context.LyricLines.Where(p => p.EndTime < Context.CurrentLyricTime)
                    .Sum(p => p.RenderingHeight);
                Context.ScrollingDelta = Math.Clamp(Context.ScrollingDelta + 2 * delta, min, max); //限制滚动范围
                //Debug.WriteLine(Context.ScrollingDelta);
                Context.IsScrolling = true;
                _lastWheelTime = Context.RenderTick;
                _forceScrollReset = false;
                _needRecalculate = true;
                _lastPointerPressedYValue = yValue;
                _scrollPreviewing = true;
            }
            else if (_lastPointerPressedYValue == null)
            {
                _lastPointerPressedYValue = e.GetCurrentPoint((UIElement)sender).Position.Y;
            }
        }

        public void LyricView_OnPointerExited(object sender, PointerRoutedEventArgs e)
        {
            lock (_frameGate)
            {
                if (!_resourcesReleased) LyricView_OnPointerExitedCore(sender, e);
            }
            OnChanged?.Invoke();
        }

        private void LyricView_OnPointerExitedCore(object sender, PointerRoutedEventArgs e)
        {
            if (Context.PointerFocusingIndex != -1 && Context.LyricLines.Count > Context.PointerFocusingIndex)
                Context.LyricLines[Context.PointerFocusingIndex].GoToReactionState(ReactionState.Leave, Context);
            Context.PointerFocusingIndex = -1;
            _pointerPressed = false;
            _lastPointerPressedYValue = null;
        }


        public void LyricView_OnPointerPressed(object sender, PointerRoutedEventArgs e)
        {
            lock (_frameGate)
            {
                if (!_resourcesReleased) LyricView_OnPointerPressedCore(sender, e);
            }
        }

        private void LyricView_OnPointerPressedCore(object sender, PointerRoutedEventArgs e)
        {
            _pointerPressed = true;
        }

        public void LyricView_PointerReleased(object sender, PointerRoutedEventArgs e)
        {
            lock (_frameGate)
            {
                if (!_resourcesReleased) LyricView_PointerReleasedCore(sender, e);
            }
        }

        private void LyricView_PointerReleasedCore(object sender, PointerRoutedEventArgs e)
        {
            _pointerPressed = false;
            _lastPointerPressedYValue = null;
        }

        public void OnDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
        {
            RenderingLyricLine? clicked;
            lock (_frameGate)
            {
                if (_resourcesReleased) return;
                clicked = OnDoubleTappedCore(sender, e);
            }
            RaiseScrollPreviewChanged();
            OnChanged?.Invoke();
            // Navigation can unload the canvas and join its game loop. Do not
            // hold the frame gate while invoking application callbacks.
            if (clicked is not null) OnLyricLineClicked?.Invoke(clicked);
        }

        private RenderingLyricLine? OnDoubleTappedCore(object sender, DoubleTappedRoutedEventArgs e)
        {
            RenderingLyricLine? clicked = null;
            var position = e.GetPosition((UIElement)sender);
            for (var renderOffsetsKey = 0; renderOffsetsKey < Context.RenderOffsets.Count; renderOffsetsKey++)
            {
                if (Context.LyricLines[renderOffsetsKey].Hidden)
                    continue;
                if (IsPointInLine(renderOffsetsKey, position))
                {
                    Context.LyricLines[renderOffsetsKey].GoToReactionState(ReactionState.Press, Context);
                    clicked = Context.LyricLines[renderOffsetsKey];
                    _jumpedLyrics = true;
                    break;
                }
            }

            Context.ScrollingDelta = 0;
            _pointerPressed = true;
            _scrollPreviewing = false;
            return clicked;
        }

        private void LyricView_Tapped(object sender, TappedRoutedEventArgs e)
        {
            _jumpedLyrics = false;
        }
    }
}
