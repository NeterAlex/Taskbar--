using TaskbarCountdown.Core.Layout;
using TaskbarCountdown.Interop.Taskbar;
using TaskbarCountdown.Interop.Win32;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Accessibility;

namespace TaskbarCountdown.Interop.UIA;

/// <summary>
/// AOT-safe native COM UI Automation probe for Windows 11 taskbar layout slots.
/// Walks shallow control tree nodes with zero reflection or managed RCWs.
/// </summary>
public sealed unsafe class TaskbarUiaScanner : IDisposable
{
    private IUIAutomation* _automation;
    private IUIAutomationTreeWalker* _walker;
    private bool _disposed;

    public TaskbarLayoutSnapshot InspectTaskbar(TaskbarWindowTarget target, bool isCenteredTaskbar, bool releaseAfterScan = true)
    {
        PixelRect? trayRect = TaskbarDetector.TryGetTrayNotifyRect(target.TaskbarHwnd);
        PixelRect? appButtons = null;
        PixelRect? leftReserved = null;
        PixelRect? rightWidgets = null;

        try
        {
            EnsureInitialized();
            if (_automation != null && _walker != null)
            {
                IUIAutomationElement* root = _automation->ElementFromHandle(new HWND((void*)target.TaskbarHwnd));
                if (root != null)
                {
                    try
                    {
                        WalkShallow(root, depth: 0, maxDepth: 4, target.ScreenRect, ref trayRect, ref appButtons, ref leftReserved, ref rightWidgets);
                    }
                    finally
                    {
                        root->Release();
                    }
                }
            }
        }
        catch
        {
            // Fall back cleanly to TrayNotifyWnd + taskbar dimensions if UIA hits transient shell state
        }
        finally
        {
            if (releaseAfterScan)
            {
                ReleaseCom();
            }
        }

        return new TaskbarLayoutSnapshot
        {
            TaskbarScreenRect = target.ScreenRect,
            MonitorScreenRect = target.MonitorRect,
            DpiScale = target.DpiScale,
            IsCenteredTaskbar = isCenteredTaskbar,
            IsAutoHide = target.IsAutoHide,
            IsWin11XamlTaskbar = target.IsWin11Xaml,
            TrayAreaRect = trayRect,
            AppButtonsBounds = appButtons,
            LeftReservedBounds = leftReserved,
            RightWidgetsBounds = rightWidgets
        };
    }

    private void EnsureInitialized()
    {
        if (_disposed || _automation != null)
        {
            return;
        }

        try
        {
            CUIAutomation8.CreateInstance<IUIAutomation>(out IUIAutomation* auto).ThrowOnFailure();
            _automation = auto;
            _walker = _automation->ControlViewWalker;
        }
        catch
        {
            ReleaseCom();
        }
    }

    private void WalkShallow(
        IUIAutomationElement* element,
        int depth,
        int maxDepth,
        PixelRect barRect,
        ref PixelRect? trayRect,
        ref PixelRect? appButtons,
        ref PixelRect? leftReserved,
        ref PixelRect? rightWidgets)
    {
        if (depth > maxDepth || _walker == null)
        {
            return;
        }

        string className = ReadBstr(() => element->CurrentClassName);
        string autoId = ReadBstr(() => element->CurrentAutomationId);

        bool shouldRecurse = true;
        if (TryGetRect(element, out PixelRect rect) && !rect.IsEmpty)
        {
            if (IsAppIconNode(className, autoId))
            {
                appButtons = Union(appButtons, rect);
                shouldRecurse = false;
            }
            else if (IsSystemTrayNode(className, autoId))
            {
                trayRect = Union(trayRect, rect);
                shouldRecurse = false;
            }
            else if (IsWidgetsOrCopilotNode(className, autoId))
            {
                if (rect.Left < barRect.Left + (barRect.Width / 2))
                {
                    leftReserved = Union(leftReserved, rect);
                }
                else
                {
                    rightWidgets = Union(rightWidgets, rect);
                }

                shouldRecurse = false;
            }
        }

        if (!shouldRecurse || depth == maxDepth)
        {
            return;
        }

        IUIAutomationElement* child = null;
        try
        {
            child = _walker->GetFirstChildElement(element);
        }
        catch
        {
            return;
        }

        int guard = 0;
        while (child != null && guard++ < 64)
        {
            try
            {
                WalkShallow(child, depth + 1, maxDepth, barRect, ref trayRect, ref appButtons, ref leftReserved, ref rightWidgets);
                IUIAutomationElement* next = _walker->GetNextSiblingElement(child);
                child->Release();
                child = next;
            }
            catch
            {
                child->Release();
                break;
            }
        }
    }

    private static bool IsAppIconNode(string className, string autoId) =>
        className.Contains("TaskListButton", StringComparison.Ordinal) ||
        autoId.StartsWith("Appid:", StringComparison.Ordinal) ||
        autoId is "StartButton" or "SearchButton" or "TaskViewButton";

    private static bool IsSystemTrayNode(string className, string autoId) =>
        className.Contains("SystemTrayIcon", StringComparison.Ordinal) ||
        className is "TrayNotifyWnd" or "TrayClockWClass" ||
        autoId is "SystemTrayIcon" or "NotifyIconOverflowButton";

    private static bool IsWidgetsOrCopilotNode(string className, string autoId) =>
        autoId.Contains("Widgets", StringComparison.OrdinalIgnoreCase) ||
        autoId.Contains("Copilot", StringComparison.OrdinalIgnoreCase);

    private static bool TryGetRect(IUIAutomationElement* element, out PixelRect rect)
    {
        try
        {
            RECT rc = element->CurrentBoundingRectangle;
            rect = new PixelRect(rc.left, rc.top, rc.right, rc.bottom);
            return !rect.IsEmpty;
        }
        catch
        {
            rect = default;
            return false;
        }
    }

    private static string ReadBstr(Func<BSTR> getter)
    {
        BSTR bstr = default;
        try
        {
            bstr = getter();
            return bstr.Value != null ? new string(bstr.Value) : string.Empty;
        }
        catch
        {
            return string.Empty;
        }
        finally
        {
            if (bstr.Value != null)
            {
                PInvoke.SysFreeString(bstr);
            }
        }
    }

    private static PixelRect Union(PixelRect? current, PixelRect added) =>
        current is { IsEmpty: false } c
            ? new PixelRect(
                Math.Min(c.Left, added.Left),
                Math.Min(c.Top, added.Top),
                Math.Max(c.Right, added.Right),
                Math.Max(c.Bottom, added.Bottom))
            : added;

    private void ReleaseCom()
    {
        if (_walker != null)
        {
            _walker->Release();
            _walker = null;
        }

        if (_automation != null)
        {
            _automation->Release();
            _automation = null;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        ReleaseCom();
    }
}
