/**
 * [INPUT]: 依赖 Theme/Palette 与 Glyphs、Capture/ScreenGrabber 的 Monitors、
 *          Translate（TranslationService、TranslationCardChrome、TranslationSpeechPlayer、ComparisonImagePane）、
 *          Rockshot.Core.Config.TranslateSection、Rockshot.Core.Ocr.ComparisonWindowLayout、Rockshot.Core.Translate.TranslationText、Infrastructure/L10n 与 Native
 * [OUTPUT]: TranslationResnipResult、TranslationCard（Bob 式双栏对照悬浮翻译窗：可折叠左侧原图缩放预览、钉住常驻/失焦即走、重新截图、多服务并列卡片、
 *           译文自然语音朗读、原文展开编辑/合并换行/抽屉内朗读、会话级目标语言切换与全局互译对菜单、同语种目标引导横幅）
 * [POS]: 全部翻译入口（Ctrl+Shift+1、快速访问「翻译」、超级钉图 T 键、剪贴板面板 Ctrl+T）共用的唯一结果窗。
 *        支持选区释放即刻弹出识别中占位态，再无缝过渡到多引擎翻译结果；绝不涂抹原图；无原生浮层提示，悬停无几何抖动。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Rockshot.App.Capture;
using Rockshot.App.Infrastructure;
using Rockshot.App.Theme;
using Rockshot.Core.Config;
using Rockshot.Core.Ocr;
using Rockshot.Core.Translate;

namespace Rockshot.App.Translate;

internal sealed record TranslationResnipResult(string Text, Int32Rect Region, string? SourceAppName = null, BitmapSource? Image = null);

internal sealed class TranslationCard : Window
{
    private const string SourceSpeakToken = "source";
    private static TranslationCard? activeUnpinned;

    private readonly RockshotConfig.TranslateSection options;
    private readonly Action<string> copy;
    private readonly Action? saveConfig;
    private readonly Func<Task<TranslationResnipResult?>>? resnipAsync;
    private readonly Action? openSettings;
    private readonly Action<bool>? setShowsImagePane;
    private readonly TranslationSpeechPlayer speechPlayer = new();

    private readonly ColumnDefinition imagePaneColumn;
    private readonly ComparisonImagePane imagePane;
    private readonly Button imageToggleButton;
    private readonly TextBlock imageToggleIcon;
    private readonly TextBlock imageToggleLabel;
    private readonly Border pinPill;
    private readonly TextBlock pinIcon;
    private readonly TextBlock pinLabel;
    private readonly TextBlock servicesLabel;
    private readonly TextBlock sourceToggleChevron;
    private readonly TextBlock sourcePreviewLabel;
    private readonly Border sourceDrawer;
    private readonly TextBox sourceBox;
    private readonly TextBlock sourceSpeakIcon;
    private readonly TextBlock sourceSpeakLabel;
    private readonly Button retranslateButton;
    private readonly TextBlock copyOriginalLabel;
    private readonly TextBlock sourceLangLabel;
    private readonly TextBlock targetLangLabel;
    private readonly Border guidanceHost;
    private readonly ScrollViewer cardsScroll;
    private readonly StackPanel cardsStack = new();
    private readonly TextBlock footerHint;
    private readonly Button copyPrimaryButton;
    private readonly List<TranslationServiceSlot> slots = [];

    private Popup? activePopup;
    private CancellationTokenSource? activeCts;
    private BitmapSource? capturedImage;
    private string? sourceAppName;
    private string selectedSource = "auto";
    private string selectedTarget;
    private string lastTranslatedText;
    private bool showsImagePanePreference;
    private bool isPinned;
    private bool isSourceExpanded;
    private bool isSourceDirty;
    private bool isResnipping;
    private bool isClosing;
    private int openPopupCount;

    public bool IsPinned => isPinned;

    public static TranslationCard OpenRecognizing(
        Int32Rect region,
        RockshotConfig.TranslateSection options,
        Action<string> copy,
        Action? saveConfig = null,
        Func<Task<TranslationResnipResult?>>? resnipAsync = null,
        Action? openSettings = null,
        string? sourceAppName = null,
        BitmapSource? sourceImage = null,
        bool initialShowsImagePane = true,
        Action<bool>? setShowsImagePane = null)
    {
        if (activeUnpinned is { isClosing: false, isPinned: false } prev)
            prev.SafeClose();

        var card = new TranslationCard("", options, copy, saveConfig, resnipAsync, openSettings, sourceAppName, autoStart: false,
            sourceImage: sourceImage, initialShowsImagePane: initialShowsImagePane, setShowsImagePane: setShowsImagePane);
        activeUnpinned = card;
        card.EnterRecognizingState();
        card.ShowNear(region);
        return card;
    }

    public static TranslationCard Open(
        string initialText,
        Int32Rect region,
        RockshotConfig.TranslateSection options,
        Action<string> copy,
        Action? saveConfig = null,
        Func<Task<TranslationResnipResult?>>? resnipAsync = null,
        Action? openSettings = null,
        string? sourceAppName = null,
        bool initialPinned = false,
        bool placeInPlace = false,
        BitmapSource? sourceImage = null,
        bool initialShowsImagePane = true,
        Action<bool>? setShowsImagePane = null)
    {
        if (!initialPinned && activeUnpinned is { isClosing: false, isPinned: false } prev)
            prev.SafeClose();

        var card = new TranslationCard(initialText, options, copy, saveConfig, resnipAsync, openSettings, sourceAppName, autoStart: true,
            initialPinned: initialPinned, sourceImage: sourceImage, initialShowsImagePane: initialShowsImagePane, setShowsImagePane: setShowsImagePane);
        if (!initialPinned) activeUnpinned = card;
        if (placeInPlace) card.ShowAt(region);
        else card.ShowNear(region);
        return card;
    }

    public TranslationCard(
        string initialText,
        RockshotConfig.TranslateSection options,
        Action<string> copy,
        Action? saveConfig = null,
        Func<Task<TranslationResnipResult?>>? resnipAsync = null,
        Action? openSettings = null,
        string? sourceAppName = null,
        bool autoStart = true,
        bool initialPinned = false,
        BitmapSource? sourceImage = null,
        bool initialShowsImagePane = true,
        Action<bool>? setShowsImagePane = null)
    {
        this.options = options;
        this.copy = copy;
        this.saveConfig = saveConfig;
        this.resnipAsync = resnipAsync;
        this.openSettings = openSettings;
        this.sourceAppName = sourceAppName;
        this.setShowsImagePane = setShowsImagePane;
        capturedImage = sourceImage;
        showsImagePanePreference = initialShowsImagePane;
        isPinned = initialPinned;
        selectedTarget = options.TargetLanguage;
        lastTranslatedText = initialText.Trim();
        speechPlayer.StateChanged += () => Dispatcher.BeginInvoke(RefreshSpeechStates);

        Title = "Rockshot";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.Height;
        Width = ComparisonWindowLayout.CompactWidth;
        FontFamily = TranslationCardChrome.CjkFontStack;

        pinIcon = new TextBlock { Text = Glyphs.Pin, FontFamily = TranslationCardChrome.IconFont, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0) };
        pinLabel = new TextBlock { FontSize = 12, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        pinPill = new Border
        {
            CornerRadius = new CornerRadius(7),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(9, 4, 10, 4),
            Cursor = Cursors.Hand,
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { pinIcon, pinLabel } },
        };
        pinPill.MouseLeftButtonDown += (_, e) => { e.Handled = true; TogglePin(); };

        imageToggleIcon = new TextBlock { Text = Glyphs.Photo, FontFamily = TranslationCardChrome.IconFont, FontSize = 11.5, Foreground = Palette.Brush("Rs.TextMuted"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0) };
        imageToggleLabel = new TextBlock { FontSize = 12, Foreground = Palette.Brush("Rs.Text"), VerticalAlignment = VerticalAlignment.Center };
        imageToggleButton = TranslationCardChrome.MakeCustomButton(
            new StackPanel { Orientation = Orientation.Horizontal, Children = { imageToggleIcon, imageToggleLabel } },
            new Thickness(8, 4, 9, 4),
            ToggleImagePane);
        imageToggleButton.Margin = new Thickness(6, 0, 0, 0);

        var topLeft = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { pinPill, imageToggleButton },
        };

        var topRight = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (resnipAsync is not null)
        {
            var resnipBtn = TranslationCardChrome.MakeChromeButton(Glyphs.Camera, L10n.T("translate.resnip"), () => _ = ResnipFlowAsync());
            resnipBtn.Margin = new Thickness(0, 0, 4, 0);
            topRight.Children.Add(resnipBtn);
        }

        servicesLabel = new TextBlock { FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        UpdateServicesLabel();
        var servicesArrow = new TextBlock { Text = " ▾", FontSize = 11, Foreground = Palette.Brush("Rs.TextMuted"), VerticalAlignment = VerticalAlignment.Center };
        var servicesContent = new StackPanel { Orientation = Orientation.Horizontal, Children = { servicesLabel, servicesArrow } };
        Button? servicesBtn = null;
        servicesBtn = TranslationCardChrome.MakeCustomButton(servicesContent, new Thickness(8, 4, 8, 4), () => ShowServicesPopup(servicesBtn!));
        servicesBtn.Margin = new Thickness(0, 0, 4, 0);
        topRight.Children.Add(servicesBtn);

        if (openSettings is not null)
        {
            var gearBtn = TranslationCardChrome.MakeIconButton(Glyphs.Settings, () =>
            {
                var closeAfter = !isPinned;
                if (closeAfter) SafeClose();
                openSettings();
            });
            gearBtn.Margin = new Thickness(0, 0, 2, 0);
            topRight.Children.Add(gearBtn);
        }
        topRight.Children.Add(TranslationCardChrome.MakeIconButton(Glyphs.Close, SafeClose));

        var topBar = new DockPanel { Background = Brushes.Transparent, Margin = new Thickness(14, 12, 14, 8) };
        DockPanel.SetDock(topLeft, Dock.Left);
        DockPanel.SetDock(topRight, Dock.Right);
        topBar.Children.Add(topLeft);
        topBar.Children.Add(topRight);
        var dragZone = new Border { Background = Brushes.Transparent, Cursor = Cursors.SizeAll };
        dragZone.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState != MouseButtonState.Pressed) return;
            CloseActivePopup();
            try { DragMove(); } catch (InvalidOperationException) { }
        };
        topBar.Children.Add(dragZone);

        sourceToggleChevron = new TextBlock { Text = "▸", FontSize = 12, Foreground = Palette.Brush("Rs.TextMuted"), VerticalAlignment = VerticalAlignment.Center, Width = 13 };
        var sourceHeaderTitle = new TextBlock
        {
            Text = L10n.T("translate.original"),
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = Palette.Brush("Rs.Text"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
        };
        sourcePreviewLabel = new TextBlock { FontSize = 12, Foreground = Palette.Brush("Rs.TextMuted"), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        UpdateSourcePreview(initialText);

        var sourceToggleLeft = new DockPanel { Cursor = Cursors.Hand, Background = Brushes.Transparent };
        DockPanel.SetDock(sourceToggleChevron, Dock.Left);
        DockPanel.SetDock(sourceHeaderTitle, Dock.Left);
        sourceToggleLeft.Children.Add(sourceToggleChevron);
        sourceToggleLeft.Children.Add(sourceHeaderTitle);
        sourceToggleLeft.Children.Add(sourcePreviewLabel);
        sourceToggleLeft.MouseLeftButtonDown += (_, e) => { e.Handled = true; SetSourceExpanded(!isSourceExpanded); };

        retranslateButton = TranslationCardChrome.MakeActionChip(L10n.T("translate.retranslate"), () =>
        {
            isSourceDirty = false;
            UpdateRetranslateState();
            StartTranslations();
        }, accentText: true);
        retranslateButton.Margin = new Thickness(0, 0, 4, 0);
        retranslateButton.Visibility = Visibility.Collapsed;

        var mergeBtn = TranslationCardChrome.MakeActionChip(L10n.T("translate.mergeLines"), MergeLineBreaksAndRetranslate);
        mergeBtn.Margin = new Thickness(0, 0, 4, 0);

        copyOriginalLabel = new TextBlock { Text = L10n.T("translate.copyOriginal"), FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };
        var copyOriginalBtn = TranslationCardChrome.MakeCustomButton(copyOriginalLabel, new Thickness(7, 3, 7, 3), () =>
        {
            copy(sourceBox!.Text);
            TranslationCardChrome.FlashLabel(copyOriginalLabel, L10n.T("translate.copiedItem"), L10n.T("translate.copyOriginal"));
        });
        copyOriginalBtn.MinWidth = 58;

        var sourceActions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0),
            Children = { retranslateButton, mergeBtn, copyOriginalBtn },
        };
        var sourceHeader = new DockPanel { Margin = new Thickness(10, 6, 8, 6) };
        DockPanel.SetDock(sourceActions, Dock.Right);
        sourceHeader.Children.Add(sourceActions);
        sourceHeader.Children.Add(sourceToggleLeft);

        sourceBox = new TextBox
        {
            Text = initialText,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            Foreground = Palette.Brush("Rs.Text"),
            CaretBrush = Palette.Brush("Rs.Text"),
            FontSize = 13,
            MinHeight = 56,
            MaxHeight = 140,
            Padding = new Thickness(10, 6, 10, 4),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        sourceBox.TextChanged += (_, _) =>
        {
            UpdateSourcePreview(sourceBox.Text);
            isSourceDirty = !string.Equals(sourceBox.Text.Trim(), lastTranslatedText, StringComparison.Ordinal);
            UpdateRetranslateState();
        };

        Button sourceSpeakBtn;
        (sourceSpeakBtn, sourceSpeakIcon, sourceSpeakLabel) = TranslationCardChrome.MakeSpeakButton(
            L10n.T("translate.speakOriginal"),
            minWidth: 72,
            () => speechPlayer.ToggleSpeak(SourceSpeakToken, sourceBox.Text.Trim(), selectedSource),
            mutedIdleText: true);
        sourceSpeakBtn.HorizontalAlignment = HorizontalAlignment.Right;
        sourceSpeakBtn.Margin = new Thickness(8, 0, 8, 6);

        sourceDrawer = new Border
        {
            BorderBrush = Palette.Brush("Rs.Stroke"),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Visibility = Visibility.Collapsed,
            Child = new StackPanel { Children = { sourceBox, sourceSpeakBtn } },
        };

        var sourceCard = new Border
        {
            Background = Palette.Brush("Rs.SidebarBg"),
            BorderBrush = Palette.Brush("Rs.Stroke"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Child = new StackPanel { Children = { sourceHeader, sourceDrawer } },
        };

        sourceLangLabel = new TextBlock { FontSize = 12, Foreground = Palette.Brush("Rs.Text"), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        targetLangLabel = new TextBlock { FontSize = 12, Foreground = Palette.Brush("Rs.Text"), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };

        Button? sourceLangBtn = null;
        sourceLangBtn = TranslationCardChrome.MakeDropdownSelector(sourceLangLabel, () => ShowSourceLanguagePopup(sourceLangBtn!));
        Button? targetLangBtn = null;
        targetLangBtn = TranslationCardChrome.MakeDropdownSelector(targetLangLabel, () => ShowTargetLanguagePopup(targetLangBtn!));

        var swapBtn = TranslationCardChrome.MakeCustomButton(
            new TextBlock { Text = "⇄", FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Palette.Brush("Rs.TextMuted") },
            new Thickness(0),
            SwapLanguages);
        swapBtn.Width = 32;
        swapBtn.Height = 28;
        swapBtn.Margin = new Thickness(6, 0, 6, 0);

        var langBar = new Grid { Margin = new Thickness(0, 8, 0, 0) };
        langBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        langBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        langBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(sourceLangBtn, 0);
        Grid.SetColumn(swapBtn, 1);
        Grid.SetColumn(targetLangBtn, 2);
        langBar.Children.Add(sourceLangBtn);
        langBar.Children.Add(swapBtn);
        langBar.Children.Add(targetLangBtn);

        guidanceHost = new Border { Margin = new Thickness(0, 6, 0, 0), Visibility = Visibility.Collapsed };

        cardsScroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            MaxHeight = 360,
            Margin = new Thickness(0, 8, 0, 0),
            Content = cardsStack,
        };

        footerHint = new TextBlock
        {
            FontSize = 11.5,
            Foreground = Palette.Brush("Rs.TextMuted"),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 0, 8, 0),
        };
        copyPrimaryButton = new Button
        {
            Content = L10n.T("translate.copyPrimary"),
            Style = (Style)Application.Current.Resources["Rs.AccentButton"],
            Padding = new Thickness(12, 5, 12, 5),
            FontSize = 12,
            IsEnabled = false,
        };
        copyPrimaryButton.Click += (_, _) => CopyFirstAndClose();

        var footer = new DockPanel();
        DockPanel.SetDock(copyPrimaryButton, Dock.Right);
        footer.Children.Add(copyPrimaryButton);
        footer.Children.Add(footerHint);

        var footerBar = new Border
        {
            BorderBrush = Palette.Brush("Rs.Stroke"),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(14, 8, 14, 8),
            MinHeight = 46,
            Child = footer,
        };

        var bodyGrid = new Grid { Margin = new Thickness(14, 0, 14, 6) };
        bodyGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        bodyGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        bodyGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        bodyGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(sourceCard, 0);
        Grid.SetRow(langBar, 1);
        Grid.SetRow(guidanceHost, 2);
        Grid.SetRow(cardsScroll, 3);
        bodyGrid.Children.Add(sourceCard);
        bodyGrid.Children.Add(langBar);
        bodyGrid.Children.Add(guidanceHost);
        bodyGrid.Children.Add(cardsScroll);

        var rightPane = new Grid();
        rightPane.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rightPane.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        rightPane.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(topBar, 0);
        Grid.SetRow(bodyGrid, 1);
        Grid.SetRow(footerBar, 2);
        rightPane.Children.Add(topBar);
        rightPane.Children.Add(bodyGrid);
        rightPane.Children.Add(footerBar);

        imagePane = new ComparisonImagePane();
        imagePane.SetImage(capturedImage);

        imagePaneColumn = new ColumnDefinition { Width = new GridLength(0) };
        var shellGrid = new Grid();
        shellGrid.ColumnDefinitions.Add(imagePaneColumn);
        shellGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(imagePane, 0);
        Grid.SetColumn(rightPane, 1);
        shellGrid.Children.Add(imagePane);
        shellGrid.Children.Add(rightPane);

        Content = new Border
        {
            Background = Palette.Brush("Rs.WindowBg"),
            BorderBrush = Palette.Brush("Rs.Stroke"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Margin = new Thickness(12),
            Child = shellGrid,
            Effect = new DropShadowEffect { BlurRadius = 20, ShadowDepth = 3, Opacity = 0.25, Direction = 270 },
        };

        UpdatePinVisual();
        ApplyComparisonPaneLayout(clamp: false);
        UpdateLanguageLabels(ResolveEffectiveTarget(initialText));
        UpdateGuidanceBanner(initialText);

        PreviewKeyDown += OnPreviewKeyDown;
        Deactivated += OnWindowDeactivated;
        SizeChanged += (_, _) => ClampWithinWorkArea();
        Closed += (_, _) =>
        {
            isClosing = true;
            CloseActivePopup();
            CancelInFlight();
            speechPlayer.Dispose();
            if (ReferenceEquals(activeUnpinned, this)) activeUnpinned = null;
        };

        if (autoStart) StartTranslations();
    }

    public void EnterRecognizingState()
    {
        CancelInFlight();
        speechPlayer.Stop();
        sourcePreviewLabel.Text = L10n.T("translate.recognizing");
        cardsStack.Children.Clear();
        slots.Clear();
        cardsStack.Children.Add(new Border
        {
            Background = Palette.Brush("Rs.CardBg"),
            BorderBrush = Palette.Brush("Rs.Stroke"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 12, 12, 12),
            Margin = new Thickness(0, 0, 0, 8),
            Child = new TextBlock
            {
                Text = L10n.T("translate.recognizingHint"),
                FontSize = 13,
                Foreground = Palette.Brush("Rs.TextMuted"),
                TextWrapping = TextWrapping.Wrap,
            },
        });
        UpdatePrimaryCopyState();
    }

    public void CompleteRecognition(string text, string? appName = null)
    {
        if (isClosing) return;
        if (!string.IsNullOrWhiteSpace(appName)) sourceAppName = appName;
        var trimmed = text.Trim();
        if (trimmed.Length == 0)
        {
            FailRecognition(L10n.T("translate.noTextInline"));
            return;
        }
        sourceBox.Text = trimmed;
        lastTranslatedText = trimmed;
        isSourceDirty = false;
        UpdateRetranslateState();
        StartTranslations();
    }

    public void FailRecognition(string message)
    {
        if (isClosing) return;
        CancelInFlight();
        sourcePreviewLabel.Text = L10n.T("translate.failed");
        cardsStack.Children.Clear();
        slots.Clear();
        cardsStack.Children.Add(new Border
        {
            Background = Palette.Brush("Rs.CardBg"),
            BorderBrush = Palette.Brush("Rs.Stroke"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 10, 12, 10),
            Margin = new Thickness(0, 0, 0, 8),
            Child = new TextBlock
            {
                Text = message,
                FontSize = 13,
                Foreground = Palette.Brush("Rs.Danger"),
                TextWrapping = TextWrapping.Wrap,
            },
        });
        UpdatePrimaryCopyState();
    }

    public void ShowResult(string text)
    {
        if (slots.Count == 0) RebuildServiceSlots(ResolveEffectiveTarget(sourceBox.Text));
        if (slots.Count > 0) slots[0].SetResult(text);
        UpdatePrimaryCopyState();
    }

    public void ShowNear(Int32Rect physicalRegion)
    {
        Show();
        UpdateLayout();
        var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        int w = (int)(ActualWidth * scale), h = (int)(ActualHeight * scale);
        var area = Monitors.All().FirstOrDefault(m => Monitors.Contains(m.Bounds, physicalRegion.X + physicalRegion.Width / 2, physicalRegion.Y + physicalRegion.Height / 2))?.WorkArea
                   ?? Monitors.AtCursor().WorkArea;
        var x = physicalRegion.X + physicalRegion.Width + 8 + w <= area.X + area.Width ? physicalRegion.X + physicalRegion.Width + 8
            : physicalRegion.X - 8 - w >= area.X ? physicalRegion.X - 8 - w : Math.Clamp(physicalRegion.X + 8, area.X, Math.Max(area.X, area.X + area.Width - w));
        var y = Math.Clamp(physicalRegion.Y, area.Y, Math.Max(area.Y, area.Y + area.Height - h));
        Native.SetWindowPos(new WindowInteropHelper(this).Handle, IntPtr.Zero, x, y, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOZORDER);
        Activate();
    }

    public void ShowAt(Int32Rect physicalAnchor)
    {
        Show();
        UpdateLayout();
        var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        int w = (int)(ActualWidth * scale), h = (int)(ActualHeight * scale);
        var area = Monitors.All().FirstOrDefault(m => Monitors.Contains(m.Bounds, physicalAnchor.X + physicalAnchor.Width / 2, physicalAnchor.Y + physicalAnchor.Height / 2))?.WorkArea
                   ?? Monitors.AtCursor().WorkArea;
        var x = Math.Clamp(physicalAnchor.X, area.X, Math.Max(area.X, area.X + area.Width - w));
        var y = Math.Clamp(physicalAnchor.Y, area.Y, Math.Max(area.Y, area.Y + area.Height - h));
        Native.SetWindowPos(new WindowInteropHelper(this).Handle, IntPtr.Zero, x, y, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOZORDER);
        Activate();
    }

    private void ClampWithinWorkArea()
    {
        if (!IsVisible || isClosing) return;
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero || !Native.GetWindowRect(handle, out var rect)) return;
        var area = Monitors.AtPoint(rect.Left + rect.Width / 2, rect.Top + rect.Height / 2).WorkArea;
        var clampedX = Math.Clamp(rect.Left, area.X, Math.Max(area.X, area.X + area.Width - rect.Width));
        var clampedY = Math.Clamp(rect.Top, area.Y, Math.Max(area.Y, area.Y + area.Height - rect.Height));
        if (clampedX != rect.Left || clampedY != rect.Top)
            Native.SetWindowPos(handle, IntPtr.Zero, clampedX, clampedY, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
    }

    private void TogglePin()
    {
        isPinned = !isPinned;
        Topmost = true;
        if (isPinned && ReferenceEquals(activeUnpinned, this)) activeUnpinned = null;
        else if (!isPinned) activeUnpinned = this;
        UpdatePinVisual();
    }

    private void UpdatePinVisual()
    {
        pinPill.Background = Palette.Brush(isPinned ? "Rs.Selected" : "Rs.ChipBg");
        pinPill.BorderBrush = Palette.Brush(isPinned ? "Rs.Accent" : "Rs.Stroke");
        var fg = Palette.Brush(isPinned ? "Rs.Accent" : "Rs.TextMuted");
        pinIcon.Foreground = fg;
        pinLabel.Foreground = fg;
        pinLabel.Text = L10n.T(isPinned ? "translate.pinned" : "translate.pin");
        footerHint.Text = L10n.T(isPinned ? "translate.footerPinnedHint" : "translate.footerHint");
    }

    private void OnWindowDeactivated(object? sender, EventArgs e)
    {
        if (isClosing || isPinned || isResnipping || openPopupCount > 0) return;
        SafeClose();
    }

    private void SafeClose()
    {
        if (isClosing) return;
        isClosing = true;
        CloseActivePopup();
        CancelInFlight();
        speechPlayer.Dispose();
        try { Close(); } catch (InvalidOperationException) { }
    }

    private void ToggleImagePane()
    {
        if (capturedImage is null) return;
        showsImagePanePreference = !showsImagePanePreference;
        setShowsImagePane?.Invoke(showsImagePanePreference);
        ApplyComparisonPaneLayout(clamp: true);
    }

    private void ApplyComparisonPaneLayout(bool clamp)
    {
        var hasImage = capturedImage is not null;
        var expanded = ComparisonWindowLayout.EffectiveShowsImagePane(hasImage, showsImagePanePreference);
        imageToggleButton.Visibility = hasImage ? Visibility.Visible : Visibility.Collapsed;
        imageToggleLabel.Text = L10n.T(expanded ? "compare.hideImage" : "compare.showImage");
        imageToggleIcon.Foreground = Palette.Brush(expanded ? "Rs.Accent" : "Rs.TextMuted");
        imagePane.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        imagePaneColumn.Width = expanded ? new GridLength(ComparisonWindowLayout.ImagePaneWidth) : new GridLength(0);

        if (expanded)
        {
            SizeToContent = SizeToContent.Manual;
            Width = ComparisonWindowLayout.ExpandedWidth;
            Height = ComparisonWindowLayout.ExpandedHeight;
            cardsScroll.MaxHeight = double.PositiveInfinity;
        }
        else
        {
            Width = ComparisonWindowLayout.CompactWidth;
            Height = double.NaN;
            SizeToContent = SizeToContent.Height;
            cardsScroll.MaxHeight = 360;
        }

        if (clamp)
            Dispatcher.BeginInvoke(ClampWithinWorkArea, DispatcherPriority.Loaded);
    }

    private async Task ResnipFlowAsync()
    {
        if (resnipAsync is null || isResnipping) return;
        CloseActivePopup();
        speechPlayer.Stop();
        isResnipping = true;
        try
        {
            Hide();
            var shot = await resnipAsync();
            if (isClosing) return;
            if (shot is null) { Show(); Activate(); return; }
            sourceAppName = shot.SourceAppName;
            if (shot.Image is not null)
            {
                capturedImage = shot.Image;
                imagePane.SetImage(shot.Image);
                ApplyComparisonPaneLayout(clamp: false);
            }
            sourceBox.Text = shot.Text;
            lastTranslatedText = shot.Text.Trim();
            isSourceDirty = false;
            UpdateRetranslateState();
            if (isPinned) { Show(); Activate(); } else ShowNear(shot.Region);
            StartTranslations();
        }
        finally
        {
            isResnipping = false;
        }
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            if (activePopup is { IsOpen: true }) { CloseActivePopup(); e.Handled = true; return; }
            SafeClose();
            e.Handled = true;
            return;
        }
        if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.J)
        {
            MergeLineBreaksAndRetranslate();
            e.Handled = true;
            return;
        }
        if (Keyboard.Modifiers != ModifierKeys.Control) return;
        switch (e.Key)
        {
            case Key.P:
                TogglePin();
                e.Handled = true;
                break;
            case Key.R when resnipAsync is not null:
                _ = ResnipFlowAsync();
                e.Handled = true;
                break;
            case Key.Enter or Key.Return when FirstCompletedTranslation() is not null:
                CopyFirstAndClose();
                e.Handled = true;
                break;
        }
    }

    private void SetSourceExpanded(bool expanded)
    {
        isSourceExpanded = expanded;
        sourceToggleChevron.Text = expanded ? "▾" : "▸";
        sourceDrawer.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        sourcePreviewLabel.Visibility = expanded ? Visibility.Collapsed : Visibility.Visible;
        if (!expanded) return;
        sourceBox.Focus();
        sourceBox.CaretIndex = sourceBox.Text.Length;
    }

    private void UpdateSourcePreview(string raw)
    {
        var oneLine = raw.Replace("\r", " ").Replace("\n", " ").Trim();
        sourcePreviewLabel.Text = oneLine.Length > 42 ? oneLine[..42] + "…" : oneLine;
    }

    private void UpdateRetranslateState() =>
        retranslateButton.Visibility = isSourceDirty && sourceBox.Text.Trim().Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    private void MergeLineBreaksAndRetranslate()
    {
        var merged = TranslationText.MergeLineBreaks(sourceBox.Text);
        if (!string.Equals(merged, sourceBox.Text, StringComparison.Ordinal))
            sourceBox.Text = merged;
        isSourceDirty = false;
        UpdateRetranslateState();
        StartTranslations();
    }

    private string ResolveEffectiveTarget(string text) =>
        TranslationText.ResolveTarget(selectedTarget, options.PrimaryLanguage, options.SecondaryLanguage, text, L10n.IsChinese, selectedSource);

    private void SwapLanguages()
    {
        var text = sourceBox.Text.Trim();
        var (primary, secondary) = TranslationText.ResolveLanguagePair(options.PrimaryLanguage, options.SecondaryLanguage, L10n.IsChinese);
        var currentTarget = ResolveEffectiveTarget(text);
        var currentSource = !selectedSource.Equals("auto", StringComparison.OrdinalIgnoreCase)
            ? selectedSource
            : currentTarget.Equals(primary, StringComparison.OrdinalIgnoreCase) ? secondary : primary;
        selectedSource = currentTarget;
        selectedTarget = currentSource;
        StartTranslations();
    }

    private void UpdateLanguageLabels(string effectiveTarget)
    {
        sourceLangLabel.Text = selectedSource.Equals("auto", StringComparison.OrdinalIgnoreCase)
            ? L10n.T("translate.sourceAuto")
            : TranslationLanguage.Find(selectedSource).NativeName;
        var targetNative = TranslationLanguage.Find(effectiveTarget).NativeName;
        targetLangLabel.Text = string.IsNullOrWhiteSpace(selectedTarget)
            ? $"{L10n.T("translate.targetAuto")} · {targetNative}"
            : TranslationLanguage.Find(selectedTarget).NativeName;
    }

    private void UpdateGuidanceBanner(string text)
    {
        var guidance = TranslationText.EvaluateGuidance(selectedTarget, options.PrimaryLanguage, options.SecondaryLanguage, text, L10n.IsChinese, selectedSource);
        var banner = TranslationCardChrome.BuildGuidanceBanner(
            guidance,
            onSwitchSessionTarget: targetCode => { selectedTarget = targetCode; StartTranslations(); },
            onEnableAutoPair: () =>
            {
                selectedTarget = string.Empty;
                options.TargetLanguage = string.Empty;
                var (primary, secondary) = TranslationText.ResolveLanguagePair(options.PrimaryLanguage, options.SecondaryLanguage, true);
                if (!primary.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
                {
                    options.PrimaryLanguage = "zh-CN";
                    options.SecondaryLanguage = "en";
                }
                else options.SecondaryLanguage = secondary;
                saveConfig?.Invoke();
                StartTranslations();
            });
        guidanceHost.Child = banner;
        guidanceHost.Visibility = banner is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void RefreshSpeechStates()
    {
        foreach (var slot in slots)
            slot.SetSpeaking(speechPlayer.IsSpeaking(slot.SpeakTokenId));
        var sourceSpeaking = speechPlayer.IsSpeaking(SourceSpeakToken);
        sourceSpeakLabel.Text = L10n.T(sourceSpeaking ? "translate.stopSpeak" : "translate.speakOriginal");
        var brush = Palette.Brush(sourceSpeaking ? "Rs.Accent" : "Rs.TextMuted");
        sourceSpeakIcon.Foreground = brush;
        sourceSpeakLabel.Foreground = brush;
    }

    private void UpdateServicesLabel()
    {
        var count = TranslationText.ResolveEnabledEngines(options.EnabledEngines, options.SelectedEngine).Count;
        servicesLabel.Text = count > 1 ? $"{L10n.T("translate.services")} ({count})" : L10n.T("translate.services");
    }

    private void CancelInFlight()
    {
        if (activeCts is null) return;
        try { activeCts.Cancel(); } catch (ObjectDisposedException) { }
        activeCts.Dispose();
        activeCts = null;
    }

    private void StartTranslations()
    {
        CancelInFlight();
        speechPlayer.Stop();
        var text = sourceBox.Text.Trim();
        lastTranslatedText = text;
        isSourceDirty = false;
        UpdateRetranslateState();

        var effectiveTarget = ResolveEffectiveTarget(text);
        UpdateLanguageLabels(effectiveTarget);
        UpdateGuidanceBanner(text);
        RebuildServiceSlots(effectiveTarget);
        UpdatePrimaryCopyState();
        if (text.Length == 0) return;

        var cts = new CancellationTokenSource();
        activeCts = cts;
        foreach (var slot in slots)
            _ = RunSlotAsync(slot, text, effectiveTarget, selectedSource, cts.Token);
    }

    private void RebuildServiceSlots(string effectiveTarget)
    {
        cardsStack.Children.Clear();
        slots.Clear();
        var engines = TranslationText.ResolveEnabledEngines(options.EnabledEngines, options.SelectedEngine);
        var targetName = TranslationLanguage.Find(effectiveTarget).NativeName;
        foreach (var engine in engines)
        {
            var slot = new TranslationServiceSlot(
                engine,
                EngineDisplayName(engine),
                effectiveTarget,
                targetName,
                copy,
                speak: s => speechPlayer.ToggleSpeak(s.SpeakTokenId, s.CompletedText ?? string.Empty, s.TargetCode),
                retry: s =>
                {
                    var text = sourceBox.Text.Trim();
                    if (text.Length == 0) return;
                    var cts = activeCts ??= new CancellationTokenSource();
                    _ = RunSlotAsync(s, text, ResolveEffectiveTarget(text), selectedSource, cts.Token);
                });
            slots.Add(slot);
            cardsStack.Children.Add(slot.View);
        }
    }

    private async Task RunSlotAsync(TranslationServiceSlot slot, string text, string target, string source, CancellationToken token)
    {
        slot.SetPending();
        UpdatePrimaryCopyState();
        try
        {
            var translated = await TranslationService.TranslateWithEngineAsync(slot.Engine, text, target, options, source, sourceAppName, token);
            if (token.IsCancellationRequested) return;
            slot.SetResult(translated);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
        catch (Exception e)
        {
            if (token.IsCancellationRequested) return;
            Log.Warn($"Translate [{slot.Engine}] failed: {e.Message}");
            slot.SetError(e.Message);
        }
        UpdatePrimaryCopyState();
    }

    private string? FirstCompletedTranslation() =>
        slots.Select(s => s.CompletedText).FirstOrDefault(t => !string.IsNullOrWhiteSpace(t));

    private void UpdatePrimaryCopyState() =>
        copyPrimaryButton.IsEnabled = FirstCompletedTranslation() is not null;

    private void CopyFirstAndClose()
    {
        if (FirstCompletedTranslation() is not { } result) return;
        copy(result);
        SafeClose();
    }

    public static string EngineDisplayName(TranslationEngine engine) => engine switch
    {
        TranslationEngine.FreeBilibili => L10n.T("translate.engine.bilibili"),
        TranslationEngine.Endpoint => L10n.T("translate.engine.endpoint"),
        _ => L10n.T("translate.engine.google"),
    };

    private void CloseActivePopup()
    {
        if (activePopup is { IsOpen: true } p) p.IsOpen = false;
        activePopup = null;
    }

    private Popup OpenMenuPopup(FrameworkElement target, UIElement child, double minWidth = 180)
    {
        CloseActivePopup();
        var popup = TranslationCardChrome.CreatePopup(target, child, minWidth);
        popup.Opened += (_, _) => openPopupCount++;
        popup.Closed += (_, _) =>
        {
            if (ReferenceEquals(activePopup, popup)) activePopup = null;
            Dispatcher.BeginInvoke(() =>
            {
                openPopupCount = Math.Max(0, openPopupCount - 1);
                if (!isClosing && !isPinned && !isResnipping && openPopupCount == 0 && !IsActive)
                    SafeClose();
            }, DispatcherPriority.Background);
        };
        activePopup = popup;
        popup.IsOpen = true;
        return popup;
    }

    private void ShowServicesPopup(FrameworkElement anchor) =>
        OpenMenuPopup(
            anchor,
            TranslationCardChrome.BuildMultiEngineMenu(
                () => TranslationText.ResolveEnabledEngines(options.EnabledEngines, options.SelectedEngine),
                EngineDisplayName,
                ToggleEngineEnabled),
            minWidth: 196);

    private void ToggleEngineEnabled(TranslationEngine engine)
    {
        var active = TranslationText.ResolveEnabledEngines(options.EnabledEngines, options.SelectedEngine).ToList();
        if (active.Contains(engine))
        {
            if (active.Count <= 1) return;
            active.Remove(engine);
        }
        else active.Add(engine);
        options.EnabledEngines = active.Select(TranslationText.EngineKey).ToList();
        options.SelectedEngine = options.EnabledEngines[0];
        saveConfig?.Invoke();
        UpdateServicesLabel();
        StartTranslations();
    }

    private void ShowSourceLanguagePopup(FrameworkElement anchor)
    {
        var items = new List<(string Code, string Label)> { ("auto", L10n.T("translate.sourceAuto")) };
        items.AddRange(TranslationLanguage.All.Select(l => (l.Code, l.NativeName)));
        OpenMenuPopup(
            anchor,
            TranslationCardChrome.BuildSingleChoiceMenu(items, selectedSource, picked => { selectedSource = picked; StartTranslations(); }, CloseActivePopup),
            minWidth: Math.Max(188, anchor.ActualWidth));
    }

    private void ShowTargetLanguagePopup(FrameworkElement anchor)
    {
        var (primary, secondary) = TranslationText.ResolveLanguagePair(options.PrimaryLanguage, options.SecondaryLanguage, L10n.IsChinese);
        var pairHint = $"{L10n.T("translate.targetAuto")} ({TranslationLanguage.Find(primary).NativeName} ⇄ {TranslationLanguage.Find(secondary).NativeName})";
        var items = new List<(string Code, string Label)> { ("", pairHint) };
        items.AddRange(TranslationLanguage.All.Select(l => (l.Code, l.NativeName)));
        OpenMenuPopup(
            anchor,
            TranslationCardChrome.BuildTargetLanguageMenu(
                items,
                selectedTarget,
                options.TargetLanguage,
                primary,
                secondary,
                onPickSessionTarget: picked => { selectedTarget = picked; StartTranslations(); },
                onSaveAsGlobalDefault: () => { options.TargetLanguage = selectedTarget; saveConfig?.Invoke(); },
                onPickGlobalPair: (p, s) =>
                {
                    options.PrimaryLanguage = p;
                    options.SecondaryLanguage = s;
                    options.TargetLanguage = string.Empty;
                    selectedTarget = string.Empty;
                    saveConfig?.Invoke();
                    StartTranslations();
                },
                CloseActivePopup),
            minWidth: Math.Max(228, anchor.ActualWidth));
    }
}
