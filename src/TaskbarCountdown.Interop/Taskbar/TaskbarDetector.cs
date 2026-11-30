using System.Runtime.InteropServices;
using TaskbarCountdown.Core.Layout;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Dwm;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.UI.Shell;

namespace TaskbarCountdown.Interop.Taskbar;

public readonly record struct TaskbarWindowTarget(
    nint TaskbarHwnd,
    bool IsPrimary,
    bool IsWin11Xaml,
    PixelRect ScreenRect,
    PixelRect MonitorRect,
    double DpiScale,
    bool IsAutoHide);

public static unsafe class TaskbarDetector
{
    public static List<TaskbarWindowTarget> FindTaskbars(bool includeSecondary)
    {
        List<TaskbarWindowTarget> result = [];

        HWND primary = PInvoke.FindWindow("Shell_TrayWnd", null);
        if (primary != default && PInvoke.IsWindow(primary))
        {
            if (TryBuildTarget(primary, isPrimary: true, out var target))
            {
                result.Add(target);
            }
        }

        if (includeSecondary)
        {
            List<HWND> secondaryHandles = [];
            GCHandle handle = GCHandle.Alloc(secondaryHandles);
            try
            {
                PInvoke.EnumWindows(&EnumSecondaryProc, GCHandle.ToIntPtr(handle));
            }
            finally
            {
                handle.Free();
            }

            foreach (HWND sec in secondaryHandles)
            {
                if (TryBuildTarget(sec, isPrimary: false, out var target))
                {
                    result.Add(target);
                }
            }
        }

        return result;
    }

    public static PixelRect? TryGetTrayNotifyRect(nint taskbarHwnd)
    {
        HWND tray = PInvoke.FindWindowEx(new HWND((void*)taskbarHwnd), default, "TrayNotifyWnd", null);
        if (tray == default || !PInvoke.IsWindowVisible(tray))
        {
            return null;
        }

        if (PInvoke.GetWindowRect(tray, out RECT rc))
        {
            var rect = new PixelRect(rc.left, rc.top, rc.right, rc.bottom);
            return rect.IsEmpty ? null : rect;
        }

        return null;
    }

    public static bool IsAutoHideEnabled()
    {
        APPBARDATA abd = new()
        {
            cbSize = (uint)sizeof(APPBARDATA)
        };
        nuint state = PInvoke.SHAppBarMessage(PInvoke.ABM_GETSTATE, ref abd);
        return (state & PInvoke.ABS_AUTOHIDE) != 0;
    }

    public static bool IsTaskbarVisibleAndNotAutoHidden(nint taskbarHwnd, PixelRect monitorRect)
    {
        if (taskbarHwnd == 0 || !PInvoke.IsWindowVisible(new HWND((void*)taskbarHwnd)))
        {
            return false;
        }

        if (!PInvoke.GetWindowRect(new HWND((void*)taskbarHwnd), out RECT rc))
        {
            return false;
        }

        // In auto-hide mode when collapsed, taskbar slides nearly off the monitor edge (<= 6px visible)
        int visibleHeight = Math.Min(rc.bottom, monitorRect.Bottom) - Math.Max(rc.top, monitorRect.Top);
        int visibleWidth = Math.Min(rc.right, monitorRect.Right) - Math.Max(rc.left, monitorRect.Left);
        return visibleHeight >= 16 && visibleWidth >= 60;
    }

    public static bool IsFullscreenWindowOnMonitor(nint taskbarHwnd, PixelRect monitorRect)
    {
        HWND fg = PInvoke.GetForegroundWindow();
        if (fg == default ||
            fg.Value == (void*)taskbarHwnd ||
            fg == PInvoke.GetShellWindow() ||
            fg == PInvoke.GetDesktopWindow() ||
            !PInvoke.IsWindowVisible(fg) ||
            PInvoke.IsIconic(fg))
        {
            return false;
        }

        // Skip DWM-cloaked hosts (inactive virtual desktops / suspended UWP frames).
        int cloaked = 0;
        if (PInvoke.DwmGetWindowAttribute(fg, DWMWINDOWATTRIBUTE.DWMWA_CLOAKED, &cloaked, sizeof(int)).Succeeded && cloaked != 0)
        {
            return false;
        }

        // Clicking the desktop or having no open windows focuses Progman/WorkerW whose rect spans the full screen.
        char* buffer = stackalloc char[64];
        int len = PInvoke.GetClassName(fg, buffer, 64);
        if (len > 0 && FullscreenWindowClassifier.IsNonOccludingShellClass(new ReadOnlySpan<char>(buffer, len)))
        {
            return false;
        }

        if (!PInvoke.GetWindowRect(fg, out RECT fgRect))
        {
            return false;
        }

        return FullscreenWindowClassifier.DoesRectCoverMonitor(
            new PixelRect(fgRect.left, fgRect.top, fgRect.right, fgRect.bottom),
            monitorRect);
    }

    private static bool TryBuildTarget(HWND hwnd, bool isPrimary, out TaskbarWindowTarget target)
    {
        target = default;
        if (!PInvoke.GetWindowRect(hwnd, out RECT rc))
        {
            return false;
        }

        var screenRect = new PixelRect(rc.left, rc.top, rc.right, rc.bottom);
        if (screenRect.IsEmpty)
        {
            return false;
        }

        PixelRect monitorRect = screenRect;
        HMONITOR hMon = PInvoke.MonitorFromWindow(hwnd, MONITOR_FROM_FLAGS.MONITOR_DEFAULTTONEAREST);
        if (hMon != default)
        {
            MONITORINFO mi = new() { cbSize = (uint)sizeof(MONITORINFO) };
            if (PInvoke.GetMonitorInfo(hMon, ref mi))
            {
                monitorRect = new PixelRect(mi.rcMonitor.left, mi.rcMonitor.top, mi.rcMonitor.right, mi.rcMonitor.bottom);
            }
        }

        uint dpi = PInvoke.GetDpiForWindow(hwnd);
        double scale = dpi >= 96 ? dpi / 96.0 : 1.0;

        HWND bridge = PInvoke.FindWindowEx(hwnd, default, "Windows.UI.Composition.DesktopWindowContentBridge", null);
        bool isWin11Xaml = bridge != default;

        target = new TaskbarWindowTarget(
            TaskbarHwnd: (nint)hwnd.Value,
            IsPrimary: isPrimary,
            IsWin11Xaml: isWin11Xaml,
            ScreenRect: screenRect,
            MonitorRect: monitorRect,
            DpiScale: scale,
            IsAutoHide: isPrimary && IsAutoHideEnabled());

        return true;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvStdcall)])]
    private static BOOL EnumSecondaryProc(HWND hwnd, LPARAM lParam)
    {
        GCHandle handle = GCHandle.FromIntPtr(lParam.Value);
        if (handle.Target is List<HWND> list && PInvoke.IsWindowVisible(hwnd))
        {
            char* buffer = stackalloc char[64];
            int len = PInvoke.GetClassName(hwnd, buffer, 64);
            if (len > 0)
            {
                ReadOnlySpan<char> className = new(buffer, len);
                if (className.SequenceEqual("Shell_SecondaryTrayWnd"))
                {
                    list.Add(hwnd);
                }
            }
        }

        return true;
    }
}
