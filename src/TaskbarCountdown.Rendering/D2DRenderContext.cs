using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Direct2D;
using Windows.Win32.Graphics.Direct2D.Common;
using Windows.Win32.Graphics.DirectWrite;
using Windows.Win32.Graphics.Dxgi.Common;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.UI.WindowsAndMessaging;

namespace TaskbarCountdown.Rendering;

/// <summary>
/// Manages Direct2D/DirectWrite factories, reusable offscreen DIB surface, and DRY primitive helpers.
/// </summary>
internal sealed unsafe class D2DRenderContext : IDisposable
{
    private const string PrimaryFontFamily = "Segoe UI Variable Text";
    private const string DisplayFontFamily = "Segoe UI Variable Display";
    private const string LocaleZhCn = "zh-cn";

    private ID2D1Factory* _d2dFactory;
    private IDWriteFactory* _dwriteFactory;
    private ID2D1DCRenderTarget* _dcTarget;
    private ID2D1StrokeStyle* _roundStrokeStyle;
    private IDWriteTypography* _tabularTypography;

    private HBITMAP _cachedBitmap;
    private HDC _cachedMemDc;
    private int _cachedWidth;
    private int _cachedHeight;

    private readonly Dictionary<(int SizeTenths, int Weight, int HAlign, int VAlign, bool WordWrap, bool UseDisplay), nint> _textFormatCache = [];

    private bool _disposed;

    public D2DRenderContext()
    {
        D2D1_FACTORY_OPTIONS options = default;
        PInvoke.D2D1CreateFactory(
            D2D1_FACTORY_TYPE.D2D1_FACTORY_TYPE_SINGLE_THREADED,
            typeof(ID2D1Factory).GUID,
            options,
            out void* d2dPtr).ThrowOnFailure();
        _d2dFactory = (ID2D1Factory*)d2dPtr;

        PInvoke.DWriteCreateFactory(
            DWRITE_FACTORY_TYPE.DWRITE_FACTORY_TYPE_SHARED,
            out IDWriteFactory* dwPtr).ThrowOnFailure();
        _dwriteFactory = dwPtr;

        var rtProps = new D2D1_RENDER_TARGET_PROPERTIES
        {
            type = D2D1_RENDER_TARGET_TYPE.D2D1_RENDER_TARGET_TYPE_DEFAULT,
            pixelFormat = new D2D1_PIXEL_FORMAT
            {
                format = DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM,
                alphaMode = D2D1_ALPHA_MODE.D2D1_ALPHA_MODE_PREMULTIPLIED
            },
            dpiX = 96f,
            dpiY = 96f,
            usage = D2D1_RENDER_TARGET_USAGE.D2D1_RENDER_TARGET_USAGE_NONE,
            minLevel = D2D1_FEATURE_LEVEL.D2D1_FEATURE_LEVEL_DEFAULT
        };

        ID2D1DCRenderTarget* dcTarget = null;
        _d2dFactory->CreateDCRenderTarget(&rtProps, &dcTarget);
        _dcTarget = dcTarget;
        _dcTarget->SetAntialiasMode(D2D1_ANTIALIAS_MODE.D2D1_ANTIALIAS_MODE_PER_PRIMITIVE);
        _dcTarget->SetTextAntialiasMode(D2D1_TEXT_ANTIALIAS_MODE.D2D1_TEXT_ANTIALIAS_MODE_GRAYSCALE);

        var strokeProps = new D2D1_STROKE_STYLE_PROPERTIES
        {
            startCap = D2D1_CAP_STYLE.D2D1_CAP_STYLE_ROUND,
            endCap = D2D1_CAP_STYLE.D2D1_CAP_STYLE_ROUND,
            dashCap = D2D1_CAP_STYLE.D2D1_CAP_STYLE_ROUND,
            lineJoin = D2D1_LINE_JOIN.D2D1_LINE_JOIN_ROUND,
            miterLimit = 10f
        };
        ID2D1StrokeStyle* strokeStyle = null;
        _d2dFactory->CreateStrokeStyle(&strokeProps, null, 0, &strokeStyle);
        _roundStrokeStyle = strokeStyle;

        IDWriteTypography* typo = null;
        _dwriteFactory->CreateTypography(&typo);
        if (typo != null)
        {
            typo->AddFontFeature(new DWRITE_FONT_FEATURE
            {
                nameTag = DWRITE_FONT_FEATURE_TAG.DWRITE_FONT_FEATURE_TAG_TABULAR_FIGURES,
                parameter = 1
            });
            _tabularTypography = typo;
        }
    }

