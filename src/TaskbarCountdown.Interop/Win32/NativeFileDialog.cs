using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Controls.Dialogs;

namespace TaskbarCountdown.Interop.Win32;

public static unsafe class NativeFileDialog
{
    public static string? OpenBackupFile(nint ownerHwnd)
    {
        char* fileBuffer = stackalloc char[512];
        fileBuffer[0] = '\0';

        const string filter = "TaskbarCountdown 备份 (*.tpp.zst;*.json)\0*.tpp.zst;*.json\0所有文件 (*.*)\0*.*\0\0";
        const string title = "选择倒数日备份文件";

        fixed (char* pFilter = filter)
        fixed (char* pTitle = title)
        {
            var ofn = new OPENFILENAMEW
            {
                lStructSize = (uint)sizeof(OPENFILENAMEW),
                hwndOwner = new HWND((void*)ownerHwnd),
                lpstrFilter = new PCWSTR(pFilter),
                lpstrFile = new PWSTR(fileBuffer),
                nMaxFile = 512,
                lpstrTitle = new PCWSTR(pTitle),
                Flags = OPEN_FILENAME_FLAGS.OFN_PATHMUSTEXIST |
                        OPEN_FILENAME_FLAGS.OFN_FILEMUSTEXIST |
                        OPEN_FILENAME_FLAGS.OFN_HIDEREADONLY |
                        OPEN_FILENAME_FLAGS.OFN_NOCHANGEDIR
            };

            if (PInvoke.GetOpenFileName(ref ofn))
            {
                return new string(fileBuffer);
            }
        }

        return null;
    }
}
