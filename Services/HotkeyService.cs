using System;
using ClipSidePanel.Interop;

namespace ClipSidePanel.Services;

/// <summary>
/// Registers the global Win32 hotkey Ctrl + Shift + V via RegisterHotKey.
/// </summary>
internal sealed class HotkeyService : IDisposable
{
    private const int TogglePanelHotkeyId = 0x4353;

    private readonly MessageWindowHost _messageHost;
    private bool _disposed;

    public bool IsRegistered { get; }

    public event EventHandler? TogglePanelHotkeyPressed;

    public HotkeyService(MessageWindowHost messageHost)
    {
        _messageHost = messageHost ?? throw new ArgumentNullException(nameof(messageHost));
        _messageHost.AddHook(WndProc);

        uint modifiers = NativeConstants.MOD_CONTROL
                         | NativeConstants.MOD_SHIFT
                         | NativeConstants.MOD_NOREPEAT;

        IsRegistered = NativeMethods.RegisterHotKey(
            _messageHost.Handle,
            TogglePanelHotkeyId,
            modifiers,
            NativeConstants.VK_V);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeConstants.WM_HOTKEY && wParam.ToInt32() == TogglePanelHotkeyId)
        {
            handled = true;
            TogglePanelHotkeyPressed?.Invoke(this, EventArgs.Empty);
        }

        return IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (IsRegistered)
        {
            NativeMethods.UnregisterHotKey(_messageHost.Handle, TogglePanelHotkeyId);
        }

        _messageHost.RemoveHook(WndProc);
    }
}
