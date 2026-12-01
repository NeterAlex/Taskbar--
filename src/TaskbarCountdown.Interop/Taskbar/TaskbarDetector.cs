using System.Runtime.InteropServices;
using TaskbarCountdown.Core.Layout;
using Windows.Win32;
using Windows.Win32.Foundation;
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
