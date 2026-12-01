using System.Runtime.InteropServices;
using TaskbarCountdown.Core.Layout;
using TaskbarCountdown.Core.Models;
using TaskbarCountdown.Interop.Win32;
using TaskbarCountdown.Rendering;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Direct2D;
using Windows.Win32.Graphics.Direct2D.Common;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.UI.Controls;
using Windows.Win32.UI.WindowsAndMessaging;

namespace TaskbarCountdown.App;

internal interface IFlyoutHostCallbacks
{
    void OnFlyoutAction(FlyoutActionKind action, int intParam, Guid eventId, string? stringParam);
    void OnListRowRightClicked(Guid eventId, int screenX, int screenY);
    IReadOnlyList<CountdownEvaluation> GetEvaluations();
    Guid? GetActivePinnedId();
    TaskbarSettings GetSettings();
    ThemeColors GetCurrentTheme();
    EventEditorDraft GetDraft();
    string? GetSettingsToast();
    bool IsAdvancedSettingsOpen();
    bool IsTransparencyEnabled();
}

internal sealed unsafe class FlyoutWindow : IDisposable
{
    private const string ClassName = "TaskbarCountdown_AcrylicFlyout";
    private const int TitleEditControlId = 1001;
    private const nuint TimerIdIdleReleaseGpu = 20;
    private const uint IdleReleaseGpuMs = 30_000;
    private const nuint TimerIdZoneTooltip = 21;
    private const uint ZoneTooltipDelayMs = 350;
    private const nuint TimerIdDragAutoScroll = 22;
    private const uint DragAutoScrollMs = 30;
    private static ushort _sClassAtom;

    private readonly D2DRenderContext _d2dContext;
    private readonly FlyoutRenderer _renderer;
    private readonly IFlyoutHostCallbacks _callbacks;
    private readonly GCHandle _selfHandle;

    private HWND _hwnd;
    private HWND _titleEditHwnd;
    private nint _origEditWndProc;
    private DeleteObjectHFONTSafeHandle? _editFont;
    private HBRUSH _editBgBrush;
    private uint _editBgBrushRgb;

    private ID2D1HwndRenderTarget* _hwndRt;
    private List<FlyoutHitZone> _hitZones = [];
    private FlyoutPage _currentPage = FlyoutPage.List;
    private int _widthPx = 368;
    private int _heightPx = 340;
    private float _dpiScale = 1.0f;
    private int _scrollOffsetPx;
    private float _hoverX = -1f;
    private float _hoverY = -1f;
    private int _lastHoverZoneIndex = -1;
    private HoverTooltipWindow? _zoneTooltip;
    private readonly HCURSOR _dragCursor;
    private Guid _dragCandidateId;
    private int _dragOriginIndex = -1;
    private int _dragTargetIndex = -1;
    private float _dragStartX;
    private float _dragStartY;
    private float _dragGrabOffsetY;
    private float _dragCurrentY;
    private bool _isDraggingRow;
    private bool _trackingLeave;
    private bool _suppressEditChange;
    private bool _isTitleFocused;
    private bool _disposed;

    public bool IsVisible => _hwnd != default && PInvoke.IsWindowVisible(_hwnd);
    public long LastClosedTickMs { get; private set; }
    public FlyoutPage CurrentPage => _currentPage;
    public bool SuppressDeactivateHide { get; set; }
    public nint HwndPtr => (nint)_hwnd.Value;

    public FlyoutWindow(D2DRenderContext d2dContext, FlyoutRenderer renderer, IFlyoutHostCallbacks callbacks)
    {
        _d2dContext = d2dContext;
        _renderer = renderer;
        _callbacks = callbacks;
        _selfHandle = GCHandle.Alloc(this);
        _dragCursor = PInvoke.LoadCursor(default, PInvoke.IDC_SIZENS);

        if (_sClassAtom == 0)
        {
            _sClassAtom = WindowHelpers.RegisterWindowClass(ClassName, &WndProc, PInvoke.IDC_ARROW);
        }

        fixed (char* pClass = ClassName)
        fixed (char* pTitle = "TaskbarCountdownFlyout")
        {
            _hwnd = PInvoke.CreateWindowEx(
                WINDOW_EX_STYLE.WS_EX_TOOLWINDOW | WINDOW_EX_STYLE.WS_EX_TOPMOST,
                new PCWSTR(pClass),
                new PCWSTR(pTitle),
                WINDOW_STYLE.WS_POPUP | WINDOW_STYLE.WS_CLIPCHILDREN,
                0, 0, _widthPx, _heightPx,
                default,
                default,
                PInvoke.GetModuleHandle((PCWSTR)null),
                null);
        }

        WindowHelpers.SetWindowUserData(_hwnd, _selfHandle);
        CreateTitleEditChild();
    }

