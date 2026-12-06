/**
 * [INPUT]: 依赖 Pin/PinWindow 与 PinEdgeTab、Recording/RecordingController 与 DesktopIcons、Clipboard/PasteQueueService 与 ClipboardPanelViewModel、
 *          Infrastructure/Native、Rockshot.Core（PinRules、PinOpacity）
 * [OUTPUT]: SelfTest 的超级钉图、录制护栏（静音提醒、丢弃、桌面图标）、连续粘贴栈、斜杠搜索五项检查
 * [POS]: SelfTest 的分部文件，对应 v0.4 这一批从 macOS 移植的功能。窗口截图写到自检目录，人工看 CI artifact。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Windows;
using System.Windows.Interop;
using Rockshot.App.Clipboard;
using Rockshot.App.Infrastructure;
using Rockshot.App.Pin;
using Rockshot.App.Recording;
using Rockshot.Core.Pin;

namespace Rockshot.App.Diagnostics;

internal sealed partial class SelfTest
{
    /// <summary>像素放大（最近邻 + 网格）→ 穿透（半透明、WS_EX_TRANSPARENT、退出还原）→ 折叠到边缘再展开。</summary>
    private async Task<string> SuperPinAsync()
    {
        var w = PinWindow.Open(SampleImage(160, 96, "Px"));
        try
        {
            await Idle(300);
            w.ZoomAt(8);
            await Idle(200);
            if (!w.IsGridVisible) throw new InvalidOperationException($"no pixel grid at {w.Zoom:0.##}x");
            SaveWindow(w, "pin-pixel");

            w.Perform(PinKey.ToggleGhost);
            await Idle(200);
            var hwnd = new WindowInteropHelper(w).Handle;
            var ex = Native.GetWindowLongPtr(hwnd, Native.GWL_EXSTYLE).ToInt64();
            if (!w.IsGhost || Math.Abs(w.Opacity - PinOpacity.GhostDefault) > 0.001) throw new InvalidOperationException($"ghost opacity {w.Opacity}");
            SaveScreen("pin-ghost");
            w.Perform(PinKey.ToggleGhost);
            if (w.IsGhost || w.Opacity < 0.999) throw new InvalidOperationException($"ghost exit opacity {w.Opacity}");
            var transparent = (ex & Native.WS_EX_TRANSPARENT) != 0;

            w.ToggleBeautify();
            await Idle(200);
            if (!w.IsBeautified) throw new InvalidOperationException("pin beautify did not toggle on");
            SaveWindow(w, "pin-beautify");
            w.ToggleBeautify();
            if (w.IsBeautified) throw new InvalidOperationException("pin beautify did not toggle off");

            w.Perform(PinKey.Collapse);
            await Idle(300);
            if (!w.IsTuckedInShelf || w.IsVisible || PinShelfManager.Shared.Count < 1)
                throw new InvalidOperationException("collapse did not tuck pin into right-edge shelf");
            SaveScreen("pin-edge");
            w.RestoreForTest();
            await Idle(200);
            if (!w.IsVisible || w.IsTuckedInShelf) throw new InvalidOperationException("restore from shelf failed");
            return $"grid at {w.Zoom:0.##}x, click-through={transparent}, beautify=ok, right-shelf=ok";
        }
        finally
        {
            w.Close();
        }
    }

    /// <summary>开麦克风录 6.5 秒：CI 上没有麦克风输入，5 秒时应出现静音提醒；截一张浮条。</summary>
    private async Task<string> MutedMicAsync()
    {
        var region = new Int32Rect(120, 120, 480, 300);
        var options = services.Config.Recording;
        options.Output = Rockshot.Core.Config.RecordingOutput.Video;
        options.Microphone = true;
        try
        {
            await controller.Recording.RecordForTestAsync(region, TimeSpan.FromSeconds(6.5), whileRecording: async () =>
            {
                await Task.Delay(5900);
                // 浮条排除截屏，整屏截图拍不到，直接渲染窗口
                if (controller.Recording.Bar is { } bar) SaveWindow(bar, "record-muted-mic");
            });
        }
        finally
        {
            options.Microphone = false;
        }
        if (!controller.Recording.MicWarningShown) throw new InvalidOperationException("muted-mic warning never appeared");
        return "warning shown";
    }

    /// <summary>删除：录完不留文件、不进剪贴板。</summary>
    private async Task<string> DiscardAsync()
    {
        var exports = Path.Combine(outDir, "exports");
        int Count() => Directory.Exists(exports) ? Directory.GetFiles(exports, "*.mp4").Length : 0;
        var before = Count();
        services.Config.Recording.Output = Rockshot.Core.Config.RecordingOutput.Video;
        var path = await controller.Recording.RecordForTestAsync(new Int32Rect(120, 120, 320, 200), TimeSpan.FromSeconds(1.5), RecordingFinish.Delete);
        if (path is not null || Count() != before) throw new InvalidOperationException($"discarded recording left a file ({Count()} vs {before})");
        return "no file left";
    }

    private Task<string> DesktopIconsAsync()
    {
        using (var icons = DesktopIcons.HideIf(true))
        {
            if (!icons.IsHiding) throw new InvalidOperationException("desktop icon list not found");
            if (Native.IsWindowVisible(Native.DesktopIconList())) throw new InvalidOperationException("icons still visible");
        }
        if (!Native.IsWindowVisible(Native.DesktopIconList())) throw new InvalidOperationException("icons not restored");
        return Task.FromResult("hidden and restored");
    }

    /// <summary>把最新两条剪贴放进连续粘贴栈，截底部胶囊，再停掉。</summary>
    private async Task<string> PasteStackAsync()
    {
        var items = services.Library.Feed().Take(2).ToList();
        if (items.Count < 2) throw new InvalidOperationException("not enough clips");
        var queue = controller.PasteQueue.Queue;
        controller.PasteQueue.Enqueue(items);
        await Idle(300);
        var status = $"{queue.Position}/{queue.TotalCount}";
        SaveWindow(controller.PasteQueue.Bar ?? throw new InvalidOperationException("no capsule"), "paste-stack");
        queue.Stop();
        if (queue.IsActive) throw new InvalidOperationException("stack still active after stop");
        return status;
    }

    private async Task<string> SlashSearchAsync()
    {
        var vm = controller.Panel.DataContext as ClipboardPanelViewModel ?? throw new InvalidOperationException("panel has no view model");
        controller.Panel.ShowPanel();
        vm.Search = "/sh";
        await Idle(500);
        if (!vm.HasSuggestions) throw new InvalidOperationException("no slash suggestions");
        var suggestions = string.Join(" ", vm.Suggestions);
        // 建议是 Popup 独立窗口，要看合成后的屏幕
        SaveScreen("panel-slash");
        vm.ApplySuggestion(vm.Suggestions[0]);
        await Idle(400);
        SaveWindow(controller.Panel, "panel-slash-applied");
        vm.Search = "/co";
        await Idle(200);
        controller.Panel.Hide();
        await Idle(200);
        if (vm.HasSuggestions) throw new InvalidOperationException("suggestions stayed open after the panel hid");
        return suggestions;
    }
}
