using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using ClipSidePanel.Interop;
using ClipSidePanel.Models;

namespace ClipSidePanel.Services;

/// <summary>
/// Executes the smart direct paste pipeline:
/// writes the item to clipboard, hides the panel, restores focus to the last external HWND
/// via SetForegroundWindow, and simulates Ctrl + V via Win32 SendInput.
/// </summary>
internal sealed class PasteSimulationService
{
    private readonly ClipboardService _clipboardService;
    private readonly StorageService _storageService;
    private readonly ActiveWindowTracker _activeWindowTracker;

    public PasteSimulationService(
        ClipboardService clipboardService,
        StorageService storageService,
        ActiveWindowTracker activeWindowTracker)
    {
        _clipboardService = clipboardService ?? throw new ArgumentNullException(nameof(clipboardService));
        _storageService = storageService ?? throw new ArgumentNullException(nameof(storageService));
        _activeWindowTracker = activeWindowTracker ?? throw new ArgumentNullException(nameof(activeWindowTracker));
    }

    public async Task PasteItemAsync(ClipItem item, Action beforeFocusRestore)
    {
        IntPtr targetHwnd = _activeWindowTracker.LastExternalWindowHandle;

        bool copied = await _clipboardService
            .SetClipboardContentAsync(item, _storageService)
            .ConfigureAwait(true);

        if (!copied)
        {
            return;
        }

        beforeFocusRestore();

        if (targetHwnd == IntPtr.Zero || !NativeMethods.IsWindow(targetHwnd))
        {
            return;
        }

        // Allow the panel hide transition to settle before restoring external focus.
        await Task.Delay(45).ConfigureAwait(false);

        RestoreFocusToExternalWindow(targetHwnd);

        // Allow the target window to process WM_SETFOCUS before injecting Ctrl + V.
        await Task.Delay(65).ConfigureAwait(false);

        SendCtrlV();
    }

    private static void RestoreFocusToExternalWindow(IntPtr targetHwnd)
    {
        if (NativeMethods.IsIconic(targetHwnd))
        {
            NativeMethods.ShowWindow(targetHwnd, NativeConstants.SW_RESTORE);
        }

        if (NativeMethods.SetForegroundWindow(targetHwnd) &&
            NativeMethods.GetForegroundWindow() == targetHwnd)
        {
            return;
        }

        // Fallback when Windows foreground lock restricts activation: briefly attach thread input.
        IntPtr currentForeground = NativeMethods.GetForegroundWindow();
        uint currentThreadId = NativeMethods.GetCurrentThreadId();
        uint foregroundThreadId = currentForeground != IntPtr.Zero
            ? NativeMethods.GetWindowThreadProcessId(currentForeground, out _)
            : 0;
        uint targetThreadId = NativeMethods.GetWindowThreadProcessId(targetHwnd, out _);

        bool attachedForeground = false;
        bool attachedTarget = false;

        try
        {
            if (foregroundThreadId != 0 && foregroundThreadId != currentThreadId)
            {
                attachedForeground = NativeMethods.AttachThreadInput(currentThreadId, foregroundThreadId, true);
            }

            if (targetThreadId != 0 && targetThreadId != currentThreadId && targetThreadId != foregroundThreadId)
            {
                attachedTarget = NativeMethods.AttachThreadInput(currentThreadId, targetThreadId, true);
            }

            NativeMethods.BringWindowToTop(targetHwnd);
            NativeMethods.SetForegroundWindow(targetHwnd);
        }
        finally
        {
            if (attachedTarget)
            {
                NativeMethods.AttachThreadInput(currentThreadId, targetThreadId, false);
            }

            if (attachedForeground)
            {
                NativeMethods.AttachThreadInput(currentThreadId, foregroundThreadId, false);
            }
        }
    }

    private static void SendCtrlV()
    {
        var inputs = new List<INPUT>(8);

        // Release any lingering modifier keys (e.g. Shift from Ctrl+Shift+V) before sending Ctrl+V.
        ReleaseKeyIfDown(inputs, NativeConstants.VK_LSHIFT);
        ReleaseKeyIfDown(inputs, NativeConstants.VK_RSHIFT);
        ReleaseKeyIfDown(inputs, NativeConstants.VK_LMENU);
        ReleaseKeyIfDown(inputs, NativeConstants.VK_RMENU);
        ReleaseKeyIfDown(inputs, NativeConstants.VK_LWIN);
        ReleaseKeyIfDown(inputs, NativeConstants.VK_RWIN);

        inputs.Add(CreateKeyInput(NativeConstants.VK_CONTROL, keyUp: false));
        inputs.Add(CreateKeyInput(NativeConstants.VK_V, keyUp: false));
        inputs.Add(CreateKeyInput(NativeConstants.VK_V, keyUp: true));
        inputs.Add(CreateKeyInput(NativeConstants.VK_CONTROL, keyUp: true));

        INPUT[] array = inputs.ToArray();
        _ = NativeMethods.SendInput((uint)array.Length, array, Marshal.SizeOf<INPUT>());
    }

    private static void ReleaseKeyIfDown(List<INPUT> inputs, ushort virtualKey)
    {
        if ((NativeMethods.GetAsyncKeyState(virtualKey) & 0x8000) != 0)
        {
            inputs.Add(CreateKeyInput(virtualKey, keyUp: true));
        }
    }

    private static INPUT CreateKeyInput(ushort virtualKey, bool keyUp)
    {
        ushort scanCode = (ushort)NativeMethods.MapVirtualKey(virtualKey, NativeConstants.MAPVK_VK_TO_VSC);

        return new INPUT
        {
            type = NativeConstants.INPUT_KEYBOARD,
            u = new INPUTUNION
            {
                ki = new KEYBDINPUT
                {
                    wVk = virtualKey,
                    wScan = scanCode,
                    dwFlags = keyUp ? NativeConstants.KEYEVENTF_KEYUP : 0,
                    time = 0,
                    dwExtraInfo = IntPtr.Zero
                }
            }
        };
    }
}
