using System.Collections.Generic;
using HyPlayer.LyricRenderer.Abstraction.Render;
using HyPlayer.LyricRenderer.Text;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Text;

namespace HyPlayer.LyricRenderer.Abstraction;

public class RenderContext
{

    /// <summary>
    ///     是否正在播放
    /// </summary>
    public bool IsPlaying { get; set; }

    /// <summary>
    ///     是否显示调试信息
    ///     请合理使用
    /// </summary>
    public bool Debug { get; set; } = false;

    /// <summary>
    ///     所有歌词
    /// </summary>
    public List<RenderingLyricLine> LyricLines { get; set; } = new();

    /// <summary>
    ///     视图宽度
    /// </summary>
    public float ViewWidth { get; set; }

    /// <summary>
    ///     视图高度
    /// </summary>
    public float ViewHeight { get; set; }

    public float ItemWidth { get; set; }

    /// <summary>
    ///     播放时间 单位毫秒
    /// </summary>
    public long CurrentLyricTime
    {
        get => _currentLyricTime;
        set
        {
            _currentLyricTime = value;
            _lyricTimeFraction = 0;
        }
    }

    public double PreciseLyricTime
    {
        get => _currentLyricTime + _lyricTimeFraction;
        set
        {
            var whole = System.Math.Floor(value);
            _currentLyricTime = (long)whole;
            _lyricTimeFraction = value - whole;
        }
    }

    private long _currentLyricTime;
    private double _lyricTimeFraction;

    /// <summary>
    ///     渲染时间刻 单位微秒
    ///     精细动画时使用
    /// </summary>
    public long RenderTick { get; set; }

    /// <summary>
    ///     当前主渲染的歌词行
    /// </summary>
    public RenderingLyricLine CurrentLyricLine { get; set; }

    /// <summary>
    ///     当前主渲染的歌词行号
    /// </summary>
    public int CurrentLyricLineIndex { get; set; }

    /// <summary>
    ///     在视图范围内被渲染的歌词行
    /// </summary>
    public List<RenderingLyricLine> RenderingLyricLines { get; } = new();

    /// <summary>
    ///     歌词的偏移
    /// </summary>
    public List<LineRenderOffset> RenderOffsets { get; } = new();

    /// <summary>
    ///     上一关键帧的偏移快照
    /// </summary>
    public List<LineRenderOffset> SnapshotRenderOffsets { get; } = new();

    internal double SnapshotLyricTime { get; set; }

    /// <summary>
    ///     歌词滚动的缓动计算器
    /// </summary>
    public LineRollingCalculator LineRollingEaseCalculator { get; set; }

    /// <summary>
    ///     缺省的排版设置
    /// </summary>
    public RenderTypography PreferTypography { get; set; } = new();

    /// <summary>
    ///     Typography overrides for lines attached to another lyric line, such as background vocals.
    /// </summary>
    public RenderTypography SublineTypography { get; set; } = new();

    /// <summary>
    ///     当前的关键帧
    /// </summary>
    public long CurrentKeyframe { get; set; }

    /// <summary>
    ///     是否正在滚动
    /// </summary>
    public bool IsScrolling { get; set; }

    /// <summary>
    ///     滚动的增量
    /// </summary>
    public long ScrollingDelta { get; set; }

    /// <summary>
    ///     指针设备的焦点行号
    /// </summary>
    public int PointerFocusingIndex { get; set; }

    /// <summary>
    ///     歌曲 BPM
    /// </summary>
    public float BeatPerMinute { get; set; }

    /// <summary>
    ///     歌词距离顶部的距离比例
    /// </summary>
    public float LyricPaddingTopRatio { get; set; }

    /// <summary>
    ///     歌词的宽度比例
    /// </summary>
    public float LyricWidthRatio { get; set; }

    /// <summary>
    ///     特殊效果设置
    /// </summary>
    public RenderEffects Effects { get; set; } = new();

    /// <summary>
    ///     当前歌词的不可变数值设置快照。
    /// </summary>
    public LyricRenderSettings Settings { get; set; } = LyricRenderSettings.Default;


    /// <summary>
    ///     行间距
    /// </summary>
    public int LineSpacing { get; set; } = 0;

    /// <summary>
    ///     启用翻译
    /// </summary>
    public bool EnableTranslation { get; set; } = true;

    /// <summary>
    ///     启用音译
    /// </summary>
    public bool EnableTransliteration { get; set; } = true;

    /// <summary>
    ///     播放位置改变是否由Seek操作引起
    /// </summary>
    public bool IsSeek { get; set; } = false;

    /// <summary>
    ///     DPI
    /// </summary>
    public float Dpi { get; set; } = 96f;

    // Selected by the host, separately from serialized numeric settings.
    internal LyricGlyphEffects GlyphEffects { get; set; } = LyricGlyphEffects.Default;

    // Creating the default DirectWrite parameters implicitly on the first text draw
    // of every command list is expensive. Share them across this view's own sessions.
    private CanvasTextRenderingParameters? _textParameters;
    internal CanvasTextRenderingParameters TextParameters => _textParameters ??=
        new CanvasTextRenderingParameters(CanvasTextRenderingMode.Default, CanvasTextGridFit.Default);

    internal GlyphRunBuffers GlyphBuffers { get; } = new();

    internal bool PerLineMotion { get; set; }

    internal float PreviewFocus { get; set; }

    internal int BlurCacheBudget { get; set; }
}
