using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Accessibility;

namespace TaskbarCountdown.Interop.Win32;

/// <summary>
/// Watches taskbar and tray window changes across all taskbars without observing Explorer's
/// high-frequency child-control animations.
/// </summary>
public sealed unsafe class ExplorerEventWatcher : IDisposable
{
    private readonly List<UnhookWinEventSafeHandle> _hooks = [];
    private readonly HashSet<nint> _watchedWindows = [];
    private Action? _onTaskbarLayoutChanged;
    private GCHandle _selfHandle;
    private bool _disposed;

    public uint TaskbarCreatedMessageId { get; } = PInvoke.RegisterWindowMessage("TaskbarCreated");

    public void Attach(IReadOnlyList<nint> taskbarHwnds, Action onTaskbarLayoutChanged)
    {
        Detach();
        _onTaskbarLayoutChanged = onTaskbarLayoutChanged;

        HashSet<(uint ProcessId, uint ThreadId)> eventSources = [];
        foreach (nint taskbarHwnd in taskbarHwnds)
        {
            AddWatchedWindow(taskbarHwnd, eventSources);
            if (taskbarHwnd != 0)
            {
                HWND trayHwnd = PInvoke.FindWindowEx(new HWND((void*)taskbarHwnd), default, "TrayNotifyWnd", null);
                AddWatchedWindow((nint)trayHwnd.Value, eventSources);
            }
        }

        if (_watchedWindows.Count == 0 || eventSources.Count == 0)
        {
            return;
        }

        if (!_selfHandle.IsAllocated)
        {
            _selfHandle = GCHandle.Alloc(this);
        }

        _sActiveWatcherPtr = GCHandle.ToIntPtr(_selfHandle);

        foreach ((uint processId, uint threadId) in eventSources)
        {
            AddHook(PInvoke.EVENT_OBJECT_LOCATIONCHANGE, processId, threadId);
            AddHook(PInvoke.EVENT_OBJECT_SHOW, processId, threadId);
            AddHook(PInvoke.EVENT_OBJECT_HIDE, processId, threadId);
        }
    }

    public void Detach()
    {
        _sActiveWatcherPtr = IntPtr.Zero;
        foreach (UnhookWinEventSafeHandle hook in _hooks)
        {
            hook.Dispose();
        }

        _hooks.Clear();
        _watchedWindows.Clear();
        _onTaskbarLayoutChanged = null;
    }

    private void AddWatchedWindow(nint windowHandle, HashSet<(uint ProcessId, uint ThreadId)> eventSources)
    {
        if (windowHandle == 0)
        {
            return;
        }

        HWND hwnd = new((void*)windowHandle);
        if (!PInvoke.IsWindow(hwnd))
        {
            return;
        }

        _watchedWindows.Add(windowHandle);
        uint processId = 0;
        uint threadId = PInvoke.GetWindowThreadProcessId(hwnd, &processId);
        if (processId != 0 && threadId != 0)
        {
            eventSources.Add((processId, threadId));
        }
    }

    private void AddHook(uint eventId, uint processId, uint threadId)
    {
        UnhookWinEventSafeHandle hook = PInvoke.SetWinEventHook(
            eventId,
            eventId,
            null,
            &WinEventProc,
            processId,
            threadId,
            PInvoke.WINEVENT_OUTOFCONTEXT | PInvoke.WINEVENT_SKIPOWNPROCESS);
        if (!hook.IsInvalid)
        {
            _hooks.Add(hook);
        }
        else
        {
            hook.Dispose();
        }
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
            if (watcher._watchedWindows.Contains((nint)hwnd.Value))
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
