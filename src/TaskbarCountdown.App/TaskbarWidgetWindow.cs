using System.Runtime.InteropServices;
using TaskbarCountdown.Core.Layout;
using TaskbarCountdown.Core.Models;
using TaskbarCountdown.Rendering;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

namespace TaskbarCountdown.App;

internal interface IWidgetHostCallbacks
{
    void OnWidgetClicked(TaskbarWidgetWindow widget);
    void OnWidgetDoubleClicked(TaskbarWidgetWindow widget);
    void OnWidgetRightClicked(TaskbarWidgetWindow widget, int screenX, int screenY);
    void OnWidgetMouseWheel(int delta);
    void OnWidgetHoverTimeout(TaskbarWidgetWindow widget);
    void OnWidgetHoverEnded(TaskbarWidgetWindow widget);
}

internal sealed unsafe class TaskbarWidgetWindow : IDisposable
{
    private const string ClassName = "TaskbarCountdown_WidgetWindow";
    private const nuint TimerIdHoverTip = 10;
    private const uint HoverTipDelayMs = 400;
    private static ushort _sClassAtom;

    private readonly TaskbarWidgetRenderer _renderer;
    private readonly IWidgetHostCallbacks _callbacks;
    private readonly GCHandle _selfHandle;

    private HWND _hwnd;
    private readonly HCURSOR _handCursor;
    private nint _attachedTaskbarHwnd;
    private bool _embeddedAsChild;
    private bool _isHovered;
    private bool _isPressed;
    private bool _trackingLeave;
    private bool _isCurrentlyShown;
    private bool _nativeWindowDestroyed;
    private WidgetRenderInput? _lastRenderInput;
    private bool _disposed;

    public TaskbarPlacementResult LastPlacement { get; private set; }
    public nint HwndPtr => (nint)_hwnd.Value;
    public bool NeedsRecreation => _nativeWindowDestroyed;
    public bool HasValidWindow => _hwnd != default && PInvoke.IsWindow(_hwnd);

    public TaskbarWidgetWindow(TaskbarWidgetRenderer renderer, IWidgetHostCallbacks callbacks)
    {
        _renderer = renderer;
        _callbacks = callbacks;
        _selfHandle = GCHandle.Alloc(this);
        _handCursor = PInvoke.LoadCursor(default, PInvoke.IDC_HAND);

        if (_sClassAtom == 0)
        {
            _sClassAtom = WindowHelpers.RegisterWindowClass(ClassName, &WndProc, PInvoke.IDC_HAND);
        }

        fixed (char* pClass = ClassName)
        fixed (char* pTitle = "TaskbarCountdownWidget")
        {
            _hwnd = PInvoke.CreateWindowEx(
                WINDOW_EX_STYLE.WS_EX_LAYERED | WINDOW_EX_STYLE.WS_EX_TOOLWINDOW | WINDOW_EX_STYLE.WS_EX_NOACTIVATE | WINDOW_EX_STYLE.WS_EX_TOPMOST,
                new PCWSTR(pClass),
                new PCWSTR(pTitle),
                WINDOW_STYLE.WS_POPUP,
                0, 0, 120, 40,
                default,
                default,
                PInvoke.GetModuleHandle((PCWSTR)null),
                null);
        }

        WindowHelpers.SetWindowUserData(_hwnd, _selfHandle);
    }

    public void UpdateAndRender(
        nint taskbarHwnd,
        TaskbarPlacementResult placement,
        bool compatibilityTopMostMode,
        bool isFullscreenOccluded,
        CountdownEvaluation? evaluation,
        int activeIndex,
        int totalPinnedCount,
        float dpiScale,
        float fontScale,
        ThemeColors palette)
    {
        if (_disposed || _hwnd == default)
        {
            return;
        }

        if (!placement.IsVisible || (compatibilityTopMostMode && isFullscreenOccluded))
        {
            if (_isCurrentlyShown)
            {
                PInvoke.ShowWindow(_hwnd, SHOW_WINDOW_CMD.SW_HIDE);
                _isCurrentlyShown = false;
            }

            LastPlacement = placement;
            return;
        }

        bool rebindChanged = EnsureParentBinding(taskbarHwnd, compatibilityTopMostMode);
        bool geometryChanged = rebindChanged || !_isCurrentlyShown || LastPlacement != placement;
        LastPlacement = placement;

        if (geometryChanged)
        {
            bool positioned;
            if (_embeddedAsChild)
            {
                positioned = PInvoke.SetWindowPos(
                    _hwnd,
                    HWND.HWND_TOP,
                    placement.RelativeX,
                    placement.RelativeY,
                    placement.Width,
                    placement.Height,
                    SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE | SET_WINDOW_POS_FLAGS.SWP_SHOWWINDOW);
            }
            else
            {
                positioned = PInvoke.SetWindowPos(
                    _hwnd,
                    HWND.HWND_TOPMOST,
                    placement.ScreenX,
                    placement.ScreenY,
                    placement.Width,
                    placement.Height,
                    SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE | SET_WINDOW_POS_FLAGS.SWP_SHOWWINDOW);
            }

            if (!positioned)
            {
                _isCurrentlyShown = false;
                return;
            }

            _isCurrentlyShown = true;
        }

        var renderInput = new WidgetRenderInput(
            ActiveEvaluation: evaluation,
            ActiveIndex: activeIndex,
            TotalPinnedCount: totalPinnedCount,
            IsHovered: _isHovered,
            IsPressed: _isPressed,
            IsCompact: placement.UseCompactMode,
            DpiScale: dpiScale,
            FontScale: fontScale,
            Palette: palette);

        _lastRenderInput = renderInput;
        _renderer.Render(
            (nint)_hwnd.Value,
            placement.ScreenX,
            placement.ScreenY,
            placement.Width,
            placement.Height,
            renderInput);
    }

