namespace Organizer.Windows;

public sealed class TrayIcon : IDisposable
{
    private readonly System.Windows.Forms.NotifyIcon _icon;
    private readonly System.Drawing.Icon? _applicationIcon;
    public TrayIcon(Action createPanel, Func<bool> startupEnabled, Action<bool> startupChanged, Action restore, Action quit)
    {
        var menu = new System.Windows.Forms.ContextMenuStrip();
        menu.Items.Add("新建分区", null, (_, _) => createPanel());
        var startup = new System.Windows.Forms.ToolStripMenuItem("开机启动") { CheckOnClick = true };
        startup.Click += (_, _) => startupChanged(startup.Checked); menu.Items.Add(startup);
        menu.Opening += (_, _) => startup.Checked = startupEnabled();
        menu.Items.Add("恢复原生桌面", null, (_, _) => restore());
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add("退出", null, (_, _) => quit());
        _applicationIcon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!);
        _icon = new() { Text = "格序 · 桌面分区", Icon = _applicationIcon ?? System.Drawing.SystemIcons.Application, ContextMenuStrip = menu, Visible = true };
        _icon.DoubleClick += (_, _) => createPanel();
    }
    public void Dispose() { _icon.Visible = false; _icon.ContextMenuStrip?.Dispose(); _icon.Dispose(); _applicationIcon?.Dispose(); }
}
