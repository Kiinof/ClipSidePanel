using System;
using System.Runtime.InteropServices;
using System.Text;
using ClipSidePanel.Interop;

namespace ClipSidePanel.Core;

/// <summary>
/// Encrypts and decrypts sensitive text using Windows DPAPI (CurrentUser scope)
/// so passwords are never stored in plaintext on disk.
/// </summary>
internal static class SecretProtector
{
    private const uint CRYPTPROTECT_UI_FORBIDDEN = 0x01;

    public static string? Protect(string plainText)
    {
        if (string.IsNullOrEmpty(plainText))
        {
            return null;
        }

        byte[] plainBytes = Encoding.UTF8.GetBytes(plainText);
        IntPtr inputPtr = Marshal.AllocHGlobal(plainBytes.Length);
        var outputBlob = default(DATA_BLOB);

        try
        {
            Marshal.Copy(plainBytes, 0, inputPtr, plainBytes.Length);
            var inputBlob = new DATA_BLOB
            {
                cbData = plainBytes.Length,
                pbData = inputPtr
            };

            if (!NativeMethods.CryptProtectData(
                    ref inputBlob,
                    "ClipSidePanelSecret",
                    IntPtr.Zero,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    CRYPTPROTECT_UI_FORBIDDEN,
                    out outputBlob))
            {
                return null;
            }

            byte[] encrypted = new byte[outputBlob.cbData];
            Marshal.Copy(outputBlob.pbData, encrypted, 0, outputBlob.cbData);
            return Convert.ToBase64String(encrypted);
        }
        finally
        {
            Array.Clear(plainBytes, 0, plainBytes.Length);
            Marshal.FreeHGlobal(inputPtr);
            if (outputBlob.pbData != IntPtr.Zero)
            {
                NativeMethods.LocalFree(outputBlob.pbData);
            }
        }
    }

    public static string? Unprotect(string protectedBase64)
    {
        if (string.IsNullOrWhiteSpace(protectedBase64))
        {
            return null;
        }

        byte[] encryptedBytes;
        try
        {
            encryptedBytes = Convert.FromBase64String(protectedBase64);
        }
        catch (FormatException)
        {
            return null;
        }

        if (encryptedBytes.Length == 0)
        {
            return null;
        }

        IntPtr inputPtr = Marshal.AllocHGlobal(encryptedBytes.Length);
        var outputBlob = default(DATA_BLOB);

        try
        {
            Marshal.Copy(encryptedBytes, 0, inputPtr, encryptedBytes.Length);
            var inputBlob = new DATA_BLOB
            {
                cbData = encryptedBytes.Length,
                pbData = inputPtr
            };

            if (!NativeMethods.CryptUnprotectData(
                    ref inputBlob,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    CRYPTPROTECT_UI_FORBIDDEN,
                    out outputBlob))
            {
                return null;
            }

            byte[] plainBytes = new byte[outputBlob.cbData];
            try
            {
                Marshal.Copy(outputBlob.pbData, plainBytes, 0, outputBlob.cbData);
                return Encoding.UTF8.GetString(plainBytes);
            }
            finally
            {
                Array.Clear(plainBytes, 0, plainBytes.Length);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(inputPtr);
            if (outputBlob.pbData != IntPtr.Zero)
            {
                NativeMethods.LocalFree(outputBlob.pbData);
            }
        }
    }
}