    /// <summary>
    /// Fast hover/press redraw using cached placement and state with zero UIA or SetWindowPos calls.
    /// </summary>
    public void RenderHoverStateOnly()
    {
        if (_disposed || _hwnd == default || !_isCurrentlyShown || !LastPlacement.IsVisible || _lastRenderInput is not { } cached)
        {
            return;
        }

        WidgetRenderInput updated = cached with { IsHovered = _isHovered, IsPressed = _isPressed };
        _lastRenderInput = updated;
        _renderer.Render(
            (nint)_hwnd.Value,
            LastPlacement.ScreenX,
            LastPlacement.ScreenY,
            LastPlacement.Width,
            LastPlacement.Height,
            updated);
    }

    public void SetHiddenByOcclusion(bool hidden)
    {
        if (_disposed || _hwnd == default || !LastPlacement.IsVisible)
        {
            return;
        }

        bool isVisible = PInvoke.IsWindowVisible(_hwnd);
        if (hidden && (_isCurrentlyShown || isVisible))
        {
            PInvoke.ShowWindow(_hwnd, SHOW_WINDOW_CMD.SW_HIDE);
            _isCurrentlyShown = false;
        }
        else if (!hidden && (!_isCurrentlyShown || !isVisible))
        {
            if (PInvoke.SetWindowPos(
                _hwnd,
                _embeddedAsChild ? HWND.HWND_TOP : HWND.HWND_TOPMOST,
                0, 0, 0, 0,
                SET_WINDOW_POS_FLAGS.SWP_NOMOVE | SET_WINDOW_POS_FLAGS.SWP_NOSIZE | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE | SET_WINDOW_POS_FLAGS.SWP_SHOWWINDOW))
            {
                _isCurrentlyShown = true;
            }
        }
    }

    public void ReassertZOrder()
    {
        if (_disposed || _hwnd == default || !LastPlacement.IsVisible)
        {
            return;
        }

        HWND insertAfter = _embeddedAsChild ? HWND.HWND_TOP : HWND.HWND_TOPMOST;
        PInvoke.SetWindowPos(
            _hwnd,
            insertAfter,
            0, 0, 0, 0,
            SET_WINDOW_POS_FLAGS.SWP_NOMOVE | SET_WINDOW_POS_FLAGS.SWP_NOSIZE | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE);
    }

    private bool EnsureParentBinding(nint taskbarHwnd, bool compatibilityTopMostMode)
    {
        bool wantChild = !compatibilityTopMostMode && taskbarHwnd != 0 && PInvoke.IsWindow(new HWND((void*)taskbarHwnd));

        if (wantChild)
        {
            if (!_embeddedAsChild || _attachedTaskbarHwnd != taskbarHwnd)
            {
                nint style = PInvoke.GetWindowLongPtr(_hwnd, WINDOW_LONG_PTR_INDEX.GWL_STYLE);
                style = (style & ~unchecked((nint)(uint)WINDOW_STYLE.WS_POPUP)) | (nint)WINDOW_STYLE.WS_CHILD;
                PInvoke.SetWindowLongPtr(_hwnd, WINDOW_LONG_PTR_INDEX.GWL_STYLE, style);

                nint exStyle = PInvoke.GetWindowLongPtr(_hwnd, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);
                exStyle &= ~(nint)WINDOW_EX_STYLE.WS_EX_TOPMOST;
                PInvoke.SetWindowLongPtr(_hwnd, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE, exStyle);

                _ = PInvoke.SetParent(_hwnd, new HWND((void*)taskbarHwnd));
                if (PInvoke.GetParent(_hwnd).Value == (void*)taskbarHwnd)
                {
                    _embeddedAsChild = true;
                    _attachedTaskbarHwnd = taskbarHwnd;
                }
                else
                {
                    SwitchToTopMostStyles();
                }

                return true;
            }
        }
        else if (_embeddedAsChild || _attachedTaskbarHwnd != 0)
        {
            SwitchToTopMostStyles();
            return true;
        }

        return false;
    }

