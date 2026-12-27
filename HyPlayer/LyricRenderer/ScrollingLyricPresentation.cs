using HyPlayer.LyricRenderer.Abstraction;
using HyPlayer.LyricRenderer.Abstraction.Render;
using HyPlayer.LyricRenderer.Animator;
using HyPlayer.LyricRenderer.Animator.EaseFunctions;
using HyPlayer.LyricRenderer.RollingCalculators;
using Microsoft.Graphics.Canvas;
using System;
using System.Collections.Generic;
using Windows.UI;
using Windows.UI.Xaml.Media.Animation;

namespace HyPlayer.LyricRenderer
{
    /// <summary>Owns list anchoring, motion and the visible draw order for one view.</summary>
    internal sealed class ScrollingLyricPresentation(RenderContext context)
    {
        private const float Epsilon = 0.001f;
        private readonly RenderContext Context = context;
        private readonly List<RenderingLyricLine> _groupRoots = [];
        private bool _scrollSettling;
        private bool _continueMotion;

        internal bool NeedsFrames => _scrollSettling || _springMoving;

        internal void Reset()
        {
            _groupRoots.Clear();
            _scrollSettling = _springMoving = _continueMotion = false;
            _springSnap = true;
            _layoutMoved = false;
            _velocityTime = double.NaN;
            _clockValid = _lyricJumped = false;
            _lyricRate = 1;
        }

        internal void InitializeOffsets()
        {
            var y = Context.ViewHeight * Context.LyricPaddingTopRatio;
            foreach (var line in Context.LyricLines)
            {
                if (_groupRoots.Count == 0 || _groupRoots[^1].GroupIndex != line.GroupIndex)
                    _groupRoots.Add(line);
                Context.RenderOffsets.Add(new LineRenderOffset { X = 4, Y = y });
                Context.SnapshotRenderOffsets.Add(new LineRenderOffset());
                y += line.RenderingHeight + Context.LineSpacing;
            }
        }

        internal void InvalidateLayout() => _layoutMoved = true;

        internal void PrepareLayouts(CanvasDrawingSession session, LyricLayoutQueue layouts, double budget)
        {
            if (!layouts.HasPending) return;
            var lines = Context.LyricLines;
            var count = lines.Count;
            if (count == 0) return;
            var center = FindCurrentGroup().RuntimeIndex;
            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            var origin = Context.LyricPaddingTopRatio * Context.ViewHeight;
            // A distant spring jump can start one screen away from its target.
            // Measure this corridor before arranging, otherwise zero-height rows
            // get stacked into the viewport and all request full drawing resources.
            var travel = layouts.IsVirtualizing && Context.PerLineMotion ? Context.ViewHeight : 0f;
            var preview = layouts.IsVirtualizing ? (float)Context.ScrollingDelta : 0f;
            var bottom = Context.ViewHeight + travel - Math.Min(0, preview);
            var top = -travel - Math.Max(0, preview);
            var below = origin;
            var above = origin;
            var belowKnown = true;
            var aboveKnown = true;
            var exhausted = false;
            for (var distance = 0; distance < count && layouts.HasPending; distance++)
            {
                var index = center + distance;
                if (index < count)
                {
                    var line = lines[index];
                    var required = line.Rendering || belowKnown && below <= Context.ViewHeight;
                    if (layouts.IsPending(index) && (required || !exhausted || belowKnown && below <= bottom))
                    {
                        layouts.Measure(session, index, required);
                        exhausted = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds >= budget;
                    }

                    if (layouts.IsPending(index)) belowKnown = false;
                    else if (!line.Hidden) below += line.RenderingHeight + Context.LineSpacing;
                }

                index = center - distance - 1;
                if (index < 0) continue;
                var previous = lines[index];
                var needed = previous.Rendering || aboveKnown && above > 0;
                if (layouts.IsPending(index) && (needed || !exhausted || aboveKnown && above > top))
                {
                    layouts.Measure(session, index, needed);
                    exhausted = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds >= budget;
                }

                if (layouts.IsPending(index)) aboveKnown = false;
                else if (!previous.Hidden) above -= previous.RenderingHeight + Context.LineSpacing;
            }

            InvalidateLayout();
        }

        internal void BeginFrame()
        {
            Context.PerLineMotion = Context.LineRollingEaseCalculator is PerLineSpringRollingCalculator;
            if (Context.PerLineMotion) TrackLyricClock();
        }

