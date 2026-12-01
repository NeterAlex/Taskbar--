using System.Runtime.InteropServices;
using TaskbarCountdown.Core.Layout;
using TaskbarCountdown.Core.Models;
using TaskbarCountdown.Core.Scheduling;
using TaskbarCountdown.Core.Storage;
using TaskbarCountdown.Interop.Taskbar;
using TaskbarCountdown.Interop.UIA;
using TaskbarCountdown.Interop.Win32;
using TaskbarCountdown.Rendering;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

namespace TaskbarCountdown.App;

internal sealed unsafe class AppCoordinator : IWidgetHostCallbacks, IFlyoutHostCallbacks, IDisposable
{
    public const string CoordinatorClassName = "TaskbarCountdown_Coordinator";

    private const nuint TimerIdMidnight = 1;
    private const nuint TimerIdRotate = 2;
    private const nuint TimerIdLayoutDebounce = 3;
    private const nuint TimerIdOverlayVisibility = 4;

    private const uint CmdOpenFlyout = 101;
    private const uint CmdNewEvent = 102;
    private const uint CmdToggleCompact = 103;
    private const uint CmdRecalibrate = 104;
    private const uint CmdToggleAutoStart = 105;
    private const uint CmdExit = 106;

    private const uint CmdRowTogglePin = 201;
    private const uint CmdRowEdit = 202;
    private const uint CmdRowMoveUp = 203;
    private const uint CmdRowMoveDown = 204;
    private const uint CmdRowDelete = 205;

    private static ushort _sCoordinatorAtom;

    private readonly AppDataStore _store;
    private readonly D2DRenderContext _d2d;
    private readonly TaskbarWidgetRenderer _widgetRenderer;
    private readonly FlyoutRenderer _flyoutRenderer;
    private readonly TaskbarUiaScanner _uiaScanner;
    private readonly ExplorerEventWatcher _explorerWatcher;
    private readonly ForegroundFullscreenWatcher _foregroundWatcher;
    private readonly GlobalHotkeyRegistrar _hotkeyRegistrar;
    private readonly GCHandle _selfHandle;

    private HWND _coordinatorHwnd;
    private TrayIconHost? _trayIcon;
    private FlyoutWindow? _flyout;
    private HoverTooltipWindow? _hoverTooltip;
    private nint _lastSourceWidgetHwnd;
    private readonly Dictionary<nint, TaskbarWidgetWindow> _widgets = [];
    private readonly Dictionary<nint, TaskbarLayoutSnapshot> _cachedLayouts = [];
    private List<TaskbarWindowTarget> _cachedTaskbars = [];
    private TaskbarWindowTarget? _primaryTarget;
    private SystemThemeSnapshot _themeSnapshot;

    private AppStateDocument _state;
    private WorkdayCalendar _workdayCalendar;
    private List<CountdownEvaluation> _allEvaluations = [];
    private List<CountdownEvaluation> _pinnedEvaluations = [];
    private int _activePinnedIndex;
    private EventEditorDraft _draft;
    private string? _settingsToast;
    private bool _advancedSettingsOpen;
    private bool _disposed;

    public AppCoordinator()
    {
        _store = new AppDataStore();
        _state = _store.LoadOrCreateDefault(DateTime.Now);
        _workdayCalendar = new WorkdayCalendar(_state.Holidays);
        _draft = EventEditorDraft.FromNew(DateTime.Now);

        _d2d = new D2DRenderContext();
        _widgetRenderer = new TaskbarWidgetRenderer(_d2d);
        _flyoutRenderer = new FlyoutRenderer(_d2d);
        _uiaScanner = new TaskbarUiaScanner();
        _explorerWatcher = new ExplorerEventWatcher();
        _foregroundWatcher = new ForegroundFullscreenWatcher();
        _hotkeyRegistrar = new GlobalHotkeyRegistrar();
        _selfHandle = GCHandle.Alloc(this);

        if (_sCoordinatorAtom == 0)
        {
            _sCoordinatorAtom = WindowHelpers.RegisterWindowClass(CoordinatorClassName, &CoordinatorWndProc, PInvoke.IDC_ARROW);
        }

        fixed (char* pClass = CoordinatorClassName)
        fixed (char* pTitle = "TaskbarCountdownCoordinator")
        {
            _coordinatorHwnd = PInvoke.CreateWindowEx(
                WINDOW_EX_STYLE.WS_EX_TOOLWINDOW | WINDOW_EX_STYLE.WS_EX_NOACTIVATE,
                new PCWSTR(pClass),
                new PCWSTR(pTitle),
                WINDOW_STYLE.WS_POPUP,
                0, 0, 0, 0,
                default,
                default,
                PInvoke.GetModuleHandle((PCWSTR)null),
                null);
        }

        WindowHelpers.SetWindowUserData(_coordinatorHwnd, _selfHandle);

        _trayIcon = new TrayIconHost(_coordinatorHwnd);

        SyncGlobalHotkey();
        SyncAutoStartSettingFromRegistry();
        RefreshAll(reprobeTaskbars: true);
        ScheduleMidnightTimer();
        ScheduleRotationTimer();
    }

    private FlyoutWindow EnsureFlyout() => _flyout ??= new FlyoutWindow(_d2d, _flyoutRenderer, this);

    private HoverTooltipWindow EnsureHoverTooltip() => _hoverTooltip ??= new HoverTooltipWindow(new HoverTooltipRenderer(_d2d));

    private bool SyncGlobalHotkey() =>
        _hotkeyRegistrar.SetEnabled((nint)_coordinatorHwnd.Value, _state.Settings.EnableGlobalHotkey);

    public static int RunMessageLoop()
    {
        MSG msg;
        while (PInvoke.GetMessage(out msg, default, 0, 0))
        {
            PInvoke.TranslateMessage(in msg);
            PInvoke.DispatchMessage(in msg);
        }

        return (int)msg.wParam.Value;
    }

    private void SyncAutoStartSettingFromRegistry()
    {
        bool regEnabled = NativeThemeReader.IsAutoStartEnabled();
        if (regEnabled != _state.Settings.AutoStartWithWindows)
        {
            _state = _state with { Settings = _state.Settings with { AutoStartWithWindows = regEnabled } };
        }
    }

