/**
 * [INPUT]: 依赖 System.Windows.Forms.NotifyIcon、Infrastructure/L10n、Rockshot.Core.Config
 * [OUTPUT]: TrayIcon（托盘图标、右键菜单、Notify 气泡通知）、TrayCommand
 * [POS]: macOS 菜单栏图标的 Windows 对应物。只负责展示与派发 TrayCommand，
 *        具体动作由 AppController 执行。左键单击打开剪贴板面板。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Windows.Forms;
using Rockshot.App.Infrastructure;
using Rockshot.Core.Config;

namespace Rockshot.App.Shell;

internal enum TrayCommand
{
    CaptureArea, CaptureFullscreen, CaptureWindow, RepeatArea, DelayedCapture, ScrollingCapture, Record, CaptureText, Translate, PickColor,
    OpenClipboard, OpenAnnotate, OpenComposer, TogglePauseClipboard, PauseClipboard30m, IgnoreNextCopy, CollectPasteStack,
    OpenSettings, CheckForUpdates, OpenDataFolder, Quit,
}

internal sealed class TrayIcon : IDisposable
{
    private readonly NotifyIcon icon;
    private readonly System.Drawing.Icon trayIcon;
    private readonly ContextMenuStrip menu;
    private readonly ToolStripMenuItem pauseItem;
    private Action? balloonClick;

    public event Action<TrayCommand>? Command;

    public TrayIcon(Func<RockshotConfig> config, Func<(bool Paused, int? RemainingMinutes)>? pauseState = null)
    {
        using (var stream = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/Assets/Rockshot.ico"))!.Stream)
        {
            trayIcon = new System.Drawing.Icon(stream, System.Windows.Forms.SystemInformation.SmallIconSize);
        }
        icon = new NotifyIcon
        {
            Icon = trayIcon,
            Text = "Rockshot",
            Visible = true,
        };

        menu = new ContextMenuStrip { ShowImageMargin = false };
        if (pauseState is not null)
        {
            menu.Opening += (_, _) =>
            {
                var (paused, remaining) = pauseState();
                SetClipboardPaused(paused, remaining);
            };
        }
        ToolStripMenuItem Item(string key, TrayCommand cmd, ShortcutAction? shortcut = null)
        {
            var item = new ToolStripMenuItem(L10n.T(key)) { Tag = cmd };
            item.Click += (_, _) => Command?.Invoke(cmd);
            menu.Opening += (_, _) =>
            {
                if (shortcut is { } s) item.ShortcutKeyDisplayString = config().Shortcuts.GetValueOrDefault(s, "");
            };
            return item;
        }

        // 一级菜单遵循奥卡姆剃刀：只留 9 个高频核心入口 +「更多工具」子菜单
        menu.Items.Add(Item("tray.captureArea", TrayCommand.CaptureArea, ShortcutAction.Area));
        menu.Items.Add(Item("tray.scrollingCapture", TrayCommand.ScrollingCapture, ShortcutAction.ScrollingCapture));
        menu.Items.Add(Item("tray.captureText", TrayCommand.CaptureText, ShortcutAction.Ocr));
        menu.Items.Add(Item("tray.translate", TrayCommand.Translate, ShortcutAction.Translate));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(Item("tray.record", TrayCommand.Record, ShortcutAction.Record));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(Item("tray.openClipboard", TrayCommand.OpenClipboard, ShortcutAction.Clipboard));
        menu.Items.Add(Item("tray.openAnnotate", TrayCommand.OpenAnnotate, ShortcutAction.Annotate));
        menu.Items.Add(Item("tray.openComposer", TrayCommand.OpenComposer, ShortcutAction.ComposeBento));

        var more = new ToolStripMenuItem(L10n.T("tray.moreTools"));
        more.DropDownItems.Add(Item("tray.captureFullscreen", TrayCommand.CaptureFullscreen, ShortcutAction.Fullscreen));
        more.DropDownItems.Add(Item("tray.captureWindow", TrayCommand.CaptureWindow, ShortcutAction.ActiveWindow));
        more.DropDownItems.Add(Item("tray.repeatArea", TrayCommand.RepeatArea, ShortcutAction.RepeatArea));
        more.DropDownItems.Add(Item("tray.delayedCapture", TrayCommand.DelayedCapture, ShortcutAction.DelayedCapture));
        more.DropDownItems.Add(Item("tray.pickColor", TrayCommand.PickColor, ShortcutAction.PickColor));
        more.DropDownItems.Add(new ToolStripSeparator());
        pauseItem = Item("tray.pauseClipboard", TrayCommand.TogglePauseClipboard);
        more.DropDownItems.Add(pauseItem);
        more.DropDownItems.Add(Item("tray.pauseClipboard30m", TrayCommand.PauseClipboard30m));
        more.DropDownItems.Add(Item("tray.ignoreNext", TrayCommand.IgnoreNextCopy));
        more.DropDownItems.Add(Item("tray.collectPasteStack", TrayCommand.CollectPasteStack));
        more.DropDownItems.Add(new ToolStripSeparator());
        more.DropDownItems.Add(Item("tray.openDataFolder", TrayCommand.OpenDataFolder));
        menu.Items.Add(more);

        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(Item("tray.settings", TrayCommand.OpenSettings));
        menu.Items.Add(Item("tray.checkUpdates", TrayCommand.CheckForUpdates));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(Item("tray.quit", TrayCommand.Quit));
        icon.ContextMenuStrip = menu;

        icon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) Command?.Invoke(TrayCommand.OpenClipboard);
        };
        icon.BalloonTipClicked += (_, _) =>
        {
            var action = balloonClick;
            balloonClick = null;
            action?.Invoke();
        };
    }

    public void SetClipboardPaused(bool paused, int? remainingMinutes = null)
    {
        pauseItem.Checked = paused;
        pauseItem.Text = paused && remainingMinutes is { } m
            ? string.Format(L10n.T("tray.pausedMinutes"), m)
            : L10n.T("tray.pauseClipboard");
    }

    /// <summary>系统通知。onClick 在用户点击通知时执行。</summary>
    public void Notify(string title, string text, Action? onClick = null)
    {
        balloonClick = onClick;
        icon.ShowBalloonTip(4000, title, text.Length > 200 ? text[..200] + "…" : text, ToolTipIcon.None);
    }

    public void Dispose()
    {
        icon.Visible = false;
        icon.ContextMenuStrip = null;
        icon.Icon = null;
        icon.Dispose();
        menu.Dispose();
        trayIcon.Dispose();
    }
}
