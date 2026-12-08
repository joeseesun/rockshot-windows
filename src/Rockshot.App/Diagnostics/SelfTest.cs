/**
 * [INPUT]: 依赖 Shell/AppServices、AppController 与 UrlProtocol、Capture/*、Clipboard/*、Annotate/*、Pin/PinWindow、Settings/SettingsWindow、
 *          Onboarding/WelcomeWindow、Ocr/OcrService、Translate/*、Annotate/AutoRedactor、Rockshot.Core.Ocr、ZXing（生成二维码）
 * [OUTPUT]: SelfTest.RunAsync（逐项真机检查，写 results.json 与每个窗口的 PNG，返回进程退出码）
 * [POS]: 没有 Windows 开发机时的验收手段。CI 在 windows-latest 上运行 Rockshot.exe --selftest <dir>，
 *        再把目录作为 artifact 上传，人工查看截图。数据目录由 Program 指向 <dir>/data，不碰用户数据。
 *        关键项失败返回 1；OCR、表格还原、自动打码、滚动截图、录屏与录制护栏、粘贴栈、翻译、粘贴、快捷键依赖运行环境，只记警告。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Rockshot.App.Annotate;
using Rockshot.App.Capture;
using Rockshot.App.Clipboard;
using Rockshot.App.Infrastructure;
using Rockshot.App.Ocr;
using Rockshot.App.Onboarding;
using Rockshot.App.Pin;
using Rockshot.App.Settings;
using Rockshot.App.Shell;
using Rockshot.App.Translate;
using Rockshot.Core.Clips;
using ZXing;
using ZXing.QrCode;

namespace Rockshot.App.Diagnostics;

internal sealed partial class SelfTest(AppServices services, AppController controller, string outDir)
{
    private sealed record Check(string Name, bool Ok, bool Critical, string Detail);

    private readonly List<Check> checks = [];

    public async Task<int> RunAsync()
    {
        services.Config.General.ExportLocation = Path.Combine(outDir, "exports");
        services.Config.QuickAccess.AutoDismiss = false;
        services.ClipboardMonitor.Start();

        await Step("clipboard.ingest", true, ClipboardIngestAsync);
        await Step("capture.fullscreen", true, CaptureAsync);
        await Step("window.panel", true, PanelAsync);
        await Step("window.annotate", true, AnnotateAsync);
        await Step("window.annotate.extras", true, AnnotateExtrasAsync);
        await Step("annotate.adjust", true, AdjustAsync);
        await Step("composer", true, ComposerAsync);
        await Step("mockup", false, MockupAsync);
        await Step("window.settings", true, SettingsAsync);
        await Step("window.pin", true, PinAsync);
        await Step("pin.super", true, SuperPinAsync);
        await Step("window.welcome", false, WelcomeAsync);
        await Step("window.overlay", true, OverlayAsync);
        await Step("ocr", false, OcrAsync);
        await Step("ocr.table", false, TableAsync);
        await Step("redact", false, RedactAsync);
        await Step("qr", true, QrAsync);
        await Step("capture.scrolling", false, ScrollingAsync);
        await Step("record.mp4", false, () => RecordAsync(Rockshot.Core.Config.RecordingOutput.Video));
        await Step("record.gif", false, () => RecordAsync(Rockshot.Core.Config.RecordingOutput.Gif));
        await Step("record.mutedMic", false, MutedMicAsync);
        await Step("record.discard", false, DiscardAsync);
        await Step("record.desktopIcons", false, DesktopIconsAsync);
        await Step("paste.stack", false, PasteStackAsync);
        await Step("panel.slash", true, SlashSearchAsync);
        await Step("translate", false, TranslateAsync);
        await Step("link", true, LinkAsync);
        await Step("paste", false, PasteAsync);
        await Step("hotkeys", false, HotkeysAsync);
        await Step("desktop", false, async () => { await Idle(400); SaveScreen("desktop"); return "ok"; });

        var json = JsonSerializer.Serialize(new
        {
            version = AppInfo.Version,
            os = Environment.OSVersion.VersionString,
            monitors = Monitors.All().Select(m => $"{m.Device} {m.Bounds.Width}x{m.Bounds.Height}@{m.Bounds.X},{m.Bounds.Y}"),
            checks,
        }, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(Path.Combine(outDir, "results.json"), json);
        foreach (var c in checks) Console.WriteLine($"{(c.Ok ? "PASS" : c.Critical ? "FAIL" : "WARN")} {c.Name}: {c.Detail}");
        return checks.Any(c => c.Critical && !c.Ok) ? 1 : 0;
    }

    private async Task Step(string name, bool critical, Func<Task<string>> body)
    {
        try
        {
            checks.Add(new Check(name, true, critical, await body()));
        }
        catch (Exception e)
        {
            Log.Error($"Self-test {name} failed", e);
            checks.Add(new Check(name, false, critical, e.Message));
        }
    }

    // ============================================================
    // MARK: - Checks
    // ============================================================

    private async Task<string> ClipboardIngestAsync()
    {
        var samples = new (Action Write, ClipKind Expected)[]
        {
            (() => System.Windows.Clipboard.SetText("Rockshot self-test plain text"), ClipKind.Text),
            (() => System.Windows.Clipboard.SetText("https://github.com/joeseesun/rockshot-windows"), ClipKind.Link),
            (() => System.Windows.Clipboard.SetText("public static int Main(string[] args)\n{\n    return 0;\n}"), ClipKind.Code),
            (() => System.Windows.Clipboard.SetText("#2563EB"), ClipKind.Color),
            (() => System.Windows.Clipboard.SetImage(SampleImage(320, 200, "Clipboard image")), ClipKind.Image),
            (() =>
            {
                var file = Path.Combine(outDir, "sample.txt");
                File.WriteAllText(file, "sample");
                System.Windows.Clipboard.SetFileDropList([file]);
            }, ClipKind.File),
        };
        var missing = new List<string>();
        foreach (var (write, expected) in samples)
        {
            write();
            await Idle(450);
            var latest = services.Store.AllClips().OrderByDescending(c => c.CreatedAt).FirstOrDefault();
            if (latest?.Kind != expected) missing.Add($"{expected}→{latest?.Kind.ToString() ?? "none"}");
        }
        if (missing.Count > 0) throw new InvalidOperationException("kind mismatch: " + string.Join(", ", missing));
        return $"{services.Store.AllClips().Count} clips";
    }

    private async Task<string> CaptureAsync()
    {
        var shots = await controller.Capture.FullscreenAsync();
        if (shots.Count == 0) throw new InvalidOperationException("no monitor captured");
        foreach (var shot in shots) controller.PostCapture.Handle(shot);
        await Idle(600);
        var exported = Directory.GetFiles(Path.Combine(outDir, "exports"));
        if (exported.Length < shots.Count) throw new InvalidOperationException($"saved {exported.Length} of {shots.Count}");
        if (controller.QuickAccess.Cards.Count == 0) throw new InvalidOperationException("no quick access card");
        SaveScreen("quick-access");
        return $"{shots.Count} shots, {shots[0].Image.PixelWidth}x{shots[0].Image.PixelHeight}";
    }

    private async Task<string> PanelAsync()
    {
        controller.Panel.ShowPanel();
        await Idle(700);
        SaveWindow(controller.Panel, "panel");
        controller.Panel.Hide();
        return "rendered";
    }

    private async Task<string> AnnotateAsync()
    {
        var w = AnnotateWindow.Open(SampleImage(900, 560, "Annotate"), null);
        var doc = w.Canvas.Document;
        w.Canvas.Commit(() =>
        {
            doc.Items.Add(new BoxAnnotation { Kind = BoxKind.Rectangle, Rect = new Rect(80, 80, 260, 140) });
            doc.Items.Add(new LineAnnotation { A = new Point(420, 380), B = new Point(560, 260), Arrow = true });
            doc.Items.Add(new CounterAnnotation { Center = new Point(640, 140), Number = 1 });
            doc.Items.Add(new TextAnnotation { Origin = new Point(420, 420), Text = "Rockshot 标注" });
            doc.Items.Add(new BoxAnnotation { Kind = BoxKind.Blur, Rect = new Rect(600, 360, 200, 120) });
        });
        await Idle(500);
        SaveWindow(w, "annotate");
        Save(w.RenderForTest(), "annotate-export");
        w.MarkClean();
        w.Close();
        return $"{doc.Items.Count} annotations";
    }

    /// <summary>第二批标注：平铺水印、两枚印章、带马赛克的放大镜、两条测量线；截窗口并导出。</summary>
    private async Task<string> AnnotateExtrasAsync()
    {
        var w = AnnotateWindow.Open(SampleImage(900, 560, "Extras"), null, AnnotateTool.Measure);
        var doc = w.Canvas.Document;
        w.Canvas.Commit(() =>
        {
            doc.Items.Add(new BoxAnnotation { Kind = BoxKind.Blur, Rect = new Rect(360, 250, 70, 80) });
            doc.Items.Add(new MagnifierAnnotation { Source = new Point(440, 290), Lens = new Point(180, 150), Color = Colors.White });
            doc.Items.Add(new StampAnnotation { Sticker = "zhHighlight", Center = new Point(620, 110) });
            doc.Items.Add(new StampAnnotation { Sticker = "approved", Center = new Point(620, 190) });
            doc.Items.Add(new StampAnnotation { Sticker = "heart", Center = new Point(800, 150), Stroke = 8 });
            doc.Items.Add(new MeasureAnnotation { A = new Point(80, 470), B = new Point(520, 470) });
            doc.Items.Add(new MeasureAnnotation { A = new Point(700, 300), B = new Point(820, 520), Color = Color.FromRgb(0x3B, 0x82, 0xF6) });
            doc.Items.Add(new WatermarkAnnotation { Text = "Rockshot 乔木", Style = Rockshot.Core.Annotate.WatermarkStyle.Tiled, Area = new Rect(0, 0, 900, 560), Color = Colors.Black });
        });
        await Idle(500);
        SaveWindow(w, "annotate-extras");
        Save(w.RenderForTest(), "annotate-extras-export");
        w.MarkClean();
        w.Close();
        return $"{doc.Items.Count} annotations";
    }

    private async Task<string> SettingsAsync()
    {
        SettingsWindow.ShowSingle(services);
        var w = SettingsWindow.Instance ?? throw new InvalidOperationException("settings did not open");
        foreach (var page in new[] { "general", "capture", "quickAccess", "clipboard", "shortcuts", "advanced", "about" })
        {
            w.Navigate(page);
            await Idle(300);
            SaveWindow(w, $"settings-{page}");
            if (page == "capture" && Scrollable(w) is { } scroll)
            {
                scroll.ScrollToEnd();
                await Idle(200);
                SaveWindow(w, "settings-capture-end");
            }
        }
        w.Close();
        return "7 pages";
    }

    private async Task<string> TranslateAsync()
    {
        const string source = "Screenshot translation works on Windows.";
        var options = new Rockshot.Core.Config.RockshotConfig.TranslateSection
        {
            SelectedEngine = "free:google",
            EnabledEngines = ["free:google"],
        };
        var card = new TranslationCard(source, options, _ => { }, resnipAsync: () => Task.FromResult<TranslationResnipResult?>(null), openSettings: () => { }, autoStart: false);
        card.ShowNear(new Int32Rect(120, 120, 420, 80));
        var text = await TranslationService.TranslateAsync(source, "zh-CN", options);
        card.ShowResult(text);
        await Idle(300);
        SaveWindow(card, "translate");
        card.Close();
        if (!text.Any(c => c >= 0x4E00 && c <= 0x9FFF)) throw new InvalidOperationException($"no Chinese in result: {text}");
        return text;
    }

    /// <summary>注册 rockshot://，读回注册表核对命令行；再走一遍链接分派，应打开设置的「关于」页。</summary>
    private async Task<string> LinkAsync()
    {
        UrlProtocol.Ensure();
        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Classes\rockshot\shell\open\command");
        var command = key?.GetValue(null) as string ?? throw new InvalidOperationException("protocol not registered");
        if (!command.EndsWith("\"%1\"")) throw new InvalidOperationException($"bad command: {command}");
        controller.HandleExternalArgs(["rockshot://settings/about"]);
        await Idle(300);
        var w = SettingsWindow.Instance ?? throw new InvalidOperationException("settings did not open");
        SaveWindow(w, "link-settings-about");
        w.Close();
        UrlProtocol.Remove();
        return command;
    }

    private async Task<string> PinAsync()
    {
        var w = PinWindow.Open(SampleImage(400, 240, "Pinned"));
        await Idle(300);
        SaveWindow(w, "pin");
        w.Close();
        return "rendered";
    }

    private async Task<string> WelcomeAsync()
    {
        WelcomeWindow.ShowOnce(services.Paths.DataDir, services.Config, () => { });
        await Idle(400);
        var w = Application.Current.Windows.OfType<WelcomeWindow>().FirstOrDefault()
                ?? throw new InvalidOperationException("welcome did not open");
        SaveWindow(w, "welcome");
        w.Close();
        return "rendered";
    }

    private async Task<string> OverlayAsync()
    {
        var screen = ScreenGrabber.Grab(includeCursor: false);
        var session = SelectionSession.ShowForInspection(screen, WindowFinder.List());
        await Idle(400);
        if (session.Overlays.FirstOrDefault() is { } primary)
        {
            primary.InspectAtScreenPoint(
                primary.Monitor.Bounds.X + primary.Monitor.Bounds.Width / 2,
                primary.Monitor.Bounds.Y + primary.Monitor.Bounds.Height / 2);
        }
        await Idle(200);
        SaveScreen("overlay");
        session.Cancel();

        // 纯白悬停窗口复现（#FFFFFF 无暗色遮罩）：断言十字虚线在纯白背景上仍有深色对比像素
        var whitePixels = new byte[screen.Bounds.Width * screen.Bounds.Height * 4];
        Array.Fill(whitePixels, (byte)0xFF);
        var whiteBitmap = BitmapSource.Create(
            screen.Bounds.Width, screen.Bounds.Height, 96, 96,
            PixelFormats.Bgra32, null, whitePixels, screen.Bounds.Width * 4);
        whiteBitmap.Freeze();
        var whiteScreen = new ScreenImage(whiteBitmap, screen.Bounds, screen.Monitors);
        var fullWhiteWindows = screen.Monitors
            .Select(m => new WindowCandidate(IntPtr.Zero, m.Bounds, "WhiteCanvas", null))
            .ToList();
        var lightSession = SelectionSession.ShowForInspection(whiteScreen, fullWhiteWindows);
        try
        {
            await Idle(400);
            var w = lightSession.Overlays.FirstOrDefault() ?? throw new InvalidOperationException("no overlay window");
            w.InspectAtScreenPoint(
                w.Monitor.Bounds.X + w.Monitor.Bounds.Width / 2,
                w.Monitor.Bounds.Y + w.Monitor.Bounds.Height / 2);
            await Idle(200);
            var rendered = RenderWindow(w);
            Save(rendered, "overlay-light");

            var sampleW = Math.Min(120, rendered.PixelWidth / 4);
            var sampleX = Math.Max(8, rendered.PixelWidth / 2 - sampleW - 40);
            var sampleY = Math.Clamp(rendered.PixelHeight / 2 - 4, 0, Math.Max(0, rendered.PixelHeight - 9));
            var sampleH = Math.Min(9, rendered.PixelHeight - sampleY);
            var band = new byte[sampleW * sampleH * 4];
            rendered.CopyPixels(new Int32Rect(sampleX, sampleY, sampleW, sampleH), band, sampleW * 4, 0);
            var darkest = 255;
            for (var i = 0; i < band.Length; i += 4)
                darkest = Math.Min(darkest, Math.Min(band[i], Math.Min(band[i + 1], band[i + 2])));
            if (darkest > 210)
                throw new InvalidOperationException($"crosshair invisible on white backdrop (darkest={darkest})");
        }
        finally
        {
            lightSession.Cancel();
        }
        return $"{screen.Monitors.Count} monitors, light contrast ok";
    }

    private async Task<string> OcrAsync()
    {
        if (!OcrService.IsAvailable) throw new InvalidOperationException("no OCR language installed");
        var text = await OcrService.RecognizeAsync(SampleImage(900, 200, "Rockshot OCR 2026"));
        if (!text.Contains("Rockshot", StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException($"got '{text}'");
        return text;
    }

    /// <summary>画一张三列价格表，断言识别为 4 行 3 列并输出 TSV、Markdown 供人工查看。</summary>
    private async Task<string> TableAsync()
    {
        var image = TextImage(900, 260,
        [
            (40, 30, "Product"), (420, 30, "Qty"), (640, 30, "Price"),
            (40, 90, "Apple pie"), (420, 90, "3"), (640, 90, "12.50"),
            (40, 150, "Banana"), (420, 150, "10"), (640, 150, "4.00"),
            (40, 210, "Cherry tart"), (420, 210, "2"), (640, 210, "7.25"),
        ]);
        Save(image, "ocr-table-source");
        var result = Rockshot.Core.Ocr.OcrStructuredAnalyzer.Analyze(await OcrService.RecognizeLinesAsync(image));
        File.WriteAllText(Path.Combine(outDir, "ocr-table.md"), result.Table?.Markdown ?? result.PreferredText);
        if (result.Table is not { RowCount: 4, ColumnCount: 3 } table)
            throw new InvalidOperationException($"kind={result.Kind} text='{result.PreferredText}'");
        ClipboardWriter.WriteTable(table.Tsv, table.Html, ingest: false);
        return table.Tsv.Replace("\t", " | ").Replace("\n", " / ");
    }

    /// <summary>画含邮箱、手机号、令牌的假信息，跑自动打码，保存窗口与导出图。</summary>
    private async Task<string> RedactAsync()
    {
        var image = TextImage(900, 300,
        [
            (40, 40, "Name: Demo User"),
            (40, 100, "Email: demo.user@example.com"),
            (40, 160, "Phone: 138 1234 5678"),
            (40, 220, "token=AKIAIOSFODNN7EXAMPLE"),
        ]);
        var w = AnnotateWindow.Open(image, null);
        await Idle(300);
        var count = await AutoRedactor.ApplyAsync(w.Canvas, Rockshot.Core.Privacy.RedactionTarget.All);
        await Idle(300);
        SaveWindow(w, "redact");
        Save(w.RenderForTest(), "redact-export");
        w.MarkClean();
        w.Close();
        if (count < 3) throw new InvalidOperationException($"only {count} regions");
        return $"{count} regions";
    }

    private static BitmapSource TextImage(int width, int height, (double X, double Y, string Text)[] items)
    {
        var visual = new DrawingVisual();
        using (var ctx = visual.RenderOpen())
        {
            ctx.DrawRectangle(Brushes.White, null, new Rect(0, 0, width, height));
            foreach (var (x, y, label) in items)
                ctx.DrawText(new FormattedText(label, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    new Typeface("Segoe UI"), 28, Brushes.Black, 1), new Point(x, y));
        }
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    /// <summary>打开一个 200 行的长页面，真实发送滚轮，断言拼出的长图至少是视口的 3 倍高。</summary>
    private async Task<string> ScrollingAsync()
    {
        var list = new StackPanel();
        for (var i = 0; i < 200; i++)
            list.Children.Add(new TextBlock
            {
                Text = $"Line {i:000} · Rockshot scrolling capture 滚动长截图 {new string('■', i % 17 + 1)}",
                FontSize = 18, Margin = new Thickness(12, 4, 12, 4),
                Foreground = new SolidColorBrush(Color.FromRgb((byte)(i * 37 % 200), (byte)(i * 91 % 200), (byte)(i * 53 % 200))),
            });
        var header = new Border { Height = 48, Background = new SolidColorBrush(Color.FromRgb(0x25, 0x63, 0xEB)), Child = new TextBlock { Text = "Sticky header", Foreground = Brushes.White, FontSize = 18, Margin = new Thickness(12) } };
        var root = new DockPanel { Background = Brushes.White };
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);
        root.Children.Add(new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        var w = new Window { Width = 640, Height = 480, Left = 60, Top = 60, Content = root, Topmost = true, WindowStyle = WindowStyle.None, Title = "Scrolling test" };
        w.Show();
        w.Activate();
        await Idle(500);
        var dpi = VisualTreeHelper.GetDpi(w);
        var origin = root.PointToScreen(new Point(0, 0));
        var region = new Int32Rect((int)origin.X, (int)origin.Y, (int)(root.ActualWidth * dpi.DpiScaleX), (int)(root.ActualHeight * dpi.DpiScaleY));
        var image = await ScrollingCapture.RunAsync(region) ?? throw new InvalidOperationException("no image");
        w.Close();
        Save(image, "scrolling");
        if (image.PixelHeight < region.Height * 3) throw new InvalidOperationException($"only {image.PixelHeight}px from {region.Height}px viewport");
        return $"{region.Width}x{region.Height} → {image.PixelWidth}x{image.PixelHeight}";
    }

    /// <summary>
    /// 录一个动画窗口：MP4 3 秒、GIF 2 秒。MP4 用系统 MediaClip 读回时长并抽一帧存图，
    /// GIF 用 WPF 解码数帧并存第一帧，人工核对方向、颜色与内容。
    /// </summary>
    private async Task<string> RecordAsync(Rockshot.Core.Config.RecordingOutput output)
    {
        var box = new Border { Width = 80, Height = 80, Background = new SolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44)), HorizontalAlignment = HorizontalAlignment.Left };
        var label = new TextBlock { FontSize = 28, Margin = new Thickness(16), Foreground = Brushes.Black };
        var panel = new StackPanel { Background = new SolidColorBrush(Color.FromRgb(0xEF, 0xF6, 0xFF)) };
        panel.Children.Add(label);
        panel.Children.Add(box);
        var w = new Window { Width = 480, Height = 300, Left = 80, Top = 80, Content = panel, Topmost = true, WindowStyle = WindowStyle.None };
        var started = DateTime.Now;
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        timer.Tick += (_, _) =>
        {
            var t = (DateTime.Now - started).TotalSeconds;
            label.Text = $"Rockshot REC {t:0.0}s";
            box.Margin = new Thickness(16 + t * 100 % 360, 8, 0, 0);
        };
        w.Show();
        timer.Start();
        await Idle(400);
        var dpi = VisualTreeHelper.GetDpi(w);
        var origin = panel.PointToScreen(new Point(0, 0));
        var region = new Int32Rect((int)origin.X, (int)origin.Y, (int)(panel.ActualWidth * dpi.DpiScaleX), (int)(panel.ActualHeight * dpi.DpiScaleY));
        services.Config.Recording.Output = output;
        services.Config.Recording.Microphone = false;
        var seconds = output == Rockshot.Core.Config.RecordingOutput.Video ? 3 : 2;
        var path = (await controller.Recording.RecordForTestAsync(region, TimeSpan.FromSeconds(seconds)))!;
        timer.Stop();
        w.Close();
        var size = new FileInfo(path).Length;
        File.Copy(path, Path.Combine(outDir, Path.GetFileName(path)), overwrite: true);
        if (output == Rockshot.Core.Config.RecordingOutput.Gif)
        {
            await using var gifStream = File.OpenRead(path);
            var decoder = new GifBitmapDecoder(gifStream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            Save(decoder.Frames[0], "record-gif-frame");
            if (decoder.Frames.Count < 5) throw new InvalidOperationException($"only {decoder.Frames.Count} GIF frames");
            return $"{decoder.Frames.Count} frames, {size / 1024} KB";
        }
        var file = await Windows.Storage.StorageFile.GetFileFromPathAsync(path);
        var clip = await Windows.Media.Editing.MediaClip.CreateFromFileAsync(file);
        var composition = new Windows.Media.Editing.MediaComposition();
        composition.Clips.Add(clip);
        using var thumb = await composition.GetThumbnailAsync(TimeSpan.FromSeconds(1.5), region.Width, region.Height, Windows.Media.Editing.VideoFramePrecision.NearestFrame);
        using var thumbStream = System.IO.WindowsRuntimeStreamExtensions.AsStreamForRead(thumb);
        Save(BitmapFrame.Create(thumbStream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad), "record-mp4-frame");
        var duration = clip.OriginalDuration.TotalSeconds;
        if (duration < seconds - 1) throw new InvalidOperationException($"duration {duration:0.0}s");
        return $"{duration:0.0}s, {size / 1024} KB";
    }

    private Task<string> QrAsync()
    {
        const string content = "https://github.com/joeseesun/rockshot-windows";
        var writer = new BarcodeWriterPixelData
        {
            Format = BarcodeFormat.QR_CODE,
            Options = new QrCodeEncodingOptions { Width = 300, Height = 300, Margin = 2 },
        };
        var data = writer.Write(content);
        var bitmap = BitmapSource.Create(data.Width, data.Height, 96, 96, PixelFormats.Bgra32, null, data.Pixels, data.Width * 4);
        var decoded = OcrService.DecodeQr(bitmap);
        if (!decoded.Contains(content)) throw new InvalidOperationException($"decoded [{string.Join(",", decoded)}]");
        return Task.FromResult(content);
    }

    private async Task<string> PasteAsync()
    {
        var box = new TextBox { Width = 360, Margin = new Thickness(20) };
        var w = new Window { Title = "Paste target", Content = box, SizeToContent = SizeToContent.WidthAndHeight, Topmost = true };
        w.Show();
        w.Activate();
        box.Focus();
        await Idle(300);
        services.Library.CopyText("paste-check-42");
        await Paster.PasteIntoAsync(new System.Windows.Interop.WindowInteropHelper(w).Handle);
        await Idle(500);
        var got = box.Text;
        w.Close();
        if (!got.Contains("paste-check-42")) throw new InvalidOperationException($"textbox has '{got}'");
        return "pasted";
    }

    private Task<string> HotkeysAsync()
    {
        var conflicts = services.Hotkeys.Apply(services.Config.Shortcuts);
        services.Hotkeys.Suspend();
        if (conflicts.Count > 0) throw new InvalidOperationException("conflicts: " + string.Join(", ", conflicts));
        return Task.FromResult($"{services.Config.Shortcuts.Count(s => s.Value.Length > 0)} registered");
    }

    // ============================================================
    // MARK: - Helpers
    // ============================================================

    /// <summary>窗口里第一个内容超出可视区的 ScrollViewer（设置页正文）。</summary>
    private static ScrollViewer? Scrollable(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is ScrollViewer { ScrollableHeight: > 0 } hit) return hit;
            if (Scrollable(child) is { } deeper) return deeper;
        }
        return null;
    }

    private static async Task Idle(int ms)
    {
        await Task.Delay(ms);
        await Application.Current.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }

    /// <summary>窗口内容按 DIP 渲染，不受遮挡影响。根元素的 Margin 计入画面，用 VisualBrush 平移绘制。</summary>
    private void SaveWindow(Window w, string name) => Save(RenderWindow(w), name);

    private static RenderTargetBitmap RenderWindow(Window w)
    {
        w.UpdateLayout();
        var root = (FrameworkElement)w.Content;
        var m = root.Margin;
        var size = new Size(root.ActualWidth + m.Left + m.Right, root.ActualHeight + m.Top + m.Bottom);
        var dpi = VisualTreeHelper.GetDpi(root);
        var width = (int)Math.Ceiling(size.Width * dpi.DpiScaleX);
        var height = (int)Math.Ceiling(size.Height * dpi.DpiScaleY);
        if (root.ActualWidth == 0 || root.ActualHeight == 0) throw new InvalidOperationException($"{w.GetType().Name} has zero size");
        var visual = new DrawingVisual();
        using (var ctx = visual.RenderOpen())
        {
            ctx.DrawRectangle(w.Background ?? Brushes.White, null, new Rect(size));
            ctx.DrawRectangle(new VisualBrush(root), null, new Rect(m.Left, m.Top, root.ActualWidth, root.ActualHeight));
        }
        var target = new RenderTargetBitmap(width, height, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        target.Render(visual);
        target.Freeze();
        return target;
    }

    /// <summary>真实屏幕像素：覆盖层、快速访问卡片这种分层窗口要看合成后的样子。</summary>
    private void SaveScreen(string name) => Save(ScreenGrabber.Grab(includeCursor: false).Bitmap, name);

    private void Save(BitmapSource image, string name) =>
        File.WriteAllBytes(Path.Combine(outDir, $"{name}.png"), ImageCodec.EncodePng(image));

    private static BitmapSource SampleImage(int width, int height, string label)
    {
        var visual = new DrawingVisual();
        using (var ctx = visual.RenderOpen())
        {
            var bg = new LinearGradientBrush(Color.FromRgb(0xEF, 0xF6, 0xFF), Color.FromRgb(0xDB, 0xEA, 0xFE), 45);
            ctx.DrawRectangle(bg, null, new Rect(0, 0, width, height));
            var text = new FormattedText(label, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface("Segoe UI Semibold"), Math.Min(64, height / 3.0), new SolidColorBrush(Color.FromRgb(0x17, 0x17, 0x17)), 1);
            ctx.DrawText(text, new Point((width - text.Width) / 2, (height - text.Height) / 2));
        }
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }
}