    private void RebuildEvaluations()
    {
        DateTime now = DateTime.Now;
        _workdayCalendar = new WorkdayCalendar(_state.Holidays);

        List<CountdownEvaluation> all = [];
        List<CountdownEvaluation> pinned = [];

        foreach (CountdownItem ev in _state.Events.OrderBy(e => e.SortOrder).ThenBy(e => e.CreatedAtUtc))
        {
            CountdownEvaluation eval = CountdownCalculator.Evaluate(ev, now, _workdayCalendar);
            if (eval is ArchivedCountdown)
            {
                continue;
            }

            all.Add(eval);
            if (ev.PinnedToTaskbar)
            {
                pinned.Add(eval);
            }
        }

        if (pinned.Count == 0 && all.Count > 0)
        {
            pinned.Add(all[0]);
        }

        _allEvaluations = all;
        _pinnedEvaluations = pinned;

        if (_pinnedEvaluations.Count > 0)
        {
            _activePinnedIndex = Math.Clamp(_activePinnedIndex, 0, _pinnedEvaluations.Count - 1);
        }
        else
        {
            _activePinnedIndex = 0;
        }
    }

    private CountdownEvaluation? GetActivePinnedEvaluation() =>
        _pinnedEvaluations.Count > 0 ? _pinnedEvaluations[_activePinnedIndex % _pinnedEvaluations.Count] : (CountdownEvaluation?)null;

    public Guid? GetActivePinnedId()
    {
        CountdownEvaluation? active = GetActivePinnedEvaluation();
        return active?.Value switch
        {
            UpcomingCountdown u => u.Event.Id,
            TodayCountdown t => t.Event.Id,
            OverdueCountdown o => o.Event.Id,
            _ => null
        };
    }

    public IReadOnlyList<CountdownEvaluation> GetEvaluations() => _allEvaluations;
    public TaskbarSettings GetSettings() => _state.Settings;
    public EventEditorDraft GetDraft() => _draft;
    public string? GetSettingsToast() => _settingsToast;
    public bool IsAdvancedSettingsOpen() => _advancedSettingsOpen;
    public bool IsTransparencyEnabled() => _themeSnapshot.TransparencyEnabled;

    public ThemeColors GetCurrentTheme() =>
        FluentThemePalette.Create(
            _themeSnapshot.IsTaskbarDark,
            _themeSnapshot.AccentArgb,
            NativeThemeReader.IsBackdropEffective(_state.Settings.Backdrop, _themeSnapshot.TransparencyEnabled));

    private void RefreshAll(bool reprobeTaskbars)
    {
        _themeSnapshot = NativeThemeReader.ReadThemeSnapshot(_state.Settings.Theme);
        RebuildEvaluations();

        if (reprobeTaskbars || _cachedTaskbars.Count == 0)
        {
            _cachedTaskbars = TaskbarDetector.FindTaskbars(_state.Settings.ShowOnSecondaryTaskbars);
            _cachedLayouts.Clear();
        }

        List<TaskbarWindowTarget> taskbars = _cachedTaskbars;
        _primaryTarget = taskbars.FirstOrDefault(t => t.IsPrimary);

        if (reprobeTaskbars)
        {
            if (taskbars.Count > 0)
            {
                _explorerWatcher.Attach(taskbars.Select(t => t.TaskbarHwnd).ToArray(), RequestDebouncedLayout);
            }
            else
            {
                _explorerWatcher.Detach();
            }
        }

        // Remove stale widgets for disappeared monitors/taskbars
        HashSet<nint> activeHandles = [.. taskbars.Select(t => t.TaskbarHwnd)];
        foreach (nint existingKey in _widgets.Keys.Where(k => !activeHandles.Contains(k)).ToList())
        {
            _widgets[existingKey].Dispose();
            _widgets.Remove(existingKey);
        }

        CountdownEvaluation? activeEval = GetActivePinnedEvaluation();
        ThemeColors palette = GetCurrentTheme();

        foreach (TaskbarWindowTarget tb in taskbars)
        {
            if (!_widgets.TryGetValue(tb.TaskbarHwnd, out TaskbarWidgetWindow? widget) ||
                widget.NeedsRecreation ||
                !widget.HasValidWindow)
            {
                widget?.Dispose();
                widget = new TaskbarWidgetWindow(_widgetRenderer, this);
                _widgets[tb.TaskbarHwnd] = widget;
            }

            if (reprobeTaskbars || !_cachedLayouts.ContainsKey(tb.TaskbarHwnd))
            {
                _cachedLayouts[tb.TaskbarHwnd] = _uiaScanner.InspectTaskbar(tb, _themeSnapshot.IsTaskbarCentered);
            }

            RenderSingleWidget(tb, widget, activeEval, palette);
        }

        // Tray fallback: enabled if user requested OR if no taskbar window could be found
        bool showTray = _state.Settings.ShowTrayIconFallback || taskbars.Count == 0;
        _trayIcon?.SetVisible(showTray);

        // Event-driven watcher for fullscreen apps/games without polling timers
        if (_state.Settings.CompatibilityTopMostMode && taskbars.Count > 0)
        {
            _foregroundWatcher.Attach(UpdateOverlayVisibilityFast);
            PInvoke.SetTimer(_coordinatorHwnd, TimerIdOverlayVisibility, 1000, null);
            UpdateOverlayVisibilityFast();
        }
        else
        {
            _foregroundWatcher.Detach();
            PInvoke.KillTimer(_coordinatorHwnd, TimerIdOverlayVisibility);
        }

        if (_flyout is { IsVisible: true })
        {
            var (anchor, monitor, dpi) = GetFlyoutAnchorRect();
            _flyout.RefreshVisuals(anchor, monitor, dpi);
        }
    }

    private void RenderSingleWidget(
        TaskbarWindowTarget tb,
        TaskbarWidgetWindow widget,
        CountdownEvaluation? activeEval = null,
        ThemeColors? palette = null)
    {
        CountdownEvaluation? eval = activeEval ?? GetActivePinnedEvaluation();
        ThemeColors pal = palette ?? GetCurrentTheme();

        var (expandedW, compactW) = _widgetRenderer.MeasurePreferredWidths(eval, (float)tb.DpiScale, _state.Settings.FontScale);
        TaskbarLayoutSnapshot layoutSnapshot = _cachedLayouts.TryGetValue(tb.TaskbarHwnd, out var cached)
            ? cached
            : _uiaScanner.InspectTaskbar(tb, _themeSnapshot.IsTaskbarCentered);
        TaskbarPlacementResult placement = TaskbarSlotCalculator.ComputePlacement(layoutSnapshot, _state.Settings, expandedW, compactW);

        bool occluded = _state.Settings.CompatibilityTopMostMode && IsOccludedOrHidden(tb);

        widget.UpdateAndRender(
            tb.TaskbarHwnd,
            placement,
            _state.Settings.CompatibilityTopMostMode,
            occluded,
            eval,
            _activePinnedIndex,
            _pinnedEvaluations.Count,
            (float)tb.DpiScale,
            _state.Settings.FontScale,
            pal);
    }

