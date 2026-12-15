using System;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using ClipSidePanel.Interop;
using ClipSidePanel.Models;
using ClipSidePanel.Services;
using ClipSidePanel.UI.ViewModels;

namespace ClipSidePanel.UI;

public partial class SidePanelWindow : Window
{
    private enum PanelDisplayMode
    {
        Hidden,
        AutoPopup,
        ManualLocked
    }

    private static readonly TimeSpan SlideDuration = TimeSpan.FromMilliseconds(150);
    private static readonly TimeSpan AutoHideInitialDelay = TimeSpan.FromSeconds(3.0);
    private static readonly TimeSpan AutoHideLeaveDelay = TimeSpan.FromSeconds(1.5);
    private static readonly TimeSpan RelativeTimeRefreshInterval = TimeSpan.FromSeconds(30.0);

    private readonly SidePanelViewModel _viewModel;
    private readonly ScreenPositionService _screenPositionService;
    private readonly ActiveWindowTracker _activeWindowTracker;
    private readonly MemoryTrimService _memoryTrimService;

    private readonly DispatcherTimer _autoHideTimer;
    private readonly DispatcherTimer _relativeTimeTimer;

    private IntPtr _hwnd;
    private HwndSource? _hwndSource;
    private PanelDisplayMode _displayMode = PanelDisplayMode.Hidden;
    private bool _isAnimatingOut;
    private int _animationGeneration;
    private bool _isClosingForShutdown;
    private bool _hasCustomPosition;
    private System.Windows.Controls.ScrollViewer? _historyScrollViewer;

    internal SidePanelWindow(
        SidePanelViewModel viewModel,
        ScreenPositionService screenPositionService,
        ActiveWindowTracker activeWindowTracker,
        MemoryTrimService memoryTrimService)
    {
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        _screenPositionService = screenPositionService ?? throw new ArgumentNullException(nameof(screenPositionService));
        _activeWindowTracker = activeWindowTracker ?? throw new ArgumentNullException(nameof(activeWindowTracker));
        _memoryTrimService = memoryTrimService ?? throw new ArgumentNullException(nameof(memoryTrimService));

        InitializeComponent();
        DataContext = _viewModel;

        _viewModel.PanelPinnedChanged += OnPanelPinnedChanged;

        _autoHideTimer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher);
        _autoHideTimer.Tick += OnAutoHideTimerTick;