        // Positions do not change between keyframes consumed within the same draw.
        private void CaptureMotion()
        {
            var sinceVelocity = Context.PreciseLyricTime - _velocityTime;
            var moving = sinceVelocity >= 0 && sinceVelocity <= OffsetVelocityWindowMilliseconds && !Context.IsSeek;
            Context.SnapshotLyricTime = moving ? _velocityTime : Context.CurrentKeyframe;
            for (var i = 0; i < Context.RenderOffsets.Count; i++)
            {
                Context.SnapshotRenderOffsets[i].Y = Context.RenderOffsets[i].Y;
                Context.SnapshotRenderOffsets[i].VelocityY = moving ? Context.RenderOffsets[i].VelocityY : 0;
            }
        }

        internal bool Arrange(CanvasDrawingSession session, bool keyframeProcessed)
        {
            if (keyframeProcessed) CaptureMotion();
            _continueMotion = false;
            if (Context.LineRollingEaseCalculator is PerLineSpringRollingCalculator spring)
                RecalculateSpringOffsets(spring, keyframeProcessed);
            else
                RecalculateRenderOffset(session);
            return _continueMotion;
        }

        private readonly CanvasTransition _scrollTranslation = new() {
            Duration = TimeSpan.FromSeconds(0.15),
            Easing = new CustomCircleEase { EasingMode = EasingMode.EaseOut } };


        private void RecalculateRenderOffset(CanvasDrawingSession session)
        {
            if (Context.LyricLines is { Count: <= 0 }) return;
            var currentGroup = FindCurrentGroup();
            Context.CurrentLyricLineIndex = currentGroup.RuntimeIndex;
            Context.CurrentLyricLine = Context.LyricLines[Context.CurrentLyricLineIndex];
            Context.RenderingLyricLines.Clear();
            var scrollOffset = _scrollTranslation.Animate(Context.RenderTick / TimeSpan.TicksPerMillisecond, Context.ScrollingDelta);
            _scrollSettling = Math.Abs(scrollOffset - Context.ScrollingDelta) > Epsilon;
            if (_scrollSettling) _continueMotion = true;
            var theoryRenderAfterPosition = Context.LyricPaddingTopRatio * Context.ViewHeight + scrollOffset;
            var theoryRenderBeforePosition = theoryRenderAfterPosition;
            var renderedAfterStartPosition = theoryRenderAfterPosition;
            var renderedBeforeStartPosition = theoryRenderAfterPosition;

            for (var i = Context.CurrentLyricLineIndex; i < Context.LyricLines.Count; i++)
            {
                var currentLine = Context.LyricLines[i];
                if (currentLine.Hidden || Context.CurrentKeyframe == 0)
                {
                    Context.RenderOffsets[currentLine.RuntimeIndex].Y = theoryRenderAfterPosition;
                }

                if (currentLine.Hidden)
                {
                    currentLine.Rendering = false;
                    continue;
                }

                if (renderedAfterStartPosition <= Context.ViewHeight && (Context.IsPlaying || !Context.IsScrolling) &&
                    !Context.IsSeek) // 在可视区域, 需要缓动
                    if (Math.Abs(theoryRenderAfterPosition - Context.RenderOffsets[currentLine.RuntimeIndex].Y) >
                        Epsilon)
                    {
                        renderedAfterStartPosition = Context.LineRollingEaseCalculator.CalculateCurrentY(
                            Context.SnapshotRenderOffsets[currentLine.RuntimeIndex].Y, theoryRenderAfterPosition,
                            currentLine, Context);
                        if (Context.Debug)
                        {
                            session.DrawText(renderedAfterStartPosition.ToString(), 0, renderedAfterStartPosition,
                                Colors.Green);
                        }

                        _continueMotion = true; // 滚动中, 下一帧继续渲染
                    }

                Context.RenderOffsets[currentLine.RuntimeIndex].Y = renderedAfterStartPosition;
                if (renderedAfterStartPosition + currentLine.RenderingHeight + Context.LineSpacing > 0 &&
                    renderedAfterStartPosition <= Context.ViewHeight)
                {
                    Context.RenderingLyricLines.Add(currentLine);
                    currentLine.Rendering = true;
                }
                else
                {
                    currentLine.Rendering = false;
                }
                theoryRenderAfterPosition += currentLine.RenderingHeight + Context.LineSpacing;
                renderedAfterStartPosition += currentLine.RenderingHeight + Context.LineSpacing;
            }

            // 算之前的
            for (var i = Context.CurrentLyricLineIndex - 1; i >= 0; i--)
            {
                var currentLine = Context.LyricLines[i];
                if (currentLine.Hidden || Context.CurrentKeyframe == 0)
                {
                    Context.RenderOffsets[currentLine.RuntimeIndex].Y = renderedBeforeStartPosition;
                    renderedBeforeStartPosition -= currentLine.Hidden ? 0 : currentLine.RenderingHeight;
                    theoryRenderBeforePosition -= currentLine.Hidden ? 0 : currentLine.RenderingHeight;
                }

                if (!currentLine.Hidden && Context.CurrentKeyframe != 0)
                {
                    // 行前也要算一下
                    renderedBeforeStartPosition -= currentLine.RenderingHeight + Context.LineSpacing;
                    theoryRenderBeforePosition -= currentLine.RenderingHeight + Context.LineSpacing;
                    if (renderedBeforeStartPosition + currentLine.RenderingHeight > 0) // 可见区域, 需要判断缓动
                    {
                        if (Math.Abs(Context.RenderOffsets[currentLine.RuntimeIndex].Y - theoryRenderBeforePosition) >
                            Epsilon &&
                            (Context.IsPlaying ||
                             !Context.IsScrolling)
                            && !Context.IsSeek)
                        {
                            renderedBeforeStartPosition = Context.LineRollingEaseCalculator.CalculateCurrentY(
                                Context.SnapshotRenderOffsets[currentLine.RuntimeIndex].Y, theoryRenderBeforePosition,
                                currentLine, Context);
                            if (Context.Debug)
                            {
                                session.DrawText(renderedBeforeStartPosition.ToString(), 0, renderedBeforeStartPosition,
                                    Colors.Green);
                            }

                            _continueMotion = true; // 滚动中, 下一帧继续渲染
                        }

                        if (renderedBeforeStartPosition + currentLine.RenderingHeight > 0 &&
                            renderedBeforeStartPosition < Context.ViewHeight)
                        {
                            currentLine.Rendering = true;
                            Context.RenderingLyricLines.Add(currentLine);
                        }
                        else
                        {
                            currentLine.Rendering = false;
                        }
                    }
                    else
                    {
                        currentLine.Rendering = false;
                    }
                }
                else
                {
                    if (currentLine.Hidden) currentLine.Rendering = false;
                    renderedBeforeStartPosition = theoryRenderBeforePosition;
                }


                Context.RenderOffsets[currentLine.RuntimeIndex].Y = renderedBeforeStartPosition;
            }

            TrackOffsetVelocities();
        }

