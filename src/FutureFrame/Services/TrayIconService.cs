using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using Forms = System.Windows.Forms;

namespace FutureFrame.Services;

/// <summary>
/// System Tray icon and context menu so FutureFrame can stay running in the background
/// when closed with the window X button, keeping global hotkeys and Auto-Scale active.
/// </summary>
public sealed class TrayIconService : IDisposable
{
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    private readonly Forms.NotifyIcon _notifyIcon;
    private readonly Forms.ToolStripMenuItem _toggleItem;
    private readonly Icon _idleIcon;
    private readonly Icon _activeIcon;
    private bool _balloonShown;
    private bool _disposed;

    public event Action? OpenRequested;
    public event Action? ToggleScalingRequested;
    public event Action? ExitRequested;

    public TrayIconService()
    {
        _idleIcon = CreateAppIcon(active: false);
        _activeIcon = CreateAppIcon(active: true);

        var menu = new Forms.ContextMenuStrip();
        var openItem = new Forms.ToolStripMenuItem("Abrir FutureFrame");
        openItem.Font = new Font(openItem.Font, FontStyle.Bold);
        openItem.Click += (_, _) => OpenRequested?.Invoke();

        _toggleItem = new Forms.ToolStripMenuItem("Iniciar Escalonamento");
        _toggleItem.Click += (_, _) => ToggleScalingRequested?.Invoke();

        var exitItem = new Forms.ToolStripMenuItem("Sair do FutureFrame");
        exitItem.Click += (_, _) => ExitRequested?.Invoke();

        menu.Items.Add(openItem);
        menu.Items.Add(_toggleItem);
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(exitItem);

        _notifyIcon = new Forms.NotifyIcon
        {
            Icon = _idleIcon,
            Text = "FutureFrame — Pronto",
            ContextMenuStrip = menu,
            Visible = true,
        };
        _notifyIcon.DoubleClick += (_, _) => OpenRequested?.Invoke();
    }

    public void UpdateState(bool isActive, string? activeTarget = null)
    {
        if (_disposed) return;

        _notifyIcon.Icon = isActive ? _activeIcon : _idleIcon;
        _toggleItem.Text = isActive ? "Parar Escalonamento" : "Iniciar Escalonamento";

        string tip = isActive && !string.IsNullOrWhiteSpace(activeTarget)
            ? $"FutureFrame — Ativo: {activeTarget}"
            : (isActive ? "FutureFrame — Escalonamento Ativo" : "FutureFrame — Em segundo plano");
        // NotifyIcon.Text is capped at 63 characters in Win32.
        _notifyIcon.Text = tip.Length > 63 ? tip[..63] : tip;
    }

    public void ShowMinimizedHintOnce()
    {
        if (_disposed || _balloonShown) return;
        _balloonShown = true;
        _notifyIcon.ShowBalloonTip(
            2500,
            "FutureFrame",
            "A app continua ativa junto ao relógio (atalho global e Auto-Scale ligados). Clica com o botão direito no ícone para sair.",
            Forms.ToolTipIcon.Info);
    }

    private static Icon CreateAppIcon(bool active)
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);

            using var bgBrush = new SolidBrush(Color.FromArgb(14, 22, 36));
            using var borderPen = new Pen(active ? Color.FromArgb(34, 197, 94) : Color.FromArgb(56, 189, 248), 2.2f);
            using var path = RoundedRect(new Rectangle(2, 2, 28, 28), 7);
            g.FillPath(bgBrush, path);
            g.DrawPath(borderPen, path);

            using var font = new Font("Segoe UI", 11.5f, FontStyle.Bold, GraphicsUnit.Point);
            using var textBrush = new SolidBrush(active ? Color.FromArgb(74, 222, 128) : Color.FromArgb(56, 189, 248));
            using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.DrawString("FF", font, textBrush, new RectangleF(1, 2, 30, 29), sf);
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

    private static GraphicsPath RoundedRect(Rectangle bounds, int radius)
    {
        int d = radius * 2;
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
        _notifyIcon.Visible = false;
        _notifyIcon.ContextMenuStrip?.Dispose();
        _notifyIcon.Dispose();
        _idleIcon.Dispose();
        _activeIcon.Dispose();
    }
}
