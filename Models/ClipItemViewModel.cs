using System;
using System.Windows.Media;
using ClipSidePanel.Core;

namespace ClipSidePanel.Models;

public sealed class ClipItemViewModel : ObservableObject
{
    private bool _isPinned;
    private bool _isRevealed;
    private DateTime _createdAtUtc;
    private string _relativeTime;
    private ImageSource? _thumbnail;

    public ClipItem Model { get; }

    public string Id => Model.Id;

    public ClipContentType ContentType => Model.ContentType;

    public string ContentHash => Model.ContentHash;

    public string? TextContent => Model.TextContent;

    public string TextPreview { get; }

    public string? ImageFileName => Model.ImageFileName;

    public int ImageWidth => Model.ImageWidth;

    public int ImageHeight => Model.ImageHeight;

    public bool IsImage => Model.ContentType == ClipContentType.Image;

    public bool HasText => !IsImage;

    public bool IsSensitive => Model.IsSensitive || Model.ContentType == ClipContentType.Secret;

    public bool IsRevealed
    {
        get => _isRevealed;
        set
        {
            if (SetProperty(ref _isRevealed, value))
            {
                OnPropertyChanged(nameof(IsMaskedSpoiler));
                OnPropertyChanged(nameof(ShowTextPreview));
            }
        }
    }

    public bool IsMaskedSpoiler => IsSensitive && !_isRevealed;

    public bool ShowTextPreview => HasText && (!IsSensitive || _isRevealed);

    public string TypeBadgeLabel => Model.ContentType switch
    {
        ClipContentType.Link => "Lien",
        ClipContentType.Image => "Image",
        ClipContentType.Secret => "Secret",
        _ => IsSensitive ? "Secret" : "Texte"
    };

    public string ImageDimensionsLabel => IsImage && ImageWidth > 0 && ImageHeight > 0
        ? $"{ImageWidth} × {ImageHeight} px"
        : string.Empty;

    public bool IsPinned
    {
        get => _isPinned;
        set
        {
            if (SetProperty(ref _isPinned, value))
            {
                Model.IsPinned = value;
            }
        }
    }

    public DateTime CreatedAtUtc
    {
        get => _createdAtUtc;
        set
        {
            if (SetProperty(ref _createdAtUtc, value))
            {
                Model.CreatedAtUtc = value;
                RefreshRelativeTime();
            }
        }
    }

    public string RelativeTime
    {
        get => _relativeTime;
        private set => SetProperty(ref _relativeTime, value);
    }

    public ImageSource? Thumbnail
    {
        get => _thumbnail;
        set => SetProperty(ref _thumbnail, value);
    }

    public ClipItemViewModel(ClipItem model, ImageSource? thumbnail = null)
    {
        Model = model ?? throw new ArgumentNullException(nameof(model));
        _isPinned = model.IsPinned;
        _createdAtUtc = model.CreatedAtUtc;
        _relativeTime = RelativeTimeFormatter.Format(model.CreatedAtUtc);
        _thumbnail = thumbnail;
        TextPreview = model.TextContent is not null
            ? ContentHashing.BuildTextPreview(model.TextContent)
            : string.Empty;
    }

    public void RefreshRelativeTime()
    {
        RelativeTime = RelativeTimeFormatter.Format(_createdAtUtc);
    }

    public bool MatchesSearch(string query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return true;
        }

        string trimmed = query.Trim();

        if (TypeBadgeLabel.Contains(trimmed, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (IsSensitive &&
            ("mot de passe".Contains(trimmed, StringComparison.OrdinalIgnoreCase)
             || "password".Contains(trimmed, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        // Never match hidden password content via search so typing characters cannot leak secrets.
        if (IsSensitive && !_isRevealed)
        {
            return false;
        }

        if (IsImage && ImageDimensionsLabel.Contains(trimmed, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return !string.IsNullOrEmpty(Model.TextContent)
               && Model.TextContent.Contains(trimmed, StringComparison.OrdinalIgnoreCase);
    }
}
