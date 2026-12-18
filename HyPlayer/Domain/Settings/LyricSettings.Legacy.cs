namespace HyPlayer.Domain.Settings;

public partial class LyricSettings
{
    public bool showComposerInLyric { get => ShowComposerInLyric; set => ShowComposerInLyric = value; }
    public bool lyricDropshadow { get => LyricDropShadow; set => LyricDropShadow = value; }
    public int lyricScaleSize { get => LyricScaleSize; set => LyricScaleSize = value; }
    public int lyricLineSpacing { get => LyricLineSpacing; set => LyricLineSpacing = value; }
    public int translationSize { get => TranslationSize; set => TranslationSize = value; }
    public int romajiSize { get => RomajiSize; set => RomajiSize = value; }
    public int sublineLyricSize { get => SublineLyricSize; set => SublineLyricSize = value; }
    public int sublineTranslationSize { get => SublineTranslationSize; set => SublineTranslationSize = value; }
    public int sublineRomajiSize { get => SublineRomajiSize; set => SublineRomajiSize = value; }
    public int lyricPaddingTopRatio { get => LyricPaddingTopRatio; set => LyricPaddingTopRatio = value; }
    public int lyricFadingRatio { get => LyricFadingRatio; set => LyricFadingRatio = value; }
    public bool hotlyricOnStartup { get => HotLyricOnStartup; set => HotLyricOnStartup = value; }
    public bool enableAmllTtmlDb { get => EnableAmllTtmlDb; set => EnableAmllTtmlDb = value; }
    public string amllTtmlMirrorUrl { get => AmllTtmlMirrorUrl; set => AmllTtmlMirrorUrl = value; }
    public bool lyricRenderFocusHighlighting { get => LyricRenderFocusHighlighting; set => LyricRenderFocusHighlighting = value; }
    public int lyricRenderWidthRatio { get => LyricRenderWidthRatio; set => LyricRenderWidthRatio = value; }
    public bool lyricRenderTransliterationScanning { get => LyricRenderTransliterationScanning; set => LyricRenderTransliterationScanning = value; }
    public bool lyricRenderSimpleLineScanning { get => LyricRenderSimpleLineScanning; set => LyricRenderSimpleLineScanning = value; }
    public LyricScanStyle lyricRenderScanStyle { get => LyricRenderScanStyle; set => LyricRenderScanStyle = value; }
    public bool lyricRenderScaleWhenFocusing { get => LyricRenderScaleWhenFocusing; set => LyricRenderScaleWhenFocusing = value; }
    public bool lyricRenderTransform3D { get => LyricRenderTransform3D; set => LyricRenderTransform3D = value; }
    public bool lyricRenderBlur { get => LyricRenderBlur; set => LyricRenderBlur = value; }
    public bool lyricRenderFade { get => LyricRenderFade; set => LyricRenderFade = value; }
}
