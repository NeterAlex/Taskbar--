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
using Windows.Win32.UI.Input.KeyboardAndMouse;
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
    bool IsHighContrast();
    bool AreAnimationsEnabled();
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
    private const nuint TimerIdMotionTick = 23;
    private const uint MotionTickMs = 16;
    private const long PageMotionDurationMs = 167;
    private const long ToggleMotionDurationMs = 120;
    private const long DragRowMotionDurationMs = 130;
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
    private FlyoutHitZone? _pressedZone;
    private int _focusedZoneIndex = -1;
    private bool _showFocusVisual;
    private ComboMenuTarget _openComboMenu = ComboMenuTarget.None;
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
    private long _pageAnimStartMs;
    private int _pageSlideDir = 1;
    private readonly Dictionary<FlyoutActionKind, (float From, float To, long StartMs)> _toggleAnims = [];
    private readonly Dictionary<Guid, (float FromOffset, long StartMs)> _dragRowAnims = [];
    private readonly Dictionary<Guid, int> _lastDragVisualSlots = [];
    private readonly Dictionary<FlyoutActionKind, float> _toggleFrameSnapshot = [];
    private readonly Dictionary<Guid, float> _dragFrameSnapshot = [];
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
        _pressedZone = null;
        _focusedZoneIndex = -1;
        _showFocusVisual = false;
        _openComboMenu = ComboMenuTarget.None;
        _pageAnimStartMs = 0;
        _toggleAnims.Clear();
        _dragRowAnims.Clear();
        _lastDragVisualSlots.Clear();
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
        FlyoutPage previous = _currentPage;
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
        _pressedZone = null;
        _focusedZoneIndex = -1;
        _showFocusVisual = false;
        _openComboMenu = ComboMenuTarget.None;
        _toggleAnims.Clear();
        _dragRowAnims.Clear();
        _lastDragVisualSlots.Clear();
        ResetDragState(releaseCapture: true);
        HideZoneTooltip();
        if (previous != page)
        {
            StartPageTransition(page == FlyoutPage.List ? -1 : 1);
        }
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
            _callbacks.IsTransparencyEnabled(),
            _callbacks.IsHighContrast());
    }

    public void Hide()
    {
        _pressedZone = null;
        _focusedZoneIndex = -1;
        _showFocusVisual = false;
        _openComboMenu = ComboMenuTarget.None;
        StopMotion();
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

        FlyoutInteractionState interaction = new(
            HoverX: _hoverX,
            HoverY: _hoverY,
            PressedZone: _pressedZone,
            FocusedZoneIndex: _focusedZoneIndex,
            ShowFocusVisual: _showFocusVisual,
            OpenComboMenu: _openComboMenu);

        FlyoutMotionSnapshot? motion = BuildMotionSnapshot();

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
            interaction,
            _callbacks.GetSettingsToast(),
            isTitleFocused: _isTitleFocused,
            advancedSettingsOpen: _callbacks.IsAdvancedSettingsOpen(),
            dragState: dragState,
            motion: motion);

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
        uint bgRgb = ToBgr(theme.EditBoxSurfaceBg);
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
            if (wParam.Value == (nuint)VIRTUAL_KEY.VK_TAB)
            {
                bool shift = (PInvoke.GetKeyState((int)VIRTUAL_KEY.VK_SHIFT) & 0x8000) != 0;
                PInvoke.SetFocus(self._hwnd);
                self.FocusFromTitleEdit(shift ? -1 : 1);
                return (LRESULT)0;
            }

            if (wParam.Value == (nuint)VIRTUAL_KEY.VK_RETURN)
            {
                self._callbacks.OnFlyoutAction(FlyoutActionKind.SaveDraft, 0, default, null);
                return (LRESULT)0;
            }

            if (wParam.Value == (nuint)VIRTUAL_KEY.VK_ESCAPE)
            {
                self._callbacks.OnFlyoutAction(FlyoutActionKind.BackToList, 0, default, null);
                return (LRESULT)0;
            }
        }
        else if (msg == PInvoke.WM_CHAR && (wParam.Value == '\r' || wParam.Value == '\t' || wParam.Value == 0x1B))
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
                            self._pressedZone = null;
                            self._dragCurrentY = self._hoverY;
                            self.InitDragVisualSlots();
                            self.UpdateDragTargetIndex(self._hoverY);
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
                    self.UpdateDragTargetIndex(self._hoverY);
                    PInvoke.InvalidateRect(hwnd, (RECT?)null, false);
                    return (LRESULT)0;
                }

                if (self._pressedZone is not null)
                {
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
                if (!self._isDraggingRow && self._pressedZone is null)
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
            {
                self.HideZoneTooltip();
                self._showFocusVisual = false;
                float downX = WindowHelpers.SignedLowWord(lParam.Value);
                float downY = WindowHelpers.SignedHighWord(lParam.Value);
                self._hoverX = downX;
                self._hoverY = downY;
                int zoneIdx = self.FindHitZoneIndex(downX, downY);
                if (zoneIdx >= 0)
                {
                    FlyoutHitZone zone = self._hitZones[zoneIdx];
                    self._pressedZone = zone;
                    if (self._currentPage == FlyoutPage.List &&
                        self._openComboMenu == ComboMenuTarget.None &&
                        zone.Action == FlyoutActionKind.SelectPinnedEvent &&
                        self._callbacks.GetEvaluations().Count > 1)
                    {
                        int originIdx = self.FindEvaluationIndex(zone.EventId);
                        if (originIdx >= 0)
                        {
                            self._dragCandidateId = zone.EventId;
                            self._dragOriginIndex = originIdx;
                            self._dragTargetIndex = originIdx;
                            self._dragStartX = downX;
                            self._dragStartY = downY;
                            self._dragGrabOffsetY = Math.Clamp(downY - zone.Bounds.top, 0f, zone.Bounds.bottom - zone.Bounds.top);
                            self._dragCurrentY = downY;
                            self._isDraggingRow = false;
                        }
                    }

                    PInvoke.SetCapture(hwnd);
                    PInvoke.InvalidateRect(hwnd, (RECT?)null, false);
                }

                return (LRESULT)0;
            }

            case PInvoke.WM_LBUTTONUP:
            {
                float clickX = WindowHelpers.SignedLowWord(lParam.Value);
                float clickY = WindowHelpers.SignedHighWord(lParam.Value);
                self._hoverX = clickX;
                self._hoverY = clickY;

                if (self._dragCandidateId != default)
                {
                    bool wasDragging = self._isDraggingRow;
                    Guid draggedId = self._dragCandidateId;
                    int originIdx = self._dragOriginIndex;
                    int targetIdx = self._dragTargetIndex;
                    self._pressedZone = null;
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

                if (self._pressedZone is { } pz)
                {
                    self._pressedZone = null;
                    if (PInvoke.GetCapture() == hwnd)
                    {
                        PInvoke.ReleaseCapture();
                    }

                    if (FlyoutRenderer.HitTest(pz.Bounds, clickX, clickY))
                    {
                        self.DispatchZoneAction(pz);
                    }
                    else
                    {
                        PInvoke.InvalidateRect(hwnd, (RECT?)null, false);
                    }

                    return (LRESULT)0;
                }

                for (int i = 0; i < self._hitZones.Count; i++)
                {
                    FlyoutHitZone zone = self._hitZones[i];
                    if (FlyoutRenderer.HitTest(zone.Bounds, clickX, clickY))
                    {
                        if (zone.IntParam == 0 && IsStepperAction(zone.Action))
                        {
                            continue;
                        }

                        self.DispatchZoneAction(zone);
                        break;
                    }
                }

                return (LRESULT)0;
            }

            case PInvoke.WM_CAPTURECHANGED:
                if ((void*)lParam.Value != hwnd.Value && (self._dragCandidateId != default || self._pressedZone is not null))
                {
                    self._pressedZone = null;
                    self.ResetDragState(releaseCapture: false);
                    PInvoke.InvalidateRect(hwnd, (RECT?)null, false);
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
                                    self.UpdateDragTargetIndex(self._dragCurrentY);
                                    PInvoke.InvalidateRect(hwnd, (RECT?)null, false);
                                }
                            }
                        }
                    }

                    return (LRESULT)0;
                }
                else if (wParam.Value == TimerIdMotionTick)
                {
                    self.AdvanceMotionTick();
                    return (LRESULT)0;
                }

                break;

            case PInvoke.WM_KEYDOWN:
                if (wParam.Value == (nuint)VIRTUAL_KEY.VK_TAB)
                {
                    bool shift = (PInvoke.GetKeyState((int)VIRTUAL_KEY.VK_SHIFT) & 0x8000) != 0;
                    self.MoveFocus(shift ? -1 : 1);
                    return (LRESULT)0;
                }

                if (wParam.Value is (nuint)VIRTUAL_KEY.VK_UP or (nuint)VIRTUAL_KEY.VK_DOWN)
                {
                    int step = wParam.Value == (nuint)VIRTUAL_KEY.VK_DOWN ? 1 : -1;
                    if (self._openComboMenu != ComboMenuTarget.None)
                    {
                        self.MoveFocus(step);
                        return (LRESULT)0;
                    }

                    if (self._currentPage == FlyoutPage.List)
                    {
                        self.MoveFocus(step, listRowsOnly: true);
                        return (LRESULT)0;
                    }
                }

                if (wParam.Value == (nuint)VIRTUAL_KEY.VK_SPACE &&
                    self._showFocusVisual &&
                    self._focusedZoneIndex >= 0 &&
                    self._focusedZoneIndex < self._hitZones.Count)
                {
                    self.DispatchZoneAction(self._hitZones[self._focusedZoneIndex]);
                    return (LRESULT)0;
                }

                if (wParam.Value == (nuint)VIRTUAL_KEY.VK_RETURN)
                {
                    if (self._showFocusVisual &&
                        self._focusedZoneIndex >= 0 &&
                        self._focusedZoneIndex < self._hitZones.Count)
                    {
                        self.DispatchZoneAction(self._hitZones[self._focusedZoneIndex]);
                        return (LRESULT)0;
                    }

                    if (self._currentPage == FlyoutPage.Editor)
                    {
                        self._callbacks.OnFlyoutAction(FlyoutActionKind.SaveDraft, 0, default, null);
                        return (LRESULT)0;
                    }
                }

                if (wParam.Value == (nuint)VIRTUAL_KEY.VK_ESCAPE)
                {
                    if (self._openComboMenu != ComboMenuTarget.None)
                    {
                        self._openComboMenu = ComboMenuTarget.None;
                        self._focusedZoneIndex = -1;
                        PInvoke.InvalidateRect(hwnd, (RECT?)null, false);
                        return (LRESULT)0;
                    }

                    if (self._dragCandidateId != default)
                    {
                        bool wasDragging = self._isDraggingRow;
                        self._pressedZone = null;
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
        _dragRowAnims.Clear();
        _lastDragVisualSlots.Clear();

        if (releaseCapture && _hwnd != default && PInvoke.GetCapture() == _hwnd)
        {
            PInvoke.ReleaseCapture();
        }
    }

    private void DispatchZoneAction(FlyoutHitZone zone)
    {
        switch (zone.Action)
        {
            case FlyoutActionKind.OpenComboMenu:
                _openComboMenu = (ComboMenuTarget)zone.IntParam;
                _focusedZoneIndex = -1;
                PInvoke.InvalidateRect(_hwnd, (RECT?)null, false);
                return;

            case FlyoutActionKind.CloseComboMenu:
                _openComboMenu = ComboMenuTarget.None;
                _focusedZoneIndex = -1;
                PInvoke.InvalidateRect(_hwnd, (RECT?)null, false);
                return;

            case FlyoutActionKind.SetAnchor:
            case FlyoutActionKind.SetCompactMode:
            case FlyoutActionKind.SetThemeMode:
            case FlyoutActionKind.SetBackdropMode:
                _openComboMenu = ComboMenuTarget.None;
                _focusedZoneIndex = -1;
                break;

            case FlyoutActionKind.FocusTitleEdit:
                if (_titleEditHwnd != default)
                {
                    _showFocusVisual = false;
                    PInvoke.SetFocus(_titleEditHwnd);
                }

                return;

            case FlyoutActionKind.ClearDraftTitle:
                _callbacks.OnFlyoutAction(FlyoutActionKind.ClearDraftTitle, 0, default, null);
                if (_titleEditHwnd != default)
                {
                    PInvoke.SetFocus(_titleEditHwnd);
                }

                return;

            case FlyoutActionKind.ToggleDraftPinned:
                StartToggleAnimation(zone.Action, _callbacks.GetDraft().PinnedToTaskbar);
                break;
            case FlyoutActionKind.ToggleSecondaryTaskbars:
                StartToggleAnimation(zone.Action, _callbacks.GetSettings().ShowOnSecondaryTaskbars);
                break;
            case FlyoutActionKind.ToggleHoverTooltip:
                StartToggleAnimation(zone.Action, _callbacks.GetSettings().EnableHoverTooltip);
                break;
            case FlyoutActionKind.ToggleGlobalHotkey:
                StartToggleAnimation(zone.Action, _callbacks.GetSettings().EnableGlobalHotkey);
                break;
            case FlyoutActionKind.ToggleAutoStart:
                StartToggleAnimation(zone.Action, _callbacks.GetSettings().AutoStartWithWindows);
                break;
            case FlyoutActionKind.ToggleTrayFallback:
                StartToggleAnimation(zone.Action, _callbacks.GetSettings().ShowTrayIconFallback);
                break;
        }

        if (zone.IntParam == 0 && IsStepperAction(zone.Action))
        {
            return;
        }

        _callbacks.OnFlyoutAction(zone.Action, zone.IntParam, zone.EventId, zone.StringParam);
    }

    private void FocusFromTitleEdit(int delta)
    {
        for (int i = 0; i < _hitZones.Count; i++)
        {
            if (_hitZones[i].Action == FlyoutActionKind.FocusTitleEdit)
            {
                _focusedZoneIndex = i;
                break;
            }
        }

        MoveFocus(delta);
    }

    private void MoveFocus(int delta, bool listRowsOnly = false)
    {
        if (_hitZones.Count == 0)
        {
            return;
        }

        List<int> focusable = [];
        for (int i = 0; i < _hitZones.Count; i++)
        {
            FlyoutHitZone z = _hitZones[i];
            if (!z.IsFocusable)
            {
                continue;
            }

            if (listRowsOnly && z.Action != FlyoutActionKind.SelectPinnedEvent)
            {
                continue;
            }

            focusable.Add(i);
        }

        if (focusable.Count == 0)
        {
            return;
        }

        int pos = focusable.IndexOf(_focusedZoneIndex);
        int nextPos = pos < 0
            ? (delta > 0 ? 0 : focusable.Count - 1)
            : ((pos + delta + focusable.Count) % focusable.Count);

        _focusedZoneIndex = focusable[nextPos];
        _showFocusVisual = true;

        FlyoutHitZone target = _hitZones[_focusedZoneIndex];
        if (_currentPage == FlyoutPage.List && target.Action == FlyoutActionKind.SelectPinnedEvent)
        {
            var (clipTop, clipBottom, _) = FlyoutRenderer.GetListMetrics(_heightPx, _dpiScale);
            int maxScroll = GetMaxScrollPx();
            if (target.Bounds.top < clipTop)
            {
                _scrollOffsetPx = Math.Clamp(_scrollOffsetPx - (int)Math.Ceiling(clipTop - target.Bounds.top), 0, maxScroll);
            }
            else if (target.Bounds.bottom > clipBottom)
            {
                _scrollOffsetPx = Math.Clamp(_scrollOffsetPx + (int)Math.Ceiling(target.Bounds.bottom - clipBottom), 0, maxScroll);
            }
        }

        PInvoke.InvalidateRect(_hwnd, (RECT?)null, false);
    }

    private void StartPageTransition(int slideDirection)
    {
        if (!_callbacks.AreAnimationsEnabled())
        {
            _pageAnimStartMs = 0;
            return;
        }

        _pageSlideDir = slideDirection;
        _pageAnimStartMs = Environment.TickCount64;
        EnsureMotionTimer();
    }

    private void StartToggleAnimation(FlyoutActionKind action, bool oldValue)
    {
        if (!_callbacks.AreAnimationsEnabled())
        {
            _toggleAnims.Remove(action);
            return;
        }

        float current = oldValue ? 1f : 0f;
        if (_toggleAnims.TryGetValue(action, out var existing))
        {
            float elapsed = Math.Clamp((Environment.TickCount64 - existing.StartMs) / (float)ToggleMotionDurationMs, 0f, 1f);
            current = MotionEasing.Lerp(existing.From, existing.To, MotionEasing.FastOutSlowIn(elapsed));
        }

        _toggleAnims[action] = (current, oldValue ? 0f : 1f, Environment.TickCount64);
        EnsureMotionTimer();
    }

    private void InitDragVisualSlots()
    {
        _lastDragVisualSlots.Clear();
        _dragRowAnims.Clear();
        IReadOnlyList<CountdownEvaluation> evals = _callbacks.GetEvaluations();
        for (int i = 0; i < evals.Count; i++)
        {
            Guid id = FlyoutRenderer.GetEventId(evals[i]);
            _lastDragVisualSlots[id] = i;
        }
    }

    private void UpdateDragTargetIndex(float pointerY)
    {
        int nextTarget = ComputeDragTargetIndex(pointerY);
        if (nextTarget == _dragTargetIndex)
        {
            return;
        }

        _dragTargetIndex = nextTarget;
        if (!_callbacks.AreAnimationsEnabled() || _dragOriginIndex < 0)
        {
            return;
        }

        IReadOnlyList<CountdownEvaluation> evals = _callbacks.GetEvaluations();
        var (_, _, rowH) = FlyoutRenderer.GetListMetrics(_heightPx, _dpiScale);
        long now = Environment.TickCount64;

        for (int i = 0; i < evals.Count; i++)
        {
            if (i == _dragOriginIndex)
            {
                continue;
            }

            int newSlot = i;
            if (_dragOriginIndex < nextTarget && i > _dragOriginIndex && i <= nextTarget)
            {
                newSlot = i - 1;
            }
            else if (_dragOriginIndex > nextTarget && i >= nextTarget && i < _dragOriginIndex)
            {
                newSlot = i + 1;
            }

            Guid id = FlyoutRenderer.GetEventId(evals[i]);
            if (_lastDragVisualSlots.TryGetValue(id, out int oldSlot) && oldSlot != newSlot)
            {
                float prevOffset = 0f;
                if (_dragRowAnims.TryGetValue(id, out var existing))
                {
                    float t = Math.Clamp((now - existing.StartMs) / (float)DragRowMotionDurationMs, 0f, 1f);
                    prevOffset = MotionEasing.Lerp(existing.FromOffset, 0f, MotionEasing.FastOutSlowIn(t));
                }

                _dragRowAnims[id] = (((oldSlot - newSlot) * rowH) + prevOffset, now);
                EnsureMotionTimer();
            }

            _lastDragVisualSlots[id] = newSlot;
        }
    }

    private void EnsureMotionTimer()
    {
        if (_hwnd != default && !_disposed)
        {
            PInvoke.SetTimer(_hwnd, TimerIdMotionTick, MotionTickMs, null);
        }
    }

    private void StopMotion()
    {
        _pageAnimStartMs = 0;
        _toggleAnims.Clear();
        _dragRowAnims.Clear();
        _lastDragVisualSlots.Clear();
        if (_hwnd != default)
        {
            PInvoke.KillTimer(_hwnd, TimerIdMotionTick);
        }
    }

    private void AdvanceMotionTick()
    {
        long now = Environment.TickCount64;
        bool anyActive = false;

        if (_pageAnimStartMs > 0)
        {
            if (now - _pageAnimStartMs < PageMotionDurationMs)
            {
                anyActive = true;
            }
            else
            {
                _pageAnimStartMs = 0;
            }
        }

        if (_toggleAnims.Count > 0)
        {
            List<FlyoutActionKind>? finished = null;
            foreach (var kv in _toggleAnims)
            {
                if (now - kv.Value.StartMs < ToggleMotionDurationMs)
                {
                    anyActive = true;
                }
                else
                {
                    (finished ??= []).Add(kv.Key);
                }
            }

            if (finished is not null)
            {
                foreach (FlyoutActionKind k in finished)
                {
                    _toggleAnims.Remove(k);
                }
            }
        }

        if (_dragRowAnims.Count > 0)
        {
            List<Guid>? finished = null;
            foreach (var kv in _dragRowAnims)
            {
                if (now - kv.Value.StartMs < DragRowMotionDurationMs)
                {
                    anyActive = true;
                }
                else
                {
                    (finished ??= []).Add(kv.Key);
                }
            }

            if (finished is not null)
            {
                foreach (Guid k in finished)
                {
                    _dragRowAnims.Remove(k);
                }
            }
        }

        if (!anyActive && _hwnd != default)
        {
            PInvoke.KillTimer(_hwnd, TimerIdMotionTick);
        }

        if (_hwnd != default)
        {
            PInvoke.InvalidateRect(_hwnd, (RECT?)null, false);
        }
    }

    private FlyoutMotionSnapshot? BuildMotionSnapshot()
    {
        if (!_callbacks.AreAnimationsEnabled())
        {
            return null;
        }

        long now = Environment.TickCount64;
        float pageProgress = 1f;
        if (_pageAnimStartMs > 0)
        {
            pageProgress = Math.Clamp((now - _pageAnimStartMs) / (float)PageMotionDurationMs, 0f, 1f);
        }

        _toggleFrameSnapshot.Clear();
        foreach (var kv in _toggleAnims)
        {
            float t = Math.Clamp((now - kv.Value.StartMs) / (float)ToggleMotionDurationMs, 0f, 1f);
            _toggleFrameSnapshot[kv.Key] = MotionEasing.Lerp(kv.Value.From, kv.Value.To, MotionEasing.FastOutSlowIn(t));
        }

        _dragFrameSnapshot.Clear();
        foreach (var kv in _dragRowAnims)
        {
            float t = Math.Clamp((now - kv.Value.StartMs) / (float)DragRowMotionDurationMs, 0f, 1f);
            _dragFrameSnapshot[kv.Key] = MotionEasing.Lerp(kv.Value.FromOffset, 0f, MotionEasing.FastOutSlowIn(t));
        }

        if (pageProgress >= 1f && _toggleFrameSnapshot.Count == 0 && _dragFrameSnapshot.Count == 0)
        {
            return null;
        }

        return new FlyoutMotionSnapshot(
            PageProgress: pageProgress,
            PageSlideDirection: _pageSlideDir,
            ToggleProgress: _toggleFrameSnapshot.Count > 0 ? _toggleFrameSnapshot : null,
            DragRowYOffsets: _dragFrameSnapshot.Count > 0 ? _dragFrameSnapshot : null);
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