    private static bool IsOccludedOrHidden(TaskbarWindowTarget tb) =>
        TaskbarDetector.IsFullscreenWindowOnMonitor(tb.TaskbarHwnd, tb.MonitorRect) ||
        !TaskbarDetector.IsTaskbarVisibleAndNotAutoHidden(tb.TaskbarHwnd, tb.MonitorRect);

    private void UpdateOverlayVisibilityFast()
    {
        if (!_state.Settings.CompatibilityTopMostMode)
        {
            return;
        }

        foreach (TaskbarWindowTarget tb in _cachedTaskbars)
        {
            if (!_widgets.TryGetValue(tb.TaskbarHwnd, out TaskbarWidgetWindow? widget))
            {
                continue;
            }

            if (widget.NeedsRecreation || !widget.HasValidWindow)
            {
                if (!PInvoke.IsWindow(new HWND((void*)tb.TaskbarHwnd)))
                {
                    RequestDebouncedLayout();
                    continue;
                }

                widget.Dispose();
                widget = new TaskbarWidgetWindow(_widgetRenderer, this);
                _widgets[tb.TaskbarHwnd] = widget;
                RenderSingleWidget(tb, widget);
                continue;
            }

            bool hidden = IsOccludedOrHidden(tb);
            widget.SetHiddenByOcclusion(hidden);
            if (!hidden && IsTaskbarAboveWidget(tb.TaskbarHwnd, widget.HwndPtr))
            {
                widget.ReassertZOrder();
            }
        }
    }

    private static bool IsTaskbarAboveWidget(nint taskbarHwnd, nint widgetHwnd)
    {
        if (taskbarHwnd == 0 || widgetHwnd == 0)
        {
            return false;
        }

        // Walk upward in Z-order from widget; if we hit taskbarHwnd above us, reassert TopMost
        HWND cursor = new((void*)widgetHwnd);
        for (int i = 0; i < 128; i++)
        {
            cursor = PInvoke.GetWindow(cursor, GET_WINDOW_CMD.GW_HWNDPREV);
            if (cursor == default)
            {
                return false;
            }

            if (cursor.Value == (void*)taskbarHwnd)
            {
                return true;
            }
        }

        return false;
    }

    private void RequestDebouncedLayout()
    {
        if (!_disposed && _coordinatorHwnd != default)
        {
            PInvoke.SetTimer(_coordinatorHwnd, TimerIdLayoutDebounce, 280, null);
        }
    }

    private void ScheduleMidnightTimer()
    {
        if (_disposed || _coordinatorHwnd == default)
        {
            return;
        }

        bool needsMinuteTick = _pinnedEvaluations.Any(e => e.Value is UpcomingCountdown u && u.Event.DisplayMode == CountdownDisplayMode.ExactHoursMinutes);
        TimeSpan delay = needsMinuteTick
            ? TimeSpan.FromSeconds(30)
            : CountdownCalculator.GetDelayUntilNextMidnight(DateTime.Now);

        uint delayMs = (uint)Math.Clamp(delay.TotalMilliseconds, 1000, 86_400_000);
        PInvoke.SetTimer(_coordinatorHwnd, TimerIdMidnight, delayMs, null);
    }

    private void ScheduleRotationTimer()
    {
        if (_disposed || _coordinatorHwnd == default)
        {
            return;
        }

        if (_pinnedEvaluations.Count > 1 && _state.Settings.RotateIntervalSeconds > 0)
        {
            uint ms = (uint)Math.Clamp(_state.Settings.RotateIntervalSeconds * 1000, 3000, 3_600_000);
            PInvoke.SetTimer(_coordinatorHwnd, TimerIdRotate, ms, null);
        }
        else
        {
            PInvoke.KillTimer(_coordinatorHwnd, TimerIdRotate);
        }
    }

    private TaskbarWindowTarget? FindTargetForWidget(TaskbarWidgetWindow? widget)
    {
        if (widget is not null)
        {
            foreach (KeyValuePair<nint, TaskbarWidgetWindow> kvp in _widgets)
            {
                if (ReferenceEquals(kvp.Value, widget))
                {
                    foreach (TaskbarWindowTarget tb in _cachedTaskbars)
                    {
                        if (tb.TaskbarHwnd == kvp.Key)
                        {
                            return tb;
                        }
                    }

                    return _primaryTarget;
                }
            }
        }

        if (_lastSourceWidgetHwnd != 0)
        {
            foreach (KeyValuePair<nint, TaskbarWidgetWindow> kvp in _widgets)
            {
                if (kvp.Value.HwndPtr == _lastSourceWidgetHwnd)
                {
                    foreach (TaskbarWindowTarget tb in _cachedTaskbars)
                    {
                        if (tb.TaskbarHwnd == kvp.Key)
                        {
                            return tb;
                        }
                    }

                    return _primaryTarget;
                }
            }
        }

        return _primaryTarget;
    }

    private (PixelRect Anchor, PixelRect Monitor, float DpiScale) GetFlyoutAnchorRect(TaskbarWidgetWindow? sourceWidget = null)
    {
        TaskbarWindowTarget? target = FindTargetForWidget(sourceWidget);
        PixelRect monitor = target?.MonitorRect ?? new PixelRect(0, 0, 1920, 1080);
        float dpi = (float)(target?.DpiScale ?? 1.0);

        if (sourceWidget is not null && sourceWidget.LastPlacement.IsVisible)
        {
            var p = sourceWidget.LastPlacement;
            return (new PixelRect(p.ScreenX, p.ScreenY, p.ScreenX + p.Width, p.ScreenY + p.Height), monitor, dpi);
        }

        if (target is { } matched && _widgets.TryGetValue(matched.TaskbarHwnd, out var w) && w.LastPlacement.IsVisible)
        {
            var p = w.LastPlacement;
            return (new PixelRect(p.ScreenX, p.ScreenY, p.ScreenX + p.Width, p.ScreenY + p.Height), matched.MonitorRect, (float)matched.DpiScale);
        }

        return (new PixelRect(1500, 1032, 1680, 1072), monitor, dpi);
    }

    public void OnWidgetClicked(TaskbarWidgetWindow widget)
    {
        _hoverTooltip?.Hide();
        _lastSourceWidgetHwnd = widget.HwndPtr;

        if (_flyout is { IsVisible: true })
        {
            _flyout.Hide();
            return;
        }

        if (_flyout is not null && Environment.TickCount64 - _flyout.LastClosedTickMs < 180)
        {
            return;
        }

        var (anchor, monitor, dpi) = GetFlyoutAnchorRect(widget);
        _settingsToast = null;
        EnsureFlyout().ShowAt(anchor, monitor, dpi, FlyoutPage.List);
    }

