using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

namespace TaskbarCountdown.App;

internal static unsafe class WindowHelpers
{
    public const uint WmTrayCallback = PInvoke.WM_APP + 10;
    public const uint WmWakeupFlyout = PInvoke.WM_APP + 11;

    public static int SignedLowWord(nuint value) => unchecked((short)(value & 0xFFFF));
    public static int SignedHighWord(nuint value) => unchecked((short)((value >> 16) & 0xFFFF));
    public static int SignedLowWord(nint value) => unchecked((short)(value & 0xFFFF));
    public static int SignedHighWord(nint value) => unchecked((short)((value >> 16) & 0xFFFF));
    public static ushort LowWord(nuint value) => unchecked((ushort)(value & 0xFFFF));
    public static ushort HighWord(nuint value) => unchecked((ushort)((value >> 16) & 0xFFFF));

    public static ushort RegisterWindowClass(
        string className,
        delegate* unmanaged[Stdcall]<HWND, uint, WPARAM, LPARAM, LRESULT> wndProc,
        PCWSTR cursorName)
    {
        fixed (char* pClass = className)
        {
            var wc = new WNDCLASSEXW
            {
                cbSize = (uint)sizeof(WNDCLASSEXW),
                style = WNDCLASS_STYLES.CS_DBLCLKS | WNDCLASS_STYLES.CS_HREDRAW | WNDCLASS_STYLES.CS_VREDRAW,
                lpfnWndProc = wndProc,
                hInstance = PInvoke.GetModuleHandle((PCWSTR)null),
                hCursor = PInvoke.LoadCursor(default, cursorName),
                lpszClassName = new PCWSTR(pClass)
            };

            return PInvoke.RegisterClassEx(in wc);
        }
    }

    public static void SetWindowUserData(HWND hwnd, GCHandle handle) =>
        PInvoke.SetWindowLongPtr(hwnd, WINDOW_LONG_PTR_INDEX.GWLP_USERDATA, GCHandle.ToIntPtr(handle));

    public static T? GetWindowUserData<T>(HWND hwnd) where T : class
    {
        nint ptr = PInvoke.GetWindowLongPtr(hwnd, WINDOW_LONG_PTR_INDEX.GWLP_USERDATA);
        if (ptr == 0)
        {
            return null;
        }

        GCHandle handle = GCHandle.FromIntPtr(ptr);
        return handle.IsAllocated ? handle.Target as T : null;
    }

    public static void TrackMouseLeave(HWND hwnd)
    {
        var tme = new Windows.Win32.UI.Input.KeyboardAndMouse.TRACKMOUSEEVENT
        {
            cbSize = (uint)sizeof(Windows.Win32.UI.Input.KeyboardAndMouse.TRACKMOUSEEVENT),
            dwFlags = Windows.Win32.UI.Input.KeyboardAndMouse.TRACKMOUSEEVENT_FLAGS.TME_LEAVE,
            hwndTrack = hwnd,
            dwHoverTime = 0
        };
        PInvoke.TrackMouseEvent(ref tme);
    }
}
