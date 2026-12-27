using HyPlayer.LyricRenderer;
using HyPlayer.LyricRenderer.Abstraction;
using HyPlayer.LyricRenderer.LyricLineRenderers;
using HyPlayer.LyricRenderer.RollingCalculators;
using HyPlayer.LyricRenderer.Text;
using HyPlayer.Playback.Tests;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.UI;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using Windows.UI;

// Offscreen Win2D submission + ownership counts. No display timing or VRAM inference.
Win2DTestHost.Initialize();
var dpi = args.Length == 0 ? 96 : int.Parse(args[0], System.Globalization.CultureInfo.InvariantCulture);
using var device = new CanvasDevice();
using var target = new CanvasRenderTarget(device, 800, 600, dpi);
var scenario = args.Length > 1 ? args[1].ToLowerInvariant() : "layout";
if (scenario is "playback" or "paced")
{
    Console.WriteLine("block,frames,p50_us,p95_us,alloc_bytes_per_frame,layout_frames,pixels");
    Run(16, false, true, true);
    Run(600, false, true, false);
    return;
}
Console.WriteLine("mode,lines,aux,layout_ms,alloc_bytes,live_delta_bytes,glyph_state_bytes,visible,initial_images,after_seek_images,bitmap_count,after_seek_pixels,steady_median_us,steady_p95_us,steady_alloc_per_frame,seek_median_us,seek_p95_us,advance_median_us,advance_p95_us");
foreach (var bitmap in new[] { false, true })
foreach (var aux in new[] { true, false })
{
    Run(12, bitmap, aux, true);
    Run(120, bitmap, aux, false);
}

void Run(int count, bool bitmap, bool aux, bool warm)
{
    var view = new LyricRenderView { LayoutBudgetMilliseconds = 100000 };
    var ctx = view.Context;
    ctx.LineRollingEaseCalculator = new ElasticEaseRollingCalculator();
    ctx.LyricWidthRatio = 0.9f;
    ctx.LyricPaddingTopRatio = 0.3f;
    ctx.LineSpacing = 12;
    ctx.Effects.CacheRenderTarget = bitmap;
    ctx.EnableTranslation = ctx.EnableTransliteration = aux;
    ctx.IsPlaying = true;
    view.Redesign(800, 600, dpi);
    view.ChangeRenderFontSize(32, 18, 16);
    view.ChangeRenderColor(Colors.Gray, Colors.White);
    var tracking = new TrackingLayouter();
    var lines = Enumerable.Range(0, count).Select(i =>
    {
        var start = i * 2000;
        if (scenario != "layout") return PlaybackLine(i, start);
        var text = "今天的月光落在窗前 " + i;
        return new TextRenderingLyricLine(tracking)
        {
            Text = text, Translation = "Light passes through the open window",
            Transliteration = "jin tian de yue guang luo zai chuang qian",
            StartTime = start, EndTime = start + 2000, GroupIndex = i,
            GroupStartTime = start, GroupEndTime = start + 2000,
            Tokens = i % 2 == 0
                ? [new("今天的", start, start + 350, null), new("月光", start + 350, start + 850, null),
                   new(text[5..], start + 850, start + 2000, null)] : []
        };
    }).ToArray();
    view.SetLyricLines([..lines]);
    var tick = 0;
    void Draw(double ms, bool seek = false)
    {
        if (ms < ctx.PreciseLyricTime) view.ReflowTime(0);
        ctx.IsSeek = seek;
        ctx.PreciseLyricTime = ms;
        using var session = target.CreateDrawingSession();
        session.Clear(Colors.Transparent);
        view.Draw(session, new CanvasTimingInformation { TotalTime = TimeSpan.FromMilliseconds(tick += 16) });
    }

    if (scenario != "layout")
    {
        Draw(0);
        if (!warm) MeasurePlayback(view, ms => Draw(ms), scenario == "paced");
        view.ReleaseResources();
        return;
    }

    var initial = GC.GetTotalMemory(true);
    var allocated = GC.GetAllocatedBytesForCurrentThread();
    var t = Stopwatch.GetTimestamp();
    Draw(0);
    var elapsed = Stopwatch.GetElapsedTime(t).TotalMilliseconds;
    var bytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
    if (tracking.Layouts.Count != count || ctx.RenderingLyricLines.Count == 0) throw new Exception("Incomplete layout");
    _ = target.GetPixelBytes();
    var live = GC.GetTotalMemory(true) - initial;
    var initialImages = tracking.Images().Count();

    var steady = new double[warm ? 16 : 120];
    var jumps = new double[warm ? 5 : 40];
    var advances = new double[warm ? 5 : 40];
    for (var i = 0; i < 40; i++) Draw(5 + i * 9);
    var before = GC.GetAllocatedBytesForCurrentThread();
    for (var i = 0; i < steady.Length; i++)
    {
        t = Stopwatch.GetTimestamp();
        Draw(400 + i * 12.25);
        steady[i] = Stopwatch.GetElapsedTime(t).TotalMicroseconds;
    }
    var perFrame = (GC.GetAllocatedBytesForCurrentThread() - before) / steady.Length;
    _ = target.GetPixelBytes();

    for (var i = 0; i < jumps.Length; i++)
    {
        t = Stopwatch.GetTimestamp();
        Draw(((i + 1) * 17 % count) * 2000 + 734, true);
        jumps[i] = Stopwatch.GetElapsedTime(t).TotalMicroseconds;
        if (ctx.CurrentLyricLineIndex != (i + 1) * 17 % count) throw new Exception("Wrong group");
    }
    if (!target.GetPixelBytes().Any(b => b != 0)) throw new Exception("Empty frame");
    Array.Sort(steady);
    Array.Sort(jumps);
    var images = tracking.Images().ToArray();
    var pixels = images.OfType<CanvasRenderTarget>().Sum(r => (long)r.SizeInPixels.Width * r.SizeInPixels.Height);
    var visible = ctx.RenderingLyricLines.Count;
    var bitmapCount = images.OfType<CanvasRenderTarget>().Count();

    Draw(0, true);
    for (var i = 0; i < advances.Length; i++)
    {
        var start = (i + 1) * 2000;
        Draw(start - 20);
        t = Stopwatch.GetTimestamp();
        Draw(start + 20);
        advances[i] = Stopwatch.GetElapsedTime(t).TotalMicroseconds;
        Draw(start + 400);
        Draw(start + 1400);
    }
    _ = target.GetPixelBytes();
    Array.Sort(advances);
    if (!warm)
    {
        var mode = bitmap ? "bitmap" : "commands";
        Console.WriteLine(FormattableString.Invariant($"{mode},{count},{aux},{elapsed:F3},{bytes},{live},{Unsafe.SizeOf<LyricGlyphDrawState>()},{visible},{initialImages},{images.Length},{bitmapCount},{pixels},{steady[steady.Length/2]:F1},{steady[113]:F1},{perFrame},{jumps[jumps.Length/2]:F1},{jumps[37]:F1},{advances[advances.Length/2]:F1},{advances[37]:F1}"));
    }
    view.ReleaseResources();
    GC.KeepAlive(lines);
}