    private void EnsureRenderTarget()
    {
        if (_hwndRt == null && _hwnd != default)
        {
            _hwndRt = _d2dContext.CreateHwndRenderTarget((nint)_hwnd.Value, (uint)Math.Max(1, _widthPx), (uint)Math.Max(1, _heightPx));
        }
    }

    private void ReleaseRenderTarget()
    {
        if (_hwndRt != null)
        {
            _hwndRt->Release();
            _hwndRt = null;
        }
    }

    public void ShowAt(PixelRect anchorRect, PixelRect monitorRect, float dpiScale, FlyoutPage page)
    {
        if (_hwnd != default)
        {
            PInvoke.KillTimer(_hwnd, TimerIdIdleReleaseGpu);
        }

        _currentPage = page;
        float clampedDpi = Math.Clamp(dpiScale, 1.0f, 4.0f);
        if (Math.Abs(clampedDpi - _dpiScale) > 0.01f)
        {
            _dpiScale = clampedDpi;
            RecreateEditFont();
        }
        else
        {
            _dpiScale = clampedDpi;
        }

        _scrollOffsetPx = 0;
        _hoverX = -1f;
        _hoverY = -1f;
        _lastHoverZoneIndex = -1;
        ResetDragState(releaseCapture: true);
        HideZoneTooltip();

        UpdateLayoutSizeAndPosition(anchorRect, monitorRect);
        EnsureRenderTarget();
        ApplyBackdrop();

        SyncTitleEditVisibilityAndText();

        PInvoke.ShowWindow(_hwnd, SHOW_WINDOW_CMD.SW_SHOW);
        PInvoke.SetForegroundWindow(_hwnd);
        if (_currentPage == FlyoutPage.Editor && _titleEditHwnd != default)
        {
            PInvoke.SetFocus(_titleEditHwnd);
        }

        PInvoke.InvalidateRect(_hwnd, (RECT?)null, false);
    }

    public void SwitchPage(FlyoutPage page, PixelRect anchorRect, PixelRect monitorRect, float? dpiScale = null)
    {
        _currentPage = page;
        if (dpiScale is { } ds)
        {
            float clampedDpi = Math.Clamp(ds, 1.0f, 4.0f);
            if (Math.Abs(clampedDpi - _dpiScale) > 0.01f)
            {
                _dpiScale = clampedDpi;
                RecreateEditFont();
            }
        }

        _scrollOffsetPx = 0;
        _lastHoverZoneIndex = -1;
        ResetDragState(releaseCapture: true);
        HideZoneTooltip();
        UpdateLayoutSizeAndPosition(anchorRect, monitorRect);
        EnsureRenderTarget();
        SyncTitleEditVisibilityAndText();
        if (_currentPage == FlyoutPage.Editor && _titleEditHwnd != default)
        {
            PInvoke.SetFocus(_titleEditHwnd);
        }

        PInvoke.InvalidateRect(_hwnd, (RECT?)null, false);
    }

    public void RefreshVisuals(PixelRect anchorRect, PixelRect monitorRect, float? dpiScale = null)
    {
        if (!IsVisible)
        {
            return;
        }

        if (dpiScale is { } ds)
        {
            float clampedDpi = Math.Clamp(ds, 1.0f, 4.0f);
            if (Math.Abs(clampedDpi - _dpiScale) > 0.01f)
            {
                _dpiScale = clampedDpi;
                RecreateEditFont();
            }
        }

        UpdateLayoutSizeAndPosition(anchorRect, monitorRect);
        EnsureRenderTarget();
        ApplyBackdrop();
        SyncTitleEditVisibilityAndText();
        PInvoke.InvalidateRect(_hwnd, (RECT?)null, false);
    }

    private void ApplyBackdrop()
    {
        if (_hwnd.IsNull)
        {
            return;
        }

        NativeThemeReader.ApplyWin11PopupBackdrop(
            (nint)_hwnd.Value,
            _callbacks.GetCurrentTheme().IsDark,
            _callbacks.GetSettings().Backdrop,
            _callbacks.IsTransparencyEnabled());
    }

    public void Hide()
    {
        ResetDragState(releaseCapture: true);
        HideZoneTooltip();
        if (_hwnd != default && IsVisible)
        {
            PInvoke.ShowWindow(_hwnd, SHOW_WINDOW_CMD.SW_HIDE);
            LastClosedTickMs = Environment.TickCount64;
            PInvoke.SetTimer(_hwnd, TimerIdIdleReleaseGpu, IdleReleaseGpuMs, null);
        }
    }

