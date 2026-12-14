using System;
using ClipSidePanel.Interop;
using Drawing = System.Drawing;
using Drawing2D = System.Drawing.Drawing2D;
using Forms = System.Windows.Forms;

namespace ClipSidePanel.Services;

/// <summary>
/// Manages the Windows notification area (system tray) icon and its dark-styled context menu.
/// </summary>
internal sealed class TrayIconService : IDisposable
{
    private readonly Forms.NotifyIcon _notifyIcon;
    private readonly Forms.ContextMenuStrip _contextMenu;
    private readonly Forms.ToolStripMenuItem _pauseMenuItem;
    private readonly Forms.ToolStripMenuItem _startupMenuItem;
    private readonly Drawing.Icon _activeIcon;
    private readonly Drawing.Icon _pausedIcon;
    private bool _disposed;

    public event EventHandler? OpenRequested;
    public event EventHandler<bool>? PauseCaptureToggled;
    public event EventHandler<bool>? StartupToggled;
    public event EventHandler? ExitRequested;

    public TrayIconService(bool initialStartupEnabled, bool initialPaused = false)
    {
        _activeIcon = CreateClipboardIcon(isPaused: false);
        _pausedIcon = CreateClipboardIcon(isPaused: true);

        _contextMenu = new Forms.ContextMenuStrip
        {
            ShowImageMargin = false,
            ShowCheckMargin = true,
            BackColor = Drawing.Color.FromArgb(24, 24, 27),
            ForeColor = Drawing.Color.FromArgb(250, 250, 250),
            Renderer = new Forms.ToolStripProfessionalRenderer(new DarkTrayColorTable())
        };

        var openMenuItem = new Forms.ToolStripMenuItem("Ouvrir (Ctrl+Shift+V)")
        {
            ForeColor = Drawing.Color.FromArgb(250, 250, 250)
        };
        openMenuItem.Click += (_, _) => OpenRequested?.Invoke(this, EventArgs.Empty);

        _pauseMenuItem = new Forms.ToolStripMenuItem("Pause de la capture")
        {
            CheckOnClick = true,
            Checked = initialPaused,
            ForeColor = Drawing.Color.FromArgb(250, 250, 250)
        };
        _pauseMenuItem.CheckedChanged += (_, _) =>
        {
            UpdatePausedVisualState(_pauseMenuItem.Checked);
            PauseCaptureToggled?.Invoke(this, _pauseMenuItem.Checked);
        };

        _startupMenuItem = new Forms.ToolStripMenuItem("Lancer au démarrage de Windows")
        {
            CheckOnClick = true,
            Checked = initialStartupEnabled,
            ForeColor = Drawing.Color.FromArgb(250, 250, 250)
        };
        _startupMenuItem.CheckedChanged += (_, _) =>
        {
            StartupToggled?.Invoke(this, _startupMenuItem.Checked);
        };

        var exitMenuItem = new Forms.ToolStripMenuItem("Quitter")
        {
            ForeColor = Drawing.Color.FromArgb(248, 113, 113)
        };
        exitMenuItem.Click += (_, _) => ExitRequested?.Invoke(this, EventArgs.Empty);

        _contextMenu.Items.Add(openMenuItem);
        _contextMenu.Items.Add(new Forms.ToolStripSeparator());
        _contextMenu.Items.Add(_pauseMenuItem);
        _contextMenu.Items.Add(_startupMenuItem);
        _contextMenu.Items.Add(new Forms.ToolStripSeparator());
        _contextMenu.Items.Add(exitMenuItem);

        _notifyIcon = new Forms.NotifyIcon
        {
            Icon = initialPaused ? _pausedIcon : _activeIcon,
            Text = initialPaused ? "ClipSidePanel — Capture en pause" : "ClipSidePanel (Ctrl+Shift+V)",
            ContextMenuStrip = _contextMenu,
            Visible = true
        };

        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left)
            {
                OpenRequested?.Invoke(this, EventArgs.Empty);
            }
        };
    }

    public void SetPausedState(bool isPaused)
    {
        if (_disposed)
        {
            return;
        }

        if (_pauseMenuItem.Checked != isPaused)
        {
            _pauseMenuItem.Checked = isPaused;
        }
        else
        {
            UpdatePausedVisualState(isPaused);
        }
    }

    public void SetStartupChecked(bool isEnabled)
    {
        if (_disposed)
        {
            return;
        }

        _startupMenuItem.Checked = isEnabled;
    }

    private void UpdatePausedVisualState(bool isPaused)
    {
        if (_disposed)
        {
            return;
        }

        _notifyIcon.Icon = isPaused ? _pausedIcon : _activeIcon;
        _notifyIcon.Text = isPaused
            ? "ClipSidePanel — Capture en pause"
            : "ClipSidePanel (Ctrl+Shift+V)";
    }

    private static Drawing.Icon CreateClipboardIcon(bool isPaused)
    {
        const int size = 32;
        using var bitmap = new Drawing.Bitmap(size, size);
        using (Drawing.Graphics g = Drawing.Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = Drawing2D.SmoothingMode.AntiAlias;
            g.Clear(Drawing.Color.Transparent);

            // Clipboard board body
            using Drawing2D.GraphicsPath boardPath = CreateRoundedRectangle(new Drawing.RectangleF(4, 6, 24, 24), 4.5f);
            using var boardFill = new Drawing.SolidBrush(Drawing.Color.FromArgb(39, 39, 42));
            using var boardBorder = new Drawing.Pen(Drawing.Color.FromArgb(161, 161, 170), 1.8f);
            g.FillPath(boardFill, boardPath);
            g.DrawPath(boardBorder, boardPath);

            // Top clipboard clasp
            using Drawing2D.GraphicsPath clipPath = CreateRoundedRectangle(new Drawing.RectangleF(10, 2.5f, 12, 6), 2.5f);
            using var clipFill = new Drawing.SolidBrush(
                isPaused
                    ? Drawing.Color.FromArgb(245, 158, 11)
                    : Drawing.Color.FromArgb(129, 140, 248));
            g.FillPath(clipFill, clipPath);

            // Subtle content lines
            using var linePen = new Drawing.Pen(Drawing.Color.FromArgb(228, 228, 231), 2.0f)
            {
                StartCap = Drawing2D.LineCap.Round,
                EndCap = Drawing2D.LineCap.Round
            };
            g.DrawLine(linePen, 9.5f, 14.5f, 22.5f, 14.5f);
            g.DrawLine(linePen, 9.5f, 19.5f, 20.0f, 19.5f);
            g.DrawLine(linePen, 9.5f, 24.5f, 16.5f, 24.5f);

            if (isPaused)
            {
                using var badgeBg = new Drawing.SolidBrush(Drawing.Color.FromArgb(24, 24, 27));
                using var badgeFill = new Drawing.SolidBrush(Drawing.Color.FromArgb(245, 158, 11));
                g.FillEllipse(badgeBg, 18.5f, 18.5f, 12.5f, 12.5f);
                g.FillEllipse(badgeFill, 20.5f, 20.5f, 8.5f, 8.5f);
            }
        }

        IntPtr hIcon = bitmap.GetHicon();
        try
        {
            using Drawing.Icon tempIcon = Drawing.Icon.FromHandle(hIcon);
            return (Drawing.Icon)tempIcon.Clone();
        }
        finally
        {
            NativeMethods.DestroyIcon(hIcon);
        }
    }

    private static Drawing2D.GraphicsPath CreateRoundedRectangle(Drawing.RectangleF rect, float radius)
    {
        float diameter = radius * 2f;
        var path = new Drawing2D.GraphicsPath();
        path.AddArc(rect.X, rect.Y, diameter, diameter, 180, 90);
        path.AddArc(rect.Right - diameter, rect.Y, diameter, diameter, 270, 90);
        path.AddArc(rect.Right - diameter, rect.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(rect.X, rect.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _contextMenu.Dispose();
        _activeIcon.Dispose();
        _pausedIcon.Dispose();
    }

    private sealed class DarkTrayColorTable : Forms.ProfessionalColorTable
    {
        private static readonly Drawing.Color Bg = Drawing.Color.FromArgb(24, 24, 27);
        private static readonly Drawing.Color Hover = Drawing.Color.FromArgb(39, 39, 42);
        private static readonly Drawing.Color Border = Drawing.Color.FromArgb(63, 63, 70);
        private static readonly Drawing.Color Accent = Drawing.Color.FromArgb(99, 102, 241);

        public override Drawing.Color ToolStripDropDownBackground => Bg;
        public override Drawing.Color MenuBorder => Border;
        public override Drawing.Color MenuItemBorder => Border;
        public override Drawing.Color MenuItemSelected => Hover;
        public override Drawing.Color MenuItemSelectedGradientBegin => Hover;
        public override Drawing.Color MenuItemSelectedGradientEnd => Hover;
        public override Drawing.Color ImageMarginGradientBegin => Bg;
        public override Drawing.Color ImageMarginGradientMiddle => Bg;
        public override Drawing.Color ImageMarginGradientEnd => Bg;
        public override Drawing.Color SeparatorDark => Border;
        public override Drawing.Color SeparatorLight => Bg;
        public override Drawing.Color CheckBackground => Accent;
        public override Drawing.Color CheckSelectedBackground => Accent;
        public override Drawing.Color CheckPressedBackground => Accent;
    }
}
