using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Input.KeyboardAndMouse;

namespace TaskbarCountdown.Interop.Win32;

/// <summary>
/// Manages global hotkey registration (Ctrl + Alt + D) with safe cleanup and conflict reporting.
/// </summary>
public sealed unsafe class GlobalHotkeyRegistrar : IDisposable
{
    public const int DefaultHotkeyId = 0x5443; // 'TC'
    public const uint WmHotkey = 0x0312;

    private nint _hwnd;
    private bool _registered;

    public bool IsRegistered => _registered;

    public bool SetEnabled(nint hwndPtr, bool enabled)
    {
        if (hwndPtr == 0)
        {
            return false;
        }

        if (!enabled)
        {
            Unregister();
            return true;
        }

        if (_registered && _hwnd == hwndPtr)
        {
            return true;
        }

        Unregister();
        _hwnd = hwndPtr;

        // Ctrl + Alt + D (VK_D = 0x44)
        bool ok = PInvoke.RegisterHotKey(
            new HWND((void*)hwndPtr),
            DefaultHotkeyId,
            HOT_KEY_MODIFIERS.MOD_CONTROL | HOT_KEY_MODIFIERS.MOD_ALT | HOT_KEY_MODIFIERS.MOD_NOREPEAT,
            0x44);

        _registered = ok;
        return ok;
    }

    public void Unregister()
    {
        if (_registered && _hwnd != 0)
        {
            PInvoke.UnregisterHotKey(new HWND((void*)_hwnd), DefaultHotkeyId);
            _registered = false;
        }
    }

    public void Dispose() => Unregister();
}