    internal ID2D1Factory* D2DFactory => _d2dFactory;
    internal IDWriteFactory* DWriteFactory => _dwriteFactory;
    internal ID2D1StrokeStyle* RoundStrokeStyle => _roundStrokeStyle;

    internal IDWriteTextFormat* GetOrCreateTextFormat(
        float fontSizePx,
        DWRITE_FONT_WEIGHT weight = DWRITE_FONT_WEIGHT.DWRITE_FONT_WEIGHT_NORMAL,
        DWRITE_TEXT_ALIGNMENT hAlign = DWRITE_TEXT_ALIGNMENT.DWRITE_TEXT_ALIGNMENT_LEADING,
        DWRITE_PARAGRAPH_ALIGNMENT vAlign = DWRITE_PARAGRAPH_ALIGNMENT.DWRITE_PARAGRAPH_ALIGNMENT_CENTER,
        bool wordWrap = false,
        bool useDisplayFont = false)
    {
        int sizeTenths = Math.Max(60, (int)Math.Round(fontSizePx * 10f));
        var key = (sizeTenths, (int)weight, (int)hAlign, (int)vAlign, wordWrap, useDisplayFont);
        if (_textFormatCache.TryGetValue(key, out nint existing))
        {
            return (IDWriteTextFormat*)existing;
        }

        IDWriteTextFormat* created = CreateTextFormat(sizeTenths / 10f, weight, hAlign, vAlign, wordWrap, useDisplayFont);
        _textFormatCache[key] = (nint)created;
        return created;
    }

    internal IDWriteTextFormat* CreateTextFormat(
        float fontSizePx,
        DWRITE_FONT_WEIGHT weight = DWRITE_FONT_WEIGHT.DWRITE_FONT_WEIGHT_NORMAL,
        DWRITE_TEXT_ALIGNMENT hAlign = DWRITE_TEXT_ALIGNMENT.DWRITE_TEXT_ALIGNMENT_LEADING,
        DWRITE_PARAGRAPH_ALIGNMENT vAlign = DWRITE_PARAGRAPH_ALIGNMENT.DWRITE_PARAGRAPH_ALIGNMENT_CENTER,
        bool wordWrap = false,
        bool useDisplayFont = false)
    {
        IDWriteTextFormat* format = null;
        string family = useDisplayFont ? DisplayFontFamily : PrimaryFontFamily;
        fixed (char* pFont = family)
        fixed (char* pLocale = LocaleZhCn)
        {
            _dwriteFactory->CreateTextFormat(
                new PCWSTR(pFont),
                null,
                weight,
                DWRITE_FONT_STYLE.DWRITE_FONT_STYLE_NORMAL,
                DWRITE_FONT_STRETCH.DWRITE_FONT_STRETCH_NORMAL,
                fontSizePx,
                new PCWSTR(pLocale),
                &format);
        }

        format->SetTextAlignment(hAlign);
        format->SetParagraphAlignment(vAlign);
        format->SetWordWrapping(wordWrap
            ? DWRITE_WORD_WRAPPING.DWRITE_WORD_WRAPPING_WRAP
            : DWRITE_WORD_WRAPPING.DWRITE_WORD_WRAPPING_NO_WRAP);

        if (!wordWrap)
        {
            IDWriteInlineObject* ellipsis = null;
            _dwriteFactory->CreateEllipsisTrimmingSign(format, &ellipsis);
            try
            {
                var trimming = new DWRITE_TRIMMING
                {
                    granularity = DWRITE_TRIMMING_GRANULARITY.DWRITE_TRIMMING_GRANULARITY_CHARACTER
                };
                format->SetTrimming(&trimming, ellipsis);
            }
            finally
            {
                if (ellipsis != null)
                {
                    ellipsis->Release();
                }
            }
        }

        return format;
    }