    private void UpdateLayoutSizeAndPosition(PixelRect anchorRect, PixelRect monitorRect)
    {
        int count = _callbacks.GetEvaluations().Count;
        EventEditorDraft draft = _callbacks.GetDraft();
        TaskbarSettings settings = _callbacks.GetSettings();
        _widthPx = (int)Math.Ceiling(FlyoutRenderer.BaseWidthDip * _dpiScale);
        _heightPx = FlyoutRenderer.MeasureDesiredHeightPx(
            _currentPage,
            count,
            _dpiScale,
            ruleKindIndex: draft.RuleKindIndex,
            isCalendarOpen: draft.RuleKindIndex == 0 && draft.IsCalendarPopupOpen,
            hasCustomOffset: settings.Anchor == DockAnchor.CustomOffset,
            advancedSettingsOpen: _callbacks.IsAdvancedSettingsOpen());

        int gap = (int)Math.Round(8 * _dpiScale);
        int margin = (int)Math.Round(12 * _dpiScale);

        int centerX = anchorRect.Left + (anchorRect.Width / 2);
        int x = centerX - (_widthPx / 2);
        x = Math.Clamp(x, monitorRect.Left + margin, Math.Max(monitorRect.Left + margin, monitorRect.Right - _widthPx - margin));

        // Open above taskbar if taskbar is in lower half of monitor, otherwise open below
        bool openAbove = anchorRect.Top >= monitorRect.Top + (monitorRect.Height / 2);
        int y = openAbove ? anchorRect.Top - _heightPx - gap : anchorRect.Bottom + gap;
        y = Math.Clamp(y, monitorRect.Top + margin, Math.Max(monitorRect.Top + margin, monitorRect.Bottom - _heightPx - margin));

        PInvoke.SetWindowPos(
            _hwnd,
            HWND.HWND_TOPMOST,
            x, y, _widthPx, _heightPx,
            SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE);

        if (_hwndRt != null)
        {
            var sz = new D2D_SIZE_U { width = (uint)Math.Max(1, _widthPx), height = (uint)Math.Max(1, _heightPx) };
            _hwndRt->Resize(&sz);
        }
    }

    private void CreateTitleEditChild()
    {
        fixed (char* pClass = "EDIT")
        fixed (char* pText = "")
        {
            _titleEditHwnd = PInvoke.CreateWindowEx(
                WINDOW_EX_STYLE.WS_EX_LAYERED,
                new PCWSTR(pClass),
                new PCWSTR(pText),
                WINDOW_STYLE.WS_CHILD | (WINDOW_STYLE)PInvoke.ES_AUTOHSCROLL,
                16, 68, 300, 22,
                _hwnd,
                new HMENU((void*)TitleEditControlId),
                PInvoke.GetModuleHandle((PCWSTR)null),
                null);
        }

        RecreateEditFont();

        if (_titleEditHwnd != default)
        {
            // Force opaque alpha compositing so GDI child text never bleeds transparent over DWM Acrylic/Mica glass
            PInvoke.SetLayeredWindowAttributes(_titleEditHwnd, default, 255, LAYERED_WINDOW_ATTRIBUTES_FLAGS.LWA_ALPHA);
            WindowHelpers.SetWindowUserData(_titleEditHwnd, _selfHandle);
            _origEditWndProc = PInvoke.SetWindowLongPtr(
                _titleEditHwnd,
                WINDOW_LONG_PTR_INDEX.GWLP_WNDPROC,
                (nint)(delegate* unmanaged[Stdcall]<HWND, uint, WPARAM, LPARAM, LRESULT>)&EditSubclassWndProc);

            const string cue = "输入事件名称";
            fixed (char* pCue = cue)
            {
                PInvoke.SendMessage(_titleEditHwnd, PInvoke.EM_SETCUEBANNER, (WPARAM)1, (LPARAM)(nint)pCue);
            }
        }
    }

    private void RecreateEditFont()
    {
        if (_titleEditHwnd == default)
        {
            return;
        }

        _editFont?.Dispose();
        int heightPx = -(int)Math.Round(14 * _dpiScale);
        _editFont = PInvoke.CreateFont(
            heightPx, 0, 0, 0, 500, 0, 0, 0,
            FONT_CHARSET.DEFAULT_CHARSET,
            FONT_OUTPUT_PRECISION.OUT_DEFAULT_PRECIS,
            FONT_CLIP_PRECISION.CLIP_DEFAULT_PRECIS,
            FONT_QUALITY.CLEARTYPE_QUALITY,
            (uint)FONT_PITCH.DEFAULT_PITCH,
            "Segoe UI Variable Text");

        PInvoke.SendMessage(_titleEditHwnd, PInvoke.WM_SETFONT, (WPARAM)(nuint)_editFont.DangerousGetHandle(), (LPARAM)1);
    }

    private void SyncTitleEditVisibilityAndText()
    {
        if (_titleEditHwnd == default)
        {
            return;
        }

        if (_currentPage == FlyoutPage.Editor)
        {
            EventEditorDraft draft = _callbacks.GetDraft();
            _suppressEditChange = true;
            try
            {
                PInvoke.SetWindowText(_titleEditHwnd, draft.Title);
                PInvoke.SendMessage(_titleEditHwnd, PInvoke.EM_SETSEL, (WPARAM)0, (LPARAM)(-1));
            }
            finally
            {
                _suppressEditChange = false;
            }

            PInvoke.ShowWindow(_titleEditHwnd, SHOW_WINDOW_CMD.SW_SHOW);
        }
        else
        {
            PInvoke.ShowWindow(_titleEditHwnd, SHOW_WINDOW_CMD.SW_HIDE);
        }
    }

