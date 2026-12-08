using System.Drawing;
using Forms = System.Windows.Forms;

namespace Launchpad.Services;

internal sealed class NotifyAreaIcon : IDisposable
{
    private readonly Forms.NotifyIcon _icon;
    private readonly Icon? _customIcon;

    public NotifyAreaIcon(Action open, Action manageApps, Action settings, Action exit)
    {
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("打开启动台", null, (_, _) => open());
        menu.Items.Add("项目管理", null, (_, _) => manageApps());
        menu.Items.Add("设置", null, (_, _) => settings());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("退出 Launchpad", null, (_, _) => exit());

        _customIcon = LoadTrayIcon();
        _icon = new Forms.NotifyIcon
        {
            Text = "LaunchPad",
            Icon = _customIcon ?? SystemIcons.Application,
            ContextMenuStrip = menu,
            Visible = true,
        };
        _icon.MouseClick += (_, args) =>
        {
            if (args.Button == Forms.MouseButtons.Left) open();
        };
    }

    public void ShowNotice(string message) => _icon.ShowBalloonTip(3500, "LaunchPad", message, Forms.ToolTipIcon.Info);

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
        _icon.ContextMenuStrip?.Dispose();
        _customIcon?.Dispose();
    }

    private static Icon? LoadTrayIcon()
    {
        try
        {
            using var stream = typeof(NotifyAreaIcon).Assembly.GetManifestResourceStream("Launchpad.Resources.Launchpad.ico");
            if (stream is null) return null;
            using var baseIcon = new Icon(stream);
            return new Icon(baseIcon, Forms.SystemInformation.SmallIconSize);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }
}
