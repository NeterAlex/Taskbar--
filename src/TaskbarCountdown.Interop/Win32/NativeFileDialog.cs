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

        const string filter = "备份文件 (*.tpp.zst;*.json)\0*.tpp.zst;*.json\0所有文件 (*.*)\0*.*\0\0";
        const string title = "导入备份";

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

    public static string? SaveBackupFile(nint ownerHwnd, string defaultFileName)
    {
        char* fileBuffer = stackalloc char[512];
        int copyLen = Math.Min(defaultFileName.Length, 510);
        for (int i = 0; i < copyLen; i++)
        {
            fileBuffer[i] = defaultFileName[i];
        }

        fileBuffer[copyLen] = '\0';

        const string filter = "压缩备份 (*.tpp.zst)\0*.tpp.zst\0JSON 配置 (*.json)\0*.json\0\0";
        const string title = "导出备份";

        fixed (char* pFilter = filter)
        fixed (char* pTitle = title)
        {
            var ofn = new OPENFILENAMEW
            {
                lStructSize = (uint)sizeof(OPENFILENAMEW),
                hwndOwner = new HWND((void*)ownerHwnd),
                lpstrFilter = new PCWSTR(pFilter),
                nFilterIndex = 1,
                lpstrFile = new PWSTR(fileBuffer),
                nMaxFile = 512,
                lpstrTitle = new PCWSTR(pTitle),
                Flags = OPEN_FILENAME_FLAGS.OFN_PATHMUSTEXIST |
                        OPEN_FILENAME_FLAGS.OFN_OVERWRITEPROMPT |
                        OPEN_FILENAME_FLAGS.OFN_NOCHANGEDIR
            };

            if (PInvoke.GetSaveFileName(ref ofn))
            {
                string selected = new string(fileBuffer);
                if (ofn.nFilterIndex == 2 && !selected.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                {
                    if (selected.EndsWith(".tpp.zst", StringComparison.OrdinalIgnoreCase))
                    {
                        selected = selected[..^8] + ".json";
                    }
                    else
                    {
                        selected += ".json";
                    }
                }
                else if (ofn.nFilterIndex != 2 &&
                         !selected.EndsWith(".tpp.zst", StringComparison.OrdinalIgnoreCase) &&
                         !selected.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                {
                    selected += ".tpp.zst";
                }

                return selected;
            }
        }

        return null;
    }
}
