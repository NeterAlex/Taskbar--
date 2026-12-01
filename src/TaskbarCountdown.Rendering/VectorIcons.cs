using Windows.Win32.Graphics.Direct2D;
using Windows.Win32.Graphics.Direct2D.Common;

namespace TaskbarCountdown.Rendering;

internal enum VectorIconKind
{
    Calendar = 0,
    LunarMoon = 1,
    Briefcase = 2,
    Clock = 3,
    RepeatCycle = 4,
    Flag = 5,
    Target = 6,
    Diamond = 7,

    // Chrome / action icons
    Plus = 100,
    Gear = 101,
    ChevronLeft = 102,
    Pin = 103,
    Pencil = 104,
    Close = 105,
    Export = 106,
    Import = 107,
    ChevronUp = 108,
    ChevronDown = 109,
    ChevronRight = 110,
    DockLeft = 111,
    DockTrayLeft = 112,
    DockCustomOffset = 113,
    CompactAuto = 114,
    CompactCollapse = 115,
    CompactExpand = 116
}

/// <summary>
/// Crisp Direct2D geometric line icons (1.25px round-capped strokes on a 16x16 grid),
/// eliminating heavy system color emojis for a cohesive dbx-inspired engineering aesthetic.
/// </summary>
internal static unsafe class VectorIcons
{
    public static readonly (string Key, VectorIconKind Icon, string Label)[] EventIconChoices =
    [
        ("calendar", VectorIconKind.Calendar, "日程"),
        ("lunar", VectorIconKind.LunarMoon, "农历"),
        ("workday", VectorIconKind.Briefcase, "工作"),
        ("clock", VectorIconKind.Clock, "计时"),
        ("repeat", VectorIconKind.RepeatCycle, "循环"),
        ("flag", VectorIconKind.Flag, "节点"),
        ("target", VectorIconKind.Target, "目标"),
        ("diamond", VectorIconKind.Diamond, "纪念")
    ];

    public static VectorIconKind ResolveEventIcon(string? iconGlyph) => iconGlyph switch
    {
        "lunar" or "🏮" => VectorIconKind.LunarMoon,
        "workday" or "💼" or "☕" => VectorIconKind.Briefcase,
        "clock" => VectorIconKind.Clock,
        "repeat" or "🎉" => VectorIconKind.RepeatCycle,
        "flag" or "🚀" or "✈️" => VectorIconKind.Flag,
        "target" or "🎓" => VectorIconKind.Target,
        "diamond" or "🎂" or "❤️" => VectorIconKind.Diamond,
        _ => VectorIconKind.Calendar
    };

