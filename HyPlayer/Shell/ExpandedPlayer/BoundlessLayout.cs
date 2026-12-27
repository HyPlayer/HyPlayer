using System;
using HyPlayer.Domain;

namespace HyPlayer.Shell.ExpandedPlayer;

internal readonly record struct BoundlessLayout(double ColumnWidth, double CoverWidth, double InfoWidth, double Inset)
{
    public static BoundlessLayout Measure(double width, double height, ExpandedWindowMode mode)
    {
        var column = mode == ExpandedWindowMode.Both ? width / 2 : width;
        var inset = Math.Min(40, column * 0.06);
        // Keep the fade inside the artwork and clear of the lyric hit area.
        return new BoundlessLayout(column, Math.Min(height, column), Math.Min(560, column - 2 * inset), inset);
    }

    public static BackgroundType ResolveBackground(BackgroundType selected, bool enabled) =>
        enabled && selected is BackgroundType.CoverBlur or BackgroundType.CoverTheme
            ? BackgroundType.Isolation
            : selected;

    public static (bool Compact, bool EdgeProgress, bool InlineControls) Controls(
        bool hasCover, bool inline, bool expanded, bool immersive)
    {
        var compact = hasCover && (!expanded || immersive);
        return (compact, compact && !immersive, inline && !compact);
    }
}
