/**
 * [INPUT]: 依赖 Shell/AppServices、Shell/TrayIcon、Capture/*、QuickAccess/*、Pin/PinWindow、Annotate/AnnotateWindow、Clipboard/ClipboardPanel、Clipboard/PasteQueueService、Ocr/OcrService 与 OcrResultCard、Settings/SettingsWindow、Updates/UpdateService
 * [OUTPUT]: AppController（Start、Run 快捷键与托盘命令、Open 执行 rockshot:// 链接、识别文字（配置/Alt 裁决快复制或可编辑结果窗并原地接力翻译）、翻译、IQuickAccessActions 实现、HandleExternalArgs）
 * [POS]: 应用的总调度。快捷键、托盘、第二实例传来的参数都汇到这里，再分派给截图、面板、标注、设置。
 *        这里只编排，不画界面、不读写数据库。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Windows;
using System.Windows.Input;
using Rockshot.App.Annotate;
using Rockshot.App.Capture;
using Rockshot.App.Clipboard;
using Rockshot.App.Composer;
using Rockshot.App.Infrastructure;
using Rockshot.App.Ocr;
using Rockshot.App.Pin;
using Rockshot.App.QuickAccess;
using Rockshot.App.Recording;
using Rockshot.App.Translate;
using Rockshot.App.Settings;
using Rockshot.App.Updates;
using Rockshot.Core.Clips;
using Rockshot.Core.Config;
using Rockshot.Core.Input;
using Rockshot.Core.Ocr;
using Rockshot.Core.Storage;
using Rockshot.Core.Translate;

namespace Rockshot.App.Shell;

internal sealed class AppController : IQuickAccessActions
{
    private readonly AppServices services;
    private TrayIcon? tray;

    public CaptureService Capture { get; }
    public PostCaptureHandler PostCapture { get; }
    public QuickAccessManager QuickAccess { get; }
    public ClipboardPanel Panel { get; }
    public RecordingController Recording { get; }
    public PasteQueueService PasteQueue { get; }

    public AppController(AppServices services)
    {
        this.services = services;
        var config = () => services.Config;
        Capture = new CaptureService(
            () => services.Config.Capture.ShowCursor,
            () => services.Config.Capture.ShowMagnifier,
            () => services.Config.Capture.ShowShortcutTips,
            () => services.Config.Capture.IncludeRockshotInScreenshots);
        PostCapture = new PostCaptureHandler(config, services.Paths, services.Library);
        QuickAccess = new QuickAccessManager(config, this);
        Recording = new RecordingController(services, Capture, (title, body, click) => tray?.Notify(title, body, click));
        PasteQueue = new PasteQueueService(services.Library, services);
        Panel = new ClipboardPanel(services.Library)
        {
            OpenSettings = () => SettingsWindow.ShowSingle(services),
            EnqueuePaste = PasteQueue.Enqueue,
            Toast = text => tray?.Notify("Rockshot", text),
            TranslateItem = (item, anchor) => _ = TranslateFeedItemAsync(item, anchor),
            // 剪贴图片的载荷不能被覆盖：以无路径方式打开，保存走另存为
            OpenEditor = (path, item) =>
            {
                if (item is ClipFeedItem) AnnotateWindow.Open(ImageCodec.Load(path), null);
                else AnnotateWindow.OpenFile(path);
            },
        };
        AppSettings.PasteOnSelectProvider = () => services.Config.Clipboard.PasteOnSelect;

        Capture.ChromeVisibilityRequested += QuickAccess.SetChromeVisible;
        PostCapture.QuickAccessRequested += QuickAccess.Add;
        PostCapture.AnnotateRequested += saved => AnnotateWindow.OpenFile(saved.Path);
        AnnotateWindow.Saved = path =>
        {
            services.Library.NotifyFileChanged(path);
            QuickAccess.RefreshFile(path);
        };
        AnnotateWindow.DefaultDirectory = () => PostCapture.InitialExportDirectory;
        AnnotateWindow.WatermarkText = () => services.Config.Annotate.WatermarkText is { Length: > 0 } t ? t : "Rockshot";
        AnnotateWindow.WatermarkTextUsed = text =>
        {
            if (text == services.Config.Annotate.WatermarkText) return;
            services.Config.Annotate.WatermarkText = text;
            services.SaveConfig();
        };
        AnnotateWindow.LastSolidColor = () => services.Config.Annotate.LastSolidColor;
        AnnotateWindow.ScrollWheelAdjustEnabled = () => services.Config.Annotate.ScrollWheelAdjustEnabled;
        AnnotateWindow.ToolDefaults = () => services.Config.Annotate;
        AnnotateWindow.ToolDefaultsChanged = _ => services.SaveConfig();
        AnnotateWindow.LastSolidColorUsed = hex =>
        {
            if (string.Equals(hex, services.Config.Annotate.LastSolidColor, StringComparison.OrdinalIgnoreCase)) return;
            services.Config.Annotate.LastSolidColor = hex;
            services.SaveConfig();
        };
        AnnotateWindow.Library = services.Library;
        ComposerWindow.Library = services.Library;
        PinWindow.OpenInEditor = image => AnnotateWindow.Open(image, null);
        PinWindow.TranslateRecognizedText = (text, rect, image) => OpenTranslationCard(text, rect, sourceImage: image);
        PinWindow.ConfigAccessor = () => services.Config;
        PinWindow.SaveConfigAction = services.SaveConfig;
        PinShelfManager.Shared.OpenInEditor = image => AnnotateWindow.Open(image, null);
        PinShelfManager.Shared.OpenInBento = images =>
        {
            var w = ComposerWindow.Open(ComposerMode.Bento, []);
            w.AddImages(images);
        };
        services.Hotkeys.Triggered += action => _ = RunAsync(action);
    }

    public void Start(bool background)
    {
        tray = new TrayIcon(() => services.Config, () => (services.ClipboardMonitor.Paused, services.ClipboardMonitor.RemainingPauseMinutes));
        tray.Command += cmd => _ = RunAsync(cmd);
        services.ClipboardMonitor.PauseStateChanged += () =>
            tray.SetClipboardPaused(services.ClipboardMonitor.Paused, services.ClipboardMonitor.RemainingPauseMinutes);
        var conflicts = services.Hotkeys.Apply(services.Config.Shortcuts);
        services.ClipboardMonitor.Start();
        services.Library.Prune();

        if (conflicts.Count > 0)
            tray.Notify(L10n.T("notify.hotkeyConflictTitle"),
                string.Join(", ", conflicts.Select(c => services.Config.Shortcuts[c])), () => SettingsWindow.ShowSingle(services, "shortcuts"));
        if (services.ConfigIssues.Count > 0)
            tray.Notify(L10n.T("notify.configInvalidTitle"), services.ConfigIssues[0].Key + ": " + services.ConfigIssues[0].Message);
        if (!background)
            Onboarding.WelcomeWindow.ShowOnce(services.Paths.DataDir, services.Config, () => SettingsWindow.ShowSingle(services));

        UpdateService.StartBackgroundChecks(version => Application.Current.Dispatcher.BeginInvoke(() =>
            tray.Notify(L10n.T("update.readyTitle"), string.Format(L10n.T("update.readyBody"), version), UpdateService.ApplyAndRestart)));
    }

    public void Stop()
    {
        Capture.CancelActiveSelection();
        Recording.Dispose();
        DesktopIcons.RestoreAll();
        PinShelfManager.Shared.Shutdown();
        tray?.Dispose();
    }

    /// <summary>第二个实例启动时的参数。无参数时打开设置。</summary>
    /// <summary>第二实例转来的参数：先按 rockshot:// 路由（含命令行动词），再看旧开关，都不是就打开设置。</summary>
    public void HandleExternalArgs(string[] args)
    {
        if (DeepLink.FromArgs(args) is { } link)
        {
            Open(link);
            return;
        }
        if (args.FirstOrDefault()?.StartsWith(DeepLink.Scheme + ":", StringComparison.OrdinalIgnoreCase) == true)
        {
            tray?.Notify(L10n.T("link.unsupported"), args[0]);
            return;
        }
        var cmd = args.FirstOrDefault()?.ToLowerInvariant();
        switch (cmd)
        {
            case "--background": break;
            case "--clipboard": Panel.ShowPanel(); break;
            case "--capture-area": _ = RunAsync(ShortcutAction.Area); break;
            default: SettingsWindow.ShowSingle(services); break;
        }
    }

    /// <summary>执行一条已解析的链接。Tool 类交给 OpenTool，暂不支持的工具提示一下。</summary>
    public void Open(DeepLink link)
    {
        Log.Info($"Open link: {link.Kind} {link.Action} {link.Page}{link.Tool}");
        switch (link.Kind)
        {
            case DeepLinkKind.Run:
                _ = RunAsync(link.Action);
                break;
            case DeepLinkKind.Settings:
                SettingsWindow.ShowSingle(services, link.Page);
                break;
            case DeepLinkKind.Tool:
                OpenTool(link.Tool!, link.Files);
                break;
        }
    }

    private void OpenTool(string tool, IReadOnlyList<string> files)
    {
        switch (tool)
        {
            case "measure":
                _ = MeasureScreenAsync();
                break;
            case "combine":
                ComposerWindow.Open(ComposerMode.Stitch, files);
                break;
            case "bento":
                ComposerWindow.Open(ComposerMode.Bento, files);
                break;
            case "slicer":
                ComposerWindow.Open(ComposerMode.Slicer, files.Take(1));
                break;
            default:
                tray?.Notify(L10n.T("link.unsupported"), tool);
                break;
        }
    }

    /// <summary>屏幕标尺：截下鼠标所在显示器，直接在标注窗口里用测量工具。</summary>
    private async Task MeasureScreenAsync()
    {
        var shots = await Capture.FullscreenAsync();
        var cursor = System.Windows.Forms.Cursor.Position;
        var shot = shots.FirstOrDefault(s => s.ScreenRect.X <= cursor.X && cursor.X < s.ScreenRect.X + s.ScreenRect.Width
                                            && s.ScreenRect.Y <= cursor.Y && cursor.Y < s.ScreenRect.Y + s.ScreenRect.Height)
                   ?? shots.FirstOrDefault();
        if (shot is not null) AnnotateWindow.Open(shot.Image, null, AnnotateTool.Measure);
    }

    // ============================================================
    // MARK: - Commands
    // ============================================================

    public Task RunAsync(TrayCommand cmd) => cmd switch
    {
        TrayCommand.CaptureArea => RunAsync(ShortcutAction.Area),
        TrayCommand.CaptureFullscreen => RunAsync(ShortcutAction.Fullscreen),
        TrayCommand.CaptureWindow => RunAsync(ShortcutAction.ActiveWindow),
        TrayCommand.RepeatArea => RunAsync(ShortcutAction.RepeatArea),
        TrayCommand.DelayedCapture => RunAsync(ShortcutAction.DelayedCapture),
        TrayCommand.ScrollingCapture => RunAsync(ShortcutAction.ScrollingCapture),
        TrayCommand.Record => RunAsync(ShortcutAction.Record),
        TrayCommand.Translate => RunAsync(ShortcutAction.Translate),
        TrayCommand.CaptureText => RunAsync(ShortcutAction.Ocr),
        TrayCommand.PickColor => RunAsync(ShortcutAction.PickColor),
        TrayCommand.OpenClipboard => RunAsync(ShortcutAction.Clipboard),
        TrayCommand.OpenAnnotate => RunAsync(ShortcutAction.Annotate),
        TrayCommand.OpenComposer => RunAsync(ShortcutAction.ComposeBento),
        _ => RunTrayOnly(cmd),
    };

    private Task RunTrayOnly(TrayCommand cmd)
    {
        switch (cmd)
        {
            case TrayCommand.TogglePauseClipboard:
                services.ClipboardMonitor.Paused = !services.ClipboardMonitor.Paused;
                break;
            case TrayCommand.PauseClipboard30m:
                services.ClipboardMonitor.PauseFor(ClipboardMonitor.TimedPauseDuration);
                break;
            case TrayCommand.IgnoreNextCopy:
                services.ClipboardMonitor.IgnoreNext();
                break;
            case TrayCommand.CollectPasteStack:
                PasteQueue.StartCollecting();
                break;
            case TrayCommand.OpenComposer:
                ComposerWindow.Open(ComposerMode.Stitch, []);
                break;
            case TrayCommand.OpenSettings:
                SettingsWindow.ShowSingle(services);
                break;
            case TrayCommand.CheckForUpdates:
                SettingsWindow.ShowSingle(services, "about");
                break;
            case TrayCommand.OpenDataFolder:
                ShellOpen.OpenFolder(services.Paths.DataDir);
                break;
            case TrayCommand.Quit:
                Application.Current.Shutdown();
                break;
        }
        return Task.CompletedTask;
    }

    public async Task RunAsync(ShortcutAction action)
    {
        try
        {
            switch (action)
            {
                case ShortcutAction.Area:
                    Handle(await Capture.AreaAsync());
                    break;
                case ShortcutAction.Fullscreen:
                    foreach (var shot in await Capture.FullscreenAsync()) Handle(shot);
                    break;
                case ShortcutAction.ActiveWindow:
                    Handle(await Capture.ActiveWindowAsync());
                    break;
                case ShortcutAction.RepeatArea:
                    Handle(await Capture.RepeatAreaAsync());
                    break;
                case ShortcutAction.DelayedCapture:
                    Handle(await Capture.DelayedAsync(services.Config.Capture.DelayedCaptureSeconds));
                    break;
                case ShortcutAction.Ocr:
                    await CaptureTextAsync();
                    break;
                case ShortcutAction.ScrollingCapture:
                    await ScrollingCaptureAsync();
                    break;
                case ShortcutAction.Record:
                    await Recording.ToggleAsync();
                    break;
                case ShortcutAction.Translate:
                    await TranslateCaptureAsync();
                    break;
                case ShortcutAction.PickColor:
                    if (await Capture.PickColorAsync() is { } color)
                    {
                        var hex = $"#{color.R:X2}{color.G:X2}{color.B:X2}";
                        services.Library.CopyText(hex);
                        tray?.Notify(L10n.T("notify.colorCopied"), hex);
                    }
                    break;
                case ShortcutAction.Clipboard:
                    Panel.Toggle();
                    break;
                case ShortcutAction.Annotate:
                    OpenAnnotateFromClipboardOrFile();
                    break;
                case ShortcutAction.ComposeBento:
                    ComposerWindow.Open(ComposerMode.Bento, []);
                    break;
            }
        }
        catch (Exception e)
        {
            Log.Error($"Action {action} failed", e);
            tray?.Notify("Rockshot", e.Message);
        }
    }

    private void Handle(CaptureResult? result)
    {
        if (result is null) return;
        PostCapture.Handle(result);
        if (result.PinImmediately) PinWindow.Open(result.Image, result.ScreenRect);
    }

    /// <summary>
    /// 识别文字截图：按配置 [capture.ocr] 与松手瞬间 Alt 状态裁决交付模式（静默快复制 vs 可编辑结果窗）。
    /// 二维码优先；否则 OCR 后交给 Core 判定结构（表格/代码/纯文本）。
    /// </summary>
    private async Task CaptureTextAsync(bool forceWindow = false)
    {
        var shot = await Capture.SelectTextAsync();
        if (shot is null) return;

        var altHeld = shot.AltHeld || Keyboard.Modifiers.HasFlag(ModifierKeys.Alt);
        var plan = forceWindow
            ? new OcrDeliveryPlan(OpenWindow: true, AutoCopy: false)
            : OcrResultSession.ResolveDelivery(services.Config.Ocr.AfterAction, services.Config.Ocr.WindowAutoCopy, altHeld);

        if (plan.OpenWindow)
        {
            await OpenOcrWindowForShotAsync(shot, plan.AutoCopy);
            return;
        }

        await RunFastCopyOcrAsync(shot);
    }

    private async Task RunFastCopyOcrAsync(CaptureResult shot)
    {
        var codes = await OcrService.DecodeQrAsync(shot.Image);
        if (codes.Count > 0)
        {
            var qr = string.Join("\n", codes);
            services.Library.CopyText(qr);
            tray?.Notify(L10n.T("notify.qrCopied"), qr, OpenIfLink(qr));
            return;
        }

        var result = OcrStructuredAnalyzer.Analyze(await OcrService.RecognizeLinesAsync(shot.Image));
        var text = result.PreferredText;
        if (text.Length == 0)
        {
            tray?.Notify(L10n.T("notify.noText"), OcrService.IsAvailable ? L10n.T("notify.noTextBody") : L10n.T("notify.ocrUnavailable"));
            return;
        }
        switch (result.Kind)
        {
            case OcrStructuredKind.Table when result.Table is { } table:
                ClipboardWriter.WriteTable(table.Tsv, table.Html, ingest: true);
                tray?.Notify(string.Format(L10n.T("notify.tableCopied"), table.RowCount, table.ColumnCount), L10n.T("notify.tableCopiedBody"),
                    () => services.Library.CopyText(table.Markdown));
                break;
            case OcrStructuredKind.Code when result.Code is { } code:
                services.Library.CopyText(code.Text);
                tray?.Notify(string.Format(L10n.T("notify.codeCopied"), code.Text.Split('\n').Length), code.Text);
                break;
            default:
                services.Library.CopyText(text);
                tray?.Notify(string.Format(L10n.T("notify.textCopied"), text.Length), text, OpenIfLink(text));
                break;
        }
    }

    private async Task OpenOcrWindowForShotAsync(CaptureResult shot, bool autoCopy)
    {
        var card = OcrResultCard.OpenRecognizing(
            shot.ScreenRect,
            copyText: s => services.Library.CopyText(s),
            copyTable: (tsv, html) => ClipboardWriter.WriteTable(tsv, html, ingest: true),
            onTranslate: (text, anchorRegion, isPinned, appName, image) =>
                OpenTranslationCard(text, anchorRegion, appName, initialPinned: isPinned, placeInPlace: true, sourceImage: image),
            resnipAsync: onSelected => ResnipForOcrCardAsync(autoCopy, onSelected),
            openSettings: () => SettingsWindow.ShowSingle(services, "ocr"),
            sourceAppName: shot.Context.AppName,
            sourceImage: shot.Image,
            initialShowsImagePane: services.Config.Capture.ComparisonWindowShowsImagePane,
            setShowsImagePane: PersistComparisonShowsImagePane);

        var recognized = await RecognizeShotForCardAsync(shot, autoCopy);
        if (!string.IsNullOrWhiteSpace(recognized.ErrorMessage))
        {
            card.FailRecognition(recognized.ErrorMessage);
            return;
        }
        card.CompleteRecognition(recognized.Text, recognized.Structured, recognized.AutoCopied, recognized.IsQrCode, recognized.SourceAppName);
    }

    private async Task<OcrResnipResult?> ResnipForOcrCardAsync(bool autoCopy, Action<Int32Rect, System.Windows.Media.Imaging.BitmapSource?> onSelected)
    {
        var shot = await Capture.SelectTextAsync();
        if (shot is null) return null;
        onSelected(shot.ScreenRect, shot.Image);
        return await RecognizeShotForCardAsync(shot, autoCopy);
    }

    private async Task<OcrResnipResult> RecognizeShotForCardAsync(CaptureResult shot, bool autoCopy)
    {
        try
        {
            var codes = await OcrService.DecodeQrAsync(shot.Image);
            if (codes.Count > 0)
            {
                var qr = string.Join("\n", codes);
                if (autoCopy) services.Library.CopyText(qr);
                return new OcrResnipResult(qr, null, shot.ScreenRect, shot.Context.AppName, IsQrCode: true, AutoCopied: autoCopy, Image: shot.Image);
            }

            var result = OcrStructuredAnalyzer.Analyze(await OcrService.RecognizeLinesAsync(shot.Image));
            var text = result.PreferredText;
            if (text.Length == 0)
            {
                var msg = OcrService.IsAvailable ? L10n.T("ocr.noTextInline") : L10n.T("notify.ocrUnavailable");
                return new OcrResnipResult("", null, shot.ScreenRect, shot.Context.AppName, ErrorMessage: msg, Image: shot.Image);
            }

            if (autoCopy)
            {
                if (result.Kind == OcrStructuredKind.Table && result.Table is { } table)
                    ClipboardWriter.WriteTable(table.Tsv, table.Html, ingest: true);
                else
                    services.Library.CopyText(text);
            }

            return new OcrResnipResult(text, result, shot.ScreenRect, shot.Context.AppName, IsQrCode: false, AutoCopied: autoCopy, Image: shot.Image);
        }
        catch (Exception e)
        {
            Log.Warn($"OCR window recognition failed: {e.Message}");
            return new OcrResnipResult("", null, shot.ScreenRect, shot.Context.AppName, ErrorMessage: e.Message, Image: shot.Image);
        }
    }

    private static Action? OpenIfLink(string text)
    {
        var trimmed = text.Trim();
        return ClipClassifier.IsLink(trimmed) ? () => ShellOpen.OpenUrl(trimmed) : null;
    }

    /// <summary>先框选区域，再自动滚动拼长图，最后走与普通截图相同的保存、复制、快速访问或完成并标注流程。</summary>
    private async Task ScrollingCaptureAsync()
    {
        var selection = await Capture.AreaAsync();
        if (selection is null) return;
        var result = await Capture.ScrollingWithOutcomeAsync(selection.ScreenRect);
        if (result.Image is null || result.Outcome == Rockshot.Core.Capture.ScrollingCaptureOutcome.Cancelled) return;
        var saved = PostCapture.Handle(selection with { Image = result.Image });
        if (result.Outcome == Rockshot.Core.Capture.ScrollingCaptureOutcome.FinishAndAnnotate && !services.Config.AfterCapture.OpenAnnotate)
            AnnotateWindow.OpenFile(saved.Path);
    }

    /// <summary>框选文字 → 立即弹出识别中翻译卡片（带左侧原图对照）→ OCR 完成后无缝开始翻译。</summary>
    private async Task TranslateCaptureAsync()
    {
        var shot = await Capture.SelectTextAsync();
        if (shot is null) return;
        var card = OpenRecognizingTranslationCard(shot.ScreenRect, shot.Context.AppName, shot.Image);
        try
        {
            var text = (await OcrService.RecognizeAsync(shot.Image)).Trim();
            if (text.Length == 0)
            {
                card.FailRecognition(OcrService.IsAvailable ? L10n.T("translate.noTextInline") : L10n.T("notify.ocrUnavailable"));
                return;
            }
            card.CompleteRecognition(text, shot.Context.AppName);
        }
        catch (Exception e)
        {
            Log.Warn($"Snip translation OCR failed: {e.Message}");
            card.FailRecognition(e.Message);
        }
    }

    private async Task<TranslationResnipResult?> CaptureForTranslationAsync()
    {
        var shot = await Capture.SelectTextAsync();
        if (shot is null) return null;
        var text = (await OcrService.RecognizeAsync(shot.Image)).Trim();
        if (text.Length == 0)
        {
            tray?.Notify(L10n.T("notify.noText"), OcrService.IsAvailable ? L10n.T("notify.noTextBody") : L10n.T("notify.ocrUnavailable"));
            return null;
        }
        return new TranslationResnipResult(text, shot.ScreenRect, shot.Context.AppName, shot.Image);
    }

    private void PersistComparisonShowsImagePane(bool show)
    {
        if (services.Config.Capture.ComparisonWindowShowsImagePane == show) return;
        services.Config.Capture.ComparisonWindowShowsImagePane = show;
        services.SaveConfig();
    }

    private TranslationCard OpenRecognizingTranslationCard(
        Int32Rect region,
        string? sourceAppName = null,
        System.Windows.Media.Imaging.BitmapSource? sourceImage = null) =>
        TranslationCard.OpenRecognizing(
            region,
            services.Config.Translate,
            s => services.Library.CopyText(s),
            saveConfig: services.SaveConfig,
            resnipAsync: CaptureForTranslationAsync,
            openSettings: () => SettingsWindow.ShowSingle(services, "translate"),
            sourceAppName: sourceAppName,
            sourceImage: sourceImage,
            initialShowsImagePane: services.Config.Capture.ComparisonWindowShowsImagePane,
            setShowsImagePane: PersistComparisonShowsImagePane);

    private void OpenTranslationCard(
        string text,
        Int32Rect region,
        string? sourceAppName = null,
        bool initialPinned = false,
        bool placeInPlace = false,
        System.Windows.Media.Imaging.BitmapSource? sourceImage = null) =>
        TranslationCard.Open(
            text,
            region,
            services.Config.Translate,
            s => services.Library.CopyText(s),
            saveConfig: services.SaveConfig,
            resnipAsync: CaptureForTranslationAsync,
            openSettings: () => SettingsWindow.ShowSingle(services, "translate"),
            sourceAppName: sourceAppName,
            initialPinned: initialPinned,
            placeInPlace: placeInPlace,
            sourceImage: sourceImage,
            initialShowsImagePane: services.Config.Capture.ComparisonWindowShowsImagePane,
            setShowsImagePane: PersistComparisonShowsImagePane);

    private async Task TranslateImageAsync(System.Windows.Media.Imaging.BitmapSource image, Int32Rect anchor, string? sourceAppName = null, string? fallbackText = null)
    {
        var text = "";
        try
        {
            if (OcrService.IsAvailable) text = (await OcrService.RecognizeAsync(image)).Trim();
        }
        catch (Exception e)
        {
            Log.Warn($"Image translation OCR failed: {e.Message}");
        }
        if (text.Length == 0 && !string.IsNullOrWhiteSpace(fallbackText))
            text = fallbackText.Trim();
        if (text.Length == 0)
        {
            tray?.Notify(L10n.T("notify.noText"), OcrService.IsAvailable ? L10n.T("notify.noTextBody") : L10n.T("notify.ocrUnavailable"));
            return;
        }
        OpenTranslationCard(text, anchor, sourceAppName, sourceImage: image);
    }

    private async Task TranslateFeedItemAsync(FeedItem item, Int32Rect anchor)
    {
        if (item is ClipFeedItem { Record: { PlainText: { Length: > 0 } plain } rec } && services.Library.ImagePathOf(item) is null)
        {
            OpenTranslationCard(plain, anchor, rec.SourceAppName ?? rec.SourceAppId);
            return;
        }
        if (services.Library.ImagePathOf(item) is { } path)
        {
            var cachedOcr = item switch
            {
                ClipFeedItem clip => clip.Record.OcrText,
                CaptureFeedItem cap => cap.RecognizedText,
                _ => null,
            };
            var loaded = await Task.Run(() => File.Exists(path) ? ImageCodec.Load(path) : null);
            if (loaded is not null)
                await TranslateImageAsync(loaded, anchor, item.SourceAppName ?? item.SourceAppId, cachedOcr);
        }
    }

    private void OpenAnnotateFromClipboardOrFile()
    {
        var image = ClipboardReader.Retry(() => System.Windows.Clipboard.ContainsImage() ? System.Windows.Clipboard.GetImage() : null);
        if (image is not null)
        {
            AnnotateWindow.Open(image, null);
            return;
        }
        var initialDir = AppPaths.ResolveInitialDirectory(services.Config.General.ExportLocation);
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "Images|*.png;*.jpg;*.jpeg;*.webp;*.bmp;*.gif" };
        if (!string.IsNullOrEmpty(initialDir)) dialog.InitialDirectory = initialDir;
        try
        {
            if (DialogOwner.ShowDialog(dialog) == true)
                AnnotateWindow.OpenFile(dialog.FileName);
        }
        catch (Exception ex)
        {
            Log.Warn($"OpenAnnotate file dialog failed: {ex.Message}");
        }
    }

    // ============================================================
    // MARK: - Quick Access actions
    // ============================================================

    public void Copy(SavedCapture capture) =>
        ClipboardWriter.WriteImageFile(capture.Path, ingest: capture.History is null);

    public string Save(SavedCapture capture) => PostCapture.SaveToExport(capture);

    public void Edit(SavedCapture capture) => AnnotateWindow.OpenFile(capture.Path);

    public void Pin(SavedCapture capture) => PinWindow.Open(ImageCodec.Load(capture.Path), capture.Capture.ScreenRect);

    public void Translate(SavedCapture capture)
    {
        var anchor = capture.Capture.ScreenRect is { Width: > 0, Height: > 0 } sr
            ? sr
            : new Int32Rect(System.Windows.Forms.Cursor.Position.X - 16, System.Windows.Forms.Cursor.Position.Y - 16, 32, 32);
        _ = TranslateImageAsync(ImageCodec.Load(capture.Path), anchor, capture.Capture.Context.AppName);
    }

    public void Delete(SavedCapture capture)
    {
        if (capture.History is { } h) services.Store.DeleteCaptures([h.Id]);
        try { File.Delete(capture.Path); }
        catch (IOException e) { Log.Warn($"Delete failed: {e.Message}"); }
    }
}
