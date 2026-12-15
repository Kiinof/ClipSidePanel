using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Media.Imaging;
using ClipSidePanel.Core;
using ClipSidePanel.Models;

namespace ClipSidePanel.Services;

/// <summary>
/// Manages the in-memory clipboard history collection:
/// deduplication & promotion, pinned-first ordering, max 50 unpinned retention, and persistence.
/// </summary>
public sealed class HistoryManager
{
    public const int MaxUnpinnedItems = 50;

    private readonly StorageService _storageService;

    public ObservableCollection<ClipItemViewModel> Items { get; } = new();

    public HistoryManager(StorageService storageService)
    {
        _storageService = storageService ?? throw new ArgumentNullException(nameof(storageService));
    }

    public void LoadFromDisk()
    {
        List<ClipItem> loaded = _storageService.LoadHistory();
        Items.Clear();

        IEnumerable<ClipItem> ordered = loaded
            .OrderByDescending(static i => i.IsPinned)
            .ThenByDescending(static i => i.CreatedAtUtc);

        foreach (ClipItem item in ordered)
        {
            // Keep thumbnails unloaded while the panel is hidden to minimize idle RAM.
            Items.Add(new ClipItemViewModel(item, thumbnail: null));
        }

        if (EnforceUnpinnedLimit())
        {
            Persist();
        }
    }

    public void EnsureThumbnailsLoaded()
    {
        for (int i = 0; i < Items.Count; i++)
        {
            ClipItemViewModel item = Items[i];
            if (item.IsImage && item.Thumbnail is null)
            {
                item.Thumbnail = _storageService.LoadThumbnail(item.ImageFileName, item.ImageWidth);
            }
        }
    }

    public void UnloadAllThumbnails()
    {
        for (int i = 0; i < Items.Count; i++)
        {
            if (Items[i].Thumbnail is not null)
            {
                Items[i].Thumbnail = null;
            }
        }
    }

    public ClipItemViewModel AddOrPromoteText(string text, bool isSensitive = false)
    {
        string contentHash = ContentHashing.ComputeTextHash(text);
        ClipItemViewModel? existing = FindByHash(contentHash);
        if (existing is not null)
        {
            if (isSensitive && !existing.IsSensitive)
            {
                existing.Model.IsSensitive = true;
                existing.Model.ContentType = ClipContentType.Secret;
                existing.IsRevealed = false;
            }

            PromoteExistingItem(existing);
            Persist();
            return existing;
        }

        ClipContentType contentType = isSensitive
            ? ClipContentType.Secret
            : (ContentHashing.IsWebLink(text) ? ClipContentType.Link : ClipContentType.Text);

        var model = new ClipItem
        {
            Id = Guid.NewGuid().ToString("N"),
            ContentType = contentType,
            ContentHash = contentHash,
            TextContent = text,
            CreatedAtUtc = DateTime.UtcNow,
            IsPinned = false,
            IsSensitive = isSensitive
        };

        var vm = new ClipItemViewModel(model);
        int insertIndex = GetFirstUnpinnedIndex();
        Items.Insert(insertIndex, vm);

        EnforceUnpinnedLimit();
        Persist();
        return vm;
    }

    public void MaskAllSensitiveItems()
    {
        for (int i = 0; i < Items.Count; i++)
        {
            if (Items[i].IsSensitive && Items[i].IsRevealed)
            {
                Items[i].IsRevealed = false;
            }
        }
    }

    public ClipItemViewModel AddOrPromoteImage(BitmapSource bitmap, bool loadThumbnailNow = false)
    {
        string contentHash = ContentHashing.ComputeImageHash(bitmap);
        ClipItemViewModel? existing = FindByHash(contentHash);
        if (existing is not null)
        {
            if (loadThumbnailNow && existing.Thumbnail is null)
            {
                existing.Thumbnail = _storageService.LoadThumbnail(existing.ImageFileName, existing.ImageWidth);
            }

            PromoteExistingItem(existing);
            Persist();
            return existing;
        }

        string id = Guid.NewGuid().ToString("N");
        string fileName = $"{id}.png";
        _storageService.SaveImagePng(bitmap, fileName);

        BitmapSource? thumbnail = loadThumbnailNow
            ? _storageService.LoadThumbnail(fileName, bitmap.PixelWidth)
            : null;

        var model = new ClipItem
        {
            Id = id,
            ContentType = ClipContentType.Image,
            ContentHash = contentHash,
            ImageFileName = fileName,
            ImageWidth = bitmap.PixelWidth,
            ImageHeight = bitmap.PixelHeight,
            CreatedAtUtc = DateTime.UtcNow,
            IsPinned = false
        };

        var vm = new ClipItemViewModel(model, thumbnail);
        int insertIndex = GetFirstUnpinnedIndex();
        Items.Insert(insertIndex, vm);

        EnforceUnpinnedLimit();
        Persist();
        return vm;
    }

