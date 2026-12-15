/**
 * [INPUT]: 依赖 Shell/AppServices（Config、SaveConfig、Hotkeys）、Settings/SettingsControls 与 SettingsTranslateControls、Rockshot.Core（CaptureNaming、ShortcutAction）、Infrastructure/L10n、Updates/UpdateService
 * [OUTPUT]: SettingsWindow（左侧分页导航：通用、截图、快速访问、剪贴板、快捷键、高级、关于；支持直接定位到「文字识别」与「截图翻译」分段）
 * [POS]: 全部设置的界面。每个控件改动即写入 AppServices.Config 并 SaveConfig，没有「应用」按钮。
 *        卡片式布局，不常用的块放在「高级」页；对应 macOS 性能规则第 4 条（不用分组 Form 与常驻动画）。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using Rockshot.App.Infrastructure;
using Rockshot.App.Shell;
using Rockshot.App.Theme;
using Rockshot.App.Updates;
using Rockshot.Core.Capture;
using Rockshot.Core.Config;
using Rockshot.Core.Storage;

namespace Rockshot.App.Settings;

internal sealed class SettingsWindow : Window
{
    private static SettingsWindow? instance;
    private readonly AppServices services;
    private readonly ContentControl page = new();
    private readonly ListBox nav = new();
    private readonly (string Key, Func<FrameworkElement> Build)[] pages;
    private FrameworkElement? ocrSectionAnchor;
    private FrameworkElement? translateSectionAnchor;
    private RockshotConfig C => services.Config;

    public static void ShowSingle(AppServices services, string? section = null)
    {
        instance ??= new SettingsWindow(services);
        instance.Show();
        if (instance.WindowState == WindowState.Minimized) instance.WindowState = WindowState.Normal;
        instance.Topmost = true;
        instance.Activate();
        instance.Topmost = false;
        if (section is not null) instance.Navigate(section);
    }

    internal static SettingsWindow? Instance => instance;

    private SettingsWindow(AppServices services)
    {
        this.services = services;
        Title = L10n.T("settings.title");
        Width = 860;
        Height = 640;
        MinWidth = 700;
        MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Palette.Brush("Rs.WindowBg");
        Foreground = Palette.Brush("Rs.Text");
        Icon = new BitmapImage(new Uri("pack://application:,,,/Assets/Rockshot-256.png"));
        Closed += (_, _) => instance = null;

        pages =
        [
            ("general", BuildGeneral),
            ("capture", BuildCapture),
            ("quickAccess", BuildQuickAccess),
            ("clipboard", BuildClipboard),
            ("shortcuts", BuildShortcuts),
            ("advanced", BuildAdvanced),
            ("about", BuildAbout),
        ];
        nav.Background = Brushes.Transparent;
        nav.BorderThickness = new Thickness(0);
        nav.Padding = new Thickness(8);
        nav.ItemContainerStyle = (Style)Application.Current.Resources["Rs.SidebarItem"];
        foreach (var (key, _) in pages)
            nav.Items.Add(new ListBoxItem { Content = new TextBlock { Text = L10n.T($"settings.page.{key}"), FontSize = 13, Margin = new Thickness(6, 2, 6, 2) }, Tag = key });
        nav.SelectionChanged += (_, _) =>
        {
            if (nav.SelectedItem is ListBoxItem { Tag: string key })
                RenderPage(key);
        };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(200) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        var side = new Border
        {
            Background = Palette.Brush("Rs.SidebarBg"),
            BorderBrush = Palette.Brush("Rs.Stroke"),
            BorderThickness = new Thickness(0, 0, 1, 0),
            Child = nav,
        };
        grid.Children.Add(side);
        Grid.SetColumn(page, 1);
        grid.Children.Add(page);
        Content = grid;
        nav.SelectedIndex = 0;
    }

    public void Navigate(string key)
    {
        var scrollToTranslate = key.Equals("translate", StringComparison.OrdinalIgnoreCase);
        var scrollToOcr = key.Equals("ocr", StringComparison.OrdinalIgnoreCase);
        var targetPage = (scrollToTranslate || scrollToOcr) ? "capture" : key;
        foreach (ListBoxItem item in nav.Items)
        {
            if ((string)item.Tag == targetPage)
            {
                if (ReferenceEquals(nav.SelectedItem, item)) RenderPage(targetPage);
                else nav.SelectedItem = item;
                break;
            }
        }
        if (scrollToTranslate)
        {
            Dispatcher.BeginInvoke(() => translateSectionAnchor?.BringIntoView(), DispatcherPriority.Loaded);
        }
        else if (scrollToOcr)
        {
            Dispatcher.BeginInvoke(() => ocrSectionAnchor?.BringIntoView(), DispatcherPriority.Loaded);
        }
    }

    private void RenderPage(string key)
    {
        var build = pages.First(p => p.Key == key).Build;
        page.Content = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = new StackPanel { Margin = new Thickness(28, 20, 28, 28), Children = { build() } },
        };
    }

    private void RefreshCurrentPage()
    {
        Title = L10n.T("settings.title");
        foreach (ListBoxItem item in nav.Items)
        {
            if (item.Tag is string k && item.Content is TextBlock tb)
                tb.Text = L10n.T($"settings.page.{k}");
        }
        if (nav.SelectedItem is ListBoxItem { Tag: string key })
            RenderPage(key);
    }

    private void Save() => services.SaveConfig();

    // ============================================================
    // MARK: - Pages
    // ============================================================

    private FrameworkElement BuildGeneral()
    {
        var p = new StackPanel();
        p.Children.Add(SettingsControls.PageTitle(L10n.T("settings.page.general")));
        p.Children.Add(SettingsControls.Card(
            SettingsControls.Toggle(L10n.T("settings.startAtLogin"), null, C.General.StartAtLogin, v => { C.General.StartAtLogin = v; Save(); }),
            SettingsControls.Toggle(L10n.T("settings.playSounds"), null, C.General.PlaySounds, v => { C.General.PlaySounds = v; Save(); }),
            SettingsControls.Choice(L10n.T("settings.language"), L10n.T("settings.languageHint"),
                [("system", L10n.T("settings.language.system")), ("en", "English"), ("zh-Hans", "简体中文")],
                C.General.Language, v => { C.General.Language = v; Save(); RefreshCurrentPage(); })));
        p.Children.Add(SettingsControls.Card(
            SettingsControls.Folder(L10n.T("settings.exportLocation"), C.General.ExportLocation, v => { C.General.ExportLocation = AppPaths.NormalizeExportLocation(v); Save(); })));
        return p;
    }

    private FrameworkElement BuildCapture()
    {
        var p = new StackPanel();
        p.Children.Add(SettingsControls.PageTitle(L10n.T("settings.page.capture")));
        p.Children.Add(SettingsControls.SectionLabel(L10n.T("settings.afterCapture")));
        p.Children.Add(SettingsControls.Card(
            SettingsControls.Toggle(L10n.T("settings.after.save"), L10n.T("settings.after.saveHint"), C.AfterCapture.Save, v => { C.AfterCapture.Save = v; Save(); }),
            SettingsControls.Toggle(L10n.T("settings.after.quickAccess"), null, C.AfterCapture.QuickAccess, v => { C.AfterCapture.QuickAccess = v; Save(); }),
            SettingsControls.Toggle(L10n.T("settings.after.copy"), null, C.AfterCapture.CopyFile, v => { C.AfterCapture.CopyFile = v; Save(); }),
            SettingsControls.Toggle(L10n.T("settings.after.annotate"), null, C.AfterCapture.OpenAnnotate, v => { C.AfterCapture.OpenAnnotate = v; Save(); })));

        p.Children.Add(SettingsControls.SectionLabel(L10n.T("settings.output")));
        var preview = new TextBlock { FontSize = 12, Foreground = Palette.Brush("Rs.TextMuted"), Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap };
        void UpdatePreview() => preview.Text = string.Format(L10n.T("settings.namingPreview"),
            CaptureNaming.Render(C.Capture.ScreenshotTemplate, CaptureKind.Screenshot, DateTime.Now, new NamingContext("Code", "README.md"))
            + "." + Capture.ImageCodec.Extension(C.Capture.Format));
        UpdatePreview();
        p.Children.Add(SettingsControls.Card(
            SettingsControls.Choice(L10n.T("settings.format"), null,
                [("Png", "PNG"), ("Jpeg", "JPEG"), ("Webp", "WebP")], C.Capture.Format.ToString(),
                v => { C.Capture.Format = Enum.Parse<ImageFormat>(v); Save(); UpdatePreview(); }),
            SettingsControls.Text(L10n.T("settings.namingTemplate"), L10n.T("settings.namingHint"), C.Capture.ScreenshotTemplate,
                v => { C.Capture.ScreenshotTemplate = v.Trim().Length == 0 ? CaptureNaming.DefaultScreenshotTemplate : v.Trim(); Save(); UpdatePreview(); }, preview),
            SettingsControls.Toggle(L10n.T("settings.showCursor"), null, C.Capture.ShowCursor, v => { C.Capture.ShowCursor = v; Save(); }),
            SettingsControls.Toggle(L10n.T("settings.includeRockshot"), L10n.T("settings.includeRockshotHint"), C.Capture.IncludeRockshotInScreenshots, v => { C.Capture.IncludeRockshotInScreenshots = v; Save(); }),
            SettingsControls.Toggle(L10n.T("settings.showMagnifier"), null, C.Capture.ShowMagnifier, v => { C.Capture.ShowMagnifier = v; Save(); }),
            SettingsControls.Toggle(L10n.T("settings.showShortcutTips"), L10n.T("settings.showShortcutTipsHint"), C.Capture.ShowShortcutTips, v => { C.Capture.ShowShortcutTips = v; Save(); }),
            SettingsControls.Choice(L10n.T("settings.delay"), null,
                [("3", "3 s"), ("5", "5 s"), ("10", "10 s")], C.Capture.DelayedCaptureSeconds.ToString(),
                v => { C.Capture.DelayedCaptureSeconds = int.Parse(v); Save(); })));

        p.Children.Add(SettingsControls.SectionLabel(L10n.T("settings.recording")));
        p.Children.Add(SettingsControls.Card(
            SettingsControls.Choice(L10n.T("settings.rec.output"), null,
                [("Video", "MP4"), ("Gif", "GIF")], C.Recording.Output.ToString(),
                v => { C.Recording.Output = Enum.Parse<RecordingOutput>(v); Save(); }),
            SettingsControls.Choice(L10n.T("settings.rec.quality"), null,
                [("High", L10n.T("settings.rec.high")), ("Medium", L10n.T("settings.rec.medium")), ("Low", L10n.T("settings.rec.low"))], C.Recording.Quality.ToString(),
                v => { C.Recording.Quality = Enum.Parse<RecordingQuality>(v); Save(); }),
            SettingsControls.Choice(L10n.T("settings.rec.fps"), null,
                [("24", "24 fps"), ("30", "30 fps"), ("60", "60 fps")], C.Recording.Fps.ToString(),
                v => { C.Recording.Fps = int.Parse(v); Save(); }),
            SettingsControls.Toggle(L10n.T("settings.rec.systemAudio"), null, C.Recording.SystemAudio, v => { C.Recording.SystemAudio = v; Save(); }),
            SettingsControls.Toggle(L10n.T("settings.rec.microphone"), null, C.Recording.Microphone, v => { C.Recording.Microphone = v; Save(); }),
            SettingsControls.Toggle(L10n.T("settings.rec.showCursor"), null, C.Recording.ShowCursor, v => { C.Recording.ShowCursor = v; Save(); }),
            SettingsControls.Choice(L10n.T("settings.rec.countdown"), L10n.T("settings.rec.countdownHint"),
                [("0", "0s"), ("3", "3s")], C.Recording.CountdownSeconds > 0 ? "3" : "0",
                v => { C.Recording.CountdownSeconds = int.Parse(v); Save(); }),
            SettingsControls.Toggle(L10n.T("settings.rec.hideIcons"), L10n.T("settings.rec.hideIconsHint"), C.Recording.HideDesktopIcons, v => { C.Recording.HideDesktopIcons = v; Save(); })));

        var ocrGroup = new StackPanel();
        ocrGroup.Children.Add(SettingsControls.SectionLabel(L10n.T("settings.ocr")));
        var autoCopyRow = SettingsControls.Toggle(
            L10n.T("settings.ocr.windowAutoCopy"),
            L10n.T("settings.ocr.windowAutoCopyHint"),
            C.Ocr.WindowAutoCopy,
            v => { C.Ocr.WindowAutoCopy = v; Save(); });
        void UpdateOcrAutoCopyRowState()
        {
            var isWindow = C.Ocr.AfterAction == OcrAfterAction.Window;
            autoCopyRow.IsEnabled = isWindow;
            autoCopyRow.Opacity = isWindow ? 1.0 : 0.45;
        }
        UpdateOcrAutoCopyRowState();
        var afterActionRow = SettingsControls.Choice(
            L10n.T("settings.ocr.afterAction"),
            L10n.T("settings.ocr.afterActionHint"),
            [("Copy", L10n.T("settings.ocr.afterAction.copy")), ("Window", L10n.T("settings.ocr.afterAction.window"))],
            C.Ocr.AfterAction.ToString(),
            v =>
            {
                C.Ocr.AfterAction = Enum.Parse<OcrAfterAction>(v);
                Save();
                UpdateOcrAutoCopyRowState();
            });
        ocrGroup.Children.Add(SettingsControls.Card(afterActionRow, autoCopyRow));
        ocrSectionAnchor = ocrGroup;
        p.Children.Add(ocrGroup);

        var translateGroup = new StackPanel();
        translateGroup.Children.Add(SettingsControls.SectionLabel(L10n.T("settings.translate")));
        translateGroup.Children.Add(SettingsTranslateControls.BuildCard(C.Translate, Save));
        translateSectionAnchor = translateGroup;
        p.Children.Add(translateGroup);

        p.Children.Add(SettingsControls.SectionLabel(L10n.T("settings.annotate")));
        p.Children.Add(SettingsControls.Card(
            SettingsControls.Toggle(
                L10n.T("settings.annotate.scrollWheel"),
                L10n.T("settings.annotate.scrollWheelHint"),
                C.Annotate.ScrollWheelAdjustEnabled,
                v => { C.Annotate.ScrollWheelAdjustEnabled = v; Save(); })));

        p.Children.Add(SettingsControls.SectionLabel(L10n.T("settings.history")));
        p.Children.Add(SettingsControls.Card(
            SettingsControls.Toggle(L10n.T("settings.history.enabled"), null, C.History.Enabled, v => { C.History.Enabled = v; Save(); }),
            SettingsControls.Number(L10n.T("settings.retentionDays"), L10n.T("settings.zeroForever"), C.History.RetentionDays, 0, 3650, v => { C.History.RetentionDays = v; Save(); }),
            SettingsControls.Number(L10n.T("settings.maxCount"), L10n.T("settings.zeroForever"), C.History.MaxCount, 0, 100000, v => { C.History.MaxCount = v; Save(); })));
        return p;
    }

    private FrameworkElement BuildQuickAccess()
    {
        var p = new StackPanel();
        p.Children.Add(SettingsControls.PageTitle(L10n.T("settings.page.quickAccess")));
        p.Children.Add(SettingsControls.Card(
            SettingsControls.Toggle(L10n.T("settings.qa.enabled"), null, C.QuickAccess.Enabled, v => { C.QuickAccess.Enabled = v; Save(); }),
            SettingsControls.Choice(L10n.T("settings.qa.position"), null,
                [("BottomTrailing", L10n.T("settings.qa.bottomRight")), ("BottomLeading", L10n.T("settings.qa.bottomLeft")),
                 ("TopTrailing", L10n.T("settings.qa.topRight")), ("TopLeading", L10n.T("settings.qa.topLeft"))],
                C.QuickAccess.Position.ToString(), v => { C.QuickAccess.Position = Enum.Parse<QuickAccessPosition>(v); Save(); }),
            SettingsControls.Toggle(L10n.T("settings.qa.autoDismiss"), null, C.QuickAccess.AutoDismiss, v => { C.QuickAccess.AutoDismiss = v; Save(); }),
            SettingsControls.Number(L10n.T("settings.qa.delay"), null, (int)C.QuickAccess.AutoDismissDelay, 1, 120, v => { C.QuickAccess.AutoDismissDelay = v; Save(); }),
            SettingsControls.Toggle(L10n.T("settings.qa.pauseOnHover"), null, C.QuickAccess.PauseCountdownOnHover, v => { C.QuickAccess.PauseCountdownOnHover = v; Save(); })));
        return p;
    }

    private FrameworkElement BuildClipboard()
    {
        var p = new StackPanel();
        p.Children.Add(SettingsControls.PageTitle(L10n.T("settings.page.clipboard")));

        var modeHint = C.Clipboard.CaptureMode switch
        {
            ClipboardCaptureMode.Light => L10n.T("settings.clip.modeLightHint"),
            ClipboardCaptureMode.CollectOnly => L10n.T("settings.clip.modeCollectOnlyHint"),
            _ => L10n.T("settings.clip.modeAllHint"),
        };

        p.Children.Add(SettingsControls.Card(
            SettingsControls.Toggle(L10n.T("settings.clip.enabled"), L10n.T("settings.clip.enabledHint"), C.Clipboard.Enabled, v => { C.Clipboard.Enabled = v; Save(); }),
            SettingsControls.Choice(L10n.T("settings.clip.mode"), modeHint,
                [("All", L10n.T("settings.clip.modeAll")),
                 ("Light", L10n.T("settings.clip.modeLight")),
                 ("CollectOnly", L10n.T("settings.clip.modeCollectOnly"))],
                C.Clipboard.CaptureMode.ToString(),
                v =>
                {
                    C.Clipboard.CaptureMode = Enum.Parse<ClipboardCaptureMode>(v);
                    Save();
                    RefreshCurrentPage();
                }),
            SettingsControls.Toggle(L10n.T("settings.clip.pasteOnSelect"), L10n.T("settings.clip.pasteOnSelectHint"), C.Clipboard.PasteOnSelect, v => { C.Clipboard.PasteOnSelect = v; Save(); }),
            SettingsControls.Toggle(L10n.T("settings.clip.includeCaptures"), null, C.Clipboard.IncludeCaptures, v => { C.Clipboard.IncludeCaptures = v; Save(); }),
            SettingsControls.Toggle(L10n.T("settings.clip.ocr"), L10n.T("settings.clip.ocrHint"), C.Clipboard.RecognizeImageText, v => { C.Clipboard.RecognizeImageText = v; Save(); })));

        p.Children.Add(SettingsControls.SectionLabel(L10n.T("settings.clip.guardSection")));
        var maxItemOptions = new[] { 2, 5, 10, 15, 25, 50, 0 }
            .Select(v => (v.ToString(), v == 0 ? L10n.T("settings.clip.unlimited") : FormatMegabytes(v)))
            .ToArray();
        p.Children.Add(SettingsControls.Card(
            SettingsControls.Toggle(L10n.T("settings.clip.captureText"), null, C.Clipboard.CaptureText, v => { C.Clipboard.CaptureText = v; Save(); }),
            SettingsControls.Toggle(L10n.T("settings.clip.captureImages"), L10n.T("settings.clip.captureImagesHint"), C.Clipboard.CaptureImages, v => { C.Clipboard.CaptureImages = v; Save(); }),
            SettingsControls.Toggle(L10n.T("settings.clip.captureFiles"), L10n.T("settings.clip.captureFilesHint"), C.Clipboard.CaptureFiles, v => { C.Clipboard.CaptureFiles = v; Save(); }),
            SettingsControls.Toggle(L10n.T("settings.clip.stripCompanion"), L10n.T("settings.clip.stripCompanionHint"), C.Clipboard.StripCompanionImages, v => { C.Clipboard.StripCompanionImages = v; Save(); }),
            SettingsControls.Toggle(L10n.T("settings.clip.ignoreSmallImages"), L10n.T("settings.clip.ignoreSmallImagesHint"), C.Clipboard.IgnoreSmallImages, v => { C.Clipboard.IgnoreSmallImages = v; Save(); }),
            SettingsControls.Choice(L10n.T("settings.clip.maxItemSize"), null, maxItemOptions,
                C.Clipboard.MaxItemMb.ToString(), v => { C.Clipboard.MaxItemMb = int.Parse(v); Save(); })));

        var storageInfo = new TextBlock
        {
            Text = FormatStorageBytes(services.Library.Payloads.DiskUsageBytes()),
            FontSize = 12,
            Foreground = Palette.Brush("Rs.TextMuted"),
            Margin = new Thickness(0, 3, 0, 0),
        };
        var maxStorageOptions = new[] { 100, 250, 500, 1024, 2048, 0 }
            .Select(v => (v.ToString(), v == 0 ? L10n.T("settings.clip.unlimited") : FormatMegabytes(v)))
            .ToArray();
        p.Children.Add(SettingsControls.Card(
            SettingsControls.Number(L10n.T("settings.retentionDays"), L10n.T("settings.zeroForever"), C.Clipboard.RetentionDays, 0, 3650,
                v => { C.Clipboard.RetentionDays = v; Save(); services.Library.Prune(); storageInfo.Text = FormatStorageBytes(services.Library.Payloads.DiskUsageBytes()); }),
            SettingsControls.Number(L10n.T("settings.maxCount"), L10n.T("settings.zeroForever"), C.Clipboard.MaxCount, 0, 100000,
                v => { C.Clipboard.MaxCount = v; Save(); services.Library.Prune(); storageInfo.Text = FormatStorageBytes(services.Library.Payloads.DiskUsageBytes()); }),
            SettingsControls.Choice(L10n.T("settings.clip.maxStorage"), L10n.T("settings.clip.maxStorageHint"), maxStorageOptions,
                C.Clipboard.MaxStorageMb.ToString(),
                v => { C.Clipboard.MaxStorageMb = int.Parse(v); Save(); services.Library.Prune(); storageInfo.Text = FormatStorageBytes(services.Library.Payloads.DiskUsageBytes()); }),
            SettingsControls.Action(L10n.T("settings.clip.storageUsed"), null, L10n.T("settings.clip.clearImages"), () =>
            {
                if (MessageBox.Show(this, L10n.T("settings.clip.clearImagesConfirm"), "Rockshot", MessageBoxButton.OKCancel, MessageBoxImage.Warning) == MessageBoxResult.OK)
                {
                    services.Library.ClearImages();
                    storageInfo.Text = FormatStorageBytes(services.Library.Payloads.DiskUsageBytes());
                }
            }, storageInfo)));

        p.Children.Add(SettingsControls.SectionLabel(L10n.T("settings.clip.excluded")));
        var isExclude = C.Clipboard.AppFilterMode == ClipboardAppFilterMode.Exclude;
        p.Children.Add(SettingsControls.Card(
            SettingsControls.Choice(L10n.T("settings.clip.appFilterMode"), null,
                [("Exclude", L10n.T("settings.clip.appFilterExclude")), ("Include", L10n.T("settings.clip.appFilterInclude"))],
                C.Clipboard.AppFilterMode.ToString(),
                v =>
                {
                    C.Clipboard.AppFilterMode = Enum.Parse<ClipboardAppFilterMode>(v);
                    Save();
                    RefreshCurrentPage();
                }),
            isExclude
                ? SettingsControls.Text(L10n.T("settings.clip.excludedApps"), L10n.T("settings.clip.excludedHint"), string.Join(", ", C.Clipboard.ExcludedApps),
                    v => { C.Clipboard.ExcludedApps = ParseAppList(v); Save(); })
                : SettingsControls.Text(L10n.T("settings.clip.allowedApps"), L10n.T("settings.clip.allowedHint"), string.Join(", ", C.Clipboard.AllowedApps),
                    v => { C.Clipboard.AllowedApps = ParseAppList(v); Save(); }),
            SettingsControls.Text(L10n.T("settings.clip.imageExcludedApps"), L10n.T("settings.clip.imageExcludedHint"), string.Join(", ", C.Clipboard.ImageExcludedApps),
                v => { C.Clipboard.ImageExcludedApps = ParseAppList(v); Save(); })));

        var clear = new Button { Content = L10n.T("settings.clip.clear"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 0), Padding = new Thickness(14, 5, 14, 5) };
        clear.Click += (_, _) =>
        {
            if (MessageBox.Show(this, L10n.T("settings.clip.clearConfirm"), "Rockshot", MessageBoxButton.OKCancel, MessageBoxImage.Warning) == MessageBoxResult.OK)
            {
                services.Library.ClearAll();
                storageInfo.Text = FormatStorageBytes(services.Library.Payloads.DiskUsageBytes());
            }
        };
        p.Children.Add(clear);
        return p;
    }

    private static List<string> ParseAppList(string raw) =>
        raw.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(s => s.ToLowerInvariant())
            .Distinct()
            .ToList();

    private static string FormatMegabytes(int mb) =>
        mb >= 1024 && mb % 1024 == 0
            ? string.Format(L10n.T("settings.clip.gb"), mb / 1024)
            : string.Format(L10n.T("settings.clip.mb"), mb);

    private static string FormatStorageBytes(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:F1} KB",
        < 1024L * 1024 * 1024 => $"{bytes / (1024.0 * 1024.0):F1} MB",
        _ => $"{bytes / (1024.0 * 1024.0 * 1024.0):F2} GB",
    };

    private FrameworkElement BuildShortcuts()
    {
        var p = new StackPanel();
        p.Children.Add(SettingsControls.PageTitle(L10n.T("settings.page.shortcuts")));
        var conflicts = services.Hotkeys.Conflicts;
        var rows = Enum.GetValues<ShortcutAction>().Select(action =>
            SettingsControls.Hotkey(L10n.T($"shortcut.{action.Key()}"),
                conflicts.Contains(action) ? L10n.T("settings.shortcutConflict") : null,
                C.Shortcuts.GetValueOrDefault(action, ""),
                services.Hotkeys,
                v =>
                {
                    C.Shortcuts[action] = v;
                    Save();
                    RefreshCurrentPage();
                })).ToArray();
        p.Children.Add(SettingsControls.Card(rows));
        var reset = new Button { Content = L10n.T("settings.resetShortcuts"), HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(14, 5, 14, 5) };
        reset.Click += (_, _) =>
        {
            foreach (var a in Enum.GetValues<ShortcutAction>()) C.Shortcuts[a] = a.Default();
            Save();
            RefreshCurrentPage();
        };
        p.Children.Add(reset);
        return p;
    }

    private FrameworkElement BuildAdvanced()
    {
        var p = new StackPanel();
        p.Children.Add(SettingsControls.PageTitle(L10n.T("settings.page.advanced")));
        p.Children.Add(SettingsControls.Card(
            SettingsControls.Action(L10n.T("settings.configFile"), services.ConfigStore.FilePath, L10n.T("settings.open"), () =>
            {
                if (!File.Exists(services.ConfigStore.FilePath)) Save();
                ShellOpen.OpenFileWithNotepadFallback(services.ConfigStore.FilePath);
            }),
            SettingsControls.Action(L10n.T("settings.importConfig"), null, L10n.T("settings.import"), ImportConfig),
            SettingsControls.Action(L10n.T("settings.exportConfig"), null, L10n.T("settings.export"), ExportConfig),
            SettingsControls.Action(L10n.T("settings.dataFolder"), services.Paths.DataDir, L10n.T("settings.open"),
                () => ShellOpen.OpenFolder(services.Paths.DataDir)),
            SettingsControls.Action(L10n.T("settings.logs"), services.Paths.LogsDir, L10n.T("settings.open"),
                () => ShellOpen.OpenFolder(services.Paths.LogsDir))));
        return p;
    }

    private FrameworkElement BuildAbout()
    {
        var p = new StackPanel();
        var header = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 18) };
        header.Children.Add(new Image { Source = new BitmapImage(new Uri("pack://application:,,,/Assets/Rockshot-256.png")), Width = 64, Height = 64 });
        var info = new StackPanel { Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        info.Children.Add(new TextBlock { Text = "Rockshot", FontSize = 22, FontWeight = FontWeights.SemiBold });
        info.Children.Add(new TextBlock { Text = string.Format(L10n.T("settings.version"), AppInfo.Version), Foreground = Palette.Brush("Rs.TextMuted"), Margin = new Thickness(0, 4, 0, 0) });
        header.Children.Add(info);
        p.Children.Add(header);
        p.Children.Add(new TextBlock { Text = L10n.T("settings.aboutText"), TextWrapping = TextWrapping.Wrap, Foreground = Palette.Brush("Rs.TextMuted"), Margin = new Thickness(0, 0, 0, 16) });
        var status = new TextBlock { Foreground = Palette.Brush("Rs.TextMuted"), Margin = new Thickness(0, 0, 0, 0) };
        p.Children.Add(SettingsControls.Card(
            SettingsControls.Action(L10n.T("settings.checkUpdates"), null, L10n.T("settings.checkNow"), async () =>
            {
                status.Text = L10n.T("update.checking");
                status.Text = await UpdateService.CheckInteractiveAsync();
            }, status),
            SettingsControls.Action(L10n.T("settings.website"), AppInfo.RepositoryUrl, L10n.T("settings.open"),
                () => ShellOpen.OpenUrl(AppInfo.RepositoryUrl)),
            SettingsControls.Action(L10n.T("settings.feedback"), null, L10n.T("settings.open"),
                () => ShellOpen.OpenUrl(AppInfo.RepositoryUrl + "/issues"))));
        return p;
    }

    private void ImportConfig()
    {
        var initialDir = AppPaths.ResolveInitialDirectory(Path.GetDirectoryName(services.ConfigStore.FilePath));
        var dialog = new OpenFileDialog { Filter = "TOML|*.toml|All|*.*" };
        if (!string.IsNullOrEmpty(initialDir)) dialog.InitialDirectory = initialDir;
        try
        {
            if (dialog.ShowDialog(this) != true) return;
            var issues = services.ConfigStore.Import(dialog.FileName, out var imported);
            if (issues.Count > 0)
            {
                MessageBox.Show(this, L10n.T("settings.importFailed") + "\n\n" + string.Join("\n", issues.Select(i => $"{i.Key}: {i.Message}")),
                    "Rockshot", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            services.ReplaceConfig(imported!);
            RefreshCurrentPage();
        }
        catch (Exception ex)
        {
            Log.Warn($"Import config failed: {ex.Message}");
        }
    }

    private void ExportConfig()
    {
        var initialDir = AppPaths.ResolveInitialDirectory(Path.GetDirectoryName(services.ConfigStore.FilePath));
        var dialog = new SaveFileDialog { Filter = "TOML|*.toml", FileName = "config.toml" };
        if (!string.IsNullOrEmpty(initialDir)) dialog.InitialDirectory = initialDir;
        try
        {
            if (dialog.ShowDialog(this) == true) services.ConfigStore.Export(C, dialog.FileName);
        }
        catch (Exception ex)
        {
            Log.Warn($"Export config failed: {ex.Message}");
        }
    }
}