    public static void Draw(
        D2DRenderContext ctx,
        ID2D1RenderTarget* rt,
        VectorIconKind kind,
        float left,
        float top,
        float size,
        D2D1_COLOR_F color,
        float strokeScale = 1f,
        bool filledAccent = false)
    {
        float u = size / 16f;
        float sw = Math.Max(1.1f, 1.3f * strokeScale);
        ID2D1StrokeStyle* ss = ctx.RoundStrokeStyle;

        ID2D1SolidColorBrush* brush = null;
        rt->CreateSolidColorBrush(&color, null, &brush);
        try
        {
            ID2D1Brush* b = (ID2D1Brush*)brush;
            switch (kind)
            {
                case VectorIconKind.Calendar:
                {
                    var box = new D2D1_ROUNDED_RECT
                    {
                        rect = new D2D_RECT_F { left = left + 2f * u, top = top + 3f * u, right = left + 14f * u, bottom = top + 13.5f * u },
                        radiusX = 1.6f * u,
                        radiusY = 1.6f * u
                    };
                    rt->DrawRoundedRectangle(&box, b, sw, ss);
                    Line(rt, b, sw, ss, left, top, u, 2.2f, 6.5f, 13.8f, 6.5f);
                    Line(rt, b, sw, ss, left, top, u, 5.2f, 1.8f, 5.2f, 4.2f);
                    Line(rt, b, sw, ss, left, top, u, 10.8f, 1.8f, 10.8f, 4.2f);
                    break;
                }

                case VectorIconKind.LunarMoon:
                {
                    DrawCrescentMoon(ctx.D2DFactory, rt, b, sw, ss, left, top, u);
                    break;
                }

                case VectorIconKind.Briefcase:
                {
                    var box = new D2D1_ROUNDED_RECT
                    {
                        rect = new D2D_RECT_F { left = left + 2f * u, top = top + 5f * u, right = left + 14f * u, bottom = top + 13.2f * u },
                        radiusX = 1.5f * u,
                        radiusY = 1.5f * u
                    };
                    rt->DrawRoundedRectangle(&box, b, sw, ss);
                    PolyLine(rt, b, sw, ss, left, top, u, [(5.5f, 5f), (5.5f, 2.8f), (10.5f, 2.8f), (10.5f, 5f)]);
                    Line(rt, b, sw, ss, left, top, u, 2.2f, 8.6f, 13.8f, 8.6f);
                    break;
                }

                case VectorIconKind.Clock:
                {
                    var circle = new D2D1_ELLIPSE { point = Pt(left, top, u, 8f, 8f), radiusX = 5.6f * u, radiusY = 5.6f * u };
                    rt->DrawEllipse(&circle, b, sw, ss);
                    PolyLine(rt, b, sw, ss, left, top, u, [(8f, 4.6f), (8f, 8f), (10.6f, 9.6f)]);
                    break;
                }

                case VectorIconKind.RepeatCycle:
                {
                    PolyLine(rt, b, sw, ss, left, top, u, [(3.2f, 7.0f), (3.2f, 4.2f), (11.8f, 4.2f)]);
                    PolyLine(rt, b, sw, ss, left, top, u, [(9.8f, 2.3f), (12.1f, 4.2f), (9.8f, 6.1f)]);
                    PolyLine(rt, b, sw, ss, left, top, u, [(12.8f, 9.0f), (12.8f, 11.8f), (4.2f, 11.8f)]);
                    PolyLine(rt, b, sw, ss, left, top, u, [(6.2f, 9.9f), (3.9f, 11.8f), (6.2f, 13.7f)]);
                    break;
                }

                case VectorIconKind.Flag:
                {
                    Line(rt, b, sw, ss, left, top, u, 3.6f, 2.2f, 3.6f, 14f);
                    PolyLine(rt, b, sw, ss, left, top, u, [(3.6f, 2.8f), (12.8f, 2.8f), (10.6f, 5.6f), (12.8f, 8.4f), (3.6f, 8.4f)]);
                    break;
                }

                case VectorIconKind.Target:
                {
                    var outer = new D2D1_ELLIPSE { point = Pt(left, top, u, 8f, 8f), radiusX = 5.6f * u, radiusY = 5.6f * u };
                    var inner = new D2D1_ELLIPSE { point = Pt(left, top, u, 8f, 8f), radiusX = 2.2f * u, radiusY = 2.2f * u };
                    rt->DrawEllipse(&outer, b, sw, ss);
                    rt->DrawEllipse(&inner, b, sw, ss);
                    break;
                }

                case VectorIconKind.Diamond:
                {
                    PolyLine(rt, b, sw, ss, left, top, u, [(8f, 2f), (13.6f, 8f), (8f, 14f), (2.4f, 8f), (8f, 2f)]);
                    break;
                }

                case VectorIconKind.Plus:
                {
                    Line(rt, b, sw, ss, left, top, u, 8f, 3.2f, 8f, 12.8f);
                    Line(rt, b, sw, ss, left, top, u, 3.2f, 8f, 12.8f, 8f);
                    break;
                }

                case VectorIconKind.Gear:
                {
                    var ring = new D2D1_ELLIPSE { point = Pt(left, top, u, 8f, 8f), radiusX = 3.2f * u, radiusY = 3.2f * u };
                    rt->DrawEllipse(&ring, b, sw, ss);
                    // 8 crisp gear teeth around r=3.5..5.6
                    for (int i = 0; i < 8; i++)
                    {
                        double rad = i * Math.PI / 4.0;
                        float c = (float)Math.Cos(rad);
                        float s = (float)Math.Sin(rad);
                        Line(rt, b, sw, ss, left, top, u, 8f + c * 4.2f, 8f + s * 4.2f, 8f + c * 5.8f, 8f + s * 5.8f);
                    }

                    break;
                }

                case VectorIconKind.ChevronLeft:
                {
                    PolyLine(rt, b, sw, ss, left, top, u, [(10.2f, 3.4f), (5.6f, 8f), (10.2f, 12.6f)]);
                    break;
                }

                case VectorIconKind.Pin:
                {
                    PolyLine(rt, b, sw, ss, left, top, u, [(5.5f, 3.2f), (10.5f, 3.2f), (9.8f, 7.2f), (11.8f, 9.2f), (4.2f, 9.2f), (6.2f, 7.2f), (5.5f, 3.2f)]);
                    Line(rt, b, sw, ss, left, top, u, 8f, 9.4f, 8f, 13.8f);
                    if (filledAccent)
                    {
                        var head = new D2D1_ELLIPSE { point = Pt(left, top, u, 8f, 6.4f), radiusX = 1.6f * u, radiusY = 1.6f * u };
                        rt->FillEllipse(&head, b);
                    }

                    break;
                }

                case VectorIconKind.Pencil:
                {
                    PolyLine(rt, b, sw, ss, left, top, u, [(10.8f, 2.6f), (13.4f, 5.2f), (6.2f, 12.4f), (3f, 13f), (3.6f, 9.8f), (10.8f, 2.6f)]);
                    break;
                }

                case VectorIconKind.Close:
                {
                    Line(rt, b, sw, ss, left, top, u, 4.2f, 4.2f, 11.8f, 11.8f);
                    Line(rt, b, sw, ss, left, top, u, 11.8f, 4.2f, 4.2f, 11.8f);
                    break;
                }

                case VectorIconKind.Export:
                {
                    PolyLine(rt, b, sw, ss, left, top, u, [(3f, 9.8f), (3f, 13f), (13f, 13f), (13f, 9.8f)]);
                    Line(rt, b, sw, ss, left, top, u, 8f, 2.6f, 8f, 9.8f);
                    PolyLine(rt, b, sw, ss, left, top, u, [(5.4f, 5.2f), (8f, 2.6f), (10.6f, 5.2f)]);
                    break;
                }

                case VectorIconKind.Import:
                {
                    PolyLine(rt, b, sw, ss, left, top, u, [(3f, 9.8f), (3f, 13f), (13f, 13f), (13f, 9.8f)]);
                    Line(rt, b, sw, ss, left, top, u, 8f, 2.6f, 8f, 9.8f);
                    PolyLine(rt, b, sw, ss, left, top, u, [(5.4f, 7.2f), (8f, 9.8f), (10.6f, 7.2f)]);
                    break;
                }

                case VectorIconKind.ChevronUp:
                {
                    PolyLine(rt, b, sw, ss, left, top, u, [(4f, 10f), (8f, 5.8f), (12f, 10f)]);
                    break;
                }

                case VectorIconKind.ChevronDown:
                {
                    PolyLine(rt, b, sw, ss, left, top, u, [(4f, 6f), (8f, 10.2f), (12f, 6f)]);
                    break;
                }

                case VectorIconKind.ChevronRight:
                {
                    PolyLine(rt, b, sw, ss, left, top, u, [(5.8f, 3.4f), (10.4f, 8f), (5.8f, 12.6f)]);
                    break;
                }

                case VectorIconKind.DockLeft:
                {
                    Line(rt, b, sw, ss, left, top, u, 2.8f, 3f, 2.8f, 13f);
                    RoundRect(rt, b, sw, ss, left, top, u, 5.2f, 5.2f, 13.2f, 10.8f, 1.5f);
                    break;
                }

                case VectorIconKind.DockTrayLeft:
                {
                    Line(rt, b, sw, ss, left, top, u, 13.2f, 3f, 13.2f, 13f);
                    RoundRect(rt, b, sw, ss, left, top, u, 2.8f, 5.2f, 10.8f, 10.8f, 1.5f);
                    break;
                }

                case VectorIconKind.DockCustomOffset:
                {
                    Line(rt, b, sw, ss, left, top, u, 2.8f, 8f, 13.2f, 8f);
                    PolyLine(rt, b, sw, ss, left, top, u, [(5.4f, 5.4f), (2.6f, 8f), (5.4f, 10.6f)]);
                    PolyLine(rt, b, sw, ss, left, top, u, [(10.6f, 5.4f), (13.4f, 8f), (10.6f, 10.6f)]);
                    break;
                }

                case VectorIconKind.CompactAuto:
                {
                    PolyLine(rt, b, sw, ss, left, top, u, [(2.8f, 5.6f), (2.8f, 3.2f), (5.6f, 3.2f)]);
                    PolyLine(rt, b, sw, ss, left, top, u, [(10.4f, 3.2f), (13.2f, 3.2f), (13.2f, 5.6f)]);
                    PolyLine(rt, b, sw, ss, left, top, u, [(2.8f, 10.4f), (2.8f, 12.8f), (5.6f, 12.8f)]);
                    PolyLine(rt, b, sw, ss, left, top, u, [(10.4f, 12.8f), (13.2f, 12.8f), (13.2f, 10.4f)]);
                    RoundRect(rt, b, sw, ss, left, top, u, 5.6f, 6.2f, 10.4f, 9.8f, 1.2f);
                    break;
                }

                case VectorIconKind.CompactCollapse:
                {
                    Line(rt, b, sw, ss, left, top, u, 8f, 3f, 8f, 13f);
                    Line(rt, b, sw, ss, left, top, u, 2f, 8f, 5.6f, 8f);
                    PolyLine(rt, b, sw, ss, left, top, u, [(3.8f, 5.6f), (5.8f, 8f), (3.8f, 10.4f)]);
                    Line(rt, b, sw, ss, left, top, u, 14f, 8f, 10.4f, 8f);
                    PolyLine(rt, b, sw, ss, left, top, u, [(12.2f, 5.6f), (10.2f, 8f), (12.2f, 10.4f)]);
                    break;
                }

                case VectorIconKind.CompactExpand:
                {
                    Line(rt, b, sw, ss, left, top, u, 8f, 3.2f, 8f, 12.8f);
                    Line(rt, b, sw, ss, left, top, u, 5.8f, 8f, 2.2f, 8f);
                    PolyLine(rt, b, sw, ss, left, top, u, [(4.2f, 5.6f), (2f, 8f), (4.2f, 10.4f)]);
                    Line(rt, b, sw, ss, left, top, u, 10.2f, 8f, 13.8f, 8f);
                    PolyLine(rt, b, sw, ss, left, top, u, [(11.8f, 5.6f), (14f, 8f), (11.8f, 10.4f)]);
                    break;
                }
            }
        }
        finally
        {
            brush->Release();
        }
    }

