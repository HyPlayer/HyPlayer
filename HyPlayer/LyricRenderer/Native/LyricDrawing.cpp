// Use the ABI declarations shipped with the same Win2D package as the app.
#include <Microsoft.Graphics.Canvas.h>
#include <wrl/client.h>
#include <stddef.h>

namespace Canvas = ABI::Microsoft::Graphics::Canvas;
using Microsoft::WRL::ComPtr;
using Canvas::Text::CanvasGlyph;
using Canvas::Text::CanvasTextMeasuringMode;

static_assert(sizeof(CanvasGlyph) == 16 && offsetof(CanvasGlyph, Index) == 0 &&
              offsetof(CanvasGlyph, Advance) == 4 && offsetof(CanvasGlyph, AdvanceOffset) == 8 &&
              offsetof(CanvasGlyph, AscenderOffset) == 12);

extern "C" __declspec(dllexport) int __stdcall HyDrawingVersion() noexcept
{
    return 1;
}

// All input pointers are borrowed for this call only. The session and brush may
// expose different default interfaces, so never reinterpret their vtables.
extern "C" __declspec(dllexport) HRESULT __stdcall HyDrawGlyphRun(
    IUnknown* session, IUnknown* font, IUnknown* brush, float x, float y, float size,
    CanvasGlyph* glyphs, UINT32 count, boolean sideways, UINT32 bidi, CanvasTextMeasuringMode mode) noexcept
{
    if (!session || !font || !brush || !glyphs) return E_POINTER;
    ComPtr<Canvas::ICanvasDrawingSession> drawing;
    ComPtr<Canvas::Text::ICanvasFontFace> face;
    ComPtr<Canvas::Brushes::ICanvasBrush> paint;
    HRESULT hr = session->QueryInterface(IID_PPV_ARGS(&drawing));
    if (FAILED(hr)) return hr;
    hr = font->QueryInterface(IID_PPV_ARGS(&face));
    if (FAILED(hr)) return hr;
    hr = brush->QueryInterface(IID_PPV_ARGS(&paint));
    if (FAILED(hr)) return hr;
    return drawing->DrawGlyphRunWithMeasuringMode(
        { x, y }, face.Get(), size, count, glyphs, sideways, bidi, paint.Get(), mode);
}

// Each successful open transfers exactly one reference to the synchronous caller.
// Sessions and layers must be closed before their owning image can be consumed.
extern "C" __declspec(dllexport) HRESULT __stdcall HyCloseDrawing(IUnknown* resource) noexcept
{
    if (!resource) return E_POINTER;
    ComPtr<ABI::Windows::Foundation::IClosable> closable;
    const HRESULT hr = resource->QueryInterface(IID_PPV_ARGS(&closable));
    resource->Release();
    return FAILED(hr) ? hr : closable->Close();
}

extern "C" __declspec(dllexport) HRESULT __stdcall HyBeginDrawing(
    IUnknown* image, IUnknown* parameters, Canvas::ICanvasDrawingSession** result) noexcept
{
    if (!image || !parameters || !result) return E_POINTER;
    *result = nullptr;
    ComPtr<Canvas::ICanvasCommandList> list;
    ComPtr<Canvas::Text::ICanvasTextRenderingParameters> text;
    HRESULT hr = image->QueryInterface(IID_PPV_ARGS(&list));
    if (FAILED(hr)) return hr;
    hr = parameters->QueryInterface(IID_PPV_ARGS(&text));
    if (FAILED(hr)) return hr;
    ComPtr<Canvas::ICanvasDrawingSession> drawing;
    hr = list->CreateDrawingSession(&drawing);
    if (FAILED(hr)) return hr;
    hr = drawing->put_TextRenderingParameters(text.Get());
    if (FAILED(hr))
    {
        HyCloseDrawing(drawing.Detach());
        return hr;
    }
    *result = drawing.Detach();
    return S_OK;
}

using ABI::Windows::Foundation::Rect;
using ABI::Windows::Foundation::Numerics::Matrix3x2;
static_assert(sizeof(Rect) == 16 && sizeof(Matrix3x2) == 24 && sizeof(CanvasTextMeasuringMode) == 4);

extern "C" __declspec(dllexport) HRESULT __stdcall HySetTransform(
    Canvas::ICanvasDrawingSession* drawing, const Matrix3x2* transform) noexcept
{
    if (!drawing || !transform) return E_POINTER;
    return drawing->put_Transform(*transform);
}

extern "C" __declspec(dllexport) HRESULT __stdcall HyPushLayer(
    Canvas::ICanvasDrawingSession* drawing, float opacity, const Rect* clip,
    Canvas::ICanvasActiveLayer** layer) noexcept
{
    if (!drawing || !layer) return E_POINTER;
    return clip ? drawing->CreateLayerWithOpacityAndClipRectangle(opacity, *clip, layer)
                : drawing->CreateLayerWithOpacity(opacity, layer);
}

extern "C" __declspec(dllexport) HRESULT __stdcall HyDrawImage(
    Canvas::ICanvasDrawingSession* drawing, IUnknown* source, float x, float y,
    const Rect* rect) noexcept
{
    if (!drawing || !source) return E_POINTER;
    ComPtr<Canvas::ICanvasImage> image;
    const HRESULT hr = source->QueryInterface(IID_PPV_ARGS(&image));
    if (FAILED(hr)) return hr;
    return rect ? drawing->DrawImageAtCoordsWithSourceRectAndOpacity(image.Get(), x, y, *rect, 1.0f)
                : drawing->DrawImageAtCoords(image.Get(), x, y);
}
