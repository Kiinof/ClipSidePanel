using System;
using System.Buffers.Binary;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Resources;
using ClipSidePanel.Interop;

namespace ClipSidePanel.Services;

/// <summary>
/// Pure Win32 notification area icon (Shell_NotifyIconW + native popup menu).
/// Eliminates System.Windows.Forms and GDI+ (gdiplus.dll), saving ~15-25 MiB of idle RAM.
/// </summary>
internal sealed class TrayIconService : IDisposable
{
    private const uint TrayIconId = 1;
    private const uint CmdOpen = 1001;
    private const uint CmdPause = 1002;
    private const uint CmdStartup = 1003;
    private const uint CmdExit = 1004;

    private readonly MessageWindowHost _messageHost;
    private readonly uint _taskbarCreatedMessage;
    private readonly IntPtr _activeIconHandle;
    private readonly IntPtr _pausedIconHandle;

    private bool _isPaused;
    private bool _isStartupEnabled;
    private bool _iconAdded;
    private bool _disposed;

    public event EventHandler? OpenRequested;
    public event EventHandler<bool>? PauseCaptureToggled;
    public event EventHandler<bool>? StartupToggled;
    public event EventHandler? ExitRequested;

    public TrayIconService(
        MessageWindowHost messageHost,
        bool initialStartupEnabled,
        bool initialPaused = false)
    {
        _messageHost = messageHost ?? throw new ArgumentNullException(nameof(messageHost));
        _isStartupEnabled = initialStartupEnabled;
        _isPaused = initialPaused;
        _taskbarCreatedMessage = NativeMethods.RegisterWindowMessageW("TaskbarCreated");

        NativeMethods.TryEnableDarkNativeMenus();

        int iconWidth = Math.Max(16, NativeMethods.GetSystemMetrics(NativeConstants.SM_CXSMICON));
        int iconHeight = Math.Max(16, NativeMethods.GetSystemMetrics(NativeConstants.SM_CYSMICON));

        _activeIconHandle = LoadIconFromWpfResource("Assets/ClipSidePanel.ico", iconWidth, iconHeight);
        _pausedIconHandle = LoadIconFromWpfResource("Assets/ClipSidePanelPaused.ico", iconWidth, iconHeight);

        _messageHost.AddHook(WndProc);
        AddOrUpdateTrayIcon(add: true);
    }

    public void SetPausedState(bool isPaused)
    {
        if (_disposed || _isPaused == isPaused)
        {
            return;
        }

        _isPaused = isPaused;
        AddOrUpdateTrayIcon(add: false);
    }

    public void SetStartupChecked(bool isEnabled)
    {
        if (_disposed)
        {
            return;
        }

        _isStartupEnabled = isEnabled;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (_disposed)
        {
            return IntPtr.Zero;
        }

        if (_taskbarCreatedMessage != 0 && (uint)msg == _taskbarCreatedMessage)
        {
            // Automatically restore tray icon if explorer.exe restarts.
            AddOrUpdateTrayIcon(add: true);
            return IntPtr.Zero;
        }

        if (msg == NativeConstants.WM_TRAYICON)
        {
            int mouseMsg = (int)(lParam.ToInt64() & 0xFFFF);
            if (mouseMsg == NativeConstants.WM_LBUTTONUP)
            {
                handled = true;
                OpenRequested?.Invoke(this, EventArgs.Empty);
            }
            else if (mouseMsg == NativeConstants.WM_RBUTTONUP || mouseMsg == NativeConstants.WM_CONTEXTMENU)
            {
                handled = true;
                ShowNativeContextMenu();
            }
        }

        return IntPtr.Zero;
    }

    private void ShowNativeContextMenu()
    {
        IntPtr hMenu = NativeMethods.CreatePopupMenu();
        if (hMenu == IntPtr.Zero)
        {
            return;
        }

        try
        {
            NativeMethods.AppendMenuW(hMenu, NativeConstants.MF_STRING, new UIntPtr(CmdOpen), "Ouvrir (Ctrl+Shift+V)");
            NativeMethods.AppendMenuW(hMenu, NativeConstants.MF_SEPARATOR, UIntPtr.Zero, null);
            NativeMethods.AppendMenuW(
                hMenu,
                NativeConstants.MF_STRING | (_isPaused ? NativeConstants.MF_CHECKED : NativeConstants.MF_UNCHECKED),
                new UIntPtr(CmdPause),
                "Pause de la capture");
            NativeMethods.AppendMenuW(
                hMenu,
                NativeConstants.MF_STRING | (_isStartupEnabled ? NativeConstants.MF_CHECKED : NativeConstants.MF_UNCHECKED),
                new UIntPtr(CmdStartup),
                "Lancer au démarrage de Windows");
            NativeMethods.AppendMenuW(hMenu, NativeConstants.MF_SEPARATOR, UIntPtr.Zero, null);
            NativeMethods.AppendMenuW(hMenu, NativeConstants.MF_STRING, new UIntPtr(CmdExit), "Quitter");

            if (!NativeMethods.GetCursorPos(out POINT cursor))
            {
                cursor = new POINT { X = 0, Y = 0 };
            }

            // Documented Win32 pattern so clicking outside the popup menu dismisses it reliably.
            NativeMethods.SetForegroundWindow(_messageHost.Handle);

            int selected = NativeMethods.TrackPopupMenuEx(
                hMenu,
                NativeConstants.TPM_LEFTALIGN
                | NativeConstants.TPM_BOTTOMALIGN
                | NativeConstants.TPM_RIGHTBUTTON
                | NativeConstants.TPM_RETURNCMD,
                cursor.X,
                cursor.Y,
                _messageHost.Handle,
                IntPtr.Zero);

            NativeMethods.PostMessageW(_messageHost.Handle, NativeConstants.WM_NULL, IntPtr.Zero, IntPtr.Zero);

            switch ((uint)selected)
            {
                case CmdOpen:
                    OpenRequested?.Invoke(this, EventArgs.Empty);
                    break;
                case CmdPause:
                    _isPaused = !_isPaused;
                    AddOrUpdateTrayIcon(add: false);
                    PauseCaptureToggled?.Invoke(this, _isPaused);
                    break;
                case CmdStartup:
                    _isStartupEnabled = !_isStartupEnabled;
                    StartupToggled?.Invoke(this, _isStartupEnabled);
                    break;
                case CmdExit:
                    ExitRequested?.Invoke(this, EventArgs.Empty);
                    break;
            }
        }
        finally
        {
            NativeMethods.DestroyMenu(hMenu);
        }
    }

