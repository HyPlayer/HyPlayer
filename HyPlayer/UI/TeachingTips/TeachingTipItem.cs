using System;

namespace HyPlayer.UI.TeachingTips;

public sealed record TeachingTipItem(string Title, string? Subtitle, string? ActionText = null, Action? Action = null);