    private static void DrawCrescentMoon(
        ID2D1Factory* factory,
        ID2D1RenderTarget* rt,
        ID2D1Brush* brush,
        float strokeWidth,
        ID2D1StrokeStyle* strokeStyle,
        float left,
        float top,
        float u)
    {
        ID2D1PathGeometry* geo = null;
        factory->CreatePathGeometry(&geo);
        try
        {
            ID2D1GeometrySink* sink = null;
            geo->Open(&sink);
            try
            {
                sink->BeginFigure(Pt(left, top, u, 11.2f, 3.2f), D2D1_FIGURE_BEGIN.D2D1_FIGURE_BEGIN_HOLLOW);
                var outerArc = new D2D1_ARC_SEGMENT
                {
                    point = Pt(left, top, u, 12.8f, 10.6f),
                    size = new D2D_SIZE_F { width = 5.4f * u, height = 5.4f * u },
                    sweepDirection = D2D1_SWEEP_DIRECTION.D2D1_SWEEP_DIRECTION_COUNTER_CLOCKWISE,
                    arcSize = D2D1_ARC_SIZE.D2D1_ARC_SIZE_LARGE
                };
                sink->AddArc(&outerArc);

                var innerArc = new D2D1_ARC_SEGMENT
                {
                    point = Pt(left, top, u, 11.2f, 3.2f),
                    size = new D2D_SIZE_F { width = 4.4f * u, height = 4.4f * u },
                    sweepDirection = D2D1_SWEEP_DIRECTION.D2D1_SWEEP_DIRECTION_CLOCKWISE,
                    arcSize = D2D1_ARC_SIZE.D2D1_ARC_SIZE_SMALL
                };
                sink->AddArc(&innerArc);
                sink->EndFigure(D2D1_FIGURE_END.D2D1_FIGURE_END_CLOSED);
                sink->Close();
            }
            finally
            {
                sink->Release();
            }

            rt->DrawGeometry((ID2D1Geometry*)geo, brush, strokeWidth, strokeStyle);
        }
        finally
        {
            geo->Release();
        }
    }