    public void OnWidgetDoubleClicked(TaskbarWidgetWindow widget)
    {
        _hoverTooltip?.Hide();
        _lastSourceWidgetHwnd = widget.HwndPtr;
        _draft = EventEditorDraft.FromNew(DateTime.Now);
        var (anchor, monitor, dpi) = GetFlyoutAnchorRect(widget);
        EnsureFlyout().ShowAt(anchor, monitor, dpi, FlyoutPage.Editor);
    }

    public void OnWidgetHoverTimeout(TaskbarWidgetWindow widget)
    {
        if (!_state.Settings.EnableHoverTooltip || (_flyout is { IsVisible: true }))
        {
            return;
        }

        _lastSourceWidgetHwnd = widget.HwndPtr;
        if (!widget.LastPlacement.IsVisible)
        {
            return;
        }

        TaskbarWindowTarget? target = FindTargetForWidget(widget);
        PixelRect monitor = target?.MonitorRect ?? new PixelRect(0, 0, 1920, 1080);
        float dpi = (float)(target?.DpiScale ?? 1.0);
        EnsureHoverTooltip().ShowNear(
            widget.LastPlacement,
            monitor,
            dpi,
            GetActivePinnedEvaluation(),
            _allEvaluations,
            GetCurrentTheme());
    }

    public void OnWidgetHoverEnded(TaskbarWidgetWindow widget)
    {
        _hoverTooltip?.Hide();
    }

    public void OnWidgetMouseWheel(int delta)
    {
        if (_pinnedEvaluations.Count <= 1)
        {
            return;
        }

        int step = delta > 0 ? -1 : 1;
        _activePinnedIndex = (_activePinnedIndex + step + _pinnedEvaluations.Count) % _pinnedEvaluations.Count;
        RefreshAll(reprobeTaskbars: false);
    }

    public void OnWidgetRightClicked(TaskbarWidgetWindow widget, int screenX, int screenY)
    {
        ShowContextMenu(screenX, screenY);
    }

    public void OnListRowRightClicked(Guid eventId, int screenX, int screenY)
    {
        CountdownItem? item = _state.Events.FirstOrDefault(e => e.Id == eventId);
        if (item is null)
        {
            return;
        }

        int visIdx = _allEvaluations.FindIndex(e => GetEventId(e) == eventId);
        bool canMoveUp = visIdx > 0;
        bool canMoveDown = visIdx >= 0 && visIdx < _allEvaluations.Count - 1;

        HMENU menu = PInvoke.CreatePopupMenu();
        if (menu == default)
        {
            return;
        }

        uint chosenCmd = 0;
        try
        {
            MENU_ITEM_FLAGS pinFlags = MENU_ITEM_FLAGS.MF_STRING | (item.PinnedToTaskbar ? MENU_ITEM_FLAGS.MF_CHECKED : 0);
            AppendMenuItem(menu, pinFlags, CmdRowTogglePin, "置顶到任务栏");
            AppendMenuItem(menu, MENU_ITEM_FLAGS.MF_STRING, CmdRowEdit, "编辑...");
            AppendMenuItem(menu, MENU_ITEM_FLAGS.MF_SEPARATOR, 0, null);
            AppendMenuItem(menu, MENU_ITEM_FLAGS.MF_STRING | (canMoveUp ? 0 : MENU_ITEM_FLAGS.MF_GRAYED), CmdRowMoveUp, "上移");
            AppendMenuItem(menu, MENU_ITEM_FLAGS.MF_STRING | (canMoveDown ? 0 : MENU_ITEM_FLAGS.MF_GRAYED), CmdRowMoveDown, "下移");
            AppendMenuItem(menu, MENU_ITEM_FLAGS.MF_SEPARATOR, 0, null);
            AppendMenuItem(menu, MENU_ITEM_FLAGS.MF_STRING, CmdRowDelete, "删除");

            if (_flyout is not null)
            {
                _flyout.SuppressDeactivateHide = true;
            }

            try
            {
                HWND owner = _flyout is { IsVisible: true } ? new HWND((void*)_flyout.HwndPtr) : _coordinatorHwnd;
                PInvoke.SetForegroundWindow(owner);
                BOOL res = PInvoke.TrackPopupMenuEx(
                    menu,
                    (uint)(TRACK_POPUP_MENU_FLAGS.TPM_RIGHTBUTTON | TRACK_POPUP_MENU_FLAGS.TPM_TOPALIGN | TRACK_POPUP_MENU_FLAGS.TPM_RETURNCMD),
                    screenX,
                    screenY,
                    owner,
                    null);
                chosenCmd = unchecked((uint)res.Value);
            }
            finally
            {
                if (_flyout is not null)
                {
                    _flyout.SuppressDeactivateHide = false;
                }
            }
        }
        finally
        {
            PInvoke.DestroyMenu(menu);
        }

        switch (chosenCmd)
        {
            case CmdRowTogglePin:
                OnFlyoutAction(FlyoutActionKind.TogglePinEvent, 0, eventId, null);
                break;
            case CmdRowEdit:
                OnFlyoutAction(FlyoutActionKind.EditEvent, 0, eventId, null);
                break;
            case CmdRowMoveUp:
                OnFlyoutAction(FlyoutActionKind.MoveEventUp, 0, eventId, null);
                break;
            case CmdRowMoveDown:
                OnFlyoutAction(FlyoutActionKind.MoveEventDown, 0, eventId, null);
                break;
            case CmdRowDelete:
                OnFlyoutAction(FlyoutActionKind.DeleteEvent, 0, eventId, null);
                break;
        }
    }

