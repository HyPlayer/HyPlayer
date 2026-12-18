using System.Text;
using HyPlayer.LyricRenderer;

namespace HyPlayer.Shell.ExpandedPlayer.ExpandedCanvas;

public static class FrameMarkerText
{
    private static readonly string[] _names = ["换行", "排版", "跳转", "切歌", "过渡"];
    private static readonly string[] _descriptions = CreateDescriptions();

    public static FrameMarkers From(LyricFrameActivity activity, bool transitioning, bool trackChanged)
    {
        var markers = (FrameMarkers)((int)activity & 7);
        if (trackChanged) markers |= FrameMarkers.TrackChange;
        if (transitioning) markers |= FrameMarkers.Transition;
        return markers;
    }

    public static string Describe(this FrameMarkers markers) => _descriptions[(int)markers & 31];

    private static string[] CreateDescriptions()
    {
        var result = new string[32];
        var builder = new StringBuilder();
        for (var value = 0; value < result.Length; value++)
        {
            builder.Clear();
            for (var bit = 0; bit < _names.Length; bit++)
            {
                if ((value & 1 << bit) == 0) continue;
                if (builder.Length > 0) builder.Append(' ');
                builder.Append(_names[bit]);
            }

            result[value] = builder.Length == 0 ? "无" : builder.ToString();
        }

        return result;
    }
}
