/**
 * [INPUT]: 依赖 QuickAccess/QuickAccessManager 的 IQuickAccessActions、Capture/ImageCodec、Theme/Palette 与 Glyphs、Infrastructure/L10n
 * [OUTPUT]: QuickAccessCard（缩略图卡片：悬停显示动作按钮、倒计时自动消失、拖出文件、双击编辑）
 * [POS]: 快速访问卡片栈里的一张卡。按钮层与拖动手势挂在兄弟层，按钮单击不被拖动劫持
 *        （对应 macOS 性能规则第 1 条）。悬停时暂停倒计时。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using Rockshot.App.Capture;
using Rockshot.App.Infrastructure;
using Rockshot.App.Theme;
using Rockshot.Core.Config;

namespace Rockshot.App.QuickAccess;

internal sealed class QuickAccessCard : Border
{
    private const double CardWidth = 268;
    private readonly IQuickAccessActions actions;
    private readonly RockshotConfig.QuickAccessSection settings;
    private readonly Image thumbnail = new() { Stretch = Stretch.Uniform };
    private readonly Grid buttons = new() { Visibility = Visibility.Collapsed };
    private readonly Border progress = new() { Height = 2, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom };
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(50) };
    private double remaining;
    private Point? dragOrigin;
    private bool dismissed;

    public SavedCapture Capture { get; private set; }
    public event Action? Dismissed;

    public QuickAccessCard(SavedCapture capture, RockshotConfig.QuickAccessSection settings, IQuickAccessActions actions)
    {
        Capture = capture;
        this.settings = settings;
        this.actions = actions;
        Width = CardWidth;
        Margin = new Thickness(0, 6, 0, 6);
        CornerRadius = new CornerRadius(12);
        Background = Palette.Brush("Rs.CardBg");
        BorderBrush = Palette.Brush("Rs.Stroke");
        BorderThickness = new Thickness(1);
        Effect = new DropShadowEffect { BlurRadius = 18, ShadowDepth = 4, Opacity = 0.25, Direction = 270 };
        Padding = new Thickness(6);

        var aspect = (double)capture.Capture.Image.PixelHeight / Math.Max(1, capture.Capture.Image.PixelWidth);
        var imageHeight = Math.Clamp((CardWidth - 12) * aspect, 90, 220);
        var imageHost = new Border
        {
            Height = imageHeight,
            CornerRadius = new CornerRadius(8),
            Background = Palette.Brush("Rs.Checker"),
            ClipToBounds = true,
            Child = thumbnail,
        };
        ReloadThumbnail();

        var dim = new Border { Background = new SolidColorBrush(Color.FromArgb(0x66, 0, 0, 0)), CornerRadius = new CornerRadius(8) };
        buttons.Children.Add(dim);
        var center = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        center.Children.Add(PillButton(L10n.T("qa.copy"), () => { actions.Copy(Capture); Dismiss(); }));
        center.Children.Add(PillButton(L10n.T("qa.translate"), () => { actions.Translate(Capture); Dismiss(); }));
        center.Children.Add(PillButton(capture.IsTemporary ? L10n.T("qa.save") : L10n.T("qa.showInFolder"), SaveOrReveal));
        buttons.Children.Add(center);
        buttons.Children.Add(CornerButton(Glyphs.Close, L10n.T("qa.dismiss"), HorizontalAlignment.Left, VerticalAlignment.Top, Dismiss));
        buttons.Children.Add(CornerButton(Glyphs.Edit, L10n.T("qa.edit"), HorizontalAlignment.Right, VerticalAlignment.Top, () => { actions.Edit(Capture); Dismiss(); }));
        buttons.Children.Add(CornerButton(Glyphs.Pin, L10n.T("qa.pin"), HorizontalAlignment.Left, VerticalAlignment.Bottom, () => { actions.Pin(Capture); Dismiss(); }));
        buttons.Children.Add(CornerButton(Glyphs.Delete, L10n.T("qa.delete"), HorizontalAlignment.Right, VerticalAlignment.Bottom, () => { actions.Delete(Capture); Dismiss(); }));

        progress.Background = Palette.Brush("Rs.Accent");
        var layers = new Grid { Height = imageHeight };
        layers.Children.Add(imageHost);
        layers.Children.Add(buttons);
        layers.Children.Add(progress);
        Child = layers;

        // 拖动挂在缩略图层，按钮是兄弟层，点击不受影响
        imageHost.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount == 2)
            {
                actions.Edit(Capture);
                Dismiss();
                return;
            }
            dragOrigin = e.GetPosition(this);
        };
        dim.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount == 2) { actions.Edit(Capture); Dismiss(); return; }
            dragOrigin = e.GetPosition(this);
        };
        MouseMove += OnDragMove;
        MouseLeftButtonUp += (_, _) => dragOrigin = null;
        MouseEnter += (_, _) => buttons.Visibility = Visibility.Visible;
        MouseLeave += (_, _) =>
        {
            buttons.Visibility = Visibility.Collapsed;
            dragOrigin = null;
        };

        remaining = settings.AutoDismissDelay;
        timer.Tick += (_, _) => Tick();
        if (settings.AutoDismiss) timer.Start();
        Loaded += (_, _) => AnimateIn();
    }

    public void ReloadThumbnail() =>
        thumbnail.Source = ImageCodec.LoadThumbnail(Capture.Path, 496) ?? Capture.Capture.Image;

    private void Tick()
    {
        if (settings.PauseCountdownOnHover && IsMouseOver) return;
        remaining -= timer.Interval.TotalSeconds;
        progress.Width = Math.Max(0, ActualWidth - 12) * Math.Clamp(remaining / settings.AutoDismissDelay, 0, 1);
        if (remaining <= 0) Dismiss();
    }

    private void SaveOrReveal()
    {
        if (Capture.IsTemporary)
        {
            var path = actions.Save(Capture);
            Capture = Capture with { Path = path, IsTemporary = false };
        }
        ShellOpen.RevealFile(Capture.Path);
        Dismiss();
    }

    public void StopCountdown() => timer.Stop();

    public void Dismiss()
    {
        if (dismissed) return;
        dismissed = true;
        timer.Stop();
        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(140));
        fade.Completed += (_, _) => Dismissed?.Invoke();
        BeginAnimation(OpacityProperty, fade);
    }

    private void AnimateIn()
    {
        Opacity = 0;
        RenderTransform = new TranslateTransform(24, 0);
        BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(180)));
        RenderTransform.BeginAnimation(TranslateTransform.XProperty,
            new DoubleAnimation(0, TimeSpan.FromMilliseconds(220)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
    }

    private void OnDragMove(object sender, MouseEventArgs e)
    {
        if (dragOrigin is not { } origin || e.LeftButton != MouseButtonState.Pressed) return;
        var p = e.GetPosition(this);
        if (Math.Abs(p.X - origin.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(p.Y - origin.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        dragOrigin = null;
        if (!File.Exists(Capture.Path)) return;
        var data = new DataObject();
        data.SetFileDropList(new StringCollection { Capture.Path });
        data.SetImage(Capture.Capture.Image);
        timer.Stop();
        DragDrop.DoDragDrop(this, data, DragDropEffects.Copy);
        if (settings.AutoDismiss) timer.Start();
    }

    private static Button PillButton(string text, Action onClick)
    {
        var b = new Button
        {
            Content = text,
            Margin = new Thickness(3),
            Padding = new Thickness(10, 5, 10, 5),
            Cursor = Cursors.Hand,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Style = (Style)Application.Current.Resources["Rs.PillButton"],
        };
        b.Click += (_, _) => onClick();
        return b;
    }

    private static Button CornerButton(string glyph, string tip, HorizontalAlignment h, VerticalAlignment v, Action onClick)
    {
        var b = new Button
        {
            Content = glyph,
            ToolTip = tip,
            HorizontalAlignment = h,
            VerticalAlignment = v,
            Margin = new Thickness(6),
            Style = (Style)Application.Current.Resources["Rs.RoundIconButton"],
        };
        b.Click += (_, _) => onClick();
        return b;
    }
}
