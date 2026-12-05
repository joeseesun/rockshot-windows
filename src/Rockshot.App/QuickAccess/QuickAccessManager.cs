/**
 * [INPUT]: 依赖 Capture/PostCaptureHandler 的 SavedCapture、QuickAccess/QuickAccessCard、Infrastructure/Native、Rockshot.Core.Config
 * [OUTPUT]: QuickAccessManager（Add 卡片、SetChromeVisible、Cards）、QuickAccessActions（卡片按钮的执行者接口）
 * [POS]: 截图后浮在屏幕角落的卡片栈。一个透明、置顶、不抢焦点的窗口装下全部卡片，
 *        新卡片在靠近角落的一端。卡片动作（复制、保存、编辑、钉图、删除）回调给 AppController。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Rockshot.App.Capture;
using Rockshot.App.Infrastructure;
using Rockshot.Core.Config;

namespace Rockshot.App.QuickAccess;

internal interface IQuickAccessActions
{
    void Copy(SavedCapture capture);
    string Save(SavedCapture capture);
    void Edit(SavedCapture capture);
    void Pin(SavedCapture capture);
    void Delete(SavedCapture capture);
}

internal sealed class QuickAccessManager
{
    private const double Margin = 16;
    private readonly Func<RockshotConfig> config;
    private readonly IQuickAccessActions actions;
    private readonly Window window;
    private readonly StackPanel stack = new();
    private bool chromeHidden;

    public IReadOnlyList<QuickAccessCard> Cards => stack.Children.OfType<QuickAccessCard>().ToList();

    public QuickAccessManager(Func<RockshotConfig> config, IQuickAccessActions actions)
    {
        this.config = config;
        this.actions = actions;
        window = new Window
        {
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            Topmost = true,
            ShowInTaskbar = false,
            ShowActivated = false,
            ResizeMode = ResizeMode.NoResize,
            SizeToContent = SizeToContent.WidthAndHeight,
            Content = stack,
            Title = "Rockshot Quick Access",
        };
        window.SourceInitialized += (_, _) => Native.SetToolWindow(new WindowInteropHelper(window).Handle, noActivate: true);
        window.SizeChanged += (_, _) => Place();
    }

    public void Add(SavedCapture capture)
    {
        var card = new QuickAccessCard(capture, config().QuickAccess, actions);
        card.Dismissed += () =>
        {
            stack.Children.Remove(card);
            if (stack.Children.Count == 0) window.Hide();
        };
        var bottom = config().QuickAccess.Position is QuickAccessPosition.BottomLeading or QuickAccessPosition.BottomTrailing;
        // 新卡片贴着角落：底部位置时放在栈底，顶部位置时放在栈顶
        if (bottom) stack.Children.Add(card); else stack.Children.Insert(0, card);
        // 最多 5 张，挤掉最旧的
        while (stack.Children.Count > 5)
        {
            var oldest = bottom ? stack.Children[0] : stack.Children[^1];
            stack.Children.Remove(oldest);
        }
        if (!chromeHidden && !window.IsVisible) window.Show();
        Place();
    }

    /// <summary>截图时暂时隐藏，避免卡片被截进画面。</summary>
    public void SetChromeVisible(bool visible)
    {
        chromeHidden = !visible;
        if (!visible) window.Hide();
        else if (stack.Children.Count > 0) window.Show();
    }

    public void RefreshFile(string path)
    {
        foreach (var card in Cards)
            if (string.Equals(card.Capture.Path, path, StringComparison.OrdinalIgnoreCase)) card.ReloadThumbnail();
    }

    private void Place()
    {
        var area = SystemParameters.WorkArea;
        var pos = config().QuickAccess.Position;
        var w = window.ActualWidth;
        var h = window.ActualHeight;
        window.Left = pos is QuickAccessPosition.TopLeading or QuickAccessPosition.BottomLeading ? area.Left + Margin : area.Right - w - Margin;
        window.Top = pos is QuickAccessPosition.TopLeading or QuickAccessPosition.TopTrailing ? area.Top + Margin : area.Bottom - h - Margin;
    }
}
