using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ClipSidePanel.Interop;
using ClipSidePanel.Models;
using DrawingImage = System.Drawing.Image;
using DrawingImageFormat = System.Drawing.Imaging.ImageFormat;
using FormsClipboard = System.Windows.Forms.Clipboard;
using WpfClipboard = System.Windows.Clipboard;
using WpfDataObject = System.Windows.DataObject;
using WpfTextDataFormat = System.Windows.TextDataFormat;

namespace ClipSidePanel.Services;

public sealed class CapturedClipboardContent
{
    public ClipContentType ContentType { get; }
    public string? Text { get; }
    public BitmapSource? Image { get; }
    public bool IsSensitive { get; }

    private CapturedClipboardContent(ClipContentType contentType, string? text, BitmapSource? image, bool isSensitive)
    {
        ContentType = contentType;
        Text = text;
        Image = image;
        IsSensitive = isSensitive;
    }

    public static CapturedClipboardContent FromText(string text, bool isSensitive = false)
        => new(isSensitive ? ClipContentType.Secret : ClipContentType.Text, text, null, isSensitive);

    public static CapturedClipboardContent FromImage(BitmapSource image)
        => new(ClipContentType.Image, null, image, false);
}

/// <summary>
/// Listens natively to Windows clipboard updates via AddClipboardFormatListener (zero polling),
/// handles transient clipboard locks with async retries, and suppresses self-triggered update loops.
/// </summary>
internal sealed class ClipboardService : IDisposable
{
    private const int MaxClipboardRetries = 8;
    private const int RetryDelayMs = 35;

    private readonly MessageWindowHost _messageHost;
    private readonly Dispatcher _dispatcher;
    private readonly bool _listenerRegistered;

    private bool _isInternalWrite;
    private uint? _ignoredSequenceNumber;
    private uint _lastProcessedSequenceNumber;
    private bool _isPaused;
    private bool _disposed;

    public event Action<CapturedClipboardContent>? ContentCaptured;

    public bool IsPaused
    {
        get => _isPaused;
        set
        {
            _isPaused = value;
            if (!value)
            {
                // Sync current sequence so items copied while paused are not retroactively captured.
                _lastProcessedSequenceNumber = NativeMethods.GetClipboardSequenceNumber();
            }
        }
    }