    internal ID2D1HwndRenderTarget* CreateHwndRenderTarget(nint hwndPtr, uint width, uint height)
    {
        var rtProps = new D2D1_RENDER_TARGET_PROPERTIES
        {
            type = D2D1_RENDER_TARGET_TYPE.D2D1_RENDER_TARGET_TYPE_DEFAULT,
            pixelFormat = new D2D1_PIXEL_FORMAT
            {
                format = DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM,
                alphaMode = D2D1_ALPHA_MODE.D2D1_ALPHA_MODE_PREMULTIPLIED
            },
            dpiX = 96f,
            dpiY = 96f,
            usage = D2D1_RENDER_TARGET_USAGE.D2D1_RENDER_TARGET_USAGE_NONE,
            minLevel = D2D1_FEATURE_LEVEL.D2D1_FEATURE_LEVEL_DEFAULT
        };

        var hwndProps = new D2D1_HWND_RENDER_TARGET_PROPERTIES
        {
            hwnd = new HWND((void*)hwndPtr),
            pixelSize = new D2D_SIZE_U { width = Math.Max(1u, width), height = Math.Max(1u, height) },
            presentOptions = D2D1_PRESENT_OPTIONS.D2D1_PRESENT_OPTIONS_NONE
        };

        ID2D1HwndRenderTarget* rt = null;
        _d2dFactory->CreateHwndRenderTarget(&rtProps, &hwndProps, &rt);
        rt->SetAntialiasMode(D2D1_ANTIALIAS_MODE.D2D1_ANTIALIAS_MODE_PER_PRIMITIVE);
        rt->SetTextAntialiasMode(D2D1_TEXT_ANTIALIAS_MODE.D2D1_TEXT_ANTIALIAS_MODE_GRAYSCALE);
        return rt;
    }

    internal float MeasureTextWidth(string text, IDWriteTextFormat* format, float maxWidth = 2000f, float maxHeight = 200f, bool tabularFigures = false)
    {
        if (string.IsNullOrEmpty(text))
        {
            return 0f;
        }

        IDWriteTextLayout* layout = null;
        fixed (char* pText = text)
        {
            _dwriteFactory->CreateTextLayout(new PCWSTR(pText), (uint)text.Length, format, maxWidth, maxHeight, &layout);
        }

        try
        {
            if (tabularFigures && _tabularTypography != null)
            {
                layout->SetTypography(_tabularTypography, new DWRITE_TEXT_RANGE { startPosition = 0, length = (uint)text.Length });
            }

            DWRITE_TEXT_METRICS metrics = default;
            layout->GetMetrics(&metrics);
            return metrics.widthIncludingTrailingWhitespace;
        }
        finally
        {
            layout->Release();
        }
    }

    internal static void FillRoundedRect(ID2D1RenderTarget* rt, D2D_RECT_F rect, float radius, D2D1_COLOR_F color)
    {
        var rr = new D2D1_ROUNDED_RECT { rect = rect, radiusX = radius, radiusY = radius };
        ID2D1SolidColorBrush* brush = null;
        rt->CreateSolidColorBrush(&color, null, &brush);
        try
        {
            rt->FillRoundedRectangle(&rr, (ID2D1Brush*)brush);
        }
        finally
        {
            brush->Release();
        }
    }

    internal static void DrawRoundedRect(ID2D1RenderTarget* rt, D2D_RECT_F rect, float radius, D2D1_COLOR_F color, float strokeWidth = 1f)
    {
        var rr = new D2D1_ROUNDED_RECT { rect = rect, radiusX = radius, radiusY = radius };
        ID2D1SolidColorBrush* brush = null;
        rt->CreateSolidColorBrush(&color, null, &brush);
        try
        {
            rt->DrawRoundedRectangle(&rr, (ID2D1Brush*)brush, strokeWidth, null);
        }
        finally
        {
            brush->Release();
        }
    }

    internal static void DrawDropShadow(ID2D1RenderTarget* rt, D2D_RECT_F cardRect, float radius, float s, D2D1_COLOR_F baseShadow)
    {
        if (baseShadow.a <= 0.001f)
        {
            return;
        }

        var outer = new D2D_RECT_F
        {
            left = cardRect.left - (2f * s),
            top = cardRect.top - (0.5f * s),
            right = cardRect.right + (2f * s),
            bottom = cardRect.bottom + (3f * s)
        };
        var inner = new D2D_RECT_F
        {
            left = cardRect.left - (1f * s),
            top = cardRect.top,
            right = cardRect.right + (1f * s),
            bottom = cardRect.bottom + (1.5f * s)
        };
        FillRoundedRect(rt, outer, radius + (2f * s), FluentThemePalette.WithAlpha(baseShadow, baseShadow.a * 0.42f));
        FillRoundedRect(rt, inner, radius + (1f * s), FluentThemePalette.WithAlpha(baseShadow, baseShadow.a * 0.72f));
    }