    public void TogglePin(ClipItemViewModel item)
    {
        int currentIndex = Items.IndexOf(item);
        if (currentIndex < 0)
        {
            return;
        }

        item.IsPinned = !item.IsPinned;
        Items.RemoveAt(currentIndex);

        if (item.IsPinned)
        {
            // Place pinned item at the very top of the list.
            Items.Insert(0, item);
        }
        else
        {
            // Re-insert into the unpinned section in descending chronological order.
            int targetIndex = GetFirstUnpinnedIndex();
            while (targetIndex < Items.Count && Items[targetIndex].CreatedAtUtc > item.CreatedAtUtc)
            {
                targetIndex++;
            }

            Items.Insert(targetIndex, item);
            EnforceUnpinnedLimit();
        }

        Persist();
    }

    public void DeleteItem(ClipItemViewModel item)
    {
        if (!Items.Remove(item))
        {
            return;
        }

        if (item.IsImage)
        {
            _storageService.DeleteImageFile(item.ImageFileName);
        }

        Persist();
    }

    public void ClearUnpinnedHistory()
    {
        bool changed = false;

        for (int i = Items.Count - 1; i >= 0; i--)
        {
            if (!Items[i].IsPinned)
            {
                ClipItemViewModel removed = Items[i];
                Items.RemoveAt(i);
                if (removed.IsImage)
                {
                    _storageService.DeleteImageFile(removed.ImageFileName);
                }

                changed = true;
            }
        }

        if (changed)
        {
            Persist();
        }
    }

    public void RefreshRelativeTimestamps()
    {
        for (int i = 0; i < Items.Count; i++)
        {
            Items[i].RefreshRelativeTime();
        }
    }

    private ClipItemViewModel? FindByHash(string contentHash)
    {
        for (int i = 0; i < Items.Count; i++)
        {
            if (string.Equals(Items[i].ContentHash, contentHash, StringComparison.Ordinal))
            {
                return Items[i];
            }
        }

        return null;
    }

    private void PromoteExistingItem(ClipItemViewModel existing)
    {
        existing.CreatedAtUtc = DateTime.UtcNow;

        int currentIndex = Items.IndexOf(existing);
        if (currentIndex < 0)
        {
            return;
        }

        int targetIndex = existing.IsPinned ? 0 : GetFirstUnpinnedIndex();
        if (currentIndex != targetIndex && targetIndex < Items.Count)
        {
            Items.Move(currentIndex, targetIndex);
        }
    }

    private int GetFirstUnpinnedIndex()
    {
        int index = 0;
        while (index < Items.Count && Items[index].IsPinned)
        {
            index++;
        }

        return index;
    }

    private bool EnforceUnpinnedLimit()
    {
        int unpinnedCount = 0;
        bool pruned = false;

        for (int i = 0; i < Items.Count; i++)
        {
            if (!Items[i].IsPinned)
            {
                unpinnedCount++;
            }
        }

        while (unpinnedCount > MaxUnpinnedItems)
        {
            int oldestUnpinnedIndex = -1;
            for (int i = Items.Count - 1; i >= 0; i--)
            {
                if (!Items[i].IsPinned)
                {
                    oldestUnpinnedIndex = i;
                    break;
                }
            }

            if (oldestUnpinnedIndex < 0)
            {
                break;
            }

            ClipItemViewModel evicted = Items[oldestUnpinnedIndex];
            Items.RemoveAt(oldestUnpinnedIndex);
            if (evicted.IsImage)
            {
                _storageService.DeleteImageFile(evicted.ImageFileName);
            }

            unpinnedCount--;
            pruned = true;
        }

        return pruned;
    }

    private void Persist()
    {
        _storageService.QueueSaveHistory(Items.Select(static vm => vm.Model));
    }
}
