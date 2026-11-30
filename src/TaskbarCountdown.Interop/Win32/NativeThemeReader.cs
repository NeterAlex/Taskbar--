using Microsoft.Win32;
using TaskbarCountdown.Core.Models;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Dwm;

namespace TaskbarCountdown.Interop.Win32;

public readonly record struct SystemThemeSnapshot(
    bool IsTaskbarDark,
    bool IsAppsDark,
    uint AccentArgb,
    bool IsTaskbarCentered);

public static class NativeThemeReader
{
    private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private const string ExplorerAdvancedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string AutoStartValueName = "TaskbarCountdown";

    public static SystemThemeSnapshot ReadThemeSnapshot(ThemeMode overrideMode = ThemeMode.Auto)
    {
        bool systemLight = ReadDword(PersonalizeKey, "SystemUsesLightTheme", 0) != 0;
        bool appsLight = ReadDword(PersonalizeKey, "AppsUseLightTheme", 0) != 0;
        bool centered = ReadDword(ExplorerAdvancedKey, "TaskbarAl", 1) == 1;

        bool isTaskbarDark = overrideMode switch
        {
            ThemeMode.Dark => true,
            ThemeMode.Light => false,
            _ => !systemLight
        };

        bool isAppsDark = overrideMode switch
        {
            ThemeMode.Dark => true,
            ThemeMode.Light => false,
            _ => !appsLight
        };

        uint accent = 0xFF0078D4;
        if (PInvoke.DwmGetColorizationColor(out uint colorization, out _).Succeeded)
        {
            accent = colorization | 0xFF000000u;
        }

        return new SystemThemeSnapshot(isTaskbarDark, isAppsDark, accent, centered);
    }

    public static unsafe void ApplyWin11PopupBackdrop(nint hwndPtr, bool isDark, bool useAcrylic = false)
    {
        HWND hwnd = new((void*)hwndPtr);
        int darkVal = isDark ? 1 : 0;
        PInvoke.DwmSetWindowAttribute(
            hwnd,
            DWMWINDOWATTRIBUTE.DWMWA_USE_IMMERSIVE_DARK_MODE,
            &darkVal,
            sizeof(int));

        int corner = (int)DWM_WINDOW_CORNER_PREFERENCE.DWMWCP_ROUND;
        PInvoke.DwmSetWindowAttribute(
            hwnd,
            DWMWINDOWATTRIBUTE.DWMWA_WINDOW_CORNER_PREFERENCE,
            &corner,
            sizeof(int));

        int backdrop = useAcrylic
            ? (int)DWM_SYSTEMBACKDROP_TYPE.DWMSBT_TRANSIENTWINDOW
            : (int)DWM_SYSTEMBACKDROP_TYPE.DWMSBT_NONE;
        PInvoke.DwmSetWindowAttribute(
            hwnd,
            DWMWINDOWATTRIBUTE.DWMWA_SYSTEMBACKDROP_TYPE,
            &backdrop,
            sizeof(int));
    }

    public static bool IsAutoStartEnabled()
    {
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKey, writable: false);
        return key?.GetValue(AutoStartValueName) is string value && !string.IsNullOrWhiteSpace(value);
    }

    public static void SetAutoStart(bool enabled, string executablePath)
    {
        using RegistryKey? key = Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
        if (key is null)
        {
            return;
        }

        if (enabled)
        {
            key.SetValue(AutoStartValueName, $"\"{executablePath}\"", RegistryValueKind.String);
        }
        else
        {
            key.DeleteValue(AutoStartValueName, throwOnMissingValue: false);
        }
    }

    private static int ReadDword(string subKeyPath, string valueName, int defaultValue)
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(subKeyPath, writable: false);
            return key?.GetValue(valueName) is int i ? i : defaultValue;
        }
        catch
        {
            return defaultValue;
        }
    }
}