        private const double OffsetVelocityWindowMilliseconds = 100;
        private float[] _velocityOffsets = [];
        private double _velocityTime = double.NaN;

        private void TrackOffsetVelocities()
        {
            var offsets = Context.RenderOffsets;
            if (_velocityOffsets.Length < offsets.Count) _velocityOffsets = new float[offsets.Count];
            var now = Context.PreciseLyricTime;
            var elapsed = now - _velocityTime;
            var valid = elapsed > 0 && elapsed <= OffsetVelocityWindowMilliseconds && !Context.IsSeek;
            for (var i = 0; i < offsets.Count; i++)
            {
                var y = offsets[i].Y;
                offsets[i].VelocityY = valid ? (float)((y - _velocityOffsets[i]) / elapsed) : 0;
                _velocityOffsets[i] = y;
            }

            _velocityTime = now;
        }

        private RenderingLyricLine FindCurrentGroup() => FindGroupAt(Context.CurrentLyricTime);

        private RenderingLyricLine FindGroupAt(long time)
        {
            RenderingLyricLine? active = null;
            RenderingLyricLine? future = null;
            foreach (var group in _groupRoots)
            {
                if (group.GroupStartTime <= time &&
                    time < group.GroupEndTime)
                {
                    if (active is null || group.GroupStartTime < active.GroupStartTime ||
                        group.GroupStartTime == active.GroupStartTime && group.GroupIndex < active.GroupIndex)
                        active = group;
                }
                else if (group.GroupStartTime >= time &&
                         (future is null || group.GroupStartTime < future.GroupStartTime ||
                          group.GroupStartTime == future.GroupStartTime && group.GroupIndex < future.GroupIndex))
                {
                    future = group;
                }
            }

            return active ?? future ?? _groupRoots[^1];
        }

