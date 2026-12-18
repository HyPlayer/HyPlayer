#nullable enable
using HyPlayer.LyricRenderer.Abstraction;
using System;

namespace HyPlayer.Features.Lyrics.Effects;

public sealed class LyricRenderSettingsChangedEventArgs(LyricRenderSettings settings) : EventArgs
{
    public LyricRenderSettings Settings { get; } = settings;
}
