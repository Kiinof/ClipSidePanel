using System;

namespace ClipSidePanel.Models;

public sealed class ClipItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public ClipContentType ContentType { get; set; }

    public string ContentHash { get; set; } = string.Empty;

    public string? TextContent { get; set; }

    public string? ProtectedTextContent { get; set; }

    public string? ImageFileName { get; set; }

    public int ImageWidth { get; set; }

    public int ImageHeight { get; set; }

    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

    public bool IsPinned { get; set; }

    public bool IsSensitive { get; set; }

    public ClipItem Clone()
    {
        return new ClipItem
        {
            Id = Id,
            ContentType = ContentType,
            ContentHash = ContentHash,
            TextContent = TextContent,
            ProtectedTextContent = ProtectedTextContent,
            ImageFileName = ImageFileName,
            ImageWidth = ImageWidth,
            ImageHeight = ImageHeight,
            CreatedAtUtc = CreatedAtUtc,
            IsPinned = IsPinned,
            IsSensitive = IsSensitive
        };
    }
}
