using Microsoft.Graphics.Canvas.Text;
using System;
using System.Collections.Generic;
using System.Numerics;
using HyPlayer.LyricRenderer.Native;

namespace HyPlayer.LyricRenderer.Text;

/// <summary>
/// A view owns only numeric scratch space. Each submission consumes its contents
/// synchronously. The projection requires exact sizes; the native path takes a count.
/// </summary>
internal sealed class GlyphRunBuffers
{
    // Bound total payload, not the number of arrays. Splitting a shaped run to fit
    // a fixed bucket can change glyph placement under fractional scaling.
    internal const int MaxRetainedGlyphs = 64 * 1024;
    private readonly Dictionary<int, CanvasGlyph[]> _buffers = new();
    private readonly Queue<int> _order = new();

    internal int RetainedGlyphs { get; private set; }

    internal CanvasGlyph[] GetForDraw(int count)
    {
        if (GlyphSubmission.Available && count <= MaxRetainedGlyphs)
            count = (int)BitOperations.RoundUpToPowerOf2((uint)count);
        return Get(count);
    }

    internal CanvasGlyph[] Get(int count)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 2);
        if (count > MaxRetainedGlyphs) return new CanvasGlyph[count];
        if (_buffers.TryGetValue(count, out var existing)) return existing;

        while (RetainedGlyphs + count > MaxRetainedGlyphs)
        {
            var length = _order.Dequeue();
            _buffers.Remove(length);
            RetainedGlyphs -= length;
        }

        var buffer = new CanvasGlyph[count];
        _buffers.Add(count, buffer);
        _order.Enqueue(count);
        RetainedGlyphs += count;
        return buffer;
    }

    internal void Clear()
    {
        _buffers.Clear();
        _order.Clear();
        RetainedGlyphs = 0;
    }
}
