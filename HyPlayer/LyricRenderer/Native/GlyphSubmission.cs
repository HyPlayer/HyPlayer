#nullable enable
using System;
using System.Numerics;
using System.Runtime.InteropServices;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Brushes;
using Microsoft.Graphics.Canvas.Text;
using Windows.Foundation;
using WinRT;

namespace HyPlayer.LyricRenderer.Native;

/// <summary>Typed Win2D forwarding only. The optional helper never stores pointers between frames.</summary>
internal static unsafe partial class GlyphSubmission
{
    private const string Library = "HyPlayer.LyricDrawing.dll";
    private const DllImportSearchPath Search = DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32;
    internal static bool Available { get; } = IsSupported();

    private static bool IsSupported()
    {
        if (sizeof(CanvasGlyph) != 16 || sizeof(Matrix3x2) != 24 || sizeof(Rect) != 16) return false;
        try { return Version() == 1; }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            return false;
        }
    }

    [LibraryImport(Library, EntryPoint = "HyDrawingVersion"), DefaultDllImportSearchPaths(Search)]
    private static partial int Version();

    [LibraryImport(Library, EntryPoint = "HyBeginDrawing"), DefaultDllImportSearchPaths(Search)]
    private static partial int Begin(nint list, nint parameters, out nint session);

    [LibraryImport(Library, EntryPoint = "HyCloseDrawing"), DefaultDllImportSearchPaths(Search)]
    private static partial int Close(nint resource);

    [LibraryImport(Library, EntryPoint = "HySetTransform"), DefaultDllImportSearchPaths(Search)]
    internal static partial int SetTransform(nint session, Matrix3x2* transform);

    [LibraryImport(Library, EntryPoint = "HyDrawImage"), DefaultDllImportSearchPaths(Search)]
    internal static partial int DrawImage(nint session, nint image, float x, float y, Rect* source);

    [LibraryImport(Library, EntryPoint = "HyPushLayer"), DefaultDllImportSearchPaths(Search)]
    internal static partial int PushLayer(nint session, float opacity, Rect* clip, out nint layer);

    [LibraryImport(Library, EntryPoint = "HyDrawGlyphRun"), DefaultDllImportSearchPaths(Search)]
    private static partial int Submit(nint session, nint font, nint brush,
        float x, float y, float size, CanvasGlyph* glyphs, uint count, byte sideways,
        uint bidi, CanvasTextMeasuringMode mode);

    internal static nint Borrow(object owner) => ((IWinRTObject)owner).NativeObject.ThisPtr;

    internal static nint Open(CanvasCommandList list, CanvasTextRenderingParameters parameters)
    {
        int hr = Begin(Borrow(list), Borrow(parameters), out var session);
        GC.KeepAlive(list);
        GC.KeepAlive(parameters);
        ExceptionHelpers.ThrowExceptionForHR(hr);
        return session;
    }

    internal static void End(nint resource) => ExceptionHelpers.ThrowExceptionForHR(Close(resource));

    internal static void Draw(GlyphTarget target, CanvasFontFace face, float size,
        CanvasGlyph[] glyphs, int count, Vector2 origin, bool sideways, uint bidi, ICanvasBrush brush,
        CanvasTextMeasuringMode mode)
    {
        if (count <= 0 || count > glyphs.Length) throw new ArgumentOutOfRangeException(nameof(count));
        if (!Available)
        {
            if (count != glyphs.Length) throw new ArgumentException("Managed Win2D requires an exact glyph array.");
            target.Resources.DrawGlyphRun(origin, face, size, glyphs, sideways, bidi, brush, mode);
            return;
        }

        var session = target.Recording != 0 ? target.Recording : Borrow(target.Resources);
        int hr;
        fixed (CanvasGlyph* data = glyphs)
            hr = Submit(session, Borrow(face), Borrow(brush), origin.X, origin.Y, size,
                data, (uint)count, sideways ? (byte)1 : (byte)0, bidi, mode);
        GC.KeepAlive(target.Resources);
        GC.KeepAlive(face);
        GC.KeepAlive(brush);
        ExceptionHelpers.ThrowExceptionForHR(hr);
    }
}
