namespace HyPlayer.Domain.Settings;

public partial class UISettings
{
    public ThemeRequest themeRequest { get => ThemeRequest; set => ThemeRequest = value; }
    public bool expandAnimation { get => ExpandAnimation; set => ExpandAnimation = value; }
    public LyricAlignment lyricAlignment { get => LyricAlignment; set => LyricAlignment = value; }
    public int lyricSize { get => LyricSize; set => LyricSize = value; }
    public BackgroundType expandedPlayerBackgroundType { get => ExpandedPlayerBackgroundType; set => ExpandedPlayerBackgroundType = value; }
    public bool expandedUseAcrylic { get => ExpandedUseAcrylic; set => ExpandedUseAcrylic = value; }
    public bool playBarMargin { get => PlayBarMargin; set => PlayBarMargin = value; }
    public bool displayShuffledList { get => DisplayShuffledList; set => DisplayShuffledList = value; }
    public bool displayMaintain { get => DisplayMaintain; set => DisplayMaintain = value; }
    public bool canaryChannelAvailability { get => CanaryChannelAvailability; set => CanaryChannelAvailability = value; }
}