    private void RenderFrame()
    {
        EnsureRenderTarget();
        if (_hwndRt == null)
        {
            return;
        }

        ListDragState? dragState = _currentPage == FlyoutPage.List && _isDraggingRow
            ? new ListDragState(_dragCandidateId, _dragTargetIndex, _dragCurrentY - _dragGrabOffsetY, IsDragging: true)
            : null;

        FlyoutRenderResult result = _renderer.Render(
            _hwndRt,
            _widthPx,
            _heightPx,
            _dpiScale,
            _currentPage,
            _callbacks.GetEvaluations(),
            _callbacks.GetActivePinnedId(),
            _scrollOffsetPx,
            _callbacks.GetDraft(),
            _callbacks.GetSettings(),
            DateTime.Now,
            _callbacks.GetCurrentTheme(),
            _hoverX,
            _hoverY,
            _callbacks.GetSettingsToast(),
            isTitleFocused: _isTitleFocused,
            advancedSettingsOpen: _callbacks.IsAdvancedSettingsOpen(),
            dragState: dragState);

        _hitZones = result.HitZones;

        if (_zoneTooltip is { IsVisible: true })
        {
            int activeHover = FindHitZoneIndex(_hoverX, _hoverY);
            if (activeHover >= 0 && !string.IsNullOrEmpty(_hitZones[activeHover].Tooltip))
            {
                ShowZoneTooltip(activeHover);
            }
            else
            {
                HideZoneTooltip();
            }
        }

        if (_currentPage == FlyoutPage.Editor && result.TitleEditBoxRect is { } box && _titleEditHwnd != default)
        {
            int editW = Math.Max(40, (int)Math.Round(box.right - box.left));
            int editH = Math.Max(16, (int)Math.Round(18f * _dpiScale));
            int editY = (int)Math.Round(box.top + Math.Max(0f, (box.bottom - box.top - editH) / 2f));
            PInvoke.MoveWindow(
                _titleEditHwnd,
                (int)Math.Round(box.left),
                editY,
                editW,
                editH,
                true);
        }
    }

    private static uint ToBgr(D2D1_COLOR_F c) =>
        ((uint)Math.Clamp((int)Math.Round(c.b * 255f), 0, 255) << 16)
        | ((uint)Math.Clamp((int)Math.Round(c.g * 255f), 0, 255) << 8)
        | (uint)Math.Clamp((int)Math.Round(c.r * 255f), 0, 255);

