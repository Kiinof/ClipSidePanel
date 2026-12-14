using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ClipSidePanel.Models;

namespace ClipSidePanel.Services;

/// <summary>
/// Persists clipboard history to %AppData%\ClipSidePanel\history.json
/// and captured screenshots to %AppData%\ClipSidePanel\images\ as PNG files.
/// </summary>
public sealed class StorageService : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private List<ClipItem>? _pendingSnapshot;
    private Task _activeWriteTask = Task.CompletedTask;
    private bool _disposed;

    public string RootDirectory { get; }
    public string ImagesDirectory { get; }
    public string HistoryFilePath { get; }

    public StorageService()
    {
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        RootDirectory = Path.Combine(appData, "ClipSidePanel");
        ImagesDirectory = Path.Combine(RootDirectory, "images");
        HistoryFilePath = Path.Combine(RootDirectory, "history.json");

        Directory.CreateDirectory(RootDirectory);
        Directory.CreateDirectory(ImagesDirectory);
    }

    public List<ClipItem> LoadHistory()
    {
        Directory.CreateDirectory(RootDirectory);
        Directory.CreateDirectory(ImagesDirectory);
        CleanupLeftoverTempFiles();

        if (!File.Exists(HistoryFilePath))
        {
            CleanupOrphanedImages(Array.Empty<string>());
            return new List<ClipItem>();
        }

        try
        {
            string json = File.ReadAllText(HistoryFilePath);
            List<ClipItem>? loaded = JsonSerializer.Deserialize<List<ClipItem>>(json, JsonOptions);
            if (loaded is null)
            {
                return new List<ClipItem>();
            }

            var validItems = new List<ClipItem>(loaded.Count);
            foreach (ClipItem item in loaded)
            {
                if (item.ContentType == ClipContentType.Image)
                {
                    if (string.IsNullOrWhiteSpace(item.ImageFileName))
                    {
                        continue;
                    }

                    string fullPath = GetImagePath(item.ImageFileName);
                    if (!File.Exists(fullPath))
                    {
                        continue;
                    }
                }
                else
                {
                    if (item.IsSensitive || item.ContentType == ClipContentType.Secret)
                    {
                        item.IsSensitive = true;
                        item.ContentType = ClipContentType.Secret;
                        if (string.IsNullOrEmpty(item.TextContent) && !string.IsNullOrEmpty(item.ProtectedTextContent))
                        {
                            item.TextContent = Core.SecretProtector.Unprotect(item.ProtectedTextContent);
                        }
                    }

                    if (string.IsNullOrEmpty(item.TextContent))
                    {
                        continue;
                    }
                }

                if (string.IsNullOrWhiteSpace(item.Id))
                {
                    item.Id = Guid.NewGuid().ToString("N");
                }

                validItems.Add(item);
            }

            CleanupOrphanedImages(validItems.Select(x => x.ImageFileName));
            return validItems;
        }
        catch (Exception)
        {
            // Preserve corrupted file as a single bounded backup rather than crashing startup.
            TryBackupCorruptedHistory();
            return new List<ClipItem>();
        }
    }

    public void QueueSaveHistory(IEnumerable<ClipItem> items)
    {
        if (_disposed)
        {
            return;
        }

        List<ClipItem> snapshot = items.Select(PrepareItemForDisk).ToList();
        Interlocked.Exchange(ref _pendingSnapshot, snapshot);

        if (_activeWriteTask.IsCompleted)
        {
            _activeWriteTask = Task.Run(DrainPendingWritesAsync);
        }
    }

    private static ClipItem PrepareItemForDisk(ClipItem source)
    {
        ClipItem clone = source.Clone();
        if (clone.IsSensitive || clone.ContentType == ClipContentType.Secret)
        {
            clone.IsSensitive = true;
            clone.ContentType = ClipContentType.Secret;
            if (!string.IsNullOrEmpty(clone.TextContent))
            {
                clone.ProtectedTextContent = Core.SecretProtector.Protect(clone.TextContent);
                clone.TextContent = null; // Never write plaintext passwords to disk.
            }
        }
        else
        {
            clone.ProtectedTextContent = null;
        }

        return clone;
    }

    public void FlushPendingWrites()
    {
        try
        {
            _activeWriteTask.GetAwaiter().GetResult();
            if (Volatile.Read(ref _pendingSnapshot) is not null)
            {
                DrainPendingWritesAsync().GetAwaiter().GetResult();
            }
        }
        catch (Exception)
        {
            // Ignore shutdown I/O errors cleanly.
        }
    }

    private async Task DrainPendingWritesAsync()
    {
        await _writeLock.WaitAsync().ConfigureAwait(false);
        try
        {
            while (Interlocked.Exchange(ref _pendingSnapshot, null) is { } snapshot)
            {
                Directory.CreateDirectory(RootDirectory);
                string tempPath = HistoryFilePath + ".tmp";
                string json = JsonSerializer.Serialize(snapshot, JsonOptions);
                await File.WriteAllTextAsync(tempPath, json).ConfigureAwait(false);
                File.Move(tempPath, HistoryFilePath, overwrite: true);
            }
        }
        catch (Exception)
        {
            // Swallow transient disk errors so UI remains uninterrupted.
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public string SaveImagePng(BitmapSource bitmap, string fileName)
    {
        Directory.CreateDirectory(ImagesDirectory);

        BitmapSource encodable = bitmap.Format == PixelFormats.Bgra32
            ? bitmap
            : new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);

        if (encodable.CanFreeze && !encodable.IsFrozen)
        {
            encodable.Freeze();
        }

        string targetPath = GetImagePath(fileName);
        string tempPath = targetPath + ".tmp";

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(encodable));

        using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            encoder.Save(fs);
        }

        File.Move(tempPath, targetPath, overwrite: true);
        return targetPath;
    }

    public BitmapSource? LoadThumbnail(string? fileName, int imageWidth, int maxDecodeWidth = 320)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return null;
        }

        string fullPath = GetImagePath(fileName);
        if (!File.Exists(fullPath))
        {
            return null;
        }

        try
        {
            // Stream-decode directly to thumbnail dimensions without buffering the full PNG byte[].
            // BitmapCacheOption.OnLoad finishes reading before the FileStream closes (zero file locking).
            using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read);

            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            if (imageWidth <= 0 || imageWidth > maxDecodeWidth)
            {
                bitmap.DecodePixelWidth = maxDecodeWidth;
            }

            bitmap.StreamSource = stream;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch (Exception)
        {
            return null;
        }
    }

    public (BitmapSource? Image, byte[]? PngBytes) LoadFullImageWithPngBytes(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return (null, null);
        }

        string fullPath = GetImagePath(fileName);
        if (!File.Exists(fullPath))
        {
            return (null, null);
        }

        try
        {
            byte[] bytes = File.ReadAllBytes(fullPath);
            using var stream = new MemoryStream(bytes, writable: false);

            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.StreamSource = stream;
            bitmap.EndInit();
            bitmap.Freeze();
            return (bitmap, bytes);
        }
        catch (Exception)
        {
            return (null, null);
        }
    }

    public void DeleteImageFile(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return;
        }

        string fullPath = GetImagePath(fileName);
        try
        {
            if (File.Exists(fullPath))
            {
                File.Delete(fullPath);
            }
        }
        catch (Exception)
        {
            // Best-effort cleanup.
        }
    }

    public void CleanupOrphanedImages(IEnumerable<string?> activeImageFileNames)
    {
        if (!Directory.Exists(ImagesDirectory))
        {
            return;
        }

        var activeSet = new HashSet<string>(
            activeImageFileNames.Where(static f => !string.IsNullOrWhiteSpace(f)).Select(static f => f!),
            StringComparer.OrdinalIgnoreCase);

        try
        {
            foreach (string filePath in Directory.EnumerateFiles(ImagesDirectory, "*.png"))
            {
                string name = Path.GetFileName(filePath);
                if (!activeSet.Contains(name))
                {
                    try
                    {
                        File.Delete(filePath);
                    }
                    catch (Exception)
                    {
                        // Ignore files locked transiently.
                    }
                }
            }
        }
        catch (Exception)
        {
            // Ignore directory enumeration failures.
        }
    }

    private void CleanupLeftoverTempFiles()
    {
        TryDeletePattern(RootDirectory, "*.tmp");
        TryDeletePattern(ImagesDirectory, "*.tmp");
    }

    private static void TryDeletePattern(string directory, string pattern)
    {
        if (!Directory.Exists(directory))
        {
            return;
        }

        try
        {
            foreach (string path in Directory.EnumerateFiles(directory, pattern))
            {
                try
                {
                    File.Delete(path);
                }
                catch (Exception)
                {
                    // Ignore transient locks.
                }
            }
        }
        catch (Exception)
        {
            // Ignore enumeration failures.
        }
    }

    private string GetImagePath(string fileName)
    {
        string safeName = Path.GetFileName(fileName);
        return Path.Combine(ImagesDirectory, safeName);
    }

    private void TryBackupCorruptedHistory()
    {
        try
        {
            string backupPath = Path.Combine(RootDirectory, "history.corrupt.json");
            File.Move(HistoryFilePath, backupPath, overwrite: true);
        }
        catch (Exception)
        {
            // Ignore backup errors.
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        FlushPendingWrites();
        _disposed = true;
        _writeLock.Dispose();
    }
}