        _relativeTimeTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = RelativeTimeRefreshInterval
        };
        _relativeTimeTimer.Tick += (_, _) => _viewModel.RefreshRelativeTimestamps();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        _hwnd = new WindowInteropHelper(this).Handle;
        ApplyNoActivateToolWindowStyles(_hwnd);

        _hwndSource = HwndSource.FromHwnd(_hwnd);
        _hwndSource?.AddHook(WndProc);
    }

    private static void ApplyNoActivateToolWindowStyles(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        long exStyle = NativeMethods.GetWindowLongPtr(hwnd, NativeConstants.GWL_EXSTYLE).ToInt64();
        exStyle |= NativeConstants.WS_EX_NOACTIVATE | NativeConstants.WS_EX_TOOLWINDOW | NativeConstants.WS_EX_TOPMOST;
        NativeMethods.SetWindowLongPtr(hwnd, NativeConstants.GWL_EXSTYLE, new IntPtr(exStyle));

        NativeMethods.SetWindowPos(
            hwnd,
            NativeConstants.HWND_TOPMOST,
            0,
            0,
            0,
            0,
            NativeConstants.SWP_NOMOVE
            | NativeConstants.SWP_NOSIZE
            | NativeConstants.SWP_NOZORDER
            | NativeConstants.SWP_NOACTIVATE
            | NativeConstants.SWP_FRAMECHANGED);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeConstants.WM_MOUSEACTIVATE)
        {
            // Strict focus protection: clicking cards or toolbar icons never steals focus.
            // Explicit keyboard input into SearchBox activates intentionally via SetForegroundWindow.
            handled = true;
            return new IntPtr(NativeConstants.MA_NOACTIVATE);
        }

        return IntPtr.Zero;
    }

    /// <summary>
    /// Refreshes the list silently when new clipboard content is captured without popping open the window.
    /// </summary>
    public void NotifyItemCapturedSilently()
    {
        if (!IsVisible || _isAnimatingOut)
        {
            return;
        }

        _viewModel.RefreshRelativeTimestamps();
        ScrollHistoryToTop();
    }

    /// <summary>
    /// Triggered automatically on Ctrl + C when auto-popup is used: slides in for 3s without stealing focus.
    /// </summary>
    public void ShowAutoPopup()
    {
        _viewModel.RefreshRelativeTimestamps();
        ScrollHistoryToTop();

        if (_displayMode == PanelDisplayMode.ManualLocked || _viewModel.IsPanelPinned)
        {
            if (!IsVisible || _isAnimatingOut)
            {
                PresentPanel(activate: false);
            }

            return;
        }

        _displayMode = PanelDisplayMode.AutoPopup;
        PresentPanel(activate: false);

        if (!SlideContainer.IsMouseOver && !SearchBox.IsKeyboardFocusWithin)
        {
            RestartAutoHideTimer(AutoHideInitialDelay);
        }
        else
        {
            _autoHideTimer.Stop();
        }
    }

    /// <summary>
    /// Triggered by global Ctrl + Shift + V hotkey: toggles locked-open panel.
    /// </summary>
    public void ToggleManualLock()
    {
        if (IsVisible && !_isAnimatingOut &&
            (_displayMode == PanelDisplayMode.ManualLocked || _viewModel.IsPanelPinned))
        {
            HideWithAnimation();
            return;
        }

        OpenManualLock();
    }

    /// <summary>
    /// Opens the panel locked until outside click or Escape (Ctrl + Shift + V or tray Open).
    /// </summary>
    public void OpenManualLock()
    {
        _activeWindowTracker.RefreshFromCurrentForeground();
        _viewModel.RefreshRelativeTimestamps();
        ScrollHistoryToTop();

        _autoHideTimer.Stop();
        _displayMode = PanelDisplayMode.ManualLocked;
        PresentPanel(activate: true);
    }

    public void HideWithAnimation(bool immediate = false)
    {
        _autoHideTimer.Stop();
        _relativeTimeTimer.Stop();
        _displayMode = PanelDisplayMode.Hidden;

        if (!IsVisible)
        {
            _isAnimatingOut = false;
            ClearSearchQuietly();
            return;
        }

        int token = ++_animationGeneration;
        bool useCustomFloatingPosition = _hasCustomPosition;

        if (immediate)
        {
            _isAnimatingOut = false;
            SlideTransform.BeginAnimation(TranslateTransform.XProperty, null);
            SlideTransform.X = useCustomFloatingPosition ? 0.0 : ScreenPositionService.TotalLogicalWidth;
            PanelRoot.BeginAnimation(OpacityProperty, null);
            PanelRoot.Opacity = 0.0;
            Hide();
            if (!_viewModel.IsPanelPinned)
            {
                _hasCustomPosition = false;
            }

            ClearSearchQuietly();
            return;
        }

        _isAnimatingOut = true;

        var fadeOut = new DoubleAnimation
        {
            To = 0.0,
            Duration = TimeSpan.FromMilliseconds(130),
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn }
        };

        if (useCustomFloatingPosition)
        {
            fadeOut.Completed += (_, _) =>
            {
                if (token != _animationGeneration || !_isAnimatingOut)
                {
                    return;
                }

                _isAnimatingOut = false;
                Hide();
                if (!_viewModel.IsPanelPinned)
                {
                    _hasCustomPosition = false;
                }

                ClearSearchQuietly();
            };

            PanelRoot.BeginAnimation(OpacityProperty, fadeOut);
            return;
        }

        var slideOut = new DoubleAnimation
        {
            To = ScreenPositionService.TotalLogicalWidth,
            Duration = SlideDuration,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
        };

        slideOut.Completed += (_, _) =>
        {
            if (token != _animationGeneration || !_isAnimatingOut)
            {
                return;
            }

            _isAnimatingOut = false;
            Hide();
            if (!_viewModel.IsPanelPinned)
            {
                _hasCustomPosition = false;
            }

            ClearSearchQuietly();
        };

        SlideTransform.BeginAnimation(TranslateTransform.XProperty, slideOut);
        PanelRoot.BeginAnimation(OpacityProperty, fadeOut);
    }

    public void PrepareForShutdown()
    {
        _isClosingForShutdown = true;
        _autoHideTimer.Stop();
        _autoHideTimer.Tick -= OnAutoHideTimerTick;
        _relativeTimeTimer.Stop();
        _viewModel.PanelPinnedChanged -= OnPanelPinnedChanged;

        if (_hwndSource is not null)
        {
            _hwndSource.RemoveHook(WndProc);
            _hwndSource = null;
        }
    }

    private void ScrollHistoryToTop()
    {
        _historyScrollViewer ??= FindVisualDescendant<System.Windows.Controls.ScrollViewer>(HistoryItemsControl);
        _historyScrollViewer?.ScrollToTop();
    }

    private static T? FindVisualDescendant<T>(DependencyObject parent) where T : DependencyObject
    {
        int childCount = VisualTreeHelper.GetChildrenCount(parent);
        for (int i = 0; i < childCount; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, i);
            if (child is T typed)
            {
                return typed;
            }

            T? found = FindVisualDescendant<T>(child);
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }

    private void PresentPanel(bool activate)
    {
        _memoryTrimService.CancelScheduledTrim();
        _viewModel.EnsureThumbnailsLoaded();

        bool wasHidden = !IsVisible;
        bool keepCustomPosition = _viewModel.IsPanelPinned && _hasCustomPosition;

        if (wasHidden)
        {
            SlideTransform.BeginAnimation(TranslateTransform.XProperty, null);
            SlideTransform.X = keepCustomPosition ? 0.0 : ScreenPositionService.TotalLogicalWidth;
            PanelRoot.BeginAnimation(OpacityProperty, null);
            PanelRoot.Opacity = 0.0;

            if (!keepCustomPosition)
            {
                _screenPositionService.PositionWindowOnCursorScreen(this);
            }

            ShowActivated = false;
            Show();

            // After first Show(), OnSourceInitialized has created _hwnd; apply styles and bounds.
            if (_hwnd != IntPtr.Zero)
            {
                ApplyNoActivateToolWindowStyles(_hwnd);
                if (!keepCustomPosition)
                {
                    _screenPositionService.PositionWindowOnCursorScreen(this);
                }

                if (!activate)
                {
                    NativeMethods.ShowWindow(_hwnd, NativeConstants.SW_SHOWNOACTIVATE);
                }
            }
        }
        else if (!keepCustomPosition)
        {
            _screenPositionService.PositionWindowOnCursorScreen(this);
        }

        AnimateSlideIn();

        if (!_relativeTimeTimer.IsEnabled)
        {
            _relativeTimeTimer.Start();
        }

        if (activate && _hwnd != IntPtr.Zero)
        {
            NativeMethods.SetForegroundWindow(_hwnd);
            Focus();
        }
    }

    private void AnimateSlideIn()
    {
        _animationGeneration++;
        _isAnimatingOut = false;

        var slideIn = new DoubleAnimation
        {
            To = 0.0,
            Duration = SlideDuration,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };

        var fadeIn = new DoubleAnimation
        {
            To = 1.0,
            Duration = TimeSpan.FromMilliseconds(120),
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
        };

        SlideTransform.BeginAnimation(TranslateTransform.XProperty, slideIn);
        PanelRoot.BeginAnimation(OpacityProperty, fadeIn);
    }

    private void RestartAutoHideTimer(TimeSpan interval)
    {
        _autoHideTimer.Stop();
        _autoHideTimer.Interval = interval;
        _autoHideTimer.Start();
    }

    private void OnAutoHideTimerTick(object? sender, EventArgs e)
    {
        _autoHideTimer.Stop();

        if (_viewModel.IsPanelPinned ||
            _displayMode != PanelDisplayMode.AutoPopup ||
            SlideContainer.IsMouseOver ||
            SearchBox.IsKeyboardFocusWithin)
        {
            return;
        }

        HideWithAnimation();
    }

    private void OnPanelPinnedChanged(object? sender, bool isPinned)
    {
        if (isPinned)
        {
            _autoHideTimer.Stop();
            return;
        }

        if (!IsVisible || _isAnimatingOut)
        {
            _hasCustomPosition = false;
            return;
        }

        // After pasting or interacting with another app while pinned, this window is inactive
        // (due to WS_EX_NOACTIVATE). Activate it on unpin so clicking outside or pressing Escape
        // reliably triggers deactivation/dismissal; fall back to AutoPopup if activation is denied.
        if (!IsActive && _hwnd != IntPtr.Zero)
        {
            _activeWindowTracker.RefreshFromCurrentForeground();
            bool activated = NativeMethods.SetForegroundWindow(_hwnd);
            if (!activated && NativeMethods.GetForegroundWindow() != _hwnd)
            {
                _displayMode = PanelDisplayMode.AutoPopup;
            }
        }

        if (_displayMode == PanelDisplayMode.AutoPopup &&
            !SlideContainer.IsMouseOver &&
            !SearchBox.IsKeyboardFocusWithin)
        {
            RestartAutoHideTimer(AutoHideLeaveDelay);
        }
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!_viewModel.IsPanelPinned || e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }

        if (e.OriginalSource is DependencyObject source &&
            (HasAncestor<ButtonBase>(source) || HasAncestor<TextBoxBase>(source)))
        {
            return;
        }

        double previousLeft = Left;
        double previousTop = Top;

        try
        {
            DragMove();
        }
        catch (InvalidOperationException)
        {
            return;
        }

        if (Math.Abs(Left - previousLeft) > 0.5 || Math.Abs(Top - previousTop) > 0.5)
        {
            _hasCustomPosition = true;
        }
    }

    private void PanelRoot_MouseEnter(object sender, MouseEventArgs e)
    {
        _autoHideTimer.Stop();

        if (_isAnimatingOut)
        {
            if (_displayMode == PanelDisplayMode.Hidden)
            {
                _displayMode = PanelDisplayMode.AutoPopup;
            }

            AnimateSlideIn();
        }
    }

    private void PanelRoot_MouseLeave(object sender, MouseEventArgs e)
    {
        if (_displayMode == PanelDisplayMode.AutoPopup &&
            !_viewModel.IsPanelPinned &&
            !SearchBox.IsKeyboardFocusWithin &&
            IsVisible &&
            !_isAnimatingOut)
        {
            RestartAutoHideTimer(AutoHideLeaveDelay);
        }
    }

    private void SearchBox_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // Preserve the external foreground window before explicitly activating for keyboard search.
        _activeWindowTracker.RefreshFromCurrentForeground();
        _autoHideTimer.Stop();

        if (!IsActive && _hwnd != IntPtr.Zero)
        {
            NativeMethods.SetForegroundWindow(_hwnd);
        }

        if (!SearchBox.IsKeyboardFocusWithin)
        {
            SearchBox.Focus();
        }
    }

    private void SearchBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (_displayMode == PanelDisplayMode.AutoPopup &&
            !_viewModel.IsPanelPinned &&
            !SlideContainer.IsMouseOver &&
            IsVisible &&
            !_isAnimatingOut)
        {
            RestartAutoHideTimer(AutoHideLeaveDelay);
        }
    }

    private void Window_Deactivated(object? sender, EventArgs e)
    {
        if (_viewModel.IsPanelPinned || !IsVisible || _isAnimatingOut)
        {
            return;
        }

        // Hide when clicking outside the panel while in manual locked mode or after activating SearchBox.
        if (_displayMode == PanelDisplayMode.ManualLocked || _displayMode == PanelDisplayMode.AutoPopup)
        {
            HideWithAnimation();
        }
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            HideWithAnimation();
            return;
        }

        if (e.Key == Key.Enter && SearchBox.IsKeyboardFocusWithin)
        {
            ClipItemViewModel? first = _viewModel.GetFirstVisibleItem();
            if (first is not null)
            {
                e.Handled = true;
                ExecuteSmartPaste(first);
            }
        }
    }

    private void SpoilerBlock_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ClipItemViewModel item } && item.IsMaskedSpoiler)
        {
            item.IsRevealed = true;
            e.Handled = true;
        }
    }

    private void Card_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        // Ignore clicks originating from the card's Reveal, Pin, or Delete buttons.
        if (e.OriginalSource is DependencyObject source && HasAncestor<ButtonBase>(source))
        {
            return;
        }

        if (sender is FrameworkElement { DataContext: ClipItemViewModel item })
        {
            e.Handled = true;
            ExecuteSmartPaste(item);
        }
    }

    private void ExecuteSmartPaste(ClipItemViewModel item)
    {
        _ = _viewModel.PasteItemAsync(item, hidePanelAction: () =>
        {
            if (!_viewModel.IsPanelPinned)
            {
                HideWithAnimation(immediate: true);
            }
        });
    }

    private void ClearSearchQuietly()
    {
        if (!string.IsNullOrEmpty(_viewModel.SearchQuery))
        {
            _viewModel.SearchQuery = string.Empty;
        }

        _viewModel.MaskAllSensitiveItems();
        _memoryTrimService.ScheduleTrim(delayMs: 1200);
    }

    private static bool HasAncestor<T>(DependencyObject element) where T : DependencyObject
    {
        DependencyObject? current = element;
        while (current is not null)
        {
            if (current is T)
            {
                return true;
            }

            current = current is Visual
                ? VisualTreeHelper.GetParent(current)
                : LogicalTreeHelper.GetParent(current);
        }

        return false;
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (!_isClosingForShutdown)
        {
            e.Cancel = true;
            HideWithAnimation();
            return;
        }

        base.OnClosing(e);
    }
}
