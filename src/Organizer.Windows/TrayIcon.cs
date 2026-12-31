using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace Organizer.Windows;

public sealed class TrayIcon : IDisposable
{
    private readonly System.Windows.Forms.NotifyIcon _icon;
    private readonly System.Drawing.Icon? _applicationIcon;
    private readonly Font _menuFont;

    public TrayIcon(Action createPanel, Func<bool> startupEnabled, Action<bool> startupChanged, Action restore, Action quit,
        Action? openInbox = null, Action? sweepInbox = null, Action? smartPartition = null)
    {
        _menuFont = new Font("Microsoft YaHei UI", 9.5f);
        var menu = new System.Windows.Forms.ContextMenuStrip
        {
            Font = _menuFont,
            Renderer = new DarkTrayMenuRenderer(),
            BackColor = Color.FromArgb(32, 34, 39),
            ForeColor = Color.FromArgb(240, 242, 246),
            Padding = new Padding(4, 5, 4, 5),
            ShowImageMargin = false,
            ShowCheckMargin = true,
            DropShadowEnabled = true,
        };
        menu.Opened += (_, _) => TryRoundWindowCorners(menu.Handle);

        void AddItem(string text, Action action, bool danger = false)
        {
            var item = new System.Windows.Forms.ToolStripMenuItem(text)
            {
                ForeColor = danger ? Color.FromArgb(242, 160, 160) : Color.FromArgb(240, 242, 246),
                Padding = new Padding(4, 5, 14, 5),
                Tag = danger ? "Danger" : null,
            };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }

        AddItem("新建分区", createPanel);
        if (smartPartition is not null) AddItem("智能划分桌面", smartPartition);
        if (openInbox is not null) AddItem("打开待整理区", openInbox);
        if (sweepInbox is not null) AddItem("立即收拢散落文件", sweepInbox);
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        var startup = new System.Windows.Forms.ToolStripMenuItem("开机启动")
        {
            CheckOnClick = true,
            ForeColor = Color.FromArgb(240, 242, 246),
            Padding = new Padding(4, 5, 14, 5),
        };
        startup.Click += (_, _) => startupChanged(startup.Checked);
        menu.Items.Add(startup);
        menu.Opening += (_, _) => startup.Checked = startupEnabled();
        AddItem("恢复原生桌面", restore);
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        AddItem("退出", quit, danger: true);

        _applicationIcon = LoadApplicationIcon();
        _icon = new()
        {
            Text = "格序 · 桌面分区",
            Icon = _applicationIcon ?? System.Drawing.SystemIcons.Application,
            ContextMenuStrip = menu,
            Visible = true
        };
        _icon.DoubleClick += (_, _) => createPanel();
    }