    private void AddOrUpdateTrayIcon(bool add)
    {
        var data = new NOTIFYICONDATAW
        {
            cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(),
            hWnd = _messageHost.Handle,
            uID = TrayIconId,
            uFlags = NativeConstants.NIF_MESSAGE | NativeConstants.NIF_ICON | NativeConstants.NIF_TIP,
            uCallbackMessage = NativeConstants.WM_TRAYICON,
            hIcon = _isPaused && _pausedIconHandle != IntPtr.Zero ? _pausedIconHandle : _activeIconHandle,
            szTip = _isPaused ? "ClipSidePanel — Capture en pause" : "ClipSidePanel (Ctrl+Shift+V)",
            szInfo = string.Empty,
            szInfoTitle = string.Empty
        };

        uint command = add || !_iconAdded ? NativeConstants.NIM_ADD : NativeConstants.NIM_MODIFY;
        if (NativeMethods.Shell_NotifyIconW(command, ref data))
        {
            _iconAdded = true;
        }
    }

    private static IntPtr LoadIconFromWpfResource(string relativePath, int desiredWidth, int desiredHeight)
    {
        try
        {
            var uri = new Uri($"pack://application:,,,/{relativePath}", UriKind.Absolute);
            StreamResourceInfo? info = Application.GetResourceStream(uri);
            if (info?.Stream is null)
            {
                return IntPtr.Zero;
            }

            byte[] icoBytes;
            using (Stream s = info.Stream)
            using (var ms = new MemoryStream())
            {
                s.CopyTo(ms);
                icoBytes = ms.ToArray();
            }

            return CreateBestIconHandle(icoBytes, desiredWidth, desiredHeight);
        }
        catch (Exception)
        {
            return IntPtr.Zero;
        }
    }

    private static IntPtr CreateBestIconHandle(byte[] icoBytes, int desiredWidth, int desiredHeight)
    {
        if (icoBytes.Length < 6)
        {
            return IntPtr.Zero;
        }

        ushort imageCount = BinaryPrimitives.ReadUInt16LittleEndian(icoBytes.AsSpan(4, 2));
        if (imageCount == 0 || icoBytes.Length < 6 + imageCount * 16)
        {
            return IntPtr.Zero;
        }

        int bestOffset = -1;
        int bestSize = 0;
        int bestScore = int.MaxValue;

        for (int i = 0; i < imageCount; i++)
        {
            int entryOffset = 6 + i * 16;
            int width = icoBytes[entryOffset] == 0 ? 256 : icoBytes[entryOffset];
            int height = icoBytes[entryOffset + 1] == 0 ? 256 : icoBytes[entryOffset + 1];
            int bytesInRes = BinaryPrimitives.ReadInt32LittleEndian(icoBytes.AsSpan(entryOffset + 8, 4));
            int imageOffset = BinaryPrimitives.ReadInt32LittleEndian(icoBytes.AsSpan(entryOffset + 12, 4));

            if (bytesInRes <= 0 || imageOffset < 0 || imageOffset + bytesInRes > icoBytes.Length)
            {
                continue;
            }

            // Prefer exact or slightly larger resolution over smaller (downscaling stays crisp).
            int diff = Math.Abs(width - desiredWidth) + Math.Abs(height - desiredHeight);
            int penalty = width < desiredWidth ? 1000 : 0;
            int score = diff + penalty;

            if (score < bestScore)
            {
                bestScore = score;
                bestOffset = imageOffset;
                bestSize = bytesInRes;
            }
        }

        if (bestOffset < 0 || bestSize <= 0)
        {
            return IntPtr.Zero;
        }

        IntPtr buffer = Marshal.AllocHGlobal(bestSize);
        try
        {
            Marshal.Copy(icoBytes, bestOffset, buffer, bestSize);
            return NativeMethods.CreateIconFromResourceEx(
                buffer,
                (uint)bestSize,
                fIcon: true,
                dwVer: 0x00030000,
                cxDesired: desiredWidth,
                cyDesired: desiredHeight,
                flags: 0);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _messageHost.RemoveHook(WndProc);

        if (_iconAdded)
        {
            var data = new NOTIFYICONDATAW
            {
                cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(),
                hWnd = _messageHost.Handle,
                uID = TrayIconId,
                szTip = string.Empty,
                szInfo = string.Empty,
                szInfoTitle = string.Empty
            };

            NativeMethods.Shell_NotifyIconW(NativeConstants.NIM_DELETE, ref data);
            _iconAdded = false;
        }

        if (_activeIconHandle != IntPtr.Zero)
        {
            NativeMethods.DestroyIcon(_activeIconHandle);
        }

        if (_pausedIconHandle != IntPtr.Zero)
        {
            NativeMethods.DestroyIcon(_pausedIconHandle);
        }
    }
}
