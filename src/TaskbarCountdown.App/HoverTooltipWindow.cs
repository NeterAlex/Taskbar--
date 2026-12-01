using System.Runtime.InteropServices;
using TaskbarCountdown.Core.Layout;
using TaskbarCountdown.Core.Models;
using TaskbarCountdown.Rendering;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

namespace TaskbarCountdown.App;

/// <summary>
/// Read-only floating dbx hover summary card triggered after hovering over a taskbar widget.
/// </summary>
internal sealed unsafe class HoverTooltipWindow : IDisposable
{
    private const string ClassName = "TaskbarCountdown_HoverTooltip";
    private static ushort _sClassAtom;

    private readonly HoverTooltipRenderer _renderer;
    private readonly GCHandle _selfHandle;
    private HWND _hwnd;
    private bool _visible;
    private bool _disposed;

    public bool IsVisible => _visible;

    public HoverTooltipWindow(HoverTooltipRenderer renderer)
    {
        _renderer = renderer;
        _selfHandle = GCHandle.Alloc(this);

        if (_sClassAtom == 0)
        {
            _sClassAtom = WindowHelpers.RegisterWindowClass(ClassName, &WndProc, PInvoke.IDC_ARROW);
        }

        fixed (char* pClass = ClassName)
        fixed (char* pTitle = "TaskbarCountdownTooltip")
        {
            _hwnd = PInvoke.CreateWindowEx(
                WINDOW_EX_STYLE.WS_EX_LAYERED
                | WINDOW_EX_STYLE.WS_EX_TOOLWINDOW
                | WINDOW_EX_STYLE.WS_EX_NOACTIVATE
                | WINDOW_EX_STYLE.WS_EX_TOPMOST
                | WINDOW_EX_STYLE.WS_EX_TRANSPARENT,
                new PCWSTR(pClass),
                new PCWSTR(pTitle),
                WINDOW_STYLE.WS_POPUP,
                0, 0, 1, 1,
                default,
                default,
                PInvoke.GetModuleHandle((PCWSTR)null),
                null);
        }

        WindowHelpers.SetWindowUserData(_hwnd, _selfHandle);
    }

    public void ShowNear(
        TaskbarPlacementResult anchorLayout,
        PixelRect monitorRect,
        float dpiScale,
        CountdownEvaluation? active,
        IReadOnlyList<CountdownEvaluation> allEvaluations,
        ThemeColors palette)
    {
        if (_disposed || _hwnd == default)
        {
            return;
        }

        float s = Math.Clamp(dpiScale, 1f, 4f);
        var (widthPx, heightPx) = HoverTooltipRenderer.MeasureSize(allEvaluations, s);
        int gapPx = (int)Math.Ceiling(6f * s);

        PixelRect anchorRect = new(anchorLayout.ScreenX, anchorLayout.ScreenY, anchorLayout.ScreenX + anchorLayout.Width, anchorLayout.ScreenY + anchorLayout.Height);
        int minX = monitorRect.Left + 4;
        int maxX = Math.Max(minX, monitorRect.Right - widthPx - 4);
        int x = Math.Clamp(anchorRect.Left + (anchorRect.Width - widthPx) / 2, minX, maxX);

        bool bottomTaskbar = anchorRect.Top >= monitorRect.Top + (monitorRect.Height / 2);
        int y = bottomTaskbar
            ? anchorRect.Top - heightPx - gapPx
            : anchorRect.Bottom + gapPx;

        _renderer.Render((nint)_hwnd.Value, x, y, widthPx, heightPx, s, active, allEvaluations, palette);
        PresentAt(x, y, widthPx, heightPx);
    }

    public void ShowTextAt(
        PixelRect anchorRect,
        PixelRect monitorRect,
        float dpiScale,
        string text,
        ThemeColors palette)
    {
        if (_disposed || _hwnd == default || string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        float s = Math.Clamp(dpiScale, 1f, 4f);
        var (widthPx, heightPx) = _renderer.MeasureTextTip(text, s);
        int gapPx = (int)Math.Ceiling(6f * s);

        int minX = monitorRect.Left + 4;
        int maxX = Math.Max(minX, monitorRect.Right - widthPx - 4);
        int x = Math.Clamp(anchorRect.Left + ((anchorRect.Width - widthPx) / 2), minX, maxX);

        bool canFitAbove = anchorRect.Top - heightPx - gapPx >= monitorRect.Top + 4;
        int y = canFitAbove
            ? anchorRect.Top - heightPx - gapPx
            : Math.Min(monitorRect.Bottom - heightPx - 4, anchorRect.Bottom + gapPx);

        _renderer.RenderTextTip((nint)_hwnd.Value, x, y, widthPx, heightPx, s, text, palette);
        PresentAt(x, y, widthPx, heightPx);
    }

    private void PresentAt(int x, int y, int widthPx, int heightPx)
    {
        if (!_visible)
        {
            PInvoke.ShowWindow(_hwnd, SHOW_WINDOW_CMD.SW_SHOWNOACTIVATE);
            _visible = true;
        }

        PInvoke.SetWindowPos(
            _hwnd,
            new HWND((void*)-1), // HWND_TOPMOST
            x,
            y,
            widthPx,
            heightPx,
            SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE | SET_WINDOW_POS_FLAGS.SWP_SHOWWINDOW | SET_WINDOW_POS_FLAGS.SWP_NOOWNERZORDER);
    }

    public void Hide()
    {
        if (_hwnd != default && _visible)
        {
            PInvoke.ShowWindow(_hwnd, SHOW_WINDOW_CMD.SW_HIDE);
            _visible = false;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvStdcall)])]
    private static LRESULT WndProc(HWND hwnd, uint msg, WPARAM wParam, LPARAM lParam)
    {
        if (msg == PInvoke.WM_MOUSEACTIVATE)
        {
            return (LRESULT)(nint)3; // MA_NOACTIVATE
        }

        return PInvoke.DefWindowProc(hwnd, msg, wParam, lParam);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_hwnd != default)
        {
            PInvoke.DestroyWindow(_hwnd);
            _hwnd = default;
        }

        if (_selfHandle.IsAllocated)
        {
            _selfHandle.Free();
        }
    }
}
