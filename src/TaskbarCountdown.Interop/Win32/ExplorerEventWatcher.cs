using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Accessibility;

namespace TaskbarCountdown.Interop.Win32;

/// <summary>
/// Watches only window-level taskbar geometry changes (OBJID_WINDOW on taskbar/tray HWNDs)
/// so hover/tooltip animations inside Explorer never trigger expensive layout probes.
/// </summary>
public sealed unsafe class ExplorerEventWatcher : IDisposable
{
    private UnhookWinEventSafeHandle? _locationHook;
    private Action? _onTaskbarLayoutChanged;
    private GCHandle _selfHandle;
    private nint _taskbarHwnd;
    private nint _trayHwnd;
    private bool _disposed;

    public uint TaskbarCreatedMessageId { get; } = PInvoke.RegisterWindowMessage("TaskbarCreated");

    public void Attach(nint taskbarHwnd, Action onTaskbarLayoutChanged)
    {
        Detach();
        _onTaskbarLayoutChanged = onTaskbarLayoutChanged;
        _taskbarHwnd = taskbarHwnd;
        _trayHwnd = taskbarHwnd != 0
            ? (nint)PInvoke.FindWindowEx(new HWND((void*)taskbarHwnd), default, "TrayNotifyWnd", null).Value
            : 0;

        if (taskbarHwnd == 0)
        {
            return;
        }

        uint explorerPid = 0;
        uint explorerThread = PInvoke.GetWindowThreadProcessId(new HWND((void*)taskbarHwnd), &explorerPid);
        if (explorerPid == 0)
        {
            return;
        }

        if (!_selfHandle.IsAllocated)
        {
            _selfHandle = GCHandle.Alloc(this);
        }

        _sActiveWatcherPtr = GCHandle.ToIntPtr(_selfHandle);

        _locationHook = PInvoke.SetWinEventHook(
            PInvoke.EVENT_OBJECT_LOCATIONCHANGE,
            PInvoke.EVENT_OBJECT_LOCATIONCHANGE,
            null,
            &WinEventProc,
            explorerPid,
            explorerThread,
            PInvoke.WINEVENT_OUTOFCONTEXT | PInvoke.WINEVENT_SKIPOWNPROCESS);
    }

    public void Detach()
    {
        _locationHook?.Dispose();
        _locationHook = null;
        _taskbarHwnd = 0;
        _trayHwnd = 0;
    }

    private static IntPtr _sActiveWatcherPtr;

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvStdcall)])]
    private static void WinEventProc(
        HWINEVENTHOOK hWinEventHook,
        uint @event,
        HWND hwnd,
        int idObject,
        int idChild,
        uint idEventThread,
        uint dwmsEventTime)
    {
        // Only respond to real top-level/child HWND geometry changes (OBJID_WINDOW == 0, CHILDID_SELF == 0)
        if (idObject != 0 || idChild != 0 || hwnd == default)
        {
            return;
        }

        IntPtr ptr = _sActiveWatcherPtr;
        if (ptr == IntPtr.Zero)
        {
            return;
        }

        if (GCHandle.FromIntPtr(ptr).Target is ExplorerEventWatcher watcher && !watcher._disposed)
        {
            nint h = (nint)hwnd.Value;
            if (h == watcher._taskbarHwnd || h == watcher._trayHwnd)
            {
                watcher._onTaskbarLayoutChanged?.Invoke();
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _sActiveWatcherPtr = IntPtr.Zero;
        Detach();

        if (_selfHandle.IsAllocated)
        {
            _selfHandle.Free();
        }
    }
}
