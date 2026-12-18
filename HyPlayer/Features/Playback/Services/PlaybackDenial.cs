using System;

namespace HyPlayer.Features.Playback.Services;

public sealed record PlaybackDenial(string Message, string? ActionText = null, Action? Action = null);
