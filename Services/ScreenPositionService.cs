using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using ClipSidePanel.Interop;

namespace ClipSidePanel.Services;

/// <summary>
/// Computes PerMonitorV2 DPI-aware coordinates to dock the side panel on the right edge
/// of whichever monitor currently contains the mouse cursor using pure Win32 MonitorFromPoint + GetMonitorInfoW.
/// </summary>
internal sealed class ScreenPositionService
{
    public const double PanelLogicalWidth = 340.0;
    public const double LeftShadowMargin = 16.0;
    public const double RightEdgeMargin = 10.0;
    public const double VerticalShadowMargin = 14.0;
    public const double HeightScreenRatio = 0.70;

    public static double TotalLogicalWidth => PanelLogicalWidth + LeftShadowMargin + RightEdgeMargin;

    public void PositionWindowOnCursorScreen(Window window)
    {
        if (!NativeMethods.GetCursorPos(out POINT cursorPos))
        {
            cursorPos = new POINT { X = 0, Y = 0 };
        }

        IntPtr hMonitor = NativeMethods.MonitorFromPoint(cursorPos, NativeConstants.MONITOR_DEFAULTTONEAREST);
        RECT workArea = GetMonitorWorkArea(hMonitor);
        GetMonitorScale(hMonitor, out double scaleX, out double scaleY);

        int workHeight = Math.Max(1, workArea.Bottom - workArea.Top);
        int physicalWindowWidth = (int)Math.Round(TotalLogicalWidth * scaleX);
        int desiredPanelPhysicalHeight = (int)Math.Round(workHeight * HeightScreenRatio);
        int verticalMarginsPhysical = (int)Math.Round(VerticalShadowMargin * 2.0 * scaleY);
        int physicalWindowHeight = Math.Min(workHeight, desiredPanelPhysicalHeight + verticalMarginsPhysical);

        int physicalX = workArea.Right - physicalWindowWidth;
        int physicalY = workArea.Top + (workHeight - physicalWindowHeight) / 2;

        double logicalWidth = TotalLogicalWidth;
        double logicalHeight = physicalWindowHeight / scaleY;

        IntPtr hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero)
        {
            window.Width = logicalWidth;
            window.Height = logicalHeight;
            window.Left = physicalX / scaleX;
            window.Top = physicalY / scaleY;
            return;
        }

        // Step 1: Move window onto the target monitor in physical pixels so Windows updates its PerMonitorV2 DPI context.
        NativeMethods.SetWindowPos(
            hwnd,
            NativeConstants.HWND_TOPMOST,
            physicalX,
            physicalY,
            physicalWindowWidth,
            physicalWindowHeight,
            NativeConstants.SWP_NOACTIVATE | NativeConstants.SWP_NOOWNERZORDER);

        // Step 2: Synchronize WPF logical dimensions under the target monitor's DPI.
        window.Width = logicalWidth;
        window.Height = logicalHeight;

        // Step 3: Re-apply exact physical bounds after any WM_DPICHANGED adjustment.
        NativeMethods.SetWindowPos(
            hwnd,
            NativeConstants.HWND_TOPMOST,
            physicalX,
            physicalY,
            physicalWindowWidth,
            physicalWindowHeight,
            NativeConstants.SWP_NOACTIVATE | NativeConstants.SWP_NOOWNERZORDER);
    }

    private static RECT GetMonitorWorkArea(IntPtr hMonitor)
    {
        if (hMonitor != IntPtr.Zero)
        {
            var info = new MONITORINFO
            {
                cbSize = (uint)Marshal.SizeOf<MONITORINFO>()
            };

            if (NativeMethods.GetMonitorInfoW(hMonitor, ref info))
            {
                return info.rcWork;
            }
        }

        return new RECT
        {
            Left = 0,
            Top = 0,
            Right = (int)SystemParameters.PrimaryScreenWidth,
            Bottom = (int)SystemParameters.PrimaryScreenHeight
        };
    }

    private static void GetMonitorScale(IntPtr hMonitor, out double scaleX, out double scaleY)
    {
        scaleX = 1.0;
        scaleY = 1.0;

        if (hMonitor == IntPtr.Zero)
        {
            return;
        }

        int hr = NativeMethods.GetDpiForMonitor(
            hMonitor,
            NativeConstants.MDT_EFFECTIVE_DPI,
            out uint dpiX,
            out uint dpiY);

        if (hr == 0 && dpiX >= 48 && dpiY >= 48)
        {
            scaleX = dpiX / 96.0;
            scaleY = dpiY / 96.0;
        }
    }
}
