/**
 * [INPUT]: 依赖 Rockshot.Core.Composer.MockupPreset、Annotate/BackgroundStyle（渐变预设）、Capture/ImageCodec、Clipboard/ClipboardWriter、
 *          Annotate/AnnotateWindow（在编辑器中打开、默认目录）、Theme/Palette、Infrastructure/L10n
 * [OUTPUT]: MockupRenderer（Render：渐变背景 + 3D 倾斜的圆角截图 + 投影）、MockupWindow（预设、背景、复制、保存、在编辑器中打开）
 * [POS]: 标注编辑器的 Mockup 出口，对应 macOS 的 AnnotateMockup。输入是编辑器导出的成图。
 *        渲染用离屏 Viewport3D：透视相机的距离按视角反推，让平放的截图正好是原像素大小；只用白色环境光，颜色不失真。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using Microsoft.Win32;
using Rockshot.App.Capture;
using Rockshot.App.Clipboard;
using Rockshot.App.Infrastructure;
using Rockshot.App.Theme;
using Rockshot.Core.Composer;
using Rockshot.Core.Storage;

namespace Rockshot.App.Annotate;

internal static class MockupRenderer
{
    /// <summary>长边超过这个值时先缩小，控制 3D 渲染的内存。</summary>
    private const double MaxSide = 1800;

    public static BitmapSource Render(BitmapSource image, MockupPreset preset, int gradient)
    {
        var scale = Math.Min(1, MaxSide / Math.Max(image.PixelWidth, image.PixelHeight));
        var w = Math.Round(image.PixelWidth * scale);
        var h = Math.Round(image.PixelHeight * scale);
        // 留白随图片大小缩放：mac 的数值以 800 宽为基准
        var pad = Math.Round(preset.Padding * Math.Max(w, h) / 800);
        var cw = w + pad * 2;
        var ch = h + pad * 2;

        var viewport = new Viewport3D { Width = cw, Height = ch, ClipToBounds = false };
        var fov = preset.FieldOfView;
        var distance = ch / 2 / Math.Tan(fov * Math.PI / 360);
        viewport.Camera = new PerspectiveCamera(new Point3D(0, 0, distance), new Vector3D(0, 0, -1), new Vector3D(0, 1, 0), Math.Min(170, HorizontalFov(fov, cw, ch)));

        var mesh = new MeshGeometry3D
        {
            Positions = [new(-w / 2, h / 2, 0), new(w / 2, h / 2, 0), new(w / 2, -h / 2, 0), new(-w / 2, -h / 2, 0)],
            TextureCoordinates = [new(0, 0), new(1, 0), new(1, 1), new(0, 1)],
            TriangleIndices = [0, 3, 2, 0, 2, 1],
        };
        var material = new DiffuseMaterial(new ImageBrush(Rounded(image, w, h)));
        var model = new GeometryModel3D(mesh, material) { BackMaterial = material };
        var rotation = new Transform3DGroup();
        rotation.Children.Add(new RotateTransform3D(new AxisAngleRotation3D(new Vector3D(0, 0, 1), -preset.RotationZ)));
        rotation.Children.Add(new RotateTransform3D(new AxisAngleRotation3D(new Vector3D(1, 0, 0), -preset.RotationX)));
        rotation.Children.Add(new RotateTransform3D(new AxisAngleRotation3D(new Vector3D(0, 1, 0), preset.RotationY)));
        model.Transform = rotation;
        var group = new Model3DGroup();
        group.Children.Add(new AmbientLight(Colors.White));
        group.Children.Add(model);
        viewport.Children.Add(new ModelVisual3D { Content = group });
        viewport.Effect = new DropShadowEffect { BlurRadius = Math.Max(20, pad * 0.6), ShadowDepth = Math.Max(6, pad * 0.18), Direction = 270, Opacity = 0.35 };
        viewport.Measure(new Size(cw, ch));
        viewport.Arrange(new Rect(0, 0, cw, ch));
        viewport.UpdateLayout();

        var background = new DrawingVisual();
        using (var dc = background.RenderOpen())
        {
            var (from, to) = BackgroundStyle.Presets[Math.Clamp(gradient, 0, BackgroundStyle.Presets.Length - 1)];
            dc.DrawRectangle(new LinearGradientBrush(from, to, new Point(0, 0), new Point(1, 1)), null, new Rect(0, 0, cw, ch));
        }
        var rtb = new RenderTargetBitmap((int)cw, (int)ch, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(background);
        rtb.Render(viewport);
        rtb.Freeze();
        return ImageCodec.Normalize(rtb);
    }

    /// <summary>WPF 的 FieldOfView 是水平视角；这里按竖直视角 fov 换算，让高度方向正好铺满。</summary>
    private static double HorizontalFov(double verticalFov, double width, double height) =>
        2 * Math.Atan(Math.Tan(verticalFov * Math.PI / 360) * width / height) * 180 / Math.PI;

    /// <summary>贴图做成圆角（半径为短边的 2.5%），四角透明。</summary>
    private static BitmapSource Rounded(BitmapSource image, double w, double h)
    {
        var radius = Math.Min(w, h) * 0.025;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.PushClip(new RectangleGeometry(new Rect(0, 0, w, h), radius, radius));
            dc.DrawImage(image, new Rect(0, 0, w, h));
            dc.Pop();
        }
        var rtb = new RenderTargetBitmap((int)w, (int)h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(visual);
        rtb.Freeze();
        return rtb;
    }
}

internal sealed class MockupWindow : Window
{
    private readonly BitmapSource source;
    private readonly Image preview = new() { Stretch = Stretch.Uniform, Margin = new Thickness(24) };
    private readonly Dictionary<string, ToggleButton> presetButtons = [];
    private MockupPreset preset = MockupPreset.All[4];
    private int gradient;

    internal BitmapSource? Output { get; private set; }

    private MockupWindow(BitmapSource image)
    {
        source = image;
        Title = L10n.T("mockup.title");
        Width = 1100;
        Height = 720;
        MinWidth = 760;
        MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Palette.Brush("Rs.WindowBg");

        var side = new StackPanel { Margin = new Thickness(16), Width = 220 };
        side.Children.Add(new TextBlock { Text = L10n.T("mockup.presets"), FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6) });
        foreach (var p in MockupPreset.All)
        {
            var b = new ToggleButton { Content = L10n.T($"mockup.preset.{p.Key}"), HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(0, 0, 0, 4) };
            b.Click += (_, _) => { preset = p; Refresh(); };
            presetButtons[p.Key] = b;
            side.Children.Add(b);
        }
        side.Children.Add(new TextBlock { Text = L10n.T("mockup.background"), FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 14, 0, 6) });
        var swatches = new WrapPanel();
        for (var i = 0; i < BackgroundStyle.Presets.Length; i++)
        {
            var (from, to) = BackgroundStyle.Presets[i];
            var index = i;
            var b = new Button { Width = 26, Height = 26, Margin = new Thickness(0, 0, 6, 6), Style = (Style)Application.Current.Resources["Rs.GradientButton"], Background = new LinearGradientBrush(from, to, 45) };
            b.Click += (_, _) => { gradient = index; Refresh(); };
            swatches.Children.Add(b);
        }
        side.Children.Add(swatches);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(12, 8, 12, 8) };
        actions.Children.Add(Button("mockup.openInEditor", () => { if (Output is { } o) AnnotateWindow.Open(o, null); }));
        actions.Children.Add(Button("annotate.copy", () => { if (Output is { } o) ClipboardWriter.WriteImage(o, null, ingest: true); }));
        var save = Button("annotate.saveAs", Save);
        save.Style = (Style)Application.Current.Resources["Rs.AccentButton"];
        actions.Children.Add(save);

        var root = new Grid();
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        root.ColumnDefinitions.Add(new ColumnDefinition());
        root.RowDefinitions.Add(new RowDefinition());
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var sideHost = new Border { Background = Palette.Brush("Rs.SidebarBg"), Child = side };
        Grid.SetRowSpan(sideHost, 2);
        root.Children.Add(sideHost);
        var stage = new Border { Background = Palette.Brush("Rs.Checker"), Child = preview };
        Grid.SetColumn(stage, 1);
        root.Children.Add(stage);
        var bar = new Border { BorderBrush = Palette.Brush("Rs.Stroke"), BorderThickness = new Thickness(0, 1, 0, 0), Child = actions };
        Grid.SetColumn(bar, 1);
        Grid.SetRow(bar, 1);
        root.Children.Add(bar);
        Content = root;
        Refresh();
    }

    public static MockupWindow Open(BitmapSource image, Window? owner = null)
    {
        var w = new MockupWindow(image) { Owner = owner };
        w.Show();
        return w;
    }

    internal void UsePreset(string key)
    {
        preset = MockupPreset.All.First(p => p.Key == key);
        Refresh();
    }

    private void Refresh()
    {
        foreach (var (key, b) in presetButtons) b.IsChecked = key == preset.Key;
        try
        {
            Output = MockupRenderer.Render(source, preset, gradient);
            preview.Source = Output;
        }
        catch (Exception e)
        {
            Log.Error("Mockup render failed", e);
        }
    }

    private void Save()
    {
        if (Output is not { } image) return;
        var initialDir = AppPaths.ResolveInitialDirectory(AnnotateWindow.DefaultDirectory?.Invoke());
        var dialog = new SaveFileDialog
        {
            Filter = "PNG|*.png|JPEG|*.jpg;*.jpeg|WebP|*.webp",
            FileName = $"Rockshot_Mockup_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.png",
        };
        if (!string.IsNullOrEmpty(initialDir)) dialog.InitialDirectory = initialDir;
        try
        {
            if (dialog.ShowDialog(this) == true)
                File.WriteAllBytes(dialog.FileName, ImageCodec.Encode(image, ImageCodec.FormatFor(dialog.FileName)));
        }
        catch (Exception ex)
        {
            Log.Warn($"Mockup save failed: {ex.Message}");
        }
    }

    private static Button Button(string key, Action onClick)
    {
        var b = new Button { Content = L10n.T(key), Margin = new Thickness(6, 0, 0, 0), Padding = new Thickness(14, 5, 14, 5) };
        b.Click += (_, _) => onClick();
        return b;
    }
}