    private void SwitchToTopMostStyles()
    {
        PInvoke.SetParent(_hwnd, default);
        nint style = PInvoke.GetWindowLongPtr(_hwnd, WINDOW_LONG_PTR_INDEX.GWL_STYLE);
        style = (style & ~(nint)WINDOW_STYLE.WS_CHILD) | unchecked((nint)(uint)WINDOW_STYLE.WS_POPUP);
        PInvoke.SetWindowLongPtr(_hwnd, WINDOW_LONG_PTR_INDEX.GWL_STYLE, style);

        nint exStyle = PInvoke.GetWindowLongPtr(_hwnd, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);
        exStyle |= (nint)WINDOW_EX_STYLE.WS_EX_TOPMOST;
        PInvoke.SetWindowLongPtr(_hwnd, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE, exStyle);

        _embeddedAsChild = false;
        _attachedTaskbarHwnd = 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvStdcall)])]
    private static LRESULT WndProc(HWND hwnd, uint msg, WPARAM wParam, LPARAM lParam)
    {
        TaskbarWidgetWindow? self = WindowHelpers.GetWindowUserData<TaskbarWidgetWindow>(hwnd);
        if (self is null)
        {
            return PInvoke.DefWindowProc(hwnd, msg, wParam, lParam);
        }

        if (msg == PInvoke.WM_NCDESTROY)
        {
            PInvoke.KillTimer(hwnd, TimerIdHoverTip);
            PInvoke.SetWindowLongPtr(hwnd, WINDOW_LONG_PTR_INDEX.GWLP_USERDATA, 0);
            self._hwnd = default;
            self._attachedTaskbarHwnd = 0;
            self._embeddedAsChild = false;
            self._isCurrentlyShown = false;
            self._nativeWindowDestroyed = true;
            self._lastRenderInput = null;
            return PInvoke.DefWindowProc(hwnd, msg, wParam, lParam);
        }

        if (self._disposed)
        {
            return PInvoke.DefWindowProc(hwnd, msg, wParam, lParam);
        }

        switch (msg)
        {
            case PInvoke.WM_NCHITTEST:
                return (LRESULT)1; // HTCLIENT - handle locally without parent forwarding

            case PInvoke.WM_SETCURSOR:
                PInvoke.SetCursor(self._handCursor);
                return (LRESULT)1;

            case PInvoke.WM_MOUSEACTIVATE:
                return (LRESULT)(nint)3; // MA_NOACTIVATE

            case PInvoke.WM_MOUSEMOVE:
                if (!self._trackingLeave)
                {
                    self._trackingLeave = true;
                    WindowHelpers.TrackMouseLeave(hwnd);
                }

                if (!self._isHovered)
                {
                    self._isHovered = true;
                    self.RenderHoverStateOnly();
                    PInvoke.SetTimer(hwnd, TimerIdHoverTip, HoverTipDelayMs, null);
                }

                return (LRESULT)0;

            case PInvoke.WM_TIMER:
                if (wParam.Value == TimerIdHoverTip)
                {
                    PInvoke.KillTimer(hwnd, TimerIdHoverTip);
                    if (self._isHovered && !self._isPressed)
                    {
                        self._callbacks.OnWidgetHoverTimeout(self);
                    }

                    return (LRESULT)0;
                }

                break;

            case PInvoke.WM_MOUSELEAVE:
                PInvoke.KillTimer(hwnd, TimerIdHoverTip);
                self._trackingLeave = false;
                self._callbacks.OnWidgetHoverEnded(self);
                if (self._isHovered || self._isPressed)
                {
                    self._isHovered = false;
                    self._isPressed = false;
                    self.RenderHoverStateOnly();
                }

                return (LRESULT)0;

            case PInvoke.WM_LBUTTONDOWN:
                PInvoke.KillTimer(hwnd, TimerIdHoverTip);
                self._callbacks.OnWidgetHoverEnded(self);
                self._isPressed = true;
                self.RenderHoverStateOnly();
                return (LRESULT)0;

            case PInvoke.WM_LBUTTONUP:
                self._isPressed = false;
                self.RenderHoverStateOnly();
                self._callbacks.OnWidgetClicked(self);
                return (LRESULT)0;

            case PInvoke.WM_LBUTTONDBLCLK:
                self._callbacks.OnWidgetDoubleClicked(self);
                return (LRESULT)0;

            case PInvoke.WM_RBUTTONUP:
                PInvoke.KillTimer(hwnd, TimerIdHoverTip);
                self._callbacks.OnWidgetHoverEnded(self);
                if (PInvoke.GetCursorPos(out var pt))
                {
                    self._callbacks.OnWidgetRightClicked(self, pt.X, pt.Y);
                }

                return (LRESULT)0;

            case PInvoke.WM_MOUSEWHEEL:
                PInvoke.KillTimer(hwnd, TimerIdHoverTip);
                self._callbacks.OnWidgetHoverEnded(self);
                int delta = WindowHelpers.SignedHighWord(wParam.Value);
                self._callbacks.OnWidgetMouseWheel(delta);
                return (LRESULT)0;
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