    internal static void DrawFocusVisual(ID2D1RenderTarget* rt, D2D_RECT_F rect, float radius, ThemeColors palette, float s)
    {
        var outer = new D2D_RECT_F
        {
            left = rect.left - (1f * s),
            top = rect.top - (1f * s),
            right = rect.right + (1f * s),
            bottom = rect.bottom + (1f * s)
        };
        var inner = new D2D_RECT_F
        {
            left = rect.left + (0.5f * s),
            top = rect.top + (0.5f * s),
            right = rect.right - (0.5f * s),
            bottom = rect.bottom - (0.5f * s)
        };
        DrawRoundedRect(rt, outer, radius + (1f * s), palette.FocusOuterStroke, Math.Max(1.5f, 2f * s));
        DrawRoundedRect(rt, inner, Math.Max(1f, radius - (0.5f * s)), palette.FocusInnerStroke, Math.Max(1f, 1f * s));
    }

    internal static void FillEllipse(ID2D1RenderTarget* rt, float cx, float cy, float rx, float ry, D2D1_COLOR_F color)
    {
        var ellipse = new D2D1_ELLIPSE { point = new D2D_POINT_2F { x = cx, y = cy }, radiusX = rx, radiusY = ry };
        ID2D1SolidColorBrush* brush = null;
        rt->CreateSolidColorBrush(&color, null, &brush);
        try
        {
            rt->FillEllipse(&ellipse, (ID2D1Brush*)brush);
        }
        finally
        {
            brush->Release();
        }
    }

    internal static void FillRect(ID2D1RenderTarget* rt, D2D_RECT_F rect, D2D1_COLOR_F color)
    {
        ID2D1SolidColorBrush* brush = null;
        rt->CreateSolidColorBrush(&color, null, &brush);
        try
        {
            rt->FillRectangle(&rect, (ID2D1Brush*)brush);
        }
        finally
        {
            brush->Release();
        }
    }

    internal static void DrawLine(
        ID2D1RenderTarget* rt,
        float x1,
        float y1,
        float x2,
        float y2,
        D2D1_COLOR_F color,
        float strokeWidth = 1f,
        ID2D1StrokeStyle* strokeStyle = null)
    {
        ID2D1SolidColorBrush* brush = null;
        rt->CreateSolidColorBrush(&color, null, &brush);
        try
        {
            rt->DrawLine(new D2D_POINT_2F { x = x1, y = y1 }, new D2D_POINT_2F { x = x2, y = y2 }, (ID2D1Brush*)brush, strokeWidth, strokeStyle);
        }
        finally
        {
            brush->Release();
        }
    }

    internal void DrawText(ID2D1RenderTarget* rt, string text, IDWriteTextFormat* format, D2D_RECT_F rect, D2D1_COLOR_F color, bool tabularFigures = false)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        IDWriteTextLayout* layout = null;
        fixed (char* pText = text)
        {
            _dwriteFactory->CreateTextLayout(
                new PCWSTR(pText),
                (uint)text.Length,
                format,
                Math.Max(1f, rect.right - rect.left),
                Math.Max(1f, rect.bottom - rect.top),
                &layout);
        }

        if (tabularFigures && _tabularTypography != null)
        {
            layout->SetTypography(_tabularTypography, new DWRITE_TEXT_RANGE { startPosition = 0, length = (uint)text.Length });
        }

