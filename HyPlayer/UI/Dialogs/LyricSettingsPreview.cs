#nullable enable
using HyPlayer.LyricRenderer;
using HyPlayer.LyricRenderer.Abstraction;
using HyPlayer.LyricRenderer.LyricLineRenderers;
using HyPlayer.LyricRenderer.RollingCalculators;
using HyPlayer.LyricRenderer.Text;
using Microsoft.Graphics.Canvas.UI.Xaml;
using System;
using Windows.UI;
using Windows.UI.Xaml;

namespace HyPlayer.UI.Dialogs;

internal sealed class LyricSettingsPreview : IDisposable
{
    private readonly LyricRenderView _view = new();
    private bool _closed;

    public LyricSettingsPreview()
    {
        _view.EnableRenderThreadUpdates();
        _view.Context.LineRollingEaseCalculator = new CircleEaseRollingCalculator();
        _view.Context.LyricPaddingTopRatio = 0.12f;
        _view.Context.LyricWidthRatio = 0.92f;
        _view.Context.LineSpacing = 8;
        _view.Context.IsPlaying = true;
        _view.ChangeRenderFontSize(25, 14, 14);
        _view.ChangeRenderColor(Colors.White, Color.FromArgb(255, 255, 213, 79), Colors.Black);
        _view.SetLyricLines(
        [
            new TextRenderingLyricLine { Text = "沿着光亮缓缓向前", Transliteration = "yan zhe guang liang huan huan xiang qian", StartTime = 0, EndTime = 3000, KeyFrames = [0, 3000] },
            new TextRenderingLyricLine
            {
                Text = "Keep moving into the light", Translation = "继续向光亮前行", StartTime = 3000, EndTime = 6000, KeyFrames = [3000, 6000],
                Tokens =
                [
                    new LyricTextToken("Keep ", 3000, 3300, null), new LyricTextToken("moving ", 3300, 3700, null),
                    new LyricTextToken("into ", 3700, 4000, null), new LyricTextToken("the ", 4000, 4200, null),
                    new LyricTextToken("light", 4200, 6000, null)
                ]
            },
            new TextRenderingLyricLine { Text = "这一行很长，用来观察换行后的羽化扫词和柔和抬升", StartTime = 6000, EndTime = 9000, KeyFrames = [6000, 9000] }
        ]);
    }

    public void Settings(LyricRenderSettings settings) => _view.SetRenderSettings(settings);
    public void Size(SizeChangedEventArgs args)
    {
        if (args.NewSize.Width > 0 && args.NewSize.Height > 0)
            _view.Redesign((float)args.NewSize.Width, (float)args.NewSize.Height, 96);
    }
    public void Draw(CanvasAnimatedDrawEventArgs args)
    {
        if (_closed) return;
        var time = (long)(args.Timing.TotalTime.TotalMilliseconds % 9000);
        if (time < _view.Context.CurrentLyricTime) _view.ReflowTime(0);
        _view.Context.CurrentLyricTime = time;
        _view.Draw(args.DrawingSession, args.Timing);
    }
    public void Dispose()
    {
        _closed = true;
        _view.ReleaseResources();
    }
}