// Use the built-in layouter here. TrackingLayouter opts out of virtualization.
static TextRenderingLyricLine PlaybackLine(int index, int start)
{
    var text = index % 6 == 0 ? "月光落在很远很远的窗前 这一行需要换行 office العربية " + index : "月光落在窗前 " + index;
    return new()
    {
        Text = text, Translation = "Moonlight on the windowsill",
        Transliteration = "yue guang luo zai chuang qian",
        StartTime = start, EndTime = start + 2000, GroupIndex = index,
        GroupStartTime = start, GroupEndTime = start + 2000,
        Tokens = index % 2 == 0
            ? [new("月光", start, start + 730, null), new(text[2..], start + 730, start + 2000, null)] : []
    };
}

void MeasurePlayback(LyricRenderView view, Action<int> draw, bool paced)
{
    const int frames = 240;
    var times = new double[frames];
    var warmup = paced ? 360 : 80;
    for (var i = 0; i < warmup; i++) draw(i * 16);
    for (var block = 0; block < (paced ? 3 : 6); block++)
    {
        long bytes = 0;
        var layouts = 0;
        for (var i = 0; i < frames; i++)
        {
            var start = Stopwatch.GetTimestamp();
            var before = GC.GetAllocatedBytesForCurrentThread();
            draw((warmup + block * frames + i) * 16);
            bytes += GC.GetAllocatedBytesForCurrentThread() - before;
            times[i] = Stopwatch.GetElapsedTime(start).TotalMicroseconds;
            if ((view.LastFrameActivity & LyricFrameActivity.Layout) != 0) layouts++;
            if (paced && times[i] < 16000) Thread.Sleep(16 - (int)(times[i] / 1000));
        }
        var pixels = Convert.ToHexString(SHA256.HashData(target.GetPixelBytes()));
        Array.Sort(times);
        Console.WriteLine(FormattableString.Invariant(
            $"{block},{frames},{times[frames / 2]:F2},{times[frames * 95 / 100 - 1]:F2},{bytes / (double)frames:F2},{layouts},{pixels}"));
    }
}

sealed class TrackingLayouter : ILyricTextLayouter
{
    public readonly List<LyricTextLayoutSnapshot> Layouts = new();
    private readonly Win2DLyricTextLayouter _inner = new();

    public LyricTextLayoutSnapshot CreateLayout(LyricTextLayoutRequest request)
    {
        var layout = _inner.CreateLayout(request);
        Layouts.Add(layout);
        return layout;
    }

    public IEnumerable<ICanvasImage> Images()
    {
        foreach (var s in Layouts)
        {
            if (s.DefaultTextPersistCache is { } text) yield return text;
            if (s.DefaultTranslationPersistCache is { } translation) yield return translation;
            if (s.DefaultTransliterationPersistCache is { } sound) yield return sound;
        }
    }
}
