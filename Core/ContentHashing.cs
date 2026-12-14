using System;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ClipSidePanel.Core;

public static class ContentHashing
{
    private const int MaxPreviewLength = 420;

    public static string ComputeTextHash(string text)
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(text);
        byte[] hash = SHA256.HashData(utf8);
        return Convert.ToHexString(hash);
    }

    public static string ComputeImageHash(BitmapSource bitmap)
    {
        BitmapSource normalized = bitmap.Format == PixelFormats.Bgra32
            ? bitmap
            : new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);

        int width = normalized.PixelWidth;
        int height = normalized.PixelHeight;
        int stride = checked(width * 4);

        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        Span<byte> header = stackalloc byte[8];
        BinaryPrimitives.WriteInt32LittleEndian(header[..4], width);
        BinaryPrimitives.WriteInt32LittleEndian(header[4..8], height);
        hasher.AppendData(header);

        // Hash one scanline at a time (~15 KB for 4K) to avoid Large Object Heap allocations.
        byte[] rowBuffer = new byte[stride];
        for (int y = 0; y < height; y++)
        {
            normalized.CopyPixels(new System.Windows.Int32Rect(0, y, width, 1), rowBuffer, stride, 0);
            hasher.AppendData(rowBuffer);
        }

        byte[] hash = hasher.GetHashAndReset();
        return Convert.ToHexString(hash);
    }

    public static bool IsWebLink(string text)
    {
        string trimmed = text.Trim();
        if (trimmed.Length == 0 || trimmed.Length > 2048)
        {
            return false;
        }

        for (int i = 0; i < trimmed.Length; i++)
        {
            if (char.IsWhiteSpace(trimmed[i]))
            {
                return false;
            }
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? uri))
        {
            return false;
        }

        return (uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
                || uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
               && !string.IsNullOrWhiteSpace(uri.Host);
    }

    /// <summary>
    /// Builds a clean, layout-friendly preview snippet for cards (3-line display)
    /// without altering the raw clipboard text stored for pasting.
    /// </summary>
    public static string BuildTextPreview(string rawText)
    {
        string trimmed = rawText.Trim();
        if (trimmed.Length == 0)
        {
            return string.Empty;
        }

        int scanLimit = Math.Min(trimmed.Length, MaxPreviewLength * 2);
        var builder = new StringBuilder(Math.Min(trimmed.Length, MaxPreviewLength));
        int consecutiveLineBreaks = 0;
        bool previousWasSpace = false;

        for (int i = 0; i < scanLimit && builder.Length < MaxPreviewLength; i++)
        {
            char c = trimmed[i];
            if (c == '\r')
            {
                continue;
            }

            if (c == '\n')
            {
                consecutiveLineBreaks++;
                if (consecutiveLineBreaks <= 1)
                {
                    builder.Append('\n');
                }

                previousWasSpace = false;
                continue;
            }

            consecutiveLineBreaks = 0;

            if (c == '\t' || c == ' ')
            {
                if (!previousWasSpace)
                {
                    builder.Append(' ');
                    previousWasSpace = true;
                }

                continue;
            }

            previousWasSpace = false;
            builder.Append(c);
        }

        if (trimmed.Length > scanLimit || builder.Length >= MaxPreviewLength)
        {
            builder.Append('…');
        }

        return builder.ToString();
    }
}
