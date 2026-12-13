/**
 * [INPUT]: 依赖 Theme/Palette 与 Glyphs、Capture/ScreenGrabber 的 Monitors、Translate/TranslationCardChrome 与 ComparisonImagePane、
 *          Rockshot.Core.Ocr（OcrResultSession、OcrResultPhase、ComparisonWindowLayout、OcrStructured、OcrStructuredKind）、Infrastructure/L10n、Native 与 ShellOpen
 * [OUTPUT]: OcrResnipResult、OcrResultCard（可编辑 OCR 双栏对照悬浮窗：可折叠左侧原图缩放预览、0ms 识别中骨架态、钉住/失焦防误丢、选区感知复制、
 *           合并断行、还原原文、内置表格/代码/链接动作条、带图一键原地接力 Bob 式翻译卡片）
 * [POS]: 识别文字（OCR）配置为「打开可编辑结果窗」或按住 Alt 临时反转时的结果窗；视觉与生命周期对齐 TranslationCard，
 *        所有业务状态由 Rockshot.Core.Ocr.OcrResultSession 驱动。零悬停抖动、无左竖线、无原生浮层提示。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Rockshot.App.Capture;
using Rockshot.App.Infrastructure;
using Rockshot.App.Theme;
using Rockshot.App.Translate;
using Rockshot.Core.Ocr;

namespace Rockshot.App.Ocr;

internal sealed record OcrResnipResult(
    string Text,
    OcrStructured? Structured,
    Int32Rect Region,
    string? SourceAppName = null,
    bool IsQrCode = false,
    bool AutoCopied = false,
    string? ErrorMessage = null,
    BitmapSource? Image = null);

internal sealed class OcrResultCard : Window
{
    private static OcrResultCard? activeUnpinned;

    private readonly OcrResultSession session = new();
    private readonly Action<string> copyText;
    private readonly Action<string, string> copyTable;
    private readonly Action<string, Int32Rect, bool, string?, BitmapSource?> onTranslate;
    private readonly Func<Action<Int32Rect, BitmapSource?>, Task<OcrResnipResult?>>? resnipAsync;
    private readonly Action? openSettings;
    private readonly Action<bool>? setShowsImagePane;

    private readonly ColumnDefinition imagePaneColumn;
    private readonly ComparisonImagePane imagePane;
    private readonly Button imageToggleButton;
    private readonly TextBlock imageToggleIcon;
    private readonly TextBlock imageToggleLabel;
    private readonly Border pinPill;
    private readonly TextBlock pinIcon;
    private readonly TextBlock pinLabel;
    private readonly Border recognizingPanel;
    private readonly Border errorPanel;
    private readonly TextBlock errorText;
    private readonly Border editorCard;
    private readonly TextBox editorBox;
    private readonly DockPanel utilityBar;
    private readonly TextBlock charCountLabel;
    private readonly Border statusBadge;
    private readonly TextBlock statusBadgeLabel;
    private readonly Button mergeButton;
    private readonly Button restoreButton;
    private readonly Border entityBar;
    private readonly TextBlock entityIcon;
    private readonly TextBlock entityLabel;
    private readonly WrapPanel entityActions;
    private readonly TextBlock footerHint;
    private readonly Button translateButton;
    private readonly Button copyPrimaryButton;
    private readonly TextBlock copyPrimaryLabel;

    private DispatcherTimer? copyFlashTimer;
    private BitmapSource? capturedImage;
    private Int32Rect lastCaptureRegion;
    private string? sourceAppName;
    private bool showsImagePanePreference;
    private bool isPinned;
    private bool isResnipping;
    private bool isClosing;
    private bool suppressTextSync;
    private bool isFlashingCopied;

    public bool IsPinned => isPinned;

    public static OcrResultCard OpenRecognizing(
        Int32Rect region,
        Action<string> copyText,
        Action<string, string> copyTable,
        Action<string, Int32Rect, bool, string?, BitmapSource?> onTranslate,
        Func<Action<Int32Rect, BitmapSource?>, Task<OcrResnipResult?>>? resnipAsync = null,
        Action? openSettings = null,
        string? sourceAppName = null,
        BitmapSource? sourceImage = null,
        bool initialShowsImagePane = true,
        Action<bool>? setShowsImagePane = null)
    {
        if (activeUnpinned is { isClosing: false, isPinned: false } prev && prev.session.ShouldDismissOnDeactivate(isPinned: false))
            prev.SafeClose();

        var card = new OcrResultCard(region, copyText, copyTable, onTranslate, resnipAsync, openSettings, sourceAppName, sourceImage, initialShowsImagePane, setShowsImagePane);
        activeUnpinned = card;
        card.EnterRecognizingState();
        card.ShowNear(region);
        return card;
    }

    private OcrResultCard(
        Int32Rect initialRegion,
        Action<string> copyText,
        Action<string, string> copyTable,
        Action<string, Int32Rect, bool, string?, BitmapSource?> onTranslate,
        Func<Action<Int32Rect, BitmapSource?>, Task<OcrResnipResult?>>? resnipAsync,
        Action? openSettings,
        string? sourceAppName,
        BitmapSource? sourceImage,
        bool initialShowsImagePane,
        Action<bool>? setShowsImagePane)
    {
        lastCaptureRegion = initialRegion;
        this.copyText = copyText;
        this.copyTable = copyTable;
        this.onTranslate = onTranslate;
        this.resnipAsync = resnipAsync;
        this.openSettings = openSettings;
        this.sourceAppName = sourceAppName;
        capturedImage = sourceImage;
        showsImagePanePreference = initialShowsImagePane;
        this.setShowsImagePane = setShowsImagePane;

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
            var resnipBtn = TranslationCardChrome.MakeChromeButton(Glyphs.Camera, L10n.T("ocr.resnip"), () => _ = ResnipFlowAsync());
            resnipBtn.Margin = new Thickness(0, 0, 4, 0);
            topRight.Children.Add(resnipBtn);
        }
        if (openSettings is not null)
        {
            var gearBtn = TranslationCardChrome.MakeIconButton(Glyphs.Settings, () =>
            {
                if (session.ShouldDismissOnDeactivate(isPinned)) SafeClose();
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
            try { DragMove(); } catch (InvalidOperationException) { }
        };
        topBar.Children.Add(dragZone);

        recognizingPanel = new Border
        {
            Background = Palette.Brush("Rs.CardBg"),
            BorderBrush = Palette.Brush("Rs.Stroke"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 12, 12, 12),
            Child = new StackPanel
            {
                Children =
                {
                    new TextBlock
                    {
                        Text = L10n.T("ocr.recognizing"),
                        FontSize = 13,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = Palette.Brush("Rs.Text"),
                    },
                    new TextBlock
                    {
                        Text = L10n.T("ocr.recognizingHint"),
                        FontSize = 12,
                        Foreground = Palette.Brush("Rs.TextMuted"),
                        Margin = new Thickness(0, 4, 0, 10),
                    },
                    MakeSkeletonLine(0.92),
                    MakeSkeletonLine(0.76),
                    MakeSkeletonLine(0.54, last: true),
                },
            },
        };

        errorText = new TextBlock
        {
            FontSize = 13,
            Foreground = Palette.Brush("Rs.Danger"),
            TextWrapping = TextWrapping.Wrap,
        };
        errorPanel = new Border
        {
            Background = Palette.Brush("Rs.CardBg"),
            BorderBrush = Palette.Brush("Rs.Stroke"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 12, 12, 12),
            Visibility = Visibility.Collapsed,
            Child = errorText,
        };

        editorBox = new TextBox
        {
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            Foreground = Palette.Brush("Rs.Text"),
            CaretBrush = Palette.Brush("Rs.Text"),
            FontSize = 13.5,
            MinHeight = 112,
            MaxHeight = 280,
            Padding = new Thickness(12, 10, 12, 10),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        editorBox.TextChanged += (_, _) =>
        {
            if (suppressTextSync) return;
            session.UpdateText(editorBox.Text);
            RefreshUiFromSession();
        };
        editorBox.SelectionChanged += (_, _) => UpdatePrimaryCopyLabel();

        editorCard = new Border
        {
            Background = Palette.Brush("Rs.CardBg"),
            BorderBrush = Palette.Brush("Rs.Stroke"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Visibility = Visibility.Collapsed,
            Child = editorBox,
        };

        charCountLabel = new TextBlock
        {
            FontSize = 11.5,
            Foreground = Palette.Brush("Rs.TextMuted"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
        };
        statusBadgeLabel = new TextBlock
        {
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        statusBadge = new Border
        {
            CornerRadius = new CornerRadius(999),
            Padding = new Thickness(8, 2, 8, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
            Child = statusBadgeLabel,
        };
        var utilityLeft = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { charCountLabel, statusBadge },
        };

        restoreButton = TranslationCardChrome.MakeActionChip(L10n.T("ocr.restoreOriginal"), RestoreOriginal, accentText: true);
        restoreButton.Margin = new Thickness(0, 0, 4, 0);
        restoreButton.Visibility = Visibility.Collapsed;

        mergeButton = TranslationCardChrome.MakeActionChip(L10n.T("ocr.mergeLines"), MergeLineBreaks);

        var utilityRight = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { restoreButton, mergeButton },
        };

        utilityBar = new DockPanel { Margin = new Thickness(2, 6, 0, 0), Visibility = Visibility.Collapsed };
        DockPanel.SetDock(utilityRight, Dock.Right);
        utilityBar.Children.Add(utilityRight);
        utilityBar.Children.Add(utilityLeft);

        entityIcon = new TextBlock
        {
            FontFamily = TranslationCardChrome.IconFont,
            FontSize = 12,
            Foreground = Palette.Brush("Rs.Accent"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0),
        };
        entityLabel = new TextBlock
        {
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = Palette.Brush("Rs.Text"),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        entityActions = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };

        var entityDock = new DockPanel();
        DockPanel.SetDock(entityActions, Dock.Right);
        entityDock.Children.Add(entityActions);
        entityDock.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
            Children = { entityIcon, entityLabel },
        });
        entityBar = new Border
        {
            Background = Palette.Brush("Rs.SidebarBg"),
            BorderBrush = Palette.Brush("Rs.Stroke"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 6, 8, 6),
            Margin = new Thickness(0, 8, 0, 0),
            Visibility = Visibility.Collapsed,
            Child = entityDock,
        };

        footerHint = new TextBlock
        {
            FontSize = 11.5,
            Foreground = Palette.Brush("Rs.TextMuted"),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 0, 8, 0),
        };

        translateButton = TranslationCardChrome.MakeCustomButton(
            new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children =
                {
                    new TextBlock { Text = Glyphs.Globe, FontFamily = TranslationCardChrome.IconFont, FontSize = 11.5, Foreground = Palette.Brush("Rs.Text"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0) },
                    new TextBlock { Text = L10n.T("ocr.translate"), FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Palette.Brush("Rs.Text"), VerticalAlignment = VerticalAlignment.Center },
                },
            },
            new Thickness(10, 5, 11, 5),
            HandoffToTranslate,
            bordered: true);
        translateButton.Margin = new Thickness(0, 0, 6, 0);
        translateButton.IsEnabled = false;

        copyPrimaryLabel = new TextBlock
        {
            Text = L10n.T("ocr.copyPrimary"),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        copyPrimaryButton = new Button
        {
            Content = copyPrimaryLabel,
            Style = (Style)Application.Current.Resources["Rs.AccentButton"],
            Padding = new Thickness(12, 5, 12, 5),
            MinWidth = 118,
            FontSize = 12,
            IsEnabled = false,
        };
        copyPrimaryButton.Click += (_, _) => CopyEffectiveAndMaybeClose();

        var bottomButtons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { translateButton, copyPrimaryButton },
        };

        var footer = new DockPanel();
        DockPanel.SetDock(bottomButtons, Dock.Right);
        footer.Children.Add(bottomButtons);
        footer.Children.Add(footerHint);

        var footerBar = new Border
        {
            BorderBrush = Palette.Brush("Rs.Stroke"),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(14, 8, 14, 8),
            MinHeight = 46,
            Child = footer,
        };

        var bodyGrid = new Grid { Margin = new Thickness(14, 0, 14, 10) };
        bodyGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        bodyGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        bodyGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(recognizingPanel, 0);
        Grid.SetRow(errorPanel, 0);
        Grid.SetRow(editorCard, 0);
        Grid.SetRow(utilityBar, 1);
        Grid.SetRow(entityBar, 2);
        bodyGrid.Children.Add(recognizingPanel);
        bodyGrid.Children.Add(errorPanel);
        bodyGrid.Children.Add(editorCard);
        bodyGrid.Children.Add(utilityBar);
        bodyGrid.Children.Add(entityBar);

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

        PreviewKeyDown += OnPreviewKeyDown;
        Deactivated += OnWindowDeactivated;
        SizeChanged += (_, _) => ClampWithinWorkArea();
        Closed += (_, _) =>
        {
            isClosing = true;
            StopCopyFlash();
            if (ReferenceEquals(activeUnpinned, this)) activeUnpinned = null;
        };
    }

    public void EnterRecognizingState()
    {
        if (isClosing) return;
        StopCopyFlash();
        session.BeginRecognizing();
        suppressTextSync = true;
        editorBox.Text = string.Empty;
        suppressTextSync = false;
        RefreshUiFromSession();
    }

    public void CompleteRecognition(
        string text,
        OcrStructured? structured = null,
        bool autoCopied = false,
        bool isQrCode = false,
        string? appName = null)
    {
        if (isClosing) return;
        if (!string.IsNullOrWhiteSpace(appName)) sourceAppName = appName;
        if (string.IsNullOrWhiteSpace(text))
        {
            FailRecognition(L10n.T("ocr.noTextInline"));
            return;
        }

        session.CompleteRecognition(text, structured, autoCopied, isQrCode);
        suppressTextSync = true;
        editorBox.Text = session.CurrentText;
        suppressTextSync = false;
        RefreshUiFromSession();

        Dispatcher.BeginInvoke(() =>
        {
            if (isClosing || !IsVisible) return;
            editorBox.Focus();
            editorBox.CaretIndex = editorBox.Text.Length;
        }, DispatcherPriority.Input);
    }

    public void FailRecognition(string message)
    {
        if (isClosing) return;
        StopCopyFlash();
        session.FailRecognition(message);
        RefreshUiFromSession();
    }

    public void ShowNear(Int32Rect physicalRegion)
    {
        lastCaptureRegion = physicalRegion;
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

    private Int32Rect CurrentPhysicalRect()
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle != IntPtr.Zero && Native.GetWindowRect(handle, out var rect) && rect.Width > 0 && rect.Height > 0)
            return new Int32Rect(rect.Left, rect.Top, rect.Width, rect.Height);
        return lastCaptureRegion;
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
        pinLabel.Text = L10n.T(isPinned ? "ocr.pinned" : "ocr.pin");
        UpdateFooterHint();
    }

    private void UpdateFooterHint()
    {
        if (isPinned)
            footerHint.Text = L10n.T("ocr.footerPinnedHint");
        else if (session.HasUnsavedEdits)
            footerHint.Text = L10n.T("ocr.footerUnsavedHint");
        else
            footerHint.Text = L10n.T("ocr.footerHint");
    }

    private void RefreshUiFromSession()
    {
        recognizingPanel.Visibility = session.Phase == OcrResultPhase.Recognizing ? Visibility.Visible : Visibility.Collapsed;
        errorPanel.Visibility = session.Phase == OcrResultPhase.Failed ? Visibility.Visible : Visibility.Collapsed;
        editorCard.Visibility = session.Phase == OcrResultPhase.Ready ? Visibility.Visible : Visibility.Collapsed;
        utilityBar.Visibility = session.Phase == OcrResultPhase.Ready ? Visibility.Visible : Visibility.Collapsed;

        if (session.Phase == OcrResultPhase.Failed)
            errorText.Text = session.ErrorMessage ?? L10n.T("ocr.failed");

        if (session.Phase == OcrResultPhase.Ready)
        {
            charCountLabel.Text = string.Format(L10n.T("ocr.charCount"), session.CurrentText.Length);
            restoreButton.Visibility = session.IsDirty ? Visibility.Visible : Visibility.Collapsed;
            UpdateStatusBadge();
            RebuildEntityBar();
        }
        else
        {
            statusBadge.Visibility = Visibility.Collapsed;
            entityBar.Visibility = Visibility.Collapsed;
        }

        UpdateFooterHint();
        UpdateActionButtonsState();
    }

    private void UpdateStatusBadge()
    {
        if (session.IsDirty)
        {
            statusBadge.Visibility = Visibility.Visible;
            var copied = session.HasCopiedCurrentEdit;
            statusBadge.Background = Palette.Brush(copied ? "Rs.ChipBg" : "Rs.Selected");
            statusBadgeLabel.Foreground = Palette.Brush(copied ? "Rs.Success" : "Rs.Accent");
            statusBadgeLabel.Text = L10n.T(copied ? "ocr.badge.copied" : "ocr.badge.edited");
            return;
        }
        if (session.AutoCopiedOnArrival)
        {
            statusBadge.Visibility = Visibility.Visible;
            statusBadge.Background = Palette.Brush("Rs.ChipBg");
            statusBadgeLabel.Foreground = Palette.Brush("Rs.Success");
            statusBadgeLabel.Text = L10n.T("ocr.badge.autoCopied");
            return;
        }
        if (session.IsQrCode)
        {
            statusBadge.Visibility = Visibility.Visible;
            statusBadge.Background = Palette.Brush("Rs.ChipBg");
            statusBadgeLabel.Foreground = Palette.Brush("Rs.TextMuted");
            statusBadgeLabel.Text = L10n.T("ocr.badge.qr");
            return;
        }
        statusBadge.Visibility = Visibility.Collapsed;
    }

    private void RebuildEntityBar()
    {
        entityActions.Children.Clear();

        var structured = session.StructuredResult;
        var hasTable = structured?.Kind == OcrStructuredKind.Table && structured.Table is not null;
        var hasCode = structured?.Kind == OcrStructuredKind.Code && structured.Code is not null;
        var detectedUrl = session.DetectedUrl;

        if (!hasTable && !hasCode && detectedUrl is null)
        {
            entityBar.Visibility = Visibility.Collapsed;
            return;
        }

        if (hasTable && structured!.Table is { } table)
        {
            entityIcon.Text = Glyphs.Grid;
            entityLabel.Text = string.Format(L10n.T("ocr.entity.table"), table.RowCount, table.ColumnCount);
            entityActions.Children.Add(MakeFlashingEntityChip(L10n.T("ocr.copyTable"), () =>
            {
                copyTable(table.Tsv, table.Html);
                session.MarkCopied();
                UpdateStatusBadge();
                UpdateFooterHint();
            }));
            entityActions.Children.Add(MakeFlashingEntityChip(L10n.T("ocr.copyMarkdown"), () =>
            {
                copyText(table.Markdown);
                session.MarkCopied();
                UpdateStatusBadge();
                UpdateFooterHint();
            }));
        }
        else if (hasCode && structured!.Code is { } code)
        {
            entityIcon.Text = Glyphs.Code;
            entityLabel.Text = string.Format(L10n.T("ocr.entity.code"), code.Text.Split('\n').Length);
            entityActions.Children.Add(MakeFlashingEntityChip(L10n.T("ocr.copyCode"), () =>
            {
                copyText(code.Text);
                session.MarkCopied();
                UpdateStatusBadge();
                UpdateFooterHint();
            }));
        }
        else if (detectedUrl is not null)
        {
            entityIcon.Text = Glyphs.Link;
            entityLabel.Text = L10n.T("ocr.entity.link");
        }

        if (detectedUrl is not null)
        {
            var url = detectedUrl;
            var openBtn = TranslationCardChrome.MakeCustomButton(
                new TextBlock { Text = L10n.T("ocr.openLink"), FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = Palette.Brush("Rs.Accent") },
                new Thickness(8, 3, 8, 3),
                () => ShellOpen.OpenUrl(url),
                bordered: true);
            openBtn.Margin = new Thickness(4, 0, 0, 0);
            entityActions.Children.Add(openBtn);
        }

        entityBar.Visibility = Visibility.Visible;
    }

    private static Button MakeFlashingEntityChip(string label, Action onClick)
    {
        var tb = new TextBlock { Text = label, FontSize = 11.5, Foreground = Palette.Brush("Rs.Text"), VerticalAlignment = VerticalAlignment.Center };
        var btn = TranslationCardChrome.MakeCustomButton(tb, new Thickness(8, 3, 8, 3), () =>
        {
            onClick();
            TranslationCardChrome.FlashLabel(tb, L10n.T("ocr.copiedInline"), label);
        }, bordered: true);
        btn.Margin = new Thickness(4, 0, 0, 0);
        return btn;
    }

    private void UpdateActionButtonsState()
    {
        var canAct = session.Phase == OcrResultPhase.Ready && !string.IsNullOrWhiteSpace(session.EffectiveText(editorBox.SelectedText));
        translateButton.IsEnabled = canAct;
        copyPrimaryButton.IsEnabled = canAct;
        UpdatePrimaryCopyLabel();
    }

    private void UpdatePrimaryCopyLabel()
    {
        if (isFlashingCopied) return;
        var hasSelection = session.Phase == OcrResultPhase.Ready && !string.IsNullOrWhiteSpace(editorBox.SelectedText);
        copyPrimaryLabel.Text = L10n.T(hasSelection ? "ocr.copySelection" : "ocr.copyPrimary");
    }

    private void MergeLineBreaks()
    {
        if (session.Phase != OcrResultPhase.Ready) return;
        if (!session.MergeLineBreaks()) return;
        suppressTextSync = true;
        editorBox.Text = session.CurrentText;
        editorBox.CaretIndex = editorBox.Text.Length;
        suppressTextSync = false;
        RefreshUiFromSession();
    }

    private void RestoreOriginal()
    {
        if (session.Phase != OcrResultPhase.Ready) return;
        if (!session.RestoreOriginal()) return;
        suppressTextSync = true;
        editorBox.Text = session.CurrentText;
        editorBox.CaretIndex = editorBox.Text.Length;
        suppressTextSync = false;
        RefreshUiFromSession();
    }

    private void CopyEffectiveAndMaybeClose()
    {
        if (session.Phase != OcrResultPhase.Ready) return;
        var effective = session.EffectiveText(editorBox.SelectedText);
        if (string.IsNullOrWhiteSpace(effective)) return;

        copyText(effective);
        session.MarkCopied();
        RefreshUiFromSession();

        if (!isPinned)
        {
            SafeClose();
            return;
        }
        FlashPrimaryCopied();
    }

    private void FlashPrimaryCopied()
    {
        StopCopyFlash();
        isFlashingCopied = true;
        copyPrimaryLabel.Text = L10n.T("ocr.copiedInline");
        copyFlashTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.2) };
        copyFlashTimer.Tick += (_, _) =>
        {
            StopCopyFlash();
            UpdatePrimaryCopyLabel();
        };
        copyFlashTimer.Start();
    }

    private void StopCopyFlash()
    {
        if (copyFlashTimer is not null)
        {
            copyFlashTimer.Stop();
            copyFlashTimer = null;
        }
        isFlashingCopied = false;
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
            editorBox.MaxHeight = double.PositiveInfinity;
            editorBox.VerticalAlignment = VerticalAlignment.Stretch;
        }
        else
        {
            Width = ComparisonWindowLayout.CompactWidth;
            Height = double.NaN;
            SizeToContent = SizeToContent.Height;
            editorBox.MaxHeight = 280;
            editorBox.VerticalAlignment = VerticalAlignment.Top;
        }

        if (clamp)
            Dispatcher.BeginInvoke(ClampWithinWorkArea, DispatcherPriority.Loaded);
    }

    private void HandoffToTranslate()
    {
        if (session.Phase != OcrResultPhase.Ready) return;
        var effective = session.EffectiveText(editorBox.SelectedText);
        if (string.IsNullOrWhiteSpace(effective)) return;

        var anchor = CurrentPhysicalRect();
        var pinned = isPinned;
        var appName = sourceAppName;
        var image = capturedImage;
        SafeClose();
        onTranslate(effective, anchor, pinned, appName, image);
    }

    private async Task ResnipFlowAsync()
    {
        if (resnipAsync is null || isResnipping) return;
        isResnipping = true;
        try
        {
            Hide();
            var result = await resnipAsync((region, image) =>
            {
                if (isClosing) return;
                if (image is not null)
                {
                    capturedImage = image;
                    imagePane.SetImage(image);
                    ApplyComparisonPaneLayout(clamp: false);
                }
                EnterRecognizingState();
                if (isPinned)
                {
                    lastCaptureRegion = region;
                    Show();
                    Activate();
                }
                else
                {
                    ShowNear(region);
                }
            });
            if (isClosing) return;
            if (result is null)
            {
                Show();
                Activate();
                return;
            }
            if (result.Image is not null)
            {
                capturedImage = result.Image;
                imagePane.SetImage(result.Image);
                ApplyComparisonPaneLayout(clamp: true);
            }
            if (!string.IsNullOrWhiteSpace(result.ErrorMessage))
            {
                FailRecognition(result.ErrorMessage);
                return;
            }
            CompleteRecognition(result.Text, result.Structured, result.AutoCopied, result.IsQrCode, result.SourceAppName);
        }
        finally
        {
            isResnipping = false;
        }
    }

    private void OnWindowDeactivated(object? sender, EventArgs e)
    {
        if (isClosing || isResnipping) return;
        if (session.ShouldDismissOnDeactivate(isPinned))
            SafeClose();
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            SafeClose();
            e.Handled = true;
            return;
        }

        if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.J)
        {
            MergeLineBreaks();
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
            case Key.T when session.Phase == OcrResultPhase.Ready:
                HandoffToTranslate();
                e.Handled = true;
                break;
            case Key.Enter or Key.Return when session.Phase == OcrResultPhase.Ready:
                CopyEffectiveAndMaybeClose();
                e.Handled = true;
                break;
        }
    }

    private void SafeClose()
    {
        if (isClosing) return;
        isClosing = true;
        StopCopyFlash();
        try { Close(); } catch (InvalidOperationException) { }
    }

    private static Border MakeSkeletonLine(double widthFraction, bool last = false) => new()
    {
        Height = 10,
        HorizontalAlignment = HorizontalAlignment.Left,
        Width = Math.Round(410 * widthFraction),
        CornerRadius = new CornerRadius(5),
        Background = Palette.Brush("Rs.ChipBg"),
        Margin = new Thickness(0, 0, 0, last ? 0 : 8),
    };
}
