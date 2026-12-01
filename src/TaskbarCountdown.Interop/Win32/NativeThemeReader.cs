using Microsoft.Win32;
using TaskbarCountdown.Core.Models;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Dwm;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.UI.Accessibility;
using Windows.Win32.UI.WindowsAndMessaging;

namespace TaskbarCountdown.Interop.Win32;

public readonly record struct HighContrastColors(
    uint WindowRgb,
    uint WindowTextRgb,
    uint HighlightRgb,
    uint HighlightTextRgb,
    uint ButtonFaceRgb,
    uint ButtonTextRgb,
    uint GrayTextRgb);

public readonly record struct SystemThemeSnapshot(
    bool IsTaskbarDark,
    bool IsAppsDark,
    uint AccentArgb,
    bool IsTaskbarCentered,
    bool TransparencyEnabled,
    bool IsHighContrast = false,
    bool AnimationsEnabled = true,
    HighContrastColors? HighContrast = null);

public static class NativeThemeReader
{
    private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private const string ExplorerAccentKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Accent";
    private const string ExplorerAdvancedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string AutoStartValueName = "TaskbarCountdown";

    public static SystemThemeSnapshot ReadThemeSnapshot(ThemeMode overrideMode = ThemeMode.Auto)
    {
        bool systemLight = ReadDword(PersonalizeKey, "SystemUsesLightTheme", 0) != 0;
        bool appsLight = ReadDword(PersonalizeKey, "AppsUseLightTheme", 0) != 0;
        bool centered = ReadDword(ExplorerAdvancedKey, "TaskbarAl", 1) == 1;
        bool transparencyEnabled = ReadDword(PersonalizeKey, "EnableTransparency", 1) != 0
            && Environment.OSVersion.Version.Build >= 22621;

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

        uint accent = ReadWindowsAccentColor();
        HighContrastColors? highContrast = TryReadHighContrastColors();
        bool isHighContrast = highContrast is not null;
        bool animationsEnabled = ReadClientAreaAnimationEnabled();
        return new SystemThemeSnapshot(
            isTaskbarDark,
            isAppsDark,
            accent,
            centered,
            transparencyEnabled,
            isHighContrast,
            animationsEnabled,
            highContrast);
    }

    public static bool IsBackdropEffective(BackdropMode mode, bool transparencyEnabled, bool isHighContrast = false) =>
        !isHighContrast && transparencyEnabled && mode != BackdropMode.Solid;

    private static unsafe HighContrastColors? TryReadHighContrastColors()
    {
        HIGHCONTRASTW hc = new() { cbSize = (uint)sizeof(HIGHCONTRASTW) };
        if (!PInvoke.SystemParametersInfo(
            SYSTEM_PARAMETERS_INFO_ACTION.SPI_GETHIGHCONTRAST,
            hc.cbSize,
            &hc,
            0))
        {
            return null;
        }

        if ((hc.dwFlags & HIGHCONTRASTW_FLAGS.HCF_HIGHCONTRASTON) == 0)
        {
            return null;
        }

        return new HighContrastColors(
            WindowRgb: PInvoke.GetSysColor(SYS_COLOR_INDEX.COLOR_WINDOW),
            WindowTextRgb: PInvoke.GetSysColor(SYS_COLOR_INDEX.COLOR_WINDOWTEXT),
            HighlightRgb: PInvoke.GetSysColor(SYS_COLOR_INDEX.COLOR_HIGHLIGHT),
            HighlightTextRgb: PInvoke.GetSysColor(SYS_COLOR_INDEX.COLOR_HIGHLIGHTTEXT),
            ButtonFaceRgb: PInvoke.GetSysColor(SYS_COLOR_INDEX.COLOR_BTNFACE),
            ButtonTextRgb: PInvoke.GetSysColor(SYS_COLOR_INDEX.COLOR_BTNTEXT),
            GrayTextRgb: PInvoke.GetSysColor(SYS_COLOR_INDEX.COLOR_GRAYTEXT));
    }

    private static unsafe bool ReadClientAreaAnimationEnabled()
    {
        BOOL enabled = true;
        return !PInvoke.SystemParametersInfo(
                   SYSTEM_PARAMETERS_INFO_ACTION.SPI_GETCLIENTAREAANIMATION,
                   0,
                   &enabled,
                   0) || enabled;
    }

    private static uint ReadWindowsAccentColor()
    {
        try
        {
            using RegistryKey? accentKey = Registry.CurrentUser.OpenSubKey(ExplorerAccentKey, writable: false);
            if (accentKey?.GetValue("AccentColorMenu") is int rawSigned)
            {
                uint abgr = unchecked((uint)rawSigned);
                uint r = abgr & 0xFFu;
                uint g = (abgr >> 8) & 0xFFu;
                uint b = (abgr >> 16) & 0xFFu;
                return 0xFF000000u | (r << 16) | (g << 8) | b;
            }
        }
        catch
        {
            // Fall through to DWM colorization
        }

        if (PInvoke.DwmGetColorizationColor(out uint colorization, out _).Succeeded)
        {
            return colorization | 0xFF000000u;
        }

        return 0xFF0078D4u;
    }

    public static unsafe void ApplyWin11PopupBackdrop(
        nint hwndPtr,
        bool isDark,
        BackdropMode mode,
        bool transparencyEnabled,
        bool isHighContrast = false)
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

        bool enableDwmBackdrop = IsBackdropEffective(mode, transparencyEnabled, isHighContrast);
        var margins = enableDwmBackdrop
            ? new Windows.Win32.UI.Controls.MARGINS { cxLeftWidth = -1, cxRightWidth = -1, cyTopHeight = -1, cyBottomHeight = -1 }
            : default;
        PInvoke.DwmExtendFrameIntoClientArea(hwnd, in margins);

        int backdrop = enableDwmBackdrop
            ? mode switch
            {
                BackdropMode.Mica => (int)DWM_SYSTEMBACKDROP_TYPE.DWMSBT_MAINWINDOW,
                _ => (int)DWM_SYSTEMBACKDROP_TYPE.DWMSBT_TRANSIENTWINDOW
            }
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