    private void ShowContextMenu(int screenX, int screenY)
    {
        HMENU menu = PInvoke.CreatePopupMenu();
        if (menu == default)
        {
            return;
        }

        try
        {
            AppendMenuItem(menu, MENU_ITEM_FLAGS.MF_STRING, CmdOpenFlyout, "打开面板");
            AppendMenuItem(menu, MENU_ITEM_FLAGS.MF_STRING, CmdNewEvent, "新建倒数日...");
            AppendMenuItem(menu, MENU_ITEM_FLAGS.MF_SEPARATOR, 0, null);

            MENU_ITEM_FLAGS compactFlags = MENU_ITEM_FLAGS.MF_STRING |
                (_state.Settings.Compact == CompactMode.AlwaysCompact ? MENU_ITEM_FLAGS.MF_CHECKED : 0);
            AppendMenuItem(menu, compactFlags, CmdToggleCompact, "紧凑显示");
            AppendMenuItem(menu, MENU_ITEM_FLAGS.MF_STRING, CmdRecalibrate, "刷新任务栏位置");

            MENU_ITEM_FLAGS autoFlags = MENU_ITEM_FLAGS.MF_STRING |
                (_state.Settings.AutoStartWithWindows ? MENU_ITEM_FLAGS.MF_CHECKED : 0);
            AppendMenuItem(menu, autoFlags, CmdToggleAutoStart, "开机自启");

            AppendMenuItem(menu, MENU_ITEM_FLAGS.MF_SEPARATOR, 0, null);
            AppendMenuItem(menu, MENU_ITEM_FLAGS.MF_STRING, CmdExit, "退出");

            PInvoke.SetForegroundWindow(_coordinatorHwnd);
            PInvoke.TrackPopupMenuEx(
                menu,
                (uint)(TRACK_POPUP_MENU_FLAGS.TPM_RIGHTBUTTON | TRACK_POPUP_MENU_FLAGS.TPM_BOTTOMALIGN),
                screenX,
                screenY,
                _coordinatorHwnd,
                null);
        }
        finally
        {
            PInvoke.DestroyMenu(menu);
        }
    }

    private static void AppendMenuItem(HMENU menu, MENU_ITEM_FLAGS flags, uint id, string? text)
    {
        if (text is null)
        {
            PInvoke.AppendMenu(menu, flags, id, (PCWSTR)null);
            return;
        }

        fixed (char* pText = text)
        {
            PInvoke.AppendMenu(menu, flags, id, new PCWSTR(pText));
        }
    }