        private const double OffscreenMargin = 96;

        private enum SpringEvent { Correction, Together, LineChange, Rebase, Follow, Release }

        private readonly LineSpringField _springField = new();
        private double[] _springGoals = [];
        private double[] _springPositions = [];
        private PerLineSpringRollingCalculator? _springOwner;
        private bool _springSnap = true;
        private bool _springMoving;
        private bool _layoutMoved;
        private int _springIndex;
        private double _springScroll;
        private bool _clockValid;
        private bool _lyricJumped;
        private long _clockTick;
        private double _clockLyric;
        private double _lyricRate = 1;

        private void TrackLyricClock()
        {
            var tick = Context.RenderTick;
            var lyric = Context.PreciseLyricTime;
            if (_clockValid)
            {
                var elapsedRender = (tick - _clockTick) / (double)TimeSpan.TicksPerMillisecond;
                var elapsedLyric = lyric - _clockLyric;
                if (Math.Abs(elapsedLyric) >= PerLineSpringRollingCalculator.LargeJumpMilliseconds)
                    _lyricJumped = true;
                if (Context.IsPlaying && elapsedRender is > 1 and < 250 && elapsedLyric > 0 &&
                    elapsedLyric < elapsedRender * 4.5)
                    _lyricRate += (Math.Clamp(elapsedLyric / elapsedRender, 0.25, 4) - _lyricRate) * 0.1;
            }

            _clockValid = true;
            _clockTick = tick;
            _clockLyric = lyric;
        }

        private double SecondsUntilNextLineChange(RenderingLyricLine current)
        {
            var now = Context.PreciseLyricTime;
            var probe = Context.CurrentLyricTime;
            for (var attempt = 0; attempt < 4; attempt++)
            {
                var next = long.MaxValue;
                foreach (var group in _groupRoots)
                {
                    if (group.GroupStartTime > probe && group.GroupStartTime < next) next = group.GroupStartTime;
                    if (group.GroupEndTime > probe && group.GroupEndTime < next) next = group.GroupEndTime;
                }

                if (next == long.MaxValue) return double.PositiveInfinity;
                probe = next;
                if (!ReferenceEquals(FindGroupAt(next), current)) break;
            }

            return Math.Max(0, (probe - now) / 1000 / _lyricRate);
        }

