using System;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Data;
using ClipSidePanel.Core;
using ClipSidePanel.Models;
using ClipSidePanel.Services;

namespace ClipSidePanel.UI.ViewModels;

internal sealed class SidePanelViewModel : ObservableObject, IDisposable
{
    private readonly HistoryManager _historyManager;
    private readonly PasteSimulationService _pasteService;

    private string _searchQuery = string.Empty;
    private bool _isPanelPinned;
    private bool _isCapturePaused;
    private bool _isPasting;
    private bool _isFilteredEmpty;
    private string _statusSummary = "Aucun élément";

    public ICollectionView FilteredItems { get; }

    public RelayCommand ClearHistoryCommand { get; }
    public RelayCommand ClearSearchCommand { get; }
    public RelayCommand ResumeCaptureCommand { get; }
    public RelayCommand<ClipItemViewModel> ToggleRevealSecretCommand { get; }
    public RelayCommand<ClipItemViewModel> ToggleItemPinCommand { get; }
    public RelayCommand<ClipItemViewModel> DeleteItemCommand { get; }

    public event EventHandler<bool>? CapturePauseChanged;
    public event EventHandler<bool>? PanelPinnedChanged;

    public string SearchQuery
    {
        get => _searchQuery;
        set
        {
            if (SetProperty(ref _searchQuery, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(HasSearchQuery));
                FilteredItems.Refresh();
                UpdateEmptyAndStatusState();
            }
        }
    }

    public bool HasSearchQuery => !string.IsNullOrWhiteSpace(_searchQuery);

    public bool IsPanelPinned
    {
        get => _isPanelPinned;
        set
        {
            if (SetProperty(ref _isPanelPinned, value))
            {
                PanelPinnedChanged?.Invoke(this, value);
            }
        }
    }

    public bool IsCapturePaused
    {
        get => _isCapturePaused;
        set
        {
            if (SetProperty(ref _isCapturePaused, value))
            {
                CapturePauseChanged?.Invoke(this, value);
            }
        }
    }

    public bool IsFilteredEmpty
    {
        get => _isFilteredEmpty;
        private set => SetProperty(ref _isFilteredEmpty, value);
    }

    public string StatusSummary
    {
        get => _statusSummary;
        private set => SetProperty(ref _statusSummary, value);
    }

    public SidePanelViewModel(
        HistoryManager historyManager,
        PasteSimulationService pasteService)
    {
        _historyManager = historyManager ?? throw new ArgumentNullException(nameof(historyManager));
        _pasteService = pasteService ?? throw new ArgumentNullException(nameof(pasteService));

        FilteredItems = CollectionViewSource.GetDefaultView(_historyManager.Items);
        FilteredItems.Filter = FilterPredicate;

        _historyManager.Items.CollectionChanged += OnHistoryCollectionChanged;

        ClearHistoryCommand = new RelayCommand(
            execute: () =>
            {
                _historyManager.ClearUnpinnedHistory();
                UpdateEmptyAndStatusState();
            },
            canExecute: () => _historyManager.Items.Any(static i => !i.IsPinned));

        ClearSearchCommand = new RelayCommand(() => SearchQuery = string.Empty);

        ResumeCaptureCommand = new RelayCommand(() => IsCapturePaused = false);

        ToggleRevealSecretCommand = new RelayCommand<ClipItemViewModel>(item =>
        {
            if (item is null || !item.IsSensitive)
            {
                return;
            }

            item.IsRevealed = !item.IsRevealed;
        });

        ToggleItemPinCommand = new RelayCommand<ClipItemViewModel>(item =>
        {
            if (item is null)
            {
                return;
            }

            _historyManager.TogglePin(item);
            FilteredItems.Refresh();
            UpdateEmptyAndStatusState();
        });

        DeleteItemCommand = new RelayCommand<ClipItemViewModel>(item =>
        {
            if (item is null)
            {
                return;
            }

            _historyManager.DeleteItem(item);
            UpdateEmptyAndStatusState();
        });

        UpdateEmptyAndStatusState();
    }

    public ClipItemViewModel? GetFirstVisibleItem()
    {
        foreach (object? entry in FilteredItems)
        {
            if (entry is ClipItemViewModel vm)
            {
                return vm;
            }
        }

        return null;
    }

    public async Task PasteItemAsync(ClipItemViewModel item, Action hidePanelAction)
    {
        if (_isPasting)
        {
            return;
        }

        _isPasting = true;
        try
        {
            await _pasteService.PasteItemAsync(item.Model, hidePanelAction).ConfigureAwait(true);
        }
        finally
        {
            _isPasting = false;
        }
    }

    public void RefreshRelativeTimestamps()
    {
        _historyManager.RefreshRelativeTimestamps();
    }

    public void MaskAllSensitiveItems()
    {
        _historyManager.MaskAllSensitiveItems();
    }

    public void EnsureThumbnailsLoaded()
    {
        _historyManager.EnsureThumbnailsLoaded();
    }

    public void UnloadAllThumbnails()
    {
        _historyManager.UnloadAllThumbnails();
    }

    private bool FilterPredicate(object item)
    {
        return item is ClipItemViewModel vm && vm.MatchesSearch(_searchQuery);
    }

    private void OnHistoryCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        UpdateEmptyAndStatusState();
    }

    private void UpdateEmptyAndStatusState()
    {
        IsFilteredEmpty = FilteredItems.IsEmpty;
        ClearHistoryCommand.RaiseCanExecuteChanged();

        int total = _historyManager.Items.Count;
        int pinned = 0;
        for (int i = 0; i < total; i++)
        {
            if (_historyManager.Items[i].IsPinned)
            {
                pinned++;
            }
        }

        if (total == 0)
        {
            StatusSummary = "Aucun élément";
        }
        else if (pinned > 0)
        {
            string itemWord = total > 1 ? "éléments" : "élément";
            string pinWord = pinned > 1 ? "épinglés" : "épinglé";
            StatusSummary = $"{total} {itemWord} · {pinned} {pinWord}";
        }
        else
        {
            string itemWord = total > 1 ? "éléments" : "élément";
            StatusSummary = $"{total} {itemWord}";
        }
    }

    public void Dispose()
    {
        _historyManager.Items.CollectionChanged -= OnHistoryCollectionChanged;
    }
}
