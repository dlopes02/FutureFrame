using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using FutureFrame.Core;
using Forms = System.Windows.Forms;

namespace FutureFrame.Services;

/// <summary>
/// System Tray icon and dark-styled context menu so FutureFrame stays accessible in the background
/// when closed via the window X button, keeping global hotkeys and Auto-Scale active.
/// </summary>
public sealed class TrayIconService : IDisposable
{
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    private sealed class DarkMenuColors : Forms.ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => Color.FromArgb(34, 39, 44);
        public override Color ImageMarginGradientBegin => Color.FromArgb(34, 39, 44);
        public override Color ImageMarginGradientMiddle => Color.FromArgb(34, 39, 44);
        public override Color ImageMarginGradientEnd => Color.FromArgb(34, 39, 44);
        public override Color MenuBorder => Color.FromArgb(74, 84, 93);
        public override Color MenuItemBorder => Color.FromArgb(255, 107, 107);
        public override Color MenuItemSelected => Color.FromArgb(74, 48, 52);
        public override Color MenuItemSelectedGradientBegin => Color.FromArgb(74, 48, 52);
        public override Color MenuItemSelectedGradientEnd => Color.FromArgb(74, 48, 52);
        public override Color SeparatorDark => Color.FromArgb(58, 66, 74);
        public override Color SeparatorLight => Color.FromArgb(58, 66, 74);
    }

    private readonly Forms.NotifyIcon _notifyIcon;
    private readonly Forms.ToolStripMenuItem _openItem;
    private readonly Forms.ToolStripMenuItem _toggleItem;
    private readonly Forms.ToolStripMenuItem _exitItem;
    private readonly Icon _idleIcon;
    private readonly Icon _activeIcon;
    private bool _isActive;
    private string? _activeTarget;
    private bool _balloonShown;
    private bool _disposed;

    public event Action? OpenRequested;
    public event Action? ToggleScalingRequested;
    public event Action? ExitRequested;

    public TrayIconService()
    {
        _idleIcon = CreateEmblemIcon(active: false);
        _activeIcon = CreateEmblemIcon(active: true);

        var menu = new Forms.ContextMenuStrip
        {
            Renderer = new Forms.ToolStripProfessionalRenderer(new DarkMenuColors()),
            ShowImageMargin = false,
            BackColor = Color.FromArgb(34, 39, 44),
            ForeColor = Color.FromArgb(255, 255, 255),
            Font = new Font("Segoe UI", 9.5f, FontStyle.Regular),
            Padding = new Forms.Padding(4),
        };

        _openItem = new Forms.ToolStripMenuItem(Localization.Get("TrayOpen"))
        {
            ForeColor = Color.FromArgb(255, 255, 255),
            Font = new Font("Segoe UI", 9.5f, FontStyle.Bold),
            Padding = new Forms.Padding(8, 4, 8, 4),
        };
        _openItem.Click += (_, _) => OpenRequested?.Invoke();

        _toggleItem = new Forms.ToolStripMenuItem(Localization.Get("TrayStartScaling"))
        {
            ForeColor = Color.FromArgb(255, 107, 107),
            Padding = new Forms.Padding(8, 4, 8, 4),
        };
        _toggleItem.Click += (_, _) => ToggleScalingRequested?.Invoke();

        _exitItem = new Forms.ToolStripMenuItem(Localization.Get("TrayExit"))
        {
            ForeColor = Color.FromArgb(255, 154, 150),
            Padding = new Forms.Padding(8, 4, 8, 4),
        };
        _exitItem.Click += (_, _) => ExitRequested?.Invoke();

        menu.Items.Add(_openItem);
        menu.Items.Add(_toggleItem);
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(_exitItem);

        _notifyIcon = new Forms.NotifyIcon
        {
            Icon = _idleIcon,
            Text = Localization.Get("TrayReady"),
            ContextMenuStrip = menu,
            Visible = true,
        };
        _notifyIcon.DoubleClick += (_, _) => OpenRequested?.Invoke();
        Localization.Instance.LanguageChanged += OnLanguageChanged;
    }

    private void OnLanguageChanged(string _)
    {
        if (_disposed) return;
        _openItem.Text = Localization.Get("TrayOpen");
        _exitItem.Text = Localization.Get("TrayExit");
        UpdateState(_isActive, _activeTarget);
    }

    public void UpdateState(bool isActive, string? activeTarget = null)
    {
        if (_disposed) return;

        _isActive = isActive;
        _activeTarget = activeTarget;
        _notifyIcon.Icon = isActive ? _activeIcon : _idleIcon;
        _toggleItem.Text = Localization.Get(isActive ? "TrayStopScaling" : "TrayStartScaling");
        _toggleItem.ForeColor = isActive ? Color.FromArgb(78, 205, 196) : Color.FromArgb(255, 107, 107);

        string tip = isActive && !string.IsNullOrWhiteSpace(activeTarget)
            ? Localization.Format("TrayActiveTarget", activeTarget)
            : Localization.Get(isActive ? "TrayActive" : "TrayBackground");
        _notifyIcon.Text = tip.Length > 63 ? tip[..63] : tip;
    }

    public void ShowMinimizedHintOnce()
    {
        if (_disposed || _balloonShown) return;
        _balloonShown = true;
        _notifyIcon.ShowBalloonTip(
            2500,
            "FutureFrame",
            Localization.Get("TrayBalloonText"),
            Forms.ToolTipIcon.Info);
    }

    private static Icon CreateEmblemIcon(bool active)
    {
        const int sz = 32;
        using var bmp = new Bitmap(sz, sz);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.Clear(Color.Transparent);

            Color primary = active ? Color.FromArgb(78, 205, 196) : Color.FromArgb(255, 107, 107);
            Color secondary = active ? Color.FromArgb(58, 154, 147) : Color.FromArgb(78, 205, 196);
            Color highlight = active ? Color.FromArgb(255, 255, 255) : Color.FromArgb(255, 255, 255);

            using var bgPath = RoundedRect(new RectangleF(1.5f, 1.5f, 29f, 29f), 7f);
            using var bgBrush = new LinearGradientBrush(new PointF(0, 0), new PointF(sz, sz),
                Color.FromArgb(29, 33, 37), Color.FromArgb(52, 59, 67));
            using var borderPen = new Pen(primary, 1.8f);
            g.FillPath(bgBrush, bgPath);
            g.DrawPath(borderPen, bgPath);

            // Back ghost frame (bottom-left)
            using var backPath = RoundedRect(new RectangleF(6f, 11f, 13f, 13f), 3f);
            using var backFill = new SolidBrush(Color.FromArgb(55, secondary));
            using var backPen = new Pen(Color.FromArgb(185, secondary), 1.4f);
            g.FillPath(backFill, backPath);
            g.DrawPath(backPen, backPath);

            // Front upscaled frame (top-right)
            using var frontPath = RoundedRect(new RectangleF(11f, 6.5f, 15f, 15f), 3.2f);
            using var frontFill = new SolidBrush(Color.FromArgb(95, primary));
            using var frontPen = new Pen(primary, 1.6f);
            g.FillPath(frontFill, frontPath);
            g.DrawPath(frontPen, frontPath);

            // Diagonal upscale arrow
            using var arrowPen = new Pen(highlight, 1.9f)
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round,
                LineJoin = LineJoin.Round,
            };
            g.DrawLine(arrowPen, 14.5f, 18f, 22f, 10.5f);
            g.DrawLines(arrowPen, [new PointF(17.5f, 10.2f), new PointF(22.2f, 10.2f), new PointF(22.2f, 14.9f)]);
        }

        IntPtr hIcon = bmp.GetHicon();
        try
        {
            using var temp = Icon.FromHandle(hIcon);
            return (Icon)temp.Clone();
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }

    private static GraphicsPath RoundedRect(RectangleF bounds, float radius)
    {
        float d = radius * 2f;
        var path = new GraphicsPath();
        path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Localization.Instance.LanguageChanged -= OnLanguageChanged;
        _notifyIcon.Visible = false;
        _notifyIcon.ContextMenuStrip?.Dispose();
        _notifyIcon.Dispose();
        _idleIcon.Dispose();
        _activeIcon.Dispose();
    }
}
