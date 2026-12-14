using System;
using System.Collections.Generic;
using System.Text;

namespace ClipSidePanel.Interop;

/// <summary>
/// Continuously tracks the HWND of the most recently active external top-level window
/// using SetWinEventHook(EVENT_SYSTEM_FOREGROUND), ignoring ClipSidePanel and taskbar/shell windows.
/// </summary>
internal sealed class ActiveWindowTracker : IDisposable
{
    private static readonly HashSet<string> IgnoredWindowClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
        "NotifyIconOverflowWindow",
        "TopLevelWindowForOverflowXamlIsland",
        "TaskListThumbnailWnd",
        "Progman",
        "WorkerW"
    };

    private readonly uint _currentProcessId;
    private readonly NativeMethods.WinEventDelegate _winEventDelegate;
    private IntPtr _hookHandle;
    private IntPtr _lastExternalHwnd;
    private bool _disposed;

    public IntPtr LastExternalWindowHandle
    {
        get
        {
            if (_lastExternalHwnd != IntPtr.Zero && !NativeMethods.IsWindow(_lastExternalHwnd))
            {
                _lastExternalHwnd = IntPtr.Zero;
            }

            return _lastExternalHwnd;
        }
    }

    public ActiveWindowTracker()
    {
        _currentProcessId = (uint)Environment.ProcessId;
        // Keep delegate instance rooted for the lifetime of the hook.
        _winEventDelegate = OnWinEvent;

        RefreshFromCurrentForeground();

        _hookHandle = NativeMethods.SetWinEventHook(
            NativeConstants.EVENT_SYSTEM_FOREGROUND,
            NativeConstants.EVENT_SYSTEM_FOREGROUND,
            IntPtr.Zero,
            _winEventDelegate,
            0,
            0,
            NativeConstants.WINEVENT_OUTOFCONTEXT | NativeConstants.WINEVENT_SKIPOWNPROCESS);
    }

    public void RefreshFromCurrentForeground()
    {
        IntPtr foreground = NativeMethods.GetForegroundWindow();
        TryRecordExternalWindow(foreground);
    }

    private void OnWinEvent(
        IntPtr hWinEventHook,
        uint eventType,
        IntPtr hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime)
    {
        if (eventType != NativeConstants.EVENT_SYSTEM_FOREGROUND)
        {
            return;
        }

        TryRecordExternalWindow(hwnd);
    }

    private void TryRecordExternalWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !NativeMethods.IsWindow(hwnd))
        {
            return;
        }

        _ = NativeMethods.GetWindowThreadProcessId(hwnd, out uint processId);
        if (processId == 0 || processId == _currentProcessId)
        {
            return;
        }

        string className = GetWindowClassName(hwnd);
        if (IgnoredWindowClasses.Contains(className))
        {
            return;
        }

        _lastExternalHwnd = hwnd;
    }

    private static string GetWindowClassName(IntPtr hwnd)
    {
        var buffer = new StringBuilder(256);
        int length = NativeMethods.GetClassName(hwnd, buffer, buffer.Capacity);
        return length > 0 ? buffer.ToString() : string.Empty;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_hookHandle != IntPtr.Zero)
        {
            NativeMethods.UnhookWinEvent(_hookHandle);
            _hookHandle = IntPtr.Zero;
        }
    }
}