    private LRESULT HandleCtlColorEdit(HDC hdc)
    {
        ThemeColors theme = _callbacks.GetCurrentTheme();
        uint bgRgb = ToBgr(theme.ControlSurfaceBg);
        uint fgRgb = ToBgr(theme.PrimaryText);

        if (_editBgBrush == default || _editBgBrushRgb != bgRgb)
        {
            if (_editBgBrush != default)
            {
                PInvoke.DeleteObject(_editBgBrush);
            }

            _editBgBrush = PInvoke.CreateSolidBrush(new COLORREF(bgRgb));
            _editBgBrushRgb = bgRgb;
        }

        PInvoke.SetTextColor(hdc, new COLORREF(fgRgb));
        PInvoke.SetBkColor(hdc, new COLORREF(bgRgb));
        return (LRESULT)(nint)_editBgBrush.Value;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvStdcall)])]
    private static LRESULT EditSubclassWndProc(HWND hwnd, uint msg, WPARAM wParam, LPARAM lParam)
    {
        FlyoutWindow? self = WindowHelpers.GetWindowUserData<FlyoutWindow>(hwnd);
        if (self is null || self._disposed)
        {
            return PInvoke.DefWindowProc(hwnd, msg, wParam, lParam);
        }

        if (msg == PInvoke.WM_KEYDOWN)
        {
            if (wParam.Value == (nuint)Windows.Win32.UI.Input.KeyboardAndMouse.VIRTUAL_KEY.VK_RETURN)
            {
                self._callbacks.OnFlyoutAction(FlyoutActionKind.SaveDraft, 0, default, null);
                return (LRESULT)0;
            }

            if (wParam.Value == (nuint)Windows.Win32.UI.Input.KeyboardAndMouse.VIRTUAL_KEY.VK_ESCAPE)
            {
                self._callbacks.OnFlyoutAction(FlyoutActionKind.BackToList, 0, default, null);
                return (LRESULT)0;
            }
        }
        else if (msg == PInvoke.WM_CHAR && (wParam.Value == '\r' || wParam.Value == 0x1B))
        {
            return (LRESULT)0;
        }

        return PInvoke.CallWindowProc(
            (delegate* unmanaged[Stdcall]<HWND, uint, WPARAM, LPARAM, LRESULT>)self._origEditWndProc,
            hwnd,
            msg,
            wParam,
            lParam);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvStdcall)])]
    private static LRESULT WndProc(HWND hwnd, uint msg, WPARAM wParam, LPARAM lParam)
    {
        FlyoutWindow? self = WindowHelpers.GetWindowUserData<FlyoutWindow>(hwnd);
        if (self is null || self._disposed)
        {
            return PInvoke.DefWindowProc(hwnd, msg, wParam, lParam);
        }

        switch (msg)
        {
            case PInvoke.WM_ERASEBKGND:
                return (LRESULT)1;

            case PInvoke.WM_PAINT:
                PInvoke.BeginPaint(hwnd, out PAINTSTRUCT ps);
                self.RenderFrame();
                PInvoke.EndPaint(hwnd, in ps);
                return (LRESULT)0;

            case PInvoke.WM_CTLCOLOREDIT:
                return self.HandleCtlColorEdit(new HDC((void*)(nint)wParam.Value));

            case PInvoke.WM_COMMAND:
                if (WindowHelpers.LowWord(wParam.Value) == TitleEditControlId)
                {
                    uint notifyCode = WindowHelpers.HighWord(wParam.Value);
                    if (notifyCode == PInvoke.EN_CHANGE && !self._suppressEditChange)
                    {
                        int len = PInvoke.GetWindowTextLength(self._titleEditHwnd);
                        if (len >= 0 && len <= 128)
                        {
                            char* buf = stackalloc char[len + 1];
                            int read = PInvoke.GetWindowText(self._titleEditHwnd, buf, len + 1);
                            self._callbacks.GetDraft().Title = new string(buf, 0, read);
                        }
                    }
                    else if (notifyCode == PInvoke.EN_SETFOCUS)
                    {
                        self._isTitleFocused = true;
                        PInvoke.InvalidateRect(hwnd, (RECT?)null, false);
                    }
                    else if (notifyCode == PInvoke.EN_KILLFOCUS)
                    {
                        self._isTitleFocused = false;
                        PInvoke.InvalidateRect(hwnd, (RECT?)null, false);
                    }
                }

                return (LRESULT)0;

            case PInvoke.WM_SETCURSOR:
                if (self._isDraggingRow)
                {
                    PInvoke.SetCursor(self._dragCursor);
                    return (LRESULT)1;
                }

                break;

            case PInvoke.WM_MOUSEMOVE:
                if (!self._trackingLeave)
                {
                    self._trackingLeave = true;
                    WindowHelpers.TrackMouseLeave(hwnd);
                }

                self._hoverX = WindowHelpers.SignedLowWord(lParam.Value);
                self._hoverY = WindowHelpers.SignedHighWord(lParam.Value);

                if (self._dragCandidateId != default)
                {
                    if (!self._isDraggingRow)
                    {
                        float dy = Math.Abs(self._hoverY - self._dragStartY);
                        float dx = Math.Abs(self._hoverX - self._dragStartX);
                        if (dy >= 6f * self._dpiScale && dy >= dx * 0.7f)
                        {
                            self._isDraggingRow = true;
                            self._dragCurrentY = self._hoverY;
                            self._dragTargetIndex = self.ComputeDragTargetIndex(self._hoverY);
                            self.HideZoneTooltip();
                            PInvoke.SetCursor(self._dragCursor);
                            if (self.GetMaxScrollPx() > 0)
                            {
                                PInvoke.SetTimer(hwnd, TimerIdDragAutoScroll, DragAutoScrollMs, null);
                            }

                            PInvoke.InvalidateRect(hwnd, (RECT?)null, false);
                        }

                        return (LRESULT)0;
                    }

                    self._dragCurrentY = self._hoverY;
                    self._dragTargetIndex = self.ComputeDragTargetIndex(self._hoverY);
                    PInvoke.InvalidateRect(hwnd, (RECT?)null, false);
                    return (LRESULT)0;
                }

                int hoveredIdx = self.FindHitZoneIndex(self._hoverX, self._hoverY);
                if (hoveredIdx != self._lastHoverZoneIndex)
                {
                    self._lastHoverZoneIndex = hoveredIdx;
                    self.HideZoneTooltip();
                    if (hoveredIdx >= 0 && !string.IsNullOrEmpty(self._hitZones[hoveredIdx].Tooltip))
                    {
                        PInvoke.SetTimer(hwnd, TimerIdZoneTooltip, ZoneTooltipDelayMs, null);
                    }

                    PInvoke.InvalidateRect(hwnd, (RECT?)null, false);
                }

                return (LRESULT)0;

            case PInvoke.WM_MOUSELEAVE:
                self._trackingLeave = false;
                if (!self._isDraggingRow)
                {
                    self._hoverX = -1f;
                    self._hoverY = -1f;
                    self.HideZoneTooltip();
                    if (self._lastHoverZoneIndex != -1)
                    {
                        self._lastHoverZoneIndex = -1;
                        PInvoke.InvalidateRect(hwnd, (RECT?)null, false);
                    }
                }

                return (LRESULT)0;

            case PInvoke.WM_LBUTTONDOWN:
                self.HideZoneTooltip();
                if (self._currentPage == FlyoutPage.List && self._callbacks.GetEvaluations().Count > 1)
                {
                    float downX = WindowHelpers.SignedLowWord(lParam.Value);
                    float downY = WindowHelpers.SignedHighWord(lParam.Value);
                    int zoneIdx = self.FindHitZoneIndex(downX, downY);
                    if (zoneIdx >= 0 && self._hitZones[zoneIdx].Action == FlyoutActionKind.SelectPinnedEvent)
                    {
                        FlyoutHitZone rowZone = self._hitZones[zoneIdx];
                        int originIdx = self.FindEvaluationIndex(rowZone.EventId);
                        if (originIdx >= 0)
                        {
                            self._dragCandidateId = rowZone.EventId;
                            self._dragOriginIndex = originIdx;
                            self._dragTargetIndex = originIdx;
                            self._dragStartX = downX;
                            self._dragStartY = downY;
                            self._dragGrabOffsetY = Math.Clamp(downY - rowZone.Bounds.top, 0f, rowZone.Bounds.bottom - rowZone.Bounds.top);
                            self._dragCurrentY = downY;
                            self._isDraggingRow = false;
                            PInvoke.SetCapture(hwnd);
                        }
                    }
                }

                return (LRESULT)0;

            case PInvoke.WM_LBUTTONUP:
                if (self._dragCandidateId != default)
                {
                    bool wasDragging = self._isDraggingRow;
                    Guid draggedId = self._dragCandidateId;
                    int originIdx = self._dragOriginIndex;
                    int targetIdx = self._dragTargetIndex;
                    self.ResetDragState(releaseCapture: true);
                    if (wasDragging)
                    {
                        if (originIdx >= 0 && targetIdx >= 0 && targetIdx != originIdx)
                        {
                            self._callbacks.OnFlyoutAction(FlyoutActionKind.ReorderEvent, targetIdx, draggedId, null);
                        }
                        else
                        {
                            PInvoke.InvalidateRect(hwnd, (RECT?)null, false);
                        }

                        return (LRESULT)0;
                    }
                }

                float clickX = WindowHelpers.SignedLowWord(lParam.Value);
                float clickY = WindowHelpers.SignedHighWord(lParam.Value);
                for (int i = 0; i < self._hitZones.Count; i++)
                {
                    FlyoutHitZone zone = self._hitZones[i];
                    if (FlyoutRenderer.HitTest(zone.Bounds, clickX, clickY))
                    {
                        if (zone.IntParam == 0 && IsStepperAction(zone.Action))
                        {
                            continue;
                        }

                        self._callbacks.OnFlyoutAction(zone.Action, zone.IntParam, zone.EventId, zone.StringParam);
                        break;
                    }
                }

                return (LRESULT)0;

            case PInvoke.WM_CAPTURECHANGED:
                if (self._dragCandidateId != default && (void*)lParam.Value != hwnd.Value)
                {
                    bool wasDragging = self._isDraggingRow;
                    self.ResetDragState(releaseCapture: false);
                    if (wasDragging)
                    {
                        PInvoke.InvalidateRect(hwnd, (RECT?)null, false);
                    }
                }

                return (LRESULT)0;

            case PInvoke.WM_RBUTTONUP:
                self.HideZoneTooltip();
                if (self._currentPage == FlyoutPage.List && PInvoke.GetCursorPos(out var rpt))
                {
                    float rx = WindowHelpers.SignedLowWord(lParam.Value);
                    float ry = WindowHelpers.SignedHighWord(lParam.Value);
                    for (int i = self._hitZones.Count - 1; i >= 0; i--)
                    {
                        FlyoutHitZone zone = self._hitZones[i];
                        if (zone.Action == FlyoutActionKind.SelectPinnedEvent && FlyoutRenderer.HitTest(zone.Bounds, rx, ry))
                        {
                            self._callbacks.OnListRowRightClicked(zone.EventId, rpt.X, rpt.Y);
                            break;
                        }
                    }
                }

                return (LRESULT)0;

            case PInvoke.WM_MOUSEWHEEL:
            {
                self.HideZoneTooltip();
                int delta = WindowHelpers.SignedHighWord(wParam.Value);
                if (self._currentPage == FlyoutPage.List)
                {
                    int maxScroll = self.GetMaxScrollPx();
                    self._scrollOffsetPx = Math.Clamp(self._scrollOffsetPx - (delta > 0 ? 36 : -36), 0, maxScroll);
                    if (self._isDraggingRow)
                    {
                        self._dragTargetIndex = self.ComputeDragTargetIndex(self._dragCurrentY);
                    }

                    PInvoke.InvalidateRect(hwnd, (RECT?)null, false);
                }
                else
                {
                    int hoveredStepIdx = self.FindHitZoneIndex(self._hoverX, self._hoverY);
                    if (hoveredStepIdx >= 0)
                    {
                        FlyoutHitZone z = self._hitZones[hoveredStepIdx];
                        if (IsStepperAction(z.Action))
                        {
                            self._callbacks.OnFlyoutAction(z.Action, delta > 0 ? 1 : -1, z.EventId, z.StringParam);
                        }
                    }
                }

                return (LRESULT)0;
            }

            case PInvoke.WM_TIMER:
                if (wParam.Value == TimerIdIdleReleaseGpu)
                {
                    PInvoke.KillTimer(hwnd, TimerIdIdleReleaseGpu);
                    if (!self.IsVisible)
                    {
                        self.ReleaseRenderTarget();
                    }

                    return (LRESULT)0;
                }
                else if (wParam.Value == TimerIdZoneTooltip)
                {
                    PInvoke.KillTimer(hwnd, TimerIdZoneTooltip);
                    self.ShowZoneTooltip(self._lastHoverZoneIndex);
                    return (LRESULT)0;
                }
                else if (wParam.Value == TimerIdDragAutoScroll)
                {
                    if (self._isDraggingRow)
                    {
                        int maxScroll = self.GetMaxScrollPx();
                        if (maxScroll > 0)
                        {
                            var (clipTop, clipBottom, _) = FlyoutRenderer.GetListMetrics(self._heightPx, self._dpiScale);
                            float edge = 18f * self._dpiScale;
                            int step = 0;
                            if (self._dragCurrentY < clipTop + edge)
                            {
                                step = -(int)Math.Ceiling(8f * self._dpiScale);
                            }
                            else if (self._dragCurrentY > clipBottom - edge)
                            {
                                step = (int)Math.Ceiling(8f * self._dpiScale);
                            }

                            if (step != 0)
                            {
                                int nextScroll = Math.Clamp(self._scrollOffsetPx + step, 0, maxScroll);
                                if (nextScroll != self._scrollOffsetPx)
                                {
                                    self._scrollOffsetPx = nextScroll;
                                    self._dragTargetIndex = self.ComputeDragTargetIndex(self._dragCurrentY);
                                    PInvoke.InvalidateRect(hwnd, (RECT?)null, false);
                                }
                            }
                        }
                    }

                    return (LRESULT)0;
                }

                break;

            case PInvoke.WM_KEYDOWN:
                if (wParam.Value == (nuint)Windows.Win32.UI.Input.KeyboardAndMouse.VIRTUAL_KEY.VK_RETURN &&
                    self._currentPage == FlyoutPage.Editor)
                {
                    self._callbacks.OnFlyoutAction(FlyoutActionKind.SaveDraft, 0, default, null);
                    return (LRESULT)0;
                }

                if (wParam.Value == (nuint)Windows.Win32.UI.Input.KeyboardAndMouse.VIRTUAL_KEY.VK_ESCAPE)
                {
                    if (self._dragCandidateId != default)
                    {
                        bool wasDragging = self._isDraggingRow;
                        self.ResetDragState(releaseCapture: true);
                        if (wasDragging)
                        {
                            PInvoke.InvalidateRect(hwnd, (RECT?)null, false);
                        }

                        return (LRESULT)0;
                    }

                    if (self._currentPage != FlyoutPage.List)
                    {
                        self._callbacks.OnFlyoutAction(FlyoutActionKind.BackToList, 0, default, null);
                    }
                    else
                    {
                        self.Hide();
                    }

                    return (LRESULT)0;
                }

                break;

            case PInvoke.WM_ACTIVATE:
                ushort activeState = WindowHelpers.LowWord(wParam.Value);
                if (activeState == PInvoke.WA_INACTIVE)
                {
                    // Do not close if focus transferred to child EDIT control or transient modal/menu
                    if (!self.SuppressDeactivateHide && (void*)lParam.Value != self._titleEditHwnd.Value)
                    {
                        self.Hide();
                    }
                }

                return (LRESULT)0;
        }

        return PInvoke.DefWindowProc(hwnd, msg, wParam, lParam);
    }

    private static bool IsStepperAction(FlyoutActionKind action) => action is
        FlyoutActionKind.StepYear
        or FlyoutActionKind.StepMonth
        or FlyoutActionKind.StepDay
        or FlyoutActionKind.StepHour
        or FlyoutActionKind.StepMinute
        or FlyoutActionKind.StepWarningDays
        or FlyoutActionKind.StepCustomOffset;

    private HoverTooltipWindow EnsureZoneTooltip() =>
        _zoneTooltip ??= new HoverTooltipWindow(new HoverTooltipRenderer(_d2dContext));

    private void HideZoneTooltip()
    {
        if (_hwnd != default)
        {
            PInvoke.KillTimer(_hwnd, TimerIdZoneTooltip);
        }

        _zoneTooltip?.Hide();
    }

    private void ShowZoneTooltip(int zoneIndex)
    {
        if (_disposed || !IsVisible || zoneIndex < 0 || zoneIndex >= _hitZones.Count)
        {
            return;
        }

        FlyoutHitZone zone = _hitZones[zoneIndex];
        if (string.IsNullOrEmpty(zone.Tooltip))
        {
            return;
        }

        var topLeft = new System.Drawing.Point((int)Math.Floor(zone.Bounds.left), (int)Math.Floor(zone.Bounds.top));
        var bottomRight = new System.Drawing.Point((int)Math.Ceiling(zone.Bounds.right), (int)Math.Ceiling(zone.Bounds.bottom));
        PInvoke.ClientToScreen(_hwnd, ref topLeft);
        PInvoke.ClientToScreen(_hwnd, ref bottomRight);
        var anchorRect = new PixelRect(topLeft.X, topLeft.Y, bottomRight.X, bottomRight.Y);

        EnsureZoneTooltip().ShowTextAt(anchorRect, GetCurrentMonitorRect(), _dpiScale, zone.Tooltip, _callbacks.GetCurrentTheme());
    }

    private PixelRect GetCurrentMonitorRect()
    {
        HMONITOR hMon = PInvoke.MonitorFromWindow(_hwnd, MONITOR_FROM_FLAGS.MONITOR_DEFAULTTONEAREST);
        if (hMon != default)
        {
            MONITORINFO mi = new() { cbSize = (uint)sizeof(MONITORINFO) };
            if (PInvoke.GetMonitorInfo(hMon, ref mi))
            {
                return new PixelRect(mi.rcMonitor.left, mi.rcMonitor.top, mi.rcMonitor.right, mi.rcMonitor.bottom);
            }
        }

        return new PixelRect(0, 0, 1920, 1080);
    }

    private void ResetDragState(bool releaseCapture)
    {
        if (_hwnd != default)
        {
            PInvoke.KillTimer(_hwnd, TimerIdDragAutoScroll);
        }

        _dragCandidateId = default;
        _dragOriginIndex = -1;
        _dragTargetIndex = -1;
        _isDraggingRow = false;

        if (releaseCapture && _hwnd != default && PInvoke.GetCapture() == _hwnd)
        {
            PInvoke.ReleaseCapture();
        }
    }

    private int GetMaxScrollPx()
    {
        int count = _callbacks.GetEvaluations().Count;
        var (clipTop, clipBottom, rowH) = FlyoutRenderer.GetListMetrics(_heightPx, _dpiScale);
        int contentH = (int)Math.Ceiling(count * rowH);
        int viewportH = Math.Max(1, (int)Math.Floor(clipBottom - clipTop));
        return Math.Max(0, contentH - viewportH);
    }

    private int ComputeDragTargetIndex(float pointerY)
    {
        int count = _callbacks.GetEvaluations().Count;
        if (count <= 1)
        {
            return 0;
        }

        var (clipTop, _, rowH) = FlyoutRenderer.GetListMetrics(_heightPx, _dpiScale);
        float dragTop = pointerY - _dragGrabOffsetY;
        float dragCenterY = dragTop + (rowH / 2f);
        float contentY = dragCenterY - clipTop + _scrollOffsetPx;
        return Math.Clamp((int)Math.Floor(contentY / rowH), 0, count - 1);
    }

    private int FindEvaluationIndex(Guid eventId)
    {
        IReadOnlyList<CountdownEvaluation> evals = _callbacks.GetEvaluations();
        for (int i = 0; i < evals.Count; i++)
        {
            if (FlyoutRenderer.GetEventId(evals[i]) == eventId)
            {
                return i;
            }
        }

        return -1;
    }

    private int FindHitZoneIndex(float x, float y)
    {
        for (int i = 0; i < _hitZones.Count; i++)
        {
            if (FlyoutRenderer.HitTest(_hitZones[i].Bounds, x, y))
            {
                return i;
            }
        }

        return -1;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        ResetDragState(releaseCapture: true);
        HideZoneTooltip();
        _zoneTooltip?.Dispose();
        _zoneTooltip = null;

        if (_hwndRt != null)
        {
            _hwndRt->Release();
            _hwndRt = null;
        }

        if (_editBgBrush != default)
        {
            PInvoke.DeleteObject(_editBgBrush);
            _editBgBrush = default;
        }

        _editFont?.Dispose();
        _editFont = null;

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
