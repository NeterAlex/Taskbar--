using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Com;

namespace TaskbarCountdown.App;

internal static class Program
{
    [STAThread]
    private static int Main()
    {
        using var singleInstanceMutex = new Mutex(initiallyOwned: true, @"Local\TaskbarCountdown_SingleInstance_Mutex", out bool createdNew);
        if (!createdNew)
        {
            HWND existing = PInvoke.FindWindow(AppCoordinator.CoordinatorClassName, null);
            if (existing != default)
            {
                PInvoke.PostMessage(existing, WindowHelpers.WmWakeupFlyout, default, default);
            }

            return 0;
        }

        PInvoke.CoInitializeEx(COINIT.COINIT_APARTMENTTHREADED | COINIT.COINIT_DISABLE_OLE1DDE).ThrowOnFailure();
        try
        {
            using var coordinator = new AppCoordinator();
            return AppCoordinator.RunMessageLoop();
        }
        finally
        {
            PInvoke.CoUninitialize();
        }
    }
}