    public void OnFlyoutAction(FlyoutActionKind action, int intParam, Guid eventId, string? stringParam)
    {
        var (anchor, monitor, dpi) = GetFlyoutAnchorRect();

        switch (action)
        {
            case FlyoutActionKind.OpenNewEditor:
                _draft = EventEditorDraft.FromNew(DateTime.Now);
                _flyout?.SwitchPage(FlyoutPage.Editor, anchor, monitor, dpi);
                break;

            case FlyoutActionKind.OpenSettings:
                _settingsToast = null;
                _flyout?.SwitchPage(FlyoutPage.Settings, anchor, monitor, dpi);
                break;

            case FlyoutActionKind.BackToList:
                _flyout?.SwitchPage(FlyoutPage.List, anchor, monitor, dpi);
                break;

            case FlyoutActionKind.SelectPinnedEvent:
            {
                int idx = _pinnedEvaluations.FindIndex(e => GetEventId(e) == eventId);
                if (idx >= 0)
                {
                    _activePinnedIndex = idx;
                    RefreshAll(reprobeTaskbars: false);
                }
                else
                {
                    int rawIdx = _state.Events.FindIndex(e => e.Id == eventId);
                    if (rawIdx >= 0)
                    {
                        var updated = _state.Events.ToList();
                        updated[rawIdx] = updated[rawIdx] with { PinnedToTaskbar = true };
                        CommitState(_state with { Events = updated });
                        int promotedIdx = _pinnedEvaluations.FindIndex(e => GetEventId(e) == eventId);
                        if (promotedIdx >= 0)
                        {
                            _activePinnedIndex = promotedIdx;
                            RefreshAll(reprobeTaskbars: false);
                        }
                    }
                }

                break;
            }

            case FlyoutActionKind.TogglePinEvent:
            {
                int idx = _state.Events.FindIndex(e => e.Id == eventId);
                if (idx >= 0)
                {
                    var updated = _state.Events.ToList();
                    updated[idx] = updated[idx] with { PinnedToTaskbar = !updated[idx].PinnedToTaskbar };
                    CommitState(_state with { Events = updated });
                }

                break;
            }

            case FlyoutActionKind.MoveEventUp:
                MoveEvent(eventId, -1);
                break;

            case FlyoutActionKind.MoveEventDown:
                MoveEvent(eventId, 1);
                break;

            case FlyoutActionKind.EditEvent:
            {
                CountdownItem? existing = _state.Events.FirstOrDefault(e => e.Id == eventId);
                if (existing is not null)
                {
                    _draft = EventEditorDraft.FromExisting(existing, DateTime.Now);
                    _flyout?.SwitchPage(FlyoutPage.Editor, anchor, monitor, dpi);
                }

                break;
            }

            case FlyoutActionKind.DeleteEvent:
            {
                var updated = _state.Events.Where(e => e.Id != eventId).ToList();
                CommitState(_state with { Events = updated });
                break;
            }

            case FlyoutActionKind.SelectGlyph:
                _draft.IconGlyph = stringParam ?? "calendar";
                _flyout?.RefreshVisuals(anchor, monitor, dpi);
                break;

            case FlyoutActionKind.SelectRuleKind:
                _draft.RuleKindIndex = Math.Clamp(intParam, 0, 4);
                if (_draft.RuleKindIndex != 0)
                {
                    _draft.IsCalendarPopupOpen = false;
                }

                _flyout?.RefreshVisuals(anchor, monitor, dpi);
                break;

            case FlyoutActionKind.StepYear:
                _draft.Year = Math.Clamp(_draft.Year + intParam, 1900, 2100);
                ClampDraftDay();
                _draft.CalendarViewYear = _draft.Year;
                _draft.CalendarViewMonth = _draft.Month;
                _flyout?.RefreshVisuals(anchor, monitor, dpi);
                break;

            case FlyoutActionKind.StepMonth:
                _draft.Month = ((_draft.Month - 1 + intParam + 12) % 12) + 1;
                ClampDraftDay();
                _draft.CalendarViewYear = _draft.Year;
                _draft.CalendarViewMonth = _draft.Month;
                _flyout?.RefreshVisuals(anchor, monitor, dpi);
                break;

            case FlyoutActionKind.StepDay:
            {
                int maxDay = _draft.RuleKindIndex == 2 ? 30 : (_draft.RuleKindIndex == 0 ? DateTime.DaysInMonth(_draft.Year, _draft.Month) : 31);
                _draft.Day = ((_draft.Day - 1 + intParam + maxDay) % maxDay) + 1;
                _flyout?.RefreshVisuals(anchor, monitor, dpi);
                break;
            }

            case FlyoutActionKind.ToggleCalendarPopup:
                _draft.IsCalendarPopupOpen = !_draft.IsCalendarPopupOpen;
                if (_draft.IsCalendarPopupOpen)
                {
                    _draft.CalendarViewYear = _draft.Year;
                    _draft.CalendarViewMonth = _draft.Month;
                }

                _flyout?.RefreshVisuals(anchor, monitor, dpi);
                break;

            case FlyoutActionKind.StepCalendarMonth:
            {
                var nextMonth = new DateOnly(_draft.CalendarViewYear, _draft.CalendarViewMonth, 1).AddMonths(intParam);
                if (nextMonth.Year is >= 1900 and <= 2100)
                {
                    _draft.CalendarViewYear = nextMonth.Year;
                    _draft.CalendarViewMonth = nextMonth.Month;
                }

                _flyout?.RefreshVisuals(anchor, monitor, dpi);
                break;
            }

            case FlyoutActionKind.PickCalendarDate:
            {
                int y = intParam / 10000;
                int m = (intParam / 100) % 100;
                int d = intParam % 100;
                if (y is >= 1900 and <= 2100 && m is >= 1 and <= 12 && d >= 1 && d <= DateTime.DaysInMonth(y, m))
                {
                    _draft.Year = y;
                    _draft.Month = m;
                    _draft.Day = d;
                    _draft.CalendarViewYear = y;
                    _draft.CalendarViewMonth = m;
                }

                _flyout?.RefreshVisuals(anchor, monitor, dpi);
                break;
            }

            case FlyoutActionKind.StepHour:
                _draft.Hour = (_draft.Hour + intParam + 24) % 24;
                _flyout?.RefreshVisuals(anchor, monitor, dpi);
                break;

            case FlyoutActionKind.StepMinute:
                _draft.Minute = (_draft.Minute + (intParam * 5) + 60) % 60;
                _flyout?.RefreshVisuals(anchor, monitor, dpi);
                break;

            case FlyoutActionKind.ApplyQuickTime:
                _draft.Hour = Math.Clamp(intParam / 100, 0, 23);
                _draft.Minute = Math.Clamp(intParam % 100, 0, 59);
                _flyout?.RefreshVisuals(anchor, monitor, dpi);
                break;

            case FlyoutActionKind.ToggleLeapMonth:
                _draft.IsLeapMonth = !_draft.IsLeapMonth;
                _flyout?.RefreshVisuals(anchor, monitor, dpi);
                break;

            case FlyoutActionKind.SelectWeekday:
                _draft.WeeklyDay = (DayOfWeek)Math.Clamp(intParam, 0, 6);
                _flyout?.RefreshVisuals(anchor, monitor, dpi);
                break;

            case FlyoutActionKind.ApplyQuickPresetDays:
            {
                DateTime now = DateTime.Now.Date;
                DateTime target = intParam < 0 ? new DateTime(now.Year, 12, 31) : now.AddDays(intParam);
                _draft.Year = target.Year;
                _draft.Month = target.Month;
                _draft.Day = target.Day;
                _draft.CalendarViewYear = target.Year;
                _draft.CalendarViewMonth = target.Month;
                _flyout?.RefreshVisuals(anchor, monitor, dpi);
                break;
            }

            case FlyoutActionKind.SelectDisplayMode:
                _draft.DisplayMode = (CountdownDisplayMode)Math.Clamp(intParam, 0, 2);
                _flyout?.RefreshVisuals(anchor, monitor, dpi);
                break;

            case FlyoutActionKind.StepWarningDays:
                _draft.WarningDaysThreshold = Math.Clamp(_draft.WarningDaysThreshold + intParam, 0, 30);
                _flyout?.RefreshVisuals(anchor, monitor, dpi);
                break;

            case FlyoutActionKind.CycleOverdueBehavior:
                _draft.OverdueBehavior = _draft.OverdueBehavior switch
                {
                    OverdueBehavior.ShowElapsedDays => OverdueBehavior.CountUpAsAnniversary,
                    OverdueBehavior.CountUpAsAnniversary => OverdueBehavior.HideAfterTarget,
                    _ => OverdueBehavior.ShowElapsedDays
                };
                _flyout?.RefreshVisuals(anchor, monitor, dpi);
                break;

            case FlyoutActionKind.SelectAccent:
                _draft.Accent = (AccentPreset)Math.Clamp(intParam, 0, 5);
                _flyout?.RefreshVisuals(anchor, monitor, dpi);
                break;

            case FlyoutActionKind.ToggleDraftPinned:
                _draft.PinnedToTaskbar = !_draft.PinnedToTaskbar;
                _flyout?.RefreshVisuals(anchor, monitor, dpi);
                break;

            case FlyoutActionKind.DeleteDraftEvent:
                if (_draft.EditingEventId is { } delId)
                {
                    var updated = _state.Events.Where(e => e.Id != delId).ToList();
                    CommitState(_state with { Events = updated });
                }

                _flyout?.SwitchPage(FlyoutPage.List, anchor, monitor, dpi);
                break;

            case FlyoutActionKind.SaveDraft:
                SaveEditorDraft();
                _flyout?.SwitchPage(FlyoutPage.List, anchor, monitor, dpi);
                break;

            case FlyoutActionKind.CycleAnchor:
            {
                DockAnchor next = (DockAnchor)(((int)_state.Settings.Anchor + 1) % 3);
                CommitState(_state with { Settings = _state.Settings with { Anchor = next } });
                break;
            }

            case FlyoutActionKind.StepCustomOffset:
                CommitState(_state with { Settings = _state.Settings with { CustomOffsetX = Math.Clamp(_state.Settings.CustomOffsetX + (intParam * 20), 0, 3000) } });
                break;

            case FlyoutActionKind.CycleCompactMode:
            {
                CompactMode next = (CompactMode)(((int)_state.Settings.Compact + 1) % 3);
                CommitState(_state with { Settings = _state.Settings with { Compact = next } });
                break;
            }

            case FlyoutActionKind.CycleThemeMode:
            {
                ThemeMode next = (ThemeMode)(((int)_state.Settings.Theme + 1) % 3);
                CommitState(_state with { Settings = _state.Settings with { Theme = next } });
                break;
            }

            case FlyoutActionKind.CycleBackdropMode:
            {
                BackdropMode next = (BackdropMode)(((int)_state.Settings.Backdrop + 1) % 3);
                CommitState(_state with { Settings = _state.Settings with { Backdrop = next } });
                break;
            }

            case FlyoutActionKind.ToggleAdvancedSettings:
                _advancedSettingsOpen = !_advancedSettingsOpen;
                _flyout?.RefreshVisuals(anchor, monitor, dpi);
                break;

            case FlyoutActionKind.ToggleCompatibilityTopMost:
                CommitState(_state with { Settings = _state.Settings with { CompatibilityTopMostMode = !_state.Settings.CompatibilityTopMostMode } });
                break;

            case FlyoutActionKind.ToggleSecondaryTaskbars:
                CommitState(_state with { Settings = _state.Settings with { ShowOnSecondaryTaskbars = !_state.Settings.ShowOnSecondaryTaskbars } });
                break;

            case FlyoutActionKind.ToggleTrayFallback:
                CommitState(_state with { Settings = _state.Settings with { ShowTrayIconFallback = !_state.Settings.ShowTrayIconFallback } });
                break;

            case FlyoutActionKind.ToggleHoverTooltip:
            {
                bool next = !_state.Settings.EnableHoverTooltip;
                if (!next)
                {
                    _hoverTooltip?.Hide();
                }

                CommitState(_state with { Settings = _state.Settings with { EnableHoverTooltip = next } });
                break;
            }

            case FlyoutActionKind.ToggleGlobalHotkey:
            {
                bool next = !_state.Settings.EnableGlobalHotkey;
                CommitState(_state with { Settings = _state.Settings with { EnableGlobalHotkey = next } });
                bool registered = SyncGlobalHotkey();
                _settingsToast = next
                    ? (registered ? "已启用 Ctrl+Alt+D" : "快捷键 Ctrl+Alt+D 已被占用")
                    : "已禁用全局快捷键";
                _flyout?.RefreshVisuals(anchor, monitor, dpi);
                break;
            }

            case FlyoutActionKind.ToggleAutoStart:
                ToggleAutoStart();
                break;

            case FlyoutActionKind.LoadBuiltInHolidays:
            {
                HolidayCalendarConfig merged = Core.Calendar.BuiltInHolidayPresets.MergeInto(_state.Holidays);
                CommitState(_state with
                {
                    Holidays = merged,
                    Settings = _state.Settings with { BuiltInHolidayYear = Core.Calendar.BuiltInHolidayPresets.SupportedPresetYear }
                });
                _settingsToast = $"已同步 {Core.Calendar.BuiltInHolidayPresets.SupportedPresetYear} 年节假日";
                _flyout?.RefreshVisuals(anchor, monitor, dpi);
                break;
            }

            case FlyoutActionKind.ImportBackup:
            {
                string? selectedPath;
                if (_flyout is not null)
                {
                    _flyout.SuppressDeactivateHide = true;
                }

                try
                {
                    nint owner = _flyout is { IsVisible: true } ? _flyout.HwndPtr : (nint)_coordinatorHwnd.Value;
                    selectedPath = NativeFileDialog.OpenBackupFile(owner);
                }
                finally
                {
                    if (_flyout is not null)
                    {
                        _flyout.SuppressDeactivateHide = false;
                    }
                }

                if (!string.IsNullOrEmpty(selectedPath))
                {
                    AppStateDocument? imported = AppDataStore.ImportBackupAnyFormat(selectedPath);
                    if (imported is not null)
                    {
                        CommitState(imported);
                        SyncGlobalHotkey();
                        _settingsToast = $"已导入 {imported.Events.Count} 条日程";
                    }
                    else
                    {
                        _settingsToast = "文件格式无效或读取失败";
                    }

                    _flyout?.RefreshVisuals(anchor, monitor, dpi);
                }

                break;
            }

            case FlyoutActionKind.ExportBackup:
            {
                string? selectedPath;
                if (_flyout is not null)
                {
                    _flyout.SuppressDeactivateHide = true;
                }

                try
                {
                    nint owner = _flyout is { IsVisible: true } ? _flyout.HwndPtr : (nint)_coordinatorHwnd.Value;
                    string defaultName = $"TaskbarCountdown-{DateTime.Now:yyyyMMdd}.tpp.zst";
                    selectedPath = NativeFileDialog.SaveBackupFile(owner, defaultName);
                }
                finally
                {
                    if (_flyout is not null)
                    {
                        _flyout.SuppressDeactivateHide = false;
                    }
                }

                if (!string.IsNullOrEmpty(selectedPath))
                {
                    AppDataStore.ExportAnyFormat(_state, selectedPath);
                    _settingsToast = $"已保存：{Path.GetFileName(selectedPath)}";
                    _flyout?.RefreshVisuals(anchor, monitor, dpi);
                }

                break;
            }
        }
    }

