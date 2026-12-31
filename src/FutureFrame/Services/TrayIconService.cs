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
        public override Color ToolStripDropDownBackground => Color.FromArgb(11, 19, 18);
        public override Color ImageMarginGradientBegin => Color.FromArgb(11, 19, 18);
        public override Color ImageMarginGradientMiddle => Color.FromArgb(11, 19, 18);
        public override Color ImageMarginGradientEnd => Color.FromArgb(11, 19, 18);
        public override Color MenuBorder => Color.FromArgb(48, 97, 93);
        public override Color MenuItemBorder => Color.FromArgb(235, 192, 77);
        public override Color MenuItemSelected => Color.FromArgb(66, 63, 34);
        public override Color MenuItemSelectedGradientBegin => Color.FromArgb(66, 63, 34);
        public override Color MenuItemSelectedGradientEnd => Color.FromArgb(66, 63, 34);
        public override Color SeparatorDark => Color.FromArgb(43, 86, 82);
        public override Color SeparatorLight => Color.FromArgb(43, 86, 82);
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
            BackColor = Color.FromArgb(11, 19, 18),
            ForeColor = Color.FromArgb(243, 247, 245),
            Font = new Font("Segoe UI", 9.5f, FontStyle.Regular),
            Padding = new Forms.Padding(4),
        };

        _openItem = new Forms.ToolStripMenuItem(Localization.Get("TrayOpen"))
        {
            ForeColor = Color.FromArgb(243, 247, 245),
            Font = new Font("Segoe UI", 9.5f, FontStyle.Bold),
            Padding = new Forms.Padding(8, 4, 8, 4),
        };
        _openItem.Click += (_, _) => OpenRequested?.Invoke();

        _toggleItem = new Forms.ToolStripMenuItem(Localization.Get("TrayStartScaling"))
        {
            ForeColor = Color.FromArgb(235, 192, 77),
            Padding = new Forms.Padding(8, 4, 8, 4),
        };
        _toggleItem.Click += (_, _) => ToggleScalingRequested?.Invoke();

        _exitItem = new Forms.ToolStripMenuItem(Localization.Get("TrayExit"))
        {
            ForeColor = Color.FromArgb(240, 138, 142),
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
        _toggleItem.ForeColor = isActive ? Color.FromArgb(127, 216, 180) : Color.FromArgb(235, 192, 77);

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

    /// <summary>Visible front edge of a frame lying under another one; <paramref name="y"/> is its side corner.</summary>
    private static void FillFrameEdge(Graphics g, Brush side, Brush top, float y)
    {
        PointF left = new(8f, y), notchLeft = new(19f, y - 5.5f), notch = new(50f, y + 10f);
        PointF notchRight = new(81f, y - 5.5f), right = new(92f, y);
        g.FillPolygon(side,
        [
            left, notchLeft, notch, notchRight, right,
            new PointF(92f, y + 6f), new PointF(50f, y + 27f), new PointF(8f, y + 6f),
        ]);
        g.FillPolygon(top, [left, notchLeft, notch, notchRight, right, new PointF(50f, y + 21f)]);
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

            // Stacked frames, same emblem as FutureFrame.ico; gold and mint swap while a session is active
            using var gold = new SolidBrush(Color.FromArgb(235, 192, 77));
            using var goldSide = new SolidBrush(Color.FromArgb(201, 154, 46));
            using var mint = new SolidBrush(Color.FromArgb(127, 216, 180));
            using var mintSide = new SolidBrush(Color.FromArgb(79, 168, 134));
            var (outer, outerSide) = active ? (mint, mintSide) : (gold, goldSide);
            var (middle, middleSide) = active ? (gold, goldSide) : (mint, mintSide);

            g.ScaleTransform(sz / 92f, sz / 92f);
            g.TranslateTransform(-4f, -5f);
            FillFrameEdge(g, outerSide, outer, 69f);
            FillFrameEdge(g, middleSide, middle, 48f);
            g.FillPolygon(outerSide,
            [
                new PointF(50f, 6f), new PointF(92f, 27f), new PointF(92f, 33f),
                new PointF(50f, 54f), new PointF(8f, 33f), new PointF(8f, 27f),
            ]);
            g.FillPolygon(outer, [new PointF(50f, 6f), new PointF(92f, 27f), new PointF(50f, 48f), new PointF(8f, 27f)]);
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
