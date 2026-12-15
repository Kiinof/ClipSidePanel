using System;
using System.Windows.Interop;

namespace ClipSidePanel.Interop;

/// <summary>
/// Hosts a lightweight invisible Win32 top-level tool window (0x0, never shown)
/// used to receive WM_CLIPBOARDUPDATE, WM_HOTKEY, tray icon callbacks, and TaskbarCreated broadcasts.
/// </summary>
internal sealed class MessageWindowHost : IDisposable
{
    private readonly HwndSource _hwndSource;
    private bool _disposed;

    public IntPtr Handle => _hwndSource.Handle;

    public MessageWindowHost()
    {
        var parameters = new HwndSourceParameters("ClipSidePanel_MessageHost")
        {
            Width = 0,
            Height = 0,
            PositionX = -32000,
            PositionY = -32000,
            WindowStyle = 0, // No WS_VISIBLE -> completely hidden
            ExtendedWindowStyle = (int)(NativeConstants.WS_EX_TOOLWINDOW | NativeConstants.WS_EX_NOACTIVATE),
            ParentWindow = IntPtr.Zero
        };

        _hwndSource = new HwndSource(parameters);
    }

    public void AddHook(HwndSourceHook hook)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _hwndSource.AddHook(hook);
    }

    public void RemoveHook(HwndSourceHook hook)
    {
        if (_disposed)
        {
            return;
        }

        _hwndSource.RemoveHook(hook);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _hwndSource.Dispose();
    }
}