    private void MoveEvent(Guid eventId, int direction)
    {
        int visIdx = _allEvaluations.FindIndex(e => GetEventId(e) == eventId);
        int targetVisIdx = visIdx + direction;
        if (visIdx < 0 || targetVisIdx < 0 || targetVisIdx >= _allEvaluations.Count)
        {
            return;
        }

        Guid? neighborId = GetEventId(_allEvaluations[targetVisIdx]);
        if (neighborId is null)
        {
            return;
        }

        List<CountdownItem> ordered = _state.Events.OrderBy(e => e.SortOrder).ThenBy(e => e.CreatedAtUtc).ToList();
        int idxA = ordered.FindIndex(e => e.Id == eventId);
        int idxB = ordered.FindIndex(e => e.Id == neighborId.Value);
        if (idxA < 0 || idxB < 0)
        {
            return;
        }

        (ordered[idxA], ordered[idxB]) = (ordered[idxB], ordered[idxA]);
        for (int i = 0; i < ordered.Count; i++)
        {
            ordered[i] = ordered[i] with { SortOrder = i };
        }

        CommitState(_state with { Events = ordered });
    }

    private void ClampDraftDay()
    {
        if (_draft.RuleKindIndex == 0)
        {
            _draft.Day = Math.Clamp(_draft.Day, 1, DateTime.DaysInMonth(_draft.Year, _draft.Month));
        }
        else if (_draft.RuleKindIndex == 2)
        {
            _draft.Day = Math.Clamp(_draft.Day, 1, 30);
        }
    }

    private void SaveEditorDraft()
    {
        string cleanTitle = string.IsNullOrWhiteSpace(_draft.Title) ? "未命名倒数日" : _draft.Title.Trim();
        var updated = _state.Events.ToList();

        if (_draft.EditingEventId is { } editId)
        {
            int idx = updated.FindIndex(e => e.Id == editId);
            if (idx >= 0)
            {
                updated[idx] = updated[idx] with
                {
                    Title = cleanTitle,
                    IconGlyph = _draft.IconGlyph,
                    Rule = _draft.BuildRule(),
                    DisplayMode = _draft.DisplayMode,
                    Accent = _draft.Accent,
                    PinnedToTaskbar = _draft.PinnedToTaskbar,
                    WarningDaysThreshold = _draft.WarningDaysThreshold,
                    OverdueBehavior = _draft.OverdueBehavior
                };
            }
        }
        else
        {
            updated.Add(new CountdownItem
            {
                Title = cleanTitle,
                IconGlyph = _draft.IconGlyph,
                Rule = _draft.BuildRule(),
                DisplayMode = _draft.DisplayMode,
                Accent = _draft.Accent,
                PinnedToTaskbar = _draft.PinnedToTaskbar,
                WarningDaysThreshold = _draft.WarningDaysThreshold,
                OverdueBehavior = _draft.OverdueBehavior,
                SortOrder = updated.Count
            });
        }

        CommitState(_state with { Events = updated });
    }

