using HyPlayer.LyricRenderer.Abstraction;
using HyPlayer.LyricRenderer.Abstraction.Render;
using HyPlayer.LyricRenderer.LyricLineRenderers;
using Microsoft.Graphics.Canvas;
using System;
using System.Collections.Generic;
using Windows.UI.Xaml;

namespace HyPlayer.LyricRenderer;

/// <summary>Tracks which lines need measurement. The presentation decides the order and frame budget.</summary>
internal sealed class LyricLayoutQueue(RenderContext context)
{
    private enum Change : byte { None, Size, Typography, Retry, Failed }

    // Keep the existing eager path for short tracks, previews and explicit full pre-rendering.
    internal const int VirtualizationThreshold = 128;
    internal const int BufferLines = 6;
    private readonly List<int> _resident = [];
    private bool _virtualize;
    private int _first;
    private int _last;
    private int _prefetch;
    private Change[] _changes = [];
    private int _pending;

    internal bool HasPrefetch => _prefetch > 0 && !HasPending;
    internal bool IsVirtualizing => _virtualize;
    internal static bool UsesVirtualization(RenderContext context) =>
        context.LyricLines.Count >= VirtualizationThreshold && !context.Effects.CacheRenderTarget;
    internal bool HasPending => _pending > 0;
    internal bool IsPending(int index) => _changes[index] is not (Change.None or Change.Failed);

    internal void Clear()
    {
        _resident.Clear();
        _virtualize = false;
        _first = _last = -1;
        _prefetch = 0;
        Array.Clear(_changes);
        _pending = 0;
    }

    internal void Invalidate(bool typographyChanged)
    {
        var count = context.LyricLines.Count;
        var virtualize = UsesVirtualization(context);
        if (_virtualize != virtualize)
        {
            _resident.Clear();
            _prefetch = 0;
            if (virtualize)
            {
                for (var i = 0; i < count; i++)
                    if (context.LyricLines[i] is TextRenderingLyricLine { CanVirtualize: true, HasLayout: true })
                        _resident.Add(i);
            }
            _virtualize = virtualize;
        }
        if (_changes.Length < count) _changes = new Change[count];
        _pending = count;
        for (var i = 0; i < count; i++)
        {
            _changes[i] = typographyChanged || _changes[i] is Change.Typography or Change.Retry
                ? Change.Typography : Change.Size;
        }
    }

    internal void Measure(CanvasDrawingSession session, int index, bool required)
    {
        var line = context.LyricLines[index];
        var change = _changes[index];
        if (!IsPending(index)) return;
        try
        {
            if (_virtualize && line is TextRenderingLyricLine { CanVirtualize: true, HasLayout: false } text)
            {
                if (required && !line.Hidden)
                {
                    text.OnTypographyChanged(session, context);
                    _resident.Add(index);
                }
                else
                    text.MeasureOffscreen(session, context, change == Change.Size);
            }
            else if (change == Change.Size) line.OnRenderSizeChanged(session, context);
            else line.OnTypographyChanged(session, context);
            Align(line);
        }
        catch (Exception error)
        {
            // Retry once on the next frame. A persistent failure must not keep an idle canvas awake.
            System.Diagnostics.Debug.WriteLine($"Lyric layout {index} failed (0x{error.HResult:X8}).");
            if (change != Change.Retry)
            {
                _changes[index] = Change.Retry;
                return;
            }
            _changes[index] = Change.Failed;
            _pending--;
            return;
        }

        _changes[index] = Change.None;
        _pending--;
    }

    // Use the actual drawn positions, including spring motion and manual preview.
    // Lines can be out of index order during a transition.
    internal bool UpdateWindow(CanvasDrawingSession session)
    {
        if (!_virtualize) return false;
        var first = context.LyricLines.Count;
        var last = -1;
        var built = false;
        foreach (var line in context.RenderingLyricLines)
        {
            var index = line.RuntimeIndex;
            first = Math.Min(first, index);
            last = Math.Max(last, index);
            built |= Realize(session, index);
        }

        for (var i = _resident.Count - 1; i >= 0; i--)
        {
            var index = _resident[i];
            var line = (TextRenderingLyricLine)context.LyricLines[index];
            if (line.Rendering || last >= 0 &&
                (Math.Abs(index - first) <= BufferLines || Math.Abs(index - last) <= BufferLines)) continue;
            line.EvictLayout();
            _resident.RemoveAt(i);
        }
        if (first != _first || last != _last || built || HasPending)
        {
            _first = first;
            _last = last;
            _prefetch = last >= 0 ? BufferLines * 2 : 0;
        }
        return built;
    }

    // Optional work never forces more frames or competes with pending measurement.
    internal bool Prefetch(CanvasDrawingSession session)
    {
        while (_prefetch > 0)
        {
            var step = BufferLines * 2 - _prefetch--;
            var distance = step / 2 + 1;
            var index = step % 2 == 0 ? _last + distance : _first - distance;
            if ((uint)index >= (uint)context.LyricLines.Count || context.LyricLines[index].Hidden) continue;
            if (Realize(session, index)) return true;
        }
        return false;
    }

    private bool Realize(CanvasDrawingSession session, int index)
    {
        if (_changes[index] is Change.Failed or Change.Retry ||
            context.LyricLines[index] is not TextRenderingLyricLine { CanVirtualize: true, HasLayout: false })
            return false;
        if (_changes[index] == Change.None)
        {
            _changes[index] = Change.Typography;
            _pending++;
        }
        Measure(session, index, required: true);
        return true;
    }

    internal void Realign()
    {
        foreach (var line in context.LyricLines) Align(line);
    }

    private void Align(RenderingLyricLine line)
    {
        var width = context.ViewWidth - line.RenderingWidth;
        context.RenderOffsets[line.RuntimeIndex].X = (line.Typography?.Alignment ?? context.PreferTypography?.Alignment) switch
        {
            TextAlignment.Center => width / 2,
            TextAlignment.Right => width,
            _ => 0
        };
    }
}