    private static System.Drawing.Icon? LoadApplicationIcon()
    {
        var icoPath = Path.Combine(AppContext.BaseDirectory, "Gexu.ico");
        if (File.Exists(icoPath))
        {
            try { return new System.Drawing.Icon(icoPath, new Size(32, 32)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or ExternalException) { }
        }
        try { return Environment.ProcessPath is { } path ? System.Drawing.Icon.ExtractAssociatedIcon(path) : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or ExternalException) { return null; }
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.ContextMenuStrip?.Dispose();
        _icon.Dispose();
        _applicationIcon?.Dispose();
        _menuFont.Dispose();
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);

    private static void TryRoundWindowCorners(nint handle)
    {
        if (handle == 0) return;
        try
        {
            var preference = 2; // DWMWCP_ROUND
            _ = DwmSetWindowAttribute(handle, 33 /* DWMWA_WINDOW_CORNER_PREFERENCE */, ref preference, sizeof(int));
            var dark = 1;
            _ = DwmSetWindowAttribute(handle, 20 /* DWMWA_USE_IMMERSIVE_DARK_MODE */, ref dark, sizeof(int));
        }
        catch (DllNotFoundException) { }
        catch (EntryPointNotFoundException) { }
    }

    private sealed class DarkTrayMenuRenderer() : System.Windows.Forms.ToolStripProfessionalRenderer(new DarkColorTable())
    {
        private static readonly Color Background = Color.FromArgb(32, 34, 39);
        private static readonly Color BorderColor = Color.FromArgb(58, 63, 75);
        private static readonly Color HoverFill = Color.FromArgb(54, 60, 72);
        private static readonly Color DangerHoverFill = Color.FromArgb(88, 42, 46);
        private static readonly Color SeparatorColor = Color.FromArgb(54, 58, 68);
        private static readonly Color CheckAccent = Color.FromArgb(96, 197, 255);

        protected override void OnRenderToolStripBackground(System.Windows.Forms.ToolStripRenderEventArgs e)
        {
            using var brush = new SolidBrush(Background);
            e.Graphics.FillRectangle(brush, e.AffectedBounds);
        }

        protected override void OnRenderImageMargin(System.Windows.Forms.ToolStripRenderEventArgs e)
        {
            // Suppress default light-colored gutter strip.
        }

        protected override void OnRenderToolStripBorder(System.Windows.Forms.ToolStripRenderEventArgs e)
        {
            using var pen = new Pen(BorderColor, 1f);
            e.Graphics.DrawRectangle(pen, 0, 0, e.AffectedBounds.Width - 1, e.AffectedBounds.Height - 1);
        }

        protected override void OnRenderMenuItemBackground(System.Windows.Forms.ToolStripItemRenderEventArgs e)
        {
            if (!e.Item.Selected || !e.Item.Enabled) return;
            var rect = new Rectangle(3, 1, Math.Max(1, e.Item.Width - 6), Math.Max(1, e.Item.Height - 2));
            var danger = e.Item.Tag is string tag && tag == "Danger";
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using var path = RoundedRect(rect, 6);
            using var fill = new SolidBrush(danger ? DangerHoverFill : HoverFill);
            e.Graphics.FillPath(fill, path);
        }

        protected override void OnRenderItemText(System.Windows.Forms.ToolStripItemTextRenderEventArgs e)
        {
            if (e.Item.Selected && e.Item.Enabled)
                e.TextColor = e.Item.Tag is string tag && tag == "Danger" ? Color.FromArgb(255, 224, 224) : Color.White;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderItemCheck(System.Windows.Forms.ToolStripItemImageRenderEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            var r = e.ImageRectangle;
            using var pen = new Pen(CheckAccent, 1.8f)
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round,
                LineJoin = LineJoin.Round
            };
            var x = r.Left + r.Width / 2f;
            var y = r.Top + r.Height / 2f;
            e.Graphics.DrawLines(pen, [new PointF(x - 4.5f, y + 0.5f), new PointF(x - 1.2f, y + 3.8f), new PointF(x + 4.8f, y - 3.2f)]);
        }

        protected override void OnRenderSeparator(System.Windows.Forms.ToolStripSeparatorRenderEventArgs e)
        {
            using var pen = new Pen(SeparatorColor, 1f);
            var y = e.Item.Height / 2;
            e.Graphics.DrawLine(pen, 10, y, e.Item.Width - 10, y);
        }

        private static GraphicsPath RoundedRect(Rectangle bounds, int radius)
        {
            var d = radius * 2;
            var path = new GraphicsPath();
            path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
            path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
            path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
            path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }

    private sealed class DarkColorTable : System.Windows.Forms.ProfessionalColorTable
    {
        private static readonly Color Bg = Color.FromArgb(32, 34, 39);
        public override Color ToolStripDropDownBackground => Bg;
        public override Color ImageMarginGradientBegin => Bg;
        public override Color ImageMarginGradientMiddle => Bg;
        public override Color ImageMarginGradientEnd => Bg;
        public override Color MenuBorder => Color.FromArgb(58, 63, 75);
        public override Color MenuItemBorder => Color.Transparent;
        public override Color MenuItemSelected => Color.FromArgb(54, 60, 72);
        public override Color SeparatorDark => Color.FromArgb(54, 58, 68);
        public override Color SeparatorLight => Bg;
    }
}