        ID2D1SolidColorBrush* brush = null;
        rt->CreateSolidColorBrush(&color, null, &brush);
        try
        {
            rt->DrawTextLayout(
                new D2D_POINT_2F { x = rect.left, y = rect.top },
                layout,
                (ID2D1Brush*)brush,
                D2D1_DRAW_TEXT_OPTIONS.D2D1_DRAW_TEXT_OPTIONS_ENABLE_COLOR_FONT);
        }
        finally
        {
            brush->Release();
            layout->Release();
        }
    }

    internal void RenderToLayeredWindow(
        nint hwndPtr,
        int screenX,
        int screenY,
        int width,
        int height,
        Action<ID2D1DCRenderTargetPtr> drawCallback)
    {
        if (hwndPtr == 0 || width <= 0 || height <= 0)
        {
            return;
        }

        HDC screenDc = PInvoke.GetDC(default);
        try
        {
            EnsureLayeredBuffer(screenDc, width, height);

            RECT bindRect = new() { left = 0, top = 0, right = width, bottom = height };
            _dcTarget->BindDC(_cachedMemDc, &bindRect);
            _dcTarget->BeginDraw();
            try
            {
                D2D1_COLOR_F transparent = default;
                _dcTarget->Clear(&transparent);
                drawCallback(new ID2D1DCRenderTargetPtr(_dcTarget));
            }
            finally
            {
                _dcTarget->EndDraw().ThrowOnFailure();
            }

            System.Drawing.Point pptDst = new(screenX, screenY);
            SIZE psize = new(width, height);
            System.Drawing.Point pptSrc = new(0, 0);
            BLENDFUNCTION blend = new()
            {
                BlendOp = (byte)PInvoke.AC_SRC_OVER,
                BlendFlags = 0,
                SourceConstantAlpha = 255,
                AlphaFormat = (byte)PInvoke.AC_SRC_ALPHA
            };

            PInvoke.UpdateLayeredWindow(
                new HWND((void*)hwndPtr),
                screenDc,
                &pptDst,
                &psize,
                _cachedMemDc,
                &pptSrc,
                default,
                &blend,
                UPDATE_LAYERED_WINDOW_FLAGS.ULW_ALPHA);
        }
        finally
        {
            _ = PInvoke.ReleaseDC(default, screenDc);
        }
    }

    private void EnsureLayeredBuffer(HDC screenDc, int width, int height)
    {
        if (_cachedMemDc != default && _cachedWidth == width && _cachedHeight == height)
        {
            return;
        }

        ReleaseLayeredBuffer();

        _cachedMemDc = PInvoke.CreateCompatibleDC(screenDc);
        BITMAPINFO bmi = new()
        {
            bmiHeader = new BITMAPINFOHEADER
            {
                biSize = (uint)sizeof(BITMAPINFOHEADER),
                biWidth = width,
                biHeight = -height,
                biPlanes = 1,
                biBitCount = 32,
                biCompression = (uint)BI_COMPRESSION.BI_RGB
            }
        };

        void* bits = null;
        _cachedBitmap = PInvoke.CreateDIBSection(screenDc, &bmi, DIB_USAGE.DIB_RGB_COLORS, &bits, default, 0);
        PInvoke.SelectObject(_cachedMemDc, _cachedBitmap);
        _cachedWidth = width;
        _cachedHeight = height;
    }

    private void ReleaseLayeredBuffer()
    {
        if (_cachedBitmap != default)
        {
            PInvoke.DeleteObject(_cachedBitmap);
            _cachedBitmap = default;
        }

        if (_cachedMemDc != default)
        {
            PInvoke.DeleteDC(_cachedMemDc);
            _cachedMemDc = default;
        }

        _cachedWidth = 0;
        _cachedHeight = 0;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        ReleaseLayeredBuffer();

        foreach (nint fmtPtr in _textFormatCache.Values)
        {
            if (fmtPtr != 0)
            {
                ((IDWriteTextFormat*)fmtPtr)->Release();
            }
        }

        _textFormatCache.Clear();

        if (_tabularTypography != null)
        {
            _tabularTypography->Release();
            _tabularTypography = null;
        }

        if (_roundStrokeStyle != null)
        {
            _roundStrokeStyle->Release();
            _roundStrokeStyle = null;
        }

        if (_dcTarget != null)
        {
            _dcTarget->Release();
            _dcTarget = null;
        }

        if (_dwriteFactory != null)
        {
            _dwriteFactory->Release();
            _dwriteFactory = null;
        }

        if (_d2dFactory != null)
        {
            _d2dFactory->Release();
            _d2dFactory = null;
        }
    }
}

internal readonly unsafe struct ID2D1DCRenderTargetPtr(ID2D1DCRenderTarget* ptr)
{
    public ID2D1DCRenderTarget* Ptr { get; } = ptr;
}
