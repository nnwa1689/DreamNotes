using System.Drawing;
using System.IO;
using Forms = System.Windows.Forms;

namespace DreamNotes.Services;

public sealed class TrayService : IDisposable
{
    private readonly Forms.NotifyIcon _notifyIcon;
    private readonly Icon _icon;

    public event EventHandler? ShowRequested;
    public event EventHandler? ReloadRequested;
    public event EventHandler? AboutRequested;
    public event EventHandler? ExitRequested;

    public TrayService()
    {
        _icon = LoadAppIcon();

        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("開啟 DreamNotes (Ctrl+Alt+N)", null, (_, _) => ShowRequested?.Invoke(this, EventArgs.Empty));
        menu.Items.Add("重新同步備忘錄", null, (_, _) => ReloadRequested?.Invoke(this, EventArgs.Empty));
        menu.Items.Add("關於 DreamNotes", null, (_, _) => AboutRequested?.Invoke(this, EventArgs.Empty));
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("結束 DreamNotes", null, (_, _) => ExitRequested?.Invoke(this, EventArgs.Empty));

        _notifyIcon = new Forms.NotifyIcon
        {
            Icon = _icon,
            Text = "DreamNotes - iCloud 備忘錄",
            Visible = true,
            ContextMenuStrip = menu
        };

        _notifyIcon.DoubleClick += (_, _) => ShowRequested?.Invoke(this, EventArgs.Empty);
    }

    public void ShowMinimizedHint()
    {
        _notifyIcon.ShowBalloonTip(
            2000,
            "DreamNotes 仍在背景執行",
            "按 Ctrl+Alt+N 或雙擊系統匣圖示即可快速喚出。",
            Forms.ToolTipIcon.Info);
    }

    private static Icon LoadAppIcon()
    {
        try
        {
            var exePath = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exePath) && File.Exists(exePath))
            {
                var extracted = Icon.ExtractAssociatedIcon(exePath);
                if (extracted is not null)
                {
                    return extracted;
                }
            }
        }
        catch
        {
        }

        return SystemIcons.Application;
    }

    public void Dispose()
    {
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _icon.Dispose();
    }
}