    private void CommitState(AppStateDocument newState)
    {
        _state = newState;
        _store.Save(_state);
        RefreshAll(reprobeTaskbars: false);
        ScheduleMidnightTimer();
        ScheduleRotationTimer();
    }

    private void ToggleAutoStart()
    {
        bool target = !_state.Settings.AutoStartWithWindows;
        string? exePath = Environment.ProcessPath;
        if (!string.IsNullOrEmpty(exePath))
        {
            NativeThemeReader.SetAutoStart(target, exePath);
        }

        CommitState(_state with { Settings = _state.Settings with { AutoStartWithWindows = target } });
    }

    private void HandleCommand(uint cmdId)
    {
        switch (cmdId)
        {
            case CmdOpenFlyout:
            {
                _hoverTooltip?.Hide();
                var (anchor, monitor, dpi) = GetFlyoutAnchorRect();
                _settingsToast = null;
                EnsureFlyout().ShowAt(anchor, monitor, dpi, FlyoutPage.List);
                break;
            }

            case CmdNewEvent:
            {
                _hoverTooltip?.Hide();
                _draft = EventEditorDraft.FromNew(DateTime.Now);
                var (anchor, monitor, dpi) = GetFlyoutAnchorRect();
                EnsureFlyout().ShowAt(anchor, monitor, dpi, FlyoutPage.Editor);
                break;
            }

            case CmdToggleCompact:
            {
                CompactMode next = _state.Settings.Compact == CompactMode.AlwaysCompact
                    ? CompactMode.Auto
                    : CompactMode.AlwaysCompact;
                CommitState(_state with { Settings = _state.Settings with { Compact = next } });
                break;
            }

            case CmdRecalibrate:
                RefreshAll(reprobeTaskbars: true);
                break;

            case CmdToggleAutoStart:
                ToggleAutoStart();
                break;

            case CmdExit:
                PInvoke.PostQuitMessage(0);
                break;
        }
    }

    private static Guid? GetEventId(CountdownEvaluation eval) => eval.Value switch
    {
        UpcomingCountdown u => u.Event.Id,
        TodayCountdown t => t.Event.Id,
        OverdueCountdown o => o.Event.Id,
        ArchivedCountdown a => a.Event.Id,
        _ => null
    };

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvStdcall)])]
    private static LRESULT CoordinatorWndProc(HWND hwnd, uint msg, WPARAM wParam, LPARAM lParam)
    {
        AppCoordinator? self = WindowHelpers.GetWindowUserData<AppCoordinator>(hwnd);
        if (self is null || self._disposed)
        {
            return PInvoke.DefWindowProc(hwnd, msg, wParam, lParam);
        }

        if (msg == self._explorerWatcher.TaskbarCreatedMessageId)
        {
            self.RefreshAll(reprobeTaskbars: true);
            return (LRESULT)0;
        }

        switch (msg)
        {
            case WindowHelpers.WmWakeupFlyout:
                self.HandleCommand(CmdOpenFlyout);
                return (LRESULT)0;

            case WindowHelpers.WmTrayCallback:
            {
                uint trayEvent = WindowHelpers.LowWord((nuint)lParam.Value);
                if (trayEvent == PInvoke.WM_LBUTTONUP)
                {
                    self.HandleCommand(CmdOpenFlyout);
                }
                else if (trayEvent == PInvoke.WM_RBUTTONUP && PInvoke.GetCursorPos(out var pt))
                {
                    self.ShowContextMenu(pt.X, pt.Y);
                }

                return (LRESULT)0;
            }

            case GlobalHotkeyRegistrar.WmHotkey:
                if (wParam.Value == GlobalHotkeyRegistrar.DefaultHotkeyId)
                {
                    self._hoverTooltip?.Hide();
                    if (self._flyout is { IsVisible: true })
                    {
                        self._flyout.Hide();
                    }
                    else
                    {
                        self.HandleCommand(CmdOpenFlyout);
                    }
                }

                return (LRESULT)0;

            case PInvoke.WM_COMMAND:
                self.HandleCommand(WindowHelpers.LowWord(wParam.Value));
                return (LRESULT)0;

            case PInvoke.WM_TIMER:
                if (wParam.Value == TimerIdMidnight)
                {
                    self.RefreshAll(reprobeTaskbars: false);
                    self.ScheduleMidnightTimer();
                }
                else if (wParam.Value == TimerIdRotate)
                {
                    if (self._pinnedEvaluations.Count > 1 && self._flyout is not { IsVisible: true })
                    {
                        self._activePinnedIndex = (self._activePinnedIndex + 1) % self._pinnedEvaluations.Count;
                        self.RefreshAll(reprobeTaskbars: false);
                    }
                }
                else if (wParam.Value == TimerIdLayoutDebounce)
                {
                    PInvoke.KillTimer(hwnd, TimerIdLayoutDebounce);
                    self.RefreshAll(reprobeTaskbars: true);
                }
                else if (wParam.Value == TimerIdOverlayVisibility)
                {
                    self.UpdateOverlayVisibilityFast();
                }

                return (LRESULT)0;

            case PInvoke.WM_SETTINGCHANGE:
            case PInvoke.WM_DISPLAYCHANGE:
            case PInvoke.WM_DPICHANGED:
                self.RefreshAll(reprobeTaskbars: true);
                return (LRESULT)0;

            case PInvoke.WM_TIMECHANGE:
            case PInvoke.WM_POWERBROADCAST:
                self.RefreshAll(reprobeTaskbars: false);
                self.ScheduleMidnightTimer();
                return (LRESULT)0;

            case PInvoke.WM_DESTROY:
                PInvoke.PostQuitMessage(0);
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
        _hotkeyRegistrar.Dispose();
        _foregroundWatcher.Dispose();
        _explorerWatcher.Dispose();

        foreach (TaskbarWidgetWindow w in _widgets.Values)
        {
            w.Dispose();
        }

        _widgets.Clear();
        _hoverTooltip?.Dispose();
        _flyout?.Dispose();
        _trayIcon?.Dispose();
        _uiaScanner.Dispose();
        _d2d.Dispose();

        if (_coordinatorHwnd != default)
        {
            PInvoke.DestroyWindow(_coordinatorHwnd);
            _coordinatorHwnd = default;
        }

        if (_selfHandle.IsAllocated)
        {
            _selfHandle.Free();
        }
    }
}
