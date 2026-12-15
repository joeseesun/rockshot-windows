/**
 * [INPUT]: 依赖 Annotate/AnnotateExtras（StampAnnotation 与 ExtrasRenderer 画预览）、Rockshot.Core.Annotate（StampCatalog、WatermarkStyle）、
 *          Theme/Palette、Infrastructure/L10n 与 DialogOwner
 * [OUTPUT]: AnnotateExtrasMenus（StampButton 贴纸面板、WatermarkButton 水印面板、AdjustButton 图片调整面板、TransformButton 旋转翻转菜单、BackdropStudioButton 美化 2.0 面板）
 * [POS]: 标注工具栏上三个带弹出面板的按钮。只负责界面：选中贴纸或水印样式后回调给 AnnotateWindow，
 *        由它切换工具或调用 AnnotateCanvas.AddWatermark。贴纸预览用真实渲染器画，所见即所得。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using Microsoft.Win32;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Rockshot.App.Infrastructure;
using Rockshot.App.Theme;
using Rockshot.Core.Annotate;
using Rockshot.Core.Media;

namespace Rockshot.App.Annotate;

internal static class AnnotateExtrasMenus
{
    // ============================================================
    // MARK: - Stamp
    // ============================================================

    /// <summary>「印章」按钮：弹出贴纸面板，点一枚即回调其键，面板关闭。</summary>
    public static Button StampButton(Action<string> onPick)
    {
        var button = MenuButton("annotate.stamp", "annotate.stamp.tip");
        var panel = new StackPanel { Margin = new Thickness(12), Width = 430 };
        var groups = L10n.IsChinese
            ? new[] { StampCatalog.ChineseBadges, StampCatalog.EnglishBadges, StampCatalog.Icons }
            : new[] { StampCatalog.EnglishBadges, StampCatalog.ChineseBadges, StampCatalog.Icons };
        var popup = Popup(button, panel);
        foreach (var group in groups)
        {
            var wrap = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
            foreach (var sticker in group)
            {
                var b = new Button
                {
                    Content = Preview(sticker), ToolTip = sticker.Label ?? sticker.Key,
                    Style = (Style)Application.Current.Resources["Rs.GhostIconButton"],
                    Margin = new Thickness(2), Padding = new Thickness(4), Width = double.NaN, Height = double.NaN,
                };
                b.Click += (_, _) =>
                {
                    popup.IsOpen = false;
                    onPick(sticker.Key);
                };
                wrap.Children.Add(b);
            }
            panel.Children.Add(wrap);
        }
        button.Click += (_, _) => popup.IsOpen = true;
        return button;
    }

    /// <summary>用渲染器画一枚 26 像素高的贴纸，作为面板里的按钮图。</summary>
    private static Image Preview(StampSticker sticker)
    {
        var stamp = new StampAnnotation { Sticker = sticker.Key, Stroke = 0, Center = new Point(0, 0) };
        var scale = 26 / stamp.Height;
        var group = new DrawingGroup();
        using (var dc = group.Open())
        {
            dc.PushTransform(new ScaleTransform(scale, scale));
            ExtrasRenderer.Draw(dc, stamp, _ => { });
            dc.Pop();
        }
        group.Freeze();
        return new Image { Source = new DrawingImage(group), Height = 26, Stretch = Stretch.Uniform };
    }

    // ============================================================
    // MARK: - Watermark
    // ============================================================

    /// <summary>「水印」按钮：文字框（预填上次用的文字）+ 平铺、斜向、右下角三种样式。</summary>
    public static Button WatermarkButton(Func<string> currentText, Action<string, WatermarkStyle> onAdd)
    {
        var button = MenuButton("annotate.watermark", "annotate.watermark.tip");
        var text = new TextBox { Width = 260, Margin = new Thickness(0, 6, 0, 10) };
        var panel = new StackPanel { Margin = new Thickness(12) };
        panel.Children.Add(new TextBlock { Text = L10n.T("annotate.watermark.text"), Foreground = Palette.Brush("Rs.TextMuted") });
        panel.Children.Add(text);
        var styles = new StackPanel { Orientation = Orientation.Horizontal };
        panel.Children.Add(styles);
        var popup = Popup(button, panel);
        foreach (var (style, key) in new[]
                 {
                     (WatermarkStyle.Tiled, "annotate.watermark.tiled"),
                     (WatermarkStyle.Diagonal, "annotate.watermark.diagonal"),
                     (WatermarkStyle.Single, "annotate.watermark.single"),
                 })
        {
            var b = new Button { Content = L10n.T(key), Margin = new Thickness(0, 0, 6, 0), Padding = new Thickness(12, 4, 12, 4) };
            b.Click += (_, _) =>
            {
                var value = text.Text.Trim();
                if (value.Length == 0) return;
                popup.IsOpen = false;
                onAdd(value, style);
            };
            styles.Children.Add(b);
        }
        button.Click += (_, _) =>
        {
            text.Text = currentText();
            popup.IsOpen = true;
            text.Focus();
            text.SelectAll();
        };
        return button;
    }

    // ============================================================
    // MARK: - Adjust
    // ============================================================

    /// <summary>「调整」按钮：滤镜预设 + 五个滑块 + 还原。松开滑块或换预设时回调一次（一次撤销步）。</summary>
    public static Button AdjustButton(Func<ImageAdjustments> current, Action<ImageAdjustments> apply)
    {
        var button = MenuButton("annotate.adjust", "annotate.adjust.tip");
        var panel = new StackPanel { Margin = new Thickness(14), Width = 280 };
        var popup = Popup(button, panel);
        var presets = new ComboBox { Margin = new Thickness(0, 4, 0, 10) };
        foreach (var p in Enum.GetValues<FilterPreset>()) presets.Items.Add(L10n.T($"annotate.adjust.preset.{p}"));
        var sliders = new (string Key, double Min, Slider Slider)[]
        {
            ("annotate.adjust.brightness", -100, new Slider()), ("annotate.adjust.contrast", -100, new Slider()),
            ("annotate.adjust.saturation", -100, new Slider()), ("annotate.adjust.temperature", -100, new Slider()),
            ("annotate.adjust.vignette", 0, new Slider()),
        };
        var loading = false;
        ImageAdjustments Read() => new(sliders[0].Slider.Value, sliders[1].Slider.Value, sliders[2].Slider.Value,
            sliders[3].Slider.Value, sliders[4].Slider.Value, (FilterPreset)Math.Max(0, presets.SelectedIndex));
        void Load(ImageAdjustments a)
        {
            loading = true;
            presets.SelectedIndex = (int)a.Preset;
            double[] values = [a.Brightness, a.Contrast, a.Saturation, a.Temperature, a.Vignette];
            for (var i = 0; i < sliders.Length; i++) sliders[i].Slider.Value = values[i];
            loading = false;
        }

        panel.Children.Add(new TextBlock { Text = L10n.T("annotate.adjust.filter"), Foreground = Palette.Brush("Rs.TextMuted") });
        panel.Children.Add(presets);
        presets.SelectionChanged += (_, _) => { if (!loading) apply(Read()); };
        foreach (var (key, min, slider) in sliders)
        {
            slider.Minimum = min;
            slider.Maximum = 100;
            slider.SmallChange = 1;
            slider.LargeChange = 10;
            slider.Margin = new Thickness(0, 2, 0, 8);
            slider.PreviewMouseLeftButtonUp += (_, _) => { if (!loading) apply(Read()); };
            slider.PreviewKeyUp += (_, _) => { if (!loading) apply(Read()); };
            panel.Children.Add(new TextBlock { Text = L10n.T(key), Foreground = Palette.Brush("Rs.TextMuted") });
            panel.Children.Add(slider);
        }
        var reset = new Button { Content = L10n.T("annotate.adjust.reset"), HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(12, 4, 12, 4) };
        reset.Click += (_, _) => { Load(ImageAdjustments.Identity); apply(ImageAdjustments.Identity); };
        panel.Children.Add(reset);
        button.Click += (_, _) => { Load(current()); popup.IsOpen = true; };
        return button;
    }

    // ============================================================
    // MARK: - Transform
    // ============================================================

    /// <summary>「旋转/翻转」菜单按钮：左转 90° / 右转 90° / 水平翻转 / 垂直翻转（一步撤销）。</summary>
    public static Button TransformButton(Action<ImageTransformKind> onTransform)
    {
        var button = MenuButton("annotate.transform", "annotate.transform.tip");
        var menu = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Bottom };
        foreach (var (kind, key) in new[]
                 {
                     (ImageTransformKind.Rotate90CCW, "annotate.transform.rotateCCW"),
                     (ImageTransformKind.Rotate90CW, "annotate.transform.rotateCW"),
                     (ImageTransformKind.FlipHorizontal, "annotate.transform.flipH"),
                     (ImageTransformKind.FlipVertical, "annotate.transform.flipV"),
                 })
        {
            var item = new MenuItem { Header = L10n.T(key) };
            item.Click += (_, _) => onTransform(kind);
            menu.Items.Add(item);
        }
        button.Click += (_, _) => menu.IsOpen = true;
        return button;
    }

    // ============================================================
    // MARK: - Backdrop Studio 2.0
    // ============================================================

    /// <summary>「美化精调」弹出面板：背景源、影棚纹理、自然光影、画布比例、Inset/圆角与环境投影。</summary>
    public static Button BackdropStudioButton(Func<BackgroundStyle> current, Action<BackgroundStyle> apply)
    {
        var button = MenuButton("annotate.bg.studio", "annotate.bg.studio.tip");
        button.PlacementTargetSupport();
        var panel = new StackPanel { Margin = new Thickness(12), Width = 360 };
        var popup = new Popup
        {
            PlacementTarget = button, Placement = PlacementMode.Top, StaysOpen = false, AllowsTransparency = true,
            Child = new Border
            {
                Background = Palette.Brush("Rs.WindowBg"), BorderBrush = Palette.Brush("Rs.Stroke"), BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10), Margin = new Thickness(0, 0, 0, 6), Child = panel,
            },
        };

        var loading = false;
        void CommitStyle(BackgroundStyle next) => apply(next with { Enabled = true });

        TextBlock Label(string key) => new()
        {
            Text = L10n.T(key), Foreground = Palette.Brush("Rs.TextMuted"), FontSize = 11.5, Margin = new Thickness(0, 6, 0, 4),
        };

        Button Chip(string text, Action onClick)
        {
            var b = new Button { Content = text, Margin = new Thickness(0, 0, 4, 4), Padding = new Thickness(8, 3, 8, 3) };
            b.Click += (_, _) => { if (!loading) onClick(); };
            return b;
        }

        // Source mode
        panel.Children.Add(Label("annotate.bg.source"));
        var sourceWrap = new WrapPanel();
        var patternSection = new StackPanel();
        var solidSection = new StackPanel();
        var wallpaperSection = new StackPanel();
        foreach (var (kind, key) in new[]
                 {
                     (BackdropSourceKind.Gradient, "annotate.bg.source.gradient"),
                     (BackdropSourceKind.Pattern, "annotate.bg.source.pattern"),
                     (BackdropSourceKind.Wallpaper, "annotate.bg.source.wallpaper"),
                     (BackdropSourceKind.Solid, "annotate.bg.source.solid"),
                 })
        {
            sourceWrap.Children.Add(Chip(L10n.T(key), () =>
            {
                CommitStyle(current() with { SourceKind = kind });
                SyncVisibility(current().SourceKind);
            }));
        }
        panel.Children.Add(sourceWrap);

        void SyncVisibility(BackdropSourceKind kind)
        {
            patternSection.Visibility = kind == BackdropSourceKind.Pattern ? Visibility.Visible : Visibility.Collapsed;
            solidSection.Visibility = kind == BackdropSourceKind.Solid ? Visibility.Visible : Visibility.Collapsed;
            wallpaperSection.Visibility = kind == BackdropSourceKind.Wallpaper ? Visibility.Visible : Visibility.Collapsed;
        }

        // Pattern chips
        patternSection.Children.Add(Label("annotate.bg.pattern"));
        var patWrap = new WrapPanel();
        foreach (var (pKind, key) in new[]
                 {
                     (BackdropPatternKind.Dots, "annotate.bg.pattern.dots"),
                     (BackdropPatternKind.Grid, "annotate.bg.pattern.grid"),
                     (BackdropPatternKind.Diagonal, "annotate.bg.pattern.diagonal"),
                     (BackdropPatternKind.Crosshatch, "annotate.bg.pattern.crosshatch"),
                     (BackdropPatternKind.Ripples, "annotate.bg.pattern.ripples"),
                     (BackdropPatternKind.Topo, "annotate.bg.pattern.topo"),
                     (BackdropPatternKind.Paper, "annotate.bg.pattern.paper"),
                     (BackdropPatternKind.Fluted, "annotate.bg.pattern.fluted"),
                 })
        {
            patWrap.Children.Add(Chip(L10n.T(key), () => CommitStyle(current() with { SourceKind = BackdropSourceKind.Pattern, Pattern = pKind })));
        }
        patternSection.Children.Add(patWrap);
        panel.Children.Add(patternSection);

        // Solid swatches
        var solidWrap = new WrapPanel { Margin = new Thickness(0, 4, 0, 2) };
        foreach (var hex in BackgroundStyle.SolidPresets)
        {
            var color = BackdropStudioMath.TryParseHexColor(hex, out var r, out var g, out var b)
                ? Color.FromRgb(r, g, b) : Colors.SlateGray;
            var sw = new Button
            {
                Width = 22, Height = 22, Margin = new Thickness(0, 0, 4, 4),
                Background = new SolidColorBrush(color), ToolTip = hex,
            };
            sw.Click += (_, _) => CommitStyle(current() with { SourceKind = BackdropSourceKind.Solid, SolidHex = hex });
            solidWrap.Children.Add(sw);
        }
        solidSection.Children.Add(solidWrap);
        panel.Children.Add(solidSection);

        // Wallpaper controls
        var wpRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 4) };
        var wpPick = new Button { Content = L10n.T("annotate.bg.wallpaperPick"), Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(0, 0, 6, 0) };
        wpPick.Click += (_, _) =>
        {
            var owner = Window.GetWindow(button) ?? Window.GetWindow(wpPick);
            popup.IsOpen = false;
            var dlg = new OpenFileDialog { Filter = "Images|*.png;*.jpg;*.jpeg;*.webp;*.bmp" };
            if (DialogOwner.ShowDialog(dlg, owner) == true)
                CommitStyle(current() with { SourceKind = BackdropSourceKind.Wallpaper, WallpaperPath = dlg.FileName });
        };
        wpRow.Children.Add(wpPick);
        foreach (var (fit, key) in new[]
                 {
                     (WallpaperFitMode.Fill, "annotate.bg.wallpaperFit.fill"),
                     (WallpaperFitMode.Fit, "annotate.bg.wallpaperFit.fit"),
                     (WallpaperFitMode.Tile, "annotate.bg.wallpaperFit.tile"),
                 })
        {
            wpRow.Children.Add(Chip(L10n.T(key), () => CommitStyle(current() with { SourceKind = BackdropSourceKind.Wallpaper, WallpaperFit = fit })));
        }
        wallpaperSection.Children.Add(wpRow);

        var blurSlider = new Slider { Minimum = 0, Maximum = 24, Value = 0 };
        blurSlider.PreviewMouseLeftButtonUp += (_, _) => { if (!loading) CommitStyle(current() with { WallpaperBlur = blurSlider.Value }); };
        wallpaperSection.Children.Add(Label("annotate.bg.wallpaperBlur"));
        wallpaperSection.Children.Add(blurSlider);

        var dimSlider = new Slider { Minimum = 0, Maximum = 0.65, Value = 0 };
        dimSlider.PreviewMouseLeftButtonUp += (_, _) => { if (!loading) CommitStyle(current() with { WallpaperDim = dimSlider.Value }); };
        wallpaperSection.Children.Add(Label("annotate.bg.wallpaperDim"));
        wallpaperSection.Children.Add(dimSlider);
        panel.Children.Add(wallpaperSection);

        // Lighting
        panel.Children.Add(Label("annotate.bg.lighting"));
        var lightWrap = new WrapPanel();
        foreach (var (lk, key) in new[]
                 {
                     (BackdropLightingKind.None, "annotate.bg.lighting.none"),
                     (BackdropLightingKind.WindowFrame, "annotate.bg.lighting.windowFrame"),
                     (BackdropLightingKind.Foliage, "annotate.bg.lighting.foliage"),
                     (BackdropLightingKind.Blinds, "annotate.bg.lighting.blinds"),
                     (BackdropLightingKind.StudioBeam, "annotate.bg.lighting.studioBeam"),
                     (BackdropLightingKind.Prism, "annotate.bg.lighting.prism"),
                 })
        {
            lightWrap.Children.Add(Chip(L10n.T(key), () => CommitStyle(current() with { Lighting = lk })));
        }
        panel.Children.Add(lightWrap);

        // Aspect ratios
        panel.Children.Add(Label("annotate.bg.aspectRatio"));
        var ratioWrap = new WrapPanel();
        foreach (var (ar, text) in new[]
                 {
                     (BackdropAspectRatio.Auto, L10n.T("annotate.bg.aspectRatio.auto")),
                     (BackdropAspectRatio.Square1x1, "1:1"),
                     (BackdropAspectRatio.Classic4x3, "4:3"),
                     (BackdropAspectRatio.Portrait3x4, "3:4"),
                     (BackdropAspectRatio.Wide16x9, "16:9"),
                     (BackdropAspectRatio.Story9x16, "9:16"),
                     (BackdropAspectRatio.Social191x1, "1.91:1"),
                     (BackdropAspectRatio.WeChat235x1, "2.35:1"),
                 })
        {
            ratioWrap.Children.Add(Chip(text, () => CommitStyle(current() with { AspectRatio = ar })));
        }
        panel.Children.Add(ratioWrap);

        // Inset & CornerRadius
        var insetSlider = new Slider { Minimum = 0, Maximum = 64, Value = 0 };
        insetSlider.PreviewMouseLeftButtonUp += (_, _) => { if (!loading) CommitStyle(current() with { Inset = (int)Math.Round(insetSlider.Value) }); };
        panel.Children.Add(Label("annotate.bg.inset"));
        panel.Children.Add(insetSlider);

        var radiusSlider = new Slider { Minimum = 0, Maximum = 32, Value = 12 };
        radiusSlider.PreviewMouseLeftButtonUp += (_, _) => { if (!loading) CommitStyle(current() with { CornerRadius = Math.Round(radiusSlider.Value) }); };
        panel.Children.Add(Label("annotate.bg.cornerRadius"));
        panel.Children.Add(radiusSlider);

        // Chrome & Ambient Shadow
        var toggleRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 2) };
        var chromeCheck = new CheckBox { Content = L10n.T("annotate.bg.windowChrome"), Margin = new Thickness(0, 0, 12, 0) };
        chromeCheck.Click += (_, _) => { if (!loading) CommitStyle(current() with { WindowChrome = chromeCheck.IsChecked == true }); };
        var ambientCheck = new CheckBox { Content = L10n.T("annotate.bg.ambientShadow") };
        ambientCheck.Click += (_, _) => { if (!loading) CommitStyle(current() with { AmbientShadow = ambientCheck.IsChecked == true }); };
        toggleRow.Children.Add(chromeCheck);
        toggleRow.Children.Add(ambientCheck);
        panel.Children.Add(toggleRow);

        button.Click += (_, _) =>
        {
            loading = true;
            var s = current();
            insetSlider.Value = s.Inset;
            radiusSlider.Value = s.CornerRadius;
            blurSlider.Value = s.WallpaperBlur;
            dimSlider.Value = s.WallpaperDim;
            chromeCheck.IsChecked = s.WindowChrome;
            ambientCheck.IsChecked = s.AmbientShadow;
            SyncVisibility(s.SourceKind);
            loading = false;
            popup.IsOpen = true;
        };
        return button;
    }

    private static void PlacementTargetSupport(this Button button)
    {
        button.Margin = new Thickness(8, 0, 0, 0);
        button.Padding = new Thickness(10, 3, 10, 3);
    }

    // ============================================================
    // MARK: - Helpers
    // ============================================================

    private static Button MenuButton(string key, string tipKey) => new()
    {
        Content = L10n.T(key), ToolTip = L10n.T(tipKey),
        Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center,
    };

    private static Popup Popup(UIElement target, FrameworkElement content) => new()
    {
        PlacementTarget = target, Placement = PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true,
        Child = new Border
        {
            Background = Palette.Brush("Rs.WindowBg"), BorderBrush = Palette.Brush("Rs.Stroke"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 4, 0, 0), Child = content,
        },
    };
}
