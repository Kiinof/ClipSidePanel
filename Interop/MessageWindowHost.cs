using System;
using System.Windows.Interop;

namespace ClipSidePanel.Interop;

/// <summary>
/// Hosts a lightweight hidden Win32 message-only window (HWND_MESSAGE)
/// used to receive WM_CLIPBOARDUPDATE and WM_HOTKEY independently of panel visibility.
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
            PositionX = 0,
            PositionY = 0,
            WindowStyle = 0,
            ExtendedWindowStyle = 0,
            ParentWindow = NativeConstants.HWND_MESSAGE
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
