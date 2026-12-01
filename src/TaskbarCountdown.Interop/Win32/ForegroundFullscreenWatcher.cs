using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Accessibility;

namespace TaskbarCountdown.Interop.Win32;

/// <summary>
/// Event-driven foreground window watcher (EVENT_SYSTEM_FOREGROUND) replacing polling timers
/// for instant 0ms hiding/restoring when entering or leaving fullscreen applications.
/// </summary>
public sealed unsafe class ForegroundFullscreenWatcher : IDisposable
{
    private static IntPtr _sActiveWatcherPtr;

    private UnhookWinEventSafeHandle? _foregroundHook;
    private Action? _onForegroundChanged;
    private GCHandle _selfHandle;
    private bool _disposed;

    public void Attach(Action onForegroundChanged)
    {
        if (_disposed)
        {
            return;
        }

        if (_onForegroundChanged == onForegroundChanged && _foregroundHook is not null)
        {
            return;
        }

        Detach();
        _onForegroundChanged = onForegroundChanged;

        if (!_selfHandle.IsAllocated)
        {
            _selfHandle = GCHandle.Alloc(this);
        }

        _sActiveWatcherPtr = GCHandle.ToIntPtr(_selfHandle);

        _foregroundHook = PInvoke.SetWinEventHook(
            PInvoke.EVENT_SYSTEM_FOREGROUND,
            PInvoke.EVENT_SYSTEM_FOREGROUND,
            null,
            &WinEventProc,
            0,
            0,
            PInvoke.WINEVENT_OUTOFCONTEXT | PInvoke.WINEVENT_SKIPOWNPROCESS);
    }

    public void Detach()
    {
        _sActiveWatcherPtr = IntPtr.Zero;
        _foregroundHook?.Dispose();
        _foregroundHook = null;
        _onForegroundChanged = null;
    }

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
        IntPtr ptr = _sActiveWatcherPtr;
        if (ptr == IntPtr.Zero)
        {
            return;
        }

        if (GCHandle.FromIntPtr(ptr).Target is ForegroundFullscreenWatcher watcher && !watcher._disposed)
        {
            watcher._onForegroundChanged?.Invoke();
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
