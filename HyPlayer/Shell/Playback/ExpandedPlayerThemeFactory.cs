using Windows.UI;
using Windows.UI.Xaml.Media;
using HyPlayer.Features.Playback.Services;

namespace HyPlayer.Shell.Playback;

public static class ExpandedPlayerThemeFactory
{
    public static PlaybackThemeSnapshot Create(bool isBright)
    {
        var accent = isBright ? Colors.Black : Colors.White;
        var idle = accent;
        idle.A = 180;
        return new PlaybackThemeSnapshot(new SolidColorBrush(accent), new SolidColorBrush(idle), accent, isBright);
    }
}
