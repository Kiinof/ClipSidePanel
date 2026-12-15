using System;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using ClipSidePanel.Interop;
using ClipSidePanel.Models;
using ClipSidePanel.Services;
using ClipSidePanel.UI;
using ClipSidePanel.UI.ViewModels;

namespace ClipSidePanel;

public partial class App : Application
{
    private const string SingleInstanceMutexName = @"Local\ClipSidePanel_SingleInstance_Mutex_v1";

    private Mutex? _singleInstanceMutex;
    private StorageService? _storageService;
    private HistoryManager? _historyManager;
    private MessageWindowHost? _messageWindowHost;
    private ActiveWindowTracker? _activeWindowTracker;
    private ClipboardService? _clipboardService;
    private HotkeyService? _hotkeyService;
    private PasteSimulationService? _pasteSimulationService;
    private ScreenPositionService? _screenPositionService;
    private StartupRegistryService? _startupRegistryService;
    private TrayIconService? _trayIconService;
    private MemoryTrimService? _memoryTrimService;
    private SidePanelViewModel? _sidePanelViewModel;
    private SidePanelWindow? _sidePanelWindow;

    static App()
    {
        // Use CPU software rendering for this lightweight 340px flat panel so WPF never loads
        // Direct3D9 / GPU vendor drivers into the process (~40-60 MiB RAM saved permanently).
        RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _singleInstanceMutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out bool createdNew);
        if (!createdNew)
        {
            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
            Shutdown(0);
            return;
        }

        _storageService = new StorageService();
        _historyManager = new HistoryManager(_storageService);
        _historyManager.LoadFromDisk();

        _messageWindowHost = new MessageWindowHost();
        _activeWindowTracker = new ActiveWindowTracker();
        _clipboardService = new ClipboardService(_messageWindowHost, Dispatcher);
        _hotkeyService = new HotkeyService(_messageWindowHost);
        _pasteSimulationService = new PasteSimulationService(
            _clipboardService,
            _storageService,
            _activeWindowTracker);
        _screenPositionService = new ScreenPositionService();
        _startupRegistryService = new StartupRegistryService();

        _memoryTrimService = new MemoryTrimService(Dispatcher, OnBeforeMemoryTrim);

        // SidePanelViewModel and SidePanelWindow are created lazily on first open so passive
        // startup consumes near-zero WPF UI memory.
        bool startupEnabled = _startupRegistryService.IsStartupEnabled();
        _trayIconService = new TrayIconService(
            _messageWindowHost,
            initialStartupEnabled: startupEnabled,
            initialPaused: false);

        WireEvents();

        // Trim startup initialization working set once boot settles.
        _memoryTrimService.ScheduleTrim(delayMs: 1800);
    }

    private SidePanelWindow EnsureSidePanelWindow()
    {
        if (_sidePanelWindow is not null)
        {
            return _sidePanelWindow;
        }

        _sidePanelViewModel = new SidePanelViewModel(_historyManager!, _pasteSimulationService!);
        _sidePanelViewModel.IsCapturePaused = _clipboardService?.IsPaused ?? false;
        _sidePanelViewModel.CapturePauseChanged += (_, isPaused) =>
        {
            if (_clipboardService is not null)
            {
                _clipboardService.IsPaused = isPaused;
            }

            _trayIconService?.SetPausedState(isPaused);
        };

        _sidePanelWindow = new SidePanelWindow(
            _sidePanelViewModel,
            _screenPositionService!,
            _activeWindowTracker!,
            _memoryTrimService!);

        return _sidePanelWindow;
    }

    private void OnBeforeMemoryTrim()
    {
        if (_sidePanelWindow is null || !_sidePanelWindow.IsVisible)
        {
            _historyManager?.UnloadAllThumbnails();
        }
    }

    private void WireEvents()
    {
        if (_clipboardService is null ||
            _hotkeyService is null ||
            _trayIconService is null ||
            _historyManager is null ||
            _activeWindowTracker is null ||
            _startupRegistryService is null)
        {
            return;
        }

        _clipboardService.ContentCaptured += OnClipboardContentCaptured;

        _hotkeyService.TogglePanelHotkeyPressed += (_, _) =>
        {
            Dispatcher.Invoke(() => EnsureSidePanelWindow().ToggleManualLock());
        };

        _trayIconService.OpenRequested += (_, _) =>
        {
            Dispatcher.Invoke(() => EnsureSidePanelWindow().OpenManualLock());
        };

        _trayIconService.PauseCaptureToggled += (_, isPaused) =>
        {
            Dispatcher.Invoke(() =>
            {
                _clipboardService.IsPaused = isPaused;
                if (_sidePanelViewModel is not null)
                {
                    _sidePanelViewModel.IsCapturePaused = isPaused;
                }
            });
        };

        _trayIconService.StartupToggled += (_, enableStartup) =>
        {
            bool updated = _startupRegistryService.SetStartupEnabled(enableStartup);
            if (!updated)
            {
                _trayIconService.SetStartupChecked(_startupRegistryService.IsStartupEnabled());
            }
        };

        _trayIconService.ExitRequested += (_, _) =>
        {
            Dispatcher.Invoke(Shutdown);
        };
    }

    private void OnClipboardContentCaptured(CapturedClipboardContent content)
    {
        if (_historyManager is null || _activeWindowTracker is null)
        {
            return;
        }

        _activeWindowTracker.RefreshFromCurrentForeground();

        bool panelVisible = _sidePanelWindow is { IsVisible: true };

        if (content.ContentType == ClipContentType.Image && content.Image is not null)
        {
            _historyManager.AddOrPromoteImage(content.Image, loadThumbnailNow: panelVisible);
            if (panelVisible)
            {
                _sidePanelWindow!.NotifyItemCapturedSilently();
            }
            else
            {
                // Release temporary WIC / PNG encoder buffers right after background screenshot capture.
                _memoryTrimService?.ScheduleTrim(delayMs: 1200);
            }
        }
        else if (!string.IsNullOrWhiteSpace(content.Text))
        {
            _historyManager.AddOrPromoteText(content.Text, content.IsSensitive);
            if (panelVisible)
            {
                _sidePanelWindow!.NotifyItemCapturedSilently();
            }
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_clipboardService is not null)
        {
            _clipboardService.ContentCaptured -= OnClipboardContentCaptured;
        }

        _memoryTrimService?.Dispose();

        if (_sidePanelWindow is not null)
        {
            _sidePanelWindow.PrepareForShutdown();
            _sidePanelWindow.Close();
            _sidePanelWindow = null;
        }

        _sidePanelViewModel?.Dispose();
        _trayIconService?.Dispose();
        _hotkeyService?.Dispose();
        _clipboardService?.Dispose();
        _activeWindowTracker?.Dispose();
        _messageWindowHost?.Dispose();
        _storageService?.Dispose();

        if (_singleInstanceMutex is not null)
        {
            try
            {
                _singleInstanceMutex.ReleaseMutex();
            }
            catch (ApplicationException)
            {
                // Ignore if not owned on exit thread.
            }

            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
        }

        base.OnExit(e);
    }
}