    public ClipboardService(MessageWindowHost messageHost, Dispatcher dispatcher)
    {
        _messageHost = messageHost ?? throw new ArgumentNullException(nameof(messageHost));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));

        _lastProcessedSequenceNumber = NativeMethods.GetClipboardSequenceNumber();
        _messageHost.AddHook(WndProc);
        _listenerRegistered = NativeMethods.AddClipboardFormatListener(_messageHost.Handle);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != NativeConstants.WM_CLIPBOARDUPDATE || _disposed)
        {
            return IntPtr.Zero;
        }

        uint sequenceNumber = NativeMethods.GetClipboardSequenceNumber();

        if (_isInternalWrite)
        {
            _ignoredSequenceNumber = sequenceNumber;
            _lastProcessedSequenceNumber = sequenceNumber;
            return IntPtr.Zero;
        }

        if (_ignoredSequenceNumber.HasValue && sequenceNumber == _ignoredSequenceNumber.Value)
        {
            _lastProcessedSequenceNumber = sequenceNumber;
            return IntPtr.Zero;
        }

        if (_isPaused)
        {
            _lastProcessedSequenceNumber = sequenceNumber;
            return IntPtr.Zero;
        }

        if (sequenceNumber == _lastProcessedSequenceNumber)
        {
            return IntPtr.Zero;
        }

        _lastProcessedSequenceNumber = sequenceNumber;
        _ = CaptureClipboardWithRetryAsync(sequenceNumber);
        return IntPtr.Zero;
    }

    private async Task CaptureClipboardWithRetryAsync(uint targetSequenceNumber)
    {
        for (int attempt = 0; attempt < MaxClipboardRetries; attempt++)
        {
            if (_disposed || _isPaused)
            {
                return;
            }

            uint currentSeq = NativeMethods.GetClipboardSequenceNumber();
            if (currentSeq != targetSequenceNumber ||
                (_ignoredSequenceNumber.HasValue && currentSeq == _ignoredSequenceNumber.Value))
            {
                return;
            }

            try
            {
                CapturedClipboardContent? captured = await _dispatcher.InvokeAsync(TryReadClipboardOnSta);
                if (captured is not null)
                {
                    await _dispatcher.InvokeAsync(() =>
                    {
                        if (!_disposed && !_isPaused &&
                            NativeMethods.GetClipboardSequenceNumber() == targetSequenceNumber)
                        {
                            ContentCaptured?.Invoke(captured);
                        }
                    });

                    return;
                }

                // Clipboard opened cleanly but contained no supported text or image format.
                return;
            }
            catch (COMException)
            {
                // Source application still holds the clipboard open; retry briefly.
                await Task.Delay(RetryDelayMs).ConfigureAwait(false);
            }
            catch (ExternalException)
            {
                await Task.Delay(RetryDelayMs).ConfigureAwait(false);
            }
            catch (Exception)
            {
                return;
            }
        }
    }

    private const int MaxTextLength = 512_000;
    private const long MaxImagePixels = 33_177_600; // 8K (7680 x 4320) safety cap

    private static bool IsSensitiveClipboardContent()
    {
        // Standard Windows / password manager privacy flags (KeePass, Bitwarden, 1Password, Windows Cloud Clipboard).
        if (WpfClipboard.ContainsData("ExcludeClipboardContentFromMonitorProcessing"))
        {
            return true;
        }

        if (WpfClipboard.ContainsData("CanIncludeInClipboardHistory"))
        {
            object? flag = WpfClipboard.GetData("CanIncludeInClipboardHistory");
            if (IsZeroDword(flag))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsZeroDword(object? data)
    {
        if (data is MemoryStream ms)
        {
            using (ms)
            {
                if (ms.Length >= 4)
                {
                    ms.Position = 0;
                    Span<byte> bytes = stackalloc byte[4];
                    if (ms.Read(bytes) == 4)
                    {
                        return BitConverter.ToInt32(bytes) == 0;
                    }
                }
            }
        }
        else if (data is byte[] arr && arr.Length >= 4)
        {
            return BitConverter.ToInt32(arr, 0) == 0;
        }
        else if (data is int intVal)
        {
            return intVal == 0;
        }

        return false;
    }

    private static CapturedClipboardContent? TryReadClipboardOnSta()
    {
        bool isSensitive = IsSensitiveClipboardContent();

        if (WpfClipboard.ContainsText(WpfTextDataFormat.UnicodeText) || WpfClipboard.ContainsText())
        {
            string text = WpfClipboard.GetText(WpfTextDataFormat.UnicodeText);
            if (string.IsNullOrEmpty(text))
            {
                text = WpfClipboard.GetText();
            }

            if (!string.IsNullOrWhiteSpace(text) && text.Length <= MaxTextLength)
            {
                return CapturedClipboardContent.FromText(text, isSensitive);
            }

            return null;
        }

        if (isSensitive)
        {
            return null;
        }

        BitmapSource? image = TryExtractImageFromClipboard();
        if (image is not null && image.PixelWidth > 0 && image.PixelHeight > 0)
        {
            return CapturedClipboardContent.FromImage(image);
        }

        return null;
    }

    private static BitmapSource? TryExtractImageFromClipboard()
    {
        // Priority 1: Raw PNG format preserves full alpha transparency (Snipping Tool, browsers, Figma).
        if (WpfClipboard.ContainsData("PNG"))
        {
            object? pngData = WpfClipboard.GetData("PNG");
            if (pngData is MemoryStream pngStream)
            {
                using (pngStream)
                {
                    if (pngStream.Length > 0)
                    {
                        pngStream.Position = 0;
                        var decoder = BitmapDecoder.Create(
                            pngStream,
                            BitmapCreateOptions.PreservePixelFormat,
                            BitmapCacheOption.OnLoad);

                        if (decoder.Frames.Count > 0)
                        {
                            return NormalizeToBgra32(decoder.Frames[0]);
                        }
                    }
                }
            }
        }

        // Priority 2: Standard WPF BitmapSource.
        if (WpfClipboard.ContainsImage())
        {
            BitmapSource? wpfImage = WpfClipboard.GetImage();
            if (wpfImage is not null)
            {
                return NormalizeToBgra32(wpfImage);
            }
        }

        // Priority 3: Fallback via WinForms GDI+ clipboard reader for unusual DIB formats.
        if (FormsClipboard.ContainsImage())
        {
            using DrawingImage? drawingImage = FormsClipboard.GetImage();
            if (drawingImage is not null)
            {
                if ((long)drawingImage.Width * drawingImage.Height > MaxImagePixels)
                {
                    return null;
                }

                using var ms = new MemoryStream();
                drawingImage.Save(ms, DrawingImageFormat.Png);
                ms.Position = 0;

                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.StreamSource = ms;
                bitmap.EndInit();
                bitmap.Freeze();
                return NormalizeToBgra32(bitmap);
            }
        }

        return null;
    }

    private static BitmapSource? NormalizeToBgra32(BitmapSource source)
    {
        int width = source.PixelWidth;
        int height = source.PixelHeight;
        if (width <= 0 || height <= 0 || (long)width * height > MaxImagePixels)
        {
            return null;
        }

        BitmapSource converted = source.Format == PixelFormats.Bgra32
            ? source
            : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);

        int stride = checked(width * 4);
        byte[] pixels = new byte[checked(stride * height)];
        converted.CopyPixels(pixels, stride, 0);

        // Fix a well-known Windows DIB32 quirk where source apps leave all alpha bytes at 0.
        bool hasAnyAlpha = false;
        bool hasAnyColor = false;
        for (int i = 0; i < pixels.Length; i += 4)
        {
            if (pixels[i + 3] != 0)
            {
                hasAnyAlpha = true;
                break;
            }

            if (pixels[i] != 0 || pixels[i + 1] != 0 || pixels[i + 2] != 0)
            {
                hasAnyColor = true;
            }
        }

        if (!hasAnyAlpha && hasAnyColor)
        {
            for (int i = 3; i < pixels.Length; i += 4)
            {
                pixels[i] = 255;
            }
        }

        BitmapSource result = BitmapSource.Create(
            width,
            height,
            96,
            96,
            PixelFormats.Bgra32,
            null,
            pixels,
            stride);
        result.Freeze();
        return result;
    }

    /// <summary>
    /// Writes a historical item back to the Windows clipboard while strictly suppressing
    /// self-triggered WM_CLIPBOARDUPDATE notifications.
    /// </summary>
    public async Task<bool> SetClipboardContentAsync(ClipItem item, StorageService storage)
    {
        if (_disposed)
        {
            return false;
        }

        byte[]? pngBytes = null;
        BitmapSource? fullImage = null;

        if (item.ContentType == ClipContentType.Image)
        {
            // Read PNG from disk once on a background thread and decode from the same buffer.
            (fullImage, pngBytes) = await Task.Run(() => storage.LoadFullImageWithPngBytes(item.ImageFileName))
                .ConfigureAwait(false);
            if (fullImage is null)
            {
                return false;
            }
        }
        else if (string.IsNullOrEmpty(item.TextContent))
        {
            return false;
        }

        for (int attempt = 0; attempt < MaxClipboardRetries; attempt++)
        {
            try
            {
                bool succeeded = await _dispatcher.InvokeAsync(() =>
                {
                    _isInternalWrite = true;
                    try
                    {
                        if (item.ContentType == ClipContentType.Image && fullImage is not null)
                        {
                            var dataObject = new WpfDataObject();
                            dataObject.SetImage(fullImage);
                            if (pngBytes is not null && pngBytes.Length > 0)
                            {
                                using var pngStream = new MemoryStream(pngBytes, writable: false);
                                dataObject.SetData("PNG", pngStream, autoConvert: false);
                                WpfClipboard.SetDataObject(dataObject, copy: true);
                            }
                            else
                            {
                                WpfClipboard.SetDataObject(dataObject, copy: true);
                            }
                        }
                        else
                        {
                            WpfClipboard.SetText(item.TextContent!, WpfTextDataFormat.UnicodeText);
                        }

                        uint newSeq = NativeMethods.GetClipboardSequenceNumber();
                        _ignoredSequenceNumber = newSeq;
                        _lastProcessedSequenceNumber = newSeq;
                        return true;
                    }
                    finally
                    {
                        _isInternalWrite = false;
                    }
                });

                if (succeeded)
                {
                    return true;
                }
            }
            catch (COMException)
            {
                await Task.Delay(RetryDelayMs).ConfigureAwait(false);
            }
            catch (ExternalException)
            {
                await Task.Delay(RetryDelayMs).ConfigureAwait(false);
            }
            catch (Exception)
            {
                return false;
            }
        }

        return false;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_listenerRegistered)
        {
            NativeMethods.RemoveClipboardFormatListener(_messageHost.Handle);
        }

        _messageHost.RemoveHook(WndProc);
    }
}
