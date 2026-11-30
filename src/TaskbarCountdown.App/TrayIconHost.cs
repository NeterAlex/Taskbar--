using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Shell;
using Windows.Win32.UI.WindowsAndMessaging;

namespace TaskbarCountdown.App;

internal sealed unsafe class TrayIconHost : IDisposable
{
    private const uint TrayIconId = 1;
    private readonly HWND _ownerHwnd;
    private bool _added;
    private bool _disposed;

    public TrayIconHost(HWND ownerHwnd)
    {
        _ownerHwnd = ownerHwnd;
    }

    public void SetVisible(bool visible, string tooltip = "TaskbarCountdown 倒数日")
    {
        if (_disposed)
        {
            return;
        }

        if (visible && !_added)
        {
            NOTIFYICONDATAW nid = BuildData(tooltip);
            nid.uFlags = NOTIFY_ICON_DATA_FLAGS.NIF_MESSAGE | NOTIFY_ICON_DATA_FLAGS.NIF_ICON | NOTIFY_ICON_DATA_FLAGS.NIF_TIP;
            if (PInvoke.Shell_NotifyIcon(NOTIFY_ICON_MESSAGE.NIM_ADD, in nid))
            {
                _added = true;
            }
        }
        else if (visible && _added)
        {
            NOTIFYICONDATAW nid = BuildData(tooltip);
            nid.uFlags = NOTIFY_ICON_DATA_FLAGS.NIF_TIP;
            PInvoke.Shell_NotifyIcon(NOTIFY_ICON_MESSAGE.NIM_MODIFY, in nid);
        }
        else if (!visible && _added)
        {
            NOTIFYICONDATAW nid = BuildData(tooltip);
            PInvoke.Shell_NotifyIcon(NOTIFY_ICON_MESSAGE.NIM_DELETE, in nid);
            _added = false;
        }
    }

    private static HICON LoadAppOrFallbackIcon()
    {
        HMODULE module = PInvoke.GetModuleHandle((PCWSTR)null);
        HANDLE custom = PInvoke.LoadImage(
            module,
            new PCWSTR((char*)32512),
            GDI_IMAGE_TYPE.IMAGE_ICON,
            16,
            16,
            IMAGE_FLAGS.LR_SHARED);
        if (!custom.IsNull)
        {
            return new HICON(custom.Value);
        }

        return PInvoke.LoadIcon(default, PInvoke.IDI_APPLICATION);
    }

    private NOTIFYICONDATAW BuildData(string tooltip)
    {
        var nid = new NOTIFYICONDATAW
        {
            cbSize = (uint)sizeof(NOTIFYICONDATAW),
            hWnd = _ownerHwnd,
            uID = TrayIconId,
            uCallbackMessage = WindowHelpers.WmTrayCallback,
            hIcon = LoadAppOrFallbackIcon()
        };

        ReadOnlySpan<char> tip = tooltip.AsSpan();
        int copyLen = Math.Min(tip.Length, 127);
        for (int i = 0; i < copyLen; i++)
        {
            nid.szTip[i] = tip[i];
        }

        nid.szTip[copyLen] = '\0';
        return nid;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        SetVisible(false);
    }
}