        private void RecalculateSpringOffsets(PerLineSpringRollingCalculator spring, bool keyframeProcessed)
        {
            var lines = Context.LyricLines;
            var count = lines.Count;
            if (count <= 0) return;
            var tick = Context.RenderTick;
            var current = FindCurrentGroup();
            var index = current.RuntimeIndex;
            Context.CurrentLyricLineIndex = index;
            Context.CurrentLyricLine = lines[index];
            Context.RenderingLyricLines.Clear();
            _scrollSettling = false;

            var snap = _springSnap || _springField.Count != count || !ReferenceEquals(_springOwner, spring);
            if (snap)
            {
                _springField.Reset(count);
                if (_springGoals.Length < count)
                {
                    _springGoals = new double[count];
                    _springPositions = new double[count];
                }

                _springOwner = spring;
                _springSnap = false;
            }

            var goals = _springGoals;
            var positions = _springPositions;
            var viewHeight = (double)Context.ViewHeight;
            var spacing = Context.LineSpacing;
            var scroll = (double)Context.ScrollingDelta;
            var origin = Context.LyricPaddingTopRatio * viewHeight + scroll;
            var cursor = origin;
            for (var i = index; i < count; i++)
            {
                goals[i] = cursor;
                if (!lines[i].Hidden) cursor += lines[i].RenderingHeight + spacing;
            }

            cursor = origin;
            for (var i = index - 1; i >= 0; i--)
            {
                if (!lines[i].Hidden) cursor -= lines[i].RenderingHeight + spacing;
                goals[i] = cursor;
            }

            var first = -1;
            var visible = 0;
            for (var i = 0; i < count; i++)
            {
                var line = lines[i];
                line.RestDistance = viewHeight > 0 ? (float)(Math.Abs(goals[i] - origin) / viewHeight) : 0;
                var position = positions[i] = _springField.Advance(i, tick, out _);
                if (line.Hidden || position + line.RenderingHeight <= 0 || position >= viewHeight) continue;
                if (first < 0) first = i;
                visible++;
            }

            var scrollChanged = scroll != _springScroll;
            var mode = Context.IsSeek || _lyricJumped ||
                       Math.Abs(index - _springIndex) >= PerLineSpringRollingCalculator.LargeJumpLines
                ? SpringEvent.Together
                : index != _springIndex || keyframeProcessed
                    ? SpringEvent.LineChange
                    : _layoutMoved
                        ? SpringEvent.Rebase
                        : !scrollChanged
                            ? SpringEvent.Correction
                            : scroll == 0 && !Context.IsScrolling
                                ? SpringEvent.Release
                                : SpringEvent.Follow;
            double response = PerLineSpringRollingCalculator.TogetherResponseSeconds;
            double damping = 1;
            double step = 0;
            if (mode == SpringEvent.LineChange)
            {
                var gap = SecondsUntilNextLineChange(current);
                PerLineSpringRollingCalculator.LineChangeSpring(gap, out response, out damping);
                step = PerLineSpringRollingCalculator.CascadeStep(gap, response, visible);
            }
            else if (mode == SpringEvent.Follow)
            {
                response = PerLineSpringRollingCalculator.FollowResponseSeconds;
            }
            else if (mode == SpringEvent.Release)
            {
                response = PerLineSpringRollingCalculator.ReleaseResponseSeconds;
                damping = PerLineSpringRollingCalculator.ReleaseDamping;
            }

            var lastRank = visible - 1 + PerLineSpringRollingCalculator.CascadeTrailingLines;
            var rank = -1;
            for (var i = 0; i < count; i++)
            {
                var line = lines[i];
                var goal = goals[i];
                if (snap || line.Hidden)
                {
                    _springField.Snap(i, goal);
                    continue;
                }

                if (first >= 0 && i >= first && rank < lastRank) rank++;
                var delta = goal - _springField.Goal(i);
                if (Math.Abs(delta) <= Epsilon) continue;
                if (mode == SpringEvent.Rebase)
                {
                    _springField.Shift(i, delta);
                    continue;
                }

                var position = positions[i];
                if (mode == SpringEvent.Together && viewHeight > 0 && Math.Abs(delta) > viewHeight)
                {
                    var excess = delta - Math.Sign(delta) * viewHeight;
                    _springField.Shift(i, excess);
                    position += excess;
                    delta -= excess;
                }

                var height = line.RenderingHeight;
                if (position + height < -OffscreenMargin && goal + height < -OffscreenMargin ||
                    position > viewHeight + OffscreenMargin && goal > viewHeight + OffscreenMargin)
                {
                    _springField.Snap(i, goal);
                    continue;
                }

                if (Math.Abs(delta) < PerLineSpringRollingCalculator.CorrectionDistance)
                {
                    _springField.Retarget(i, goal, tick, 0,
                        PerLineSpringRollingCalculator.CorrectionResponseSeconds, 1);
                    continue;
                }

                var delay = mode == SpringEvent.LineChange
                    ? (long)(Math.Max(rank, 0) * step * TimeSpan.TicksPerSecond)
                    : 0;
                _springField.Retarget(i, goal, tick, delay, response, damping);
            }

            var moving = false;
            for (var i = index; i < count; i++) moving |= PlaceSpringLine(i, tick);
            for (var i = index - 1; i >= 0; i--) moving |= PlaceSpringLine(i, tick);
            _springIndex = index;
            _springScroll = scroll;
            _layoutMoved = false;
            _lyricJumped = false;
            _springMoving = moving;
            if (moving) _continueMotion = true;
        }

        private bool PlaceSpringLine(int index, long tick)
        {
            var line = Context.LyricLines[index];
            var position = (float)_springField.Advance(index, tick, out _);
            Context.RenderOffsets[index].Y = position;
            var rendering = !line.Hidden && position + line.RenderingHeight + Context.LineSpacing > 0 &&
                            position <= Context.ViewHeight;
            line.Rendering = rendering;
            if (rendering) Context.RenderingLyricLines.Add(line);
            return _springField.IsMoving(index);
        }
    }
}