    private static D2D_POINT_2F Pt(float left, float top, float u, float x, float y) =>
        new() { x = left + x * u, y = top + y * u };

    private static void RoundRect(
        ID2D1RenderTarget* rt,
        ID2D1Brush* b,
        float sw,
        ID2D1StrokeStyle* ss,
        float left,
        float top,
        float u,
        float x1,
        float y1,
        float x2,
        float y2,
        float radius)
    {
        var rr = new D2D1_ROUNDED_RECT
        {
            rect = new D2D_RECT_F { left = left + x1 * u, top = top + y1 * u, right = left + x2 * u, bottom = top + y2 * u },
            radiusX = radius * u,
            radiusY = radius * u
        };
        rt->DrawRoundedRectangle(&rr, b, sw, ss);
    }

    private static void Line(
        ID2D1RenderTarget* rt,
        ID2D1Brush* b,
        float sw,
        ID2D1StrokeStyle* ss,
        float left,
        float top,
        float u,
        float x1,
        float y1,
        float x2,
        float y2) =>
        rt->DrawLine(Pt(left, top, u, x1, y1), Pt(left, top, u, x2, y2), b, sw, ss);

    private static void PolyLine(
        ID2D1RenderTarget* rt,
        ID2D1Brush* b,
        float sw,
        ID2D1StrokeStyle* ss,
        float left,
        float top,
        float u,
        ReadOnlySpan<(float X, float Y)> pts)
    {
        for (int i = 0; i < pts.Length - 1; i++)
        {
            Line(rt, b, sw, ss, left, top, u, pts[i].X, pts[i].Y, pts[i + 1].X, pts[i + 1].Y);
        }
    }
}
