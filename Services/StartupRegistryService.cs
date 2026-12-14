using System;
using Microsoft.Win32;

namespace ClipSidePanel.Services;

/// <summary>
/// Manages the Windows startup entry under HKCU\Software\Microsoft\Windows\CurrentVersion\Run.
/// </summary>
public sealed class StartupRegistryService
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string AppValueName = "ClipSidePanel";

    public bool IsStartupEnabled()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            string? value = key?.GetValue(AppValueName) as string;
            if (string.IsNullOrWhiteSpace(value))
            {
                return false;
            }

            string? processPath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(processPath))
            {
                return true;
            }

            string normalizedValue = value.Trim().Trim('"');
            return string.Equals(normalizedValue, processPath, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception)
        {
            return false;
        }
    }

    public bool SetStartupEnabled(bool enable)
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true)
                                     ?? Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
            if (key is null)
            {
                return false;
            }

            if (enable)
            {
                string? processPath = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(processPath))
                {
                    return false;
                }

                key.SetValue(AppValueName, $"\"{processPath}\"", RegistryValueKind.String);
            }
            else
            {
                key.DeleteValue(AppValueName, throwOnMissingValue: false);
            }

            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }
}
