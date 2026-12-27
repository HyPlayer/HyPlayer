#nullable enable
using HyPlayer.LyricRenderer.Abstraction.Render;
using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;

namespace HyPlayer.LyricRenderer;

/// <summary>Ordered playback events shared by all presentation policies of a view.</summary>
internal sealed class LyricTimeline
{
    private long[] _times = [];
    private List<RenderingLyricLine>[] _targets = [];
    private int _next;

    public void Initialize(List<RenderingLyricLine> lines)
    {
        // Time zero initializes every line, including metadata without explicit times.
        var events = new Dictionary<long, List<RenderingLyricLine>> { [0] = lines };
        foreach (var line in lines)
        {
            Add(line.StartTime, line);
            Add(line.EndTime, line);
            if (line.KeyFrames is { } additional)
                foreach (var time in additional) Add(time, line);
        }

        _times = [.. events.Keys];
        Array.Sort(_times);
        _targets = new List<RenderingLyricLine>[_times.Length];
        for (var i = 0; i < _times.Length; i++) _targets[i] = events[_times[i]];
        _next = 0;

        void Add(long time, RenderingLyricLine line)
        {
            if (time == 0) return;
            if (!events.TryGetValue(time, out var targets)) events[time] = targets = [];
            // A line's custom events can repeat its start or end. Registration is line-major.
            if (targets.Count == 0 || !ReferenceEquals(targets[^1], line)) targets.Add(line);
        }
    }

    public void Clear()
    {
        _times = [];
        _targets = [];
        _next = 0;
    }

    public void Reflow(long time)
    {
        var index = Array.BinarySearch(_times, time);
        // Requeue from this time inclusively without dropping earlier pending events.
        _next = Math.Min(_next, index < 0 ? ~index : index);
    }

    public bool TryTake(long time, out long key, [NotNullWhen(true)] out List<RenderingLyricLine>? targets)
    {
        if (_next == _times.Length || _times[_next] > time && _times[_next] != 0)
        {
            key = default;
            targets = null;
            return false;
        }

        key = _times[_next];
        targets = _targets[_next++];
        return true;
    }
}
