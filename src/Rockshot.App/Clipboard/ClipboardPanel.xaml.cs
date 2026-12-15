/**
 * [INPUT]: 依赖 Clipboard/ClipboardPanelViewModel、Clipboard/ClipLibrary、Rockshot.Core.Clips.ClipTextTransform、Infrastructure/Native 与 L10n
 * [OUTPUT]: ClipboardPanel（ShowPanel 记住前台窗口后唤出、键盘导航、粘贴回原窗口、右键菜单、斜杠建议补全）
 * [POS]: 剪贴板面板窗口（默认 Ctrl+Shift+V）。唤出时记下原前台窗口，回车把条目粘贴回去；
 *        失去焦点即隐藏，进程常驻不退出。打开时重置为「全部」并清空搜索，与 macOS 一致。
 *        中文输入法组字时（IME 处理中）放行按键，不当作面板快捷键。
 *        Ctrl+Shift+S 或右键把多选条目加入连续粘贴栈；右键还有「复制为 AI 优化图」「复制为 Markdown」。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Rockshot.App.Infrastructure;
using Rockshot.App.Shell;
using Rockshot.Core.Clips;

namespace Rockshot.App.Clipboard;

internal partial class ClipboardPanel : Window
{
    private readonly ClipLibrary library;
    private readonly ClipboardPanelViewModel vm;
    private IntPtr target;
    private bool reloadPending;
    private bool modal;

    /// <summary>打开设置、标注与悬浮翻译窗由 AppController 注入。</summary>
    public Action? OpenSettings { get; set; }
    public Action<string, FeedItem>? OpenEditor { get; set; }
    public Action<FeedItem, Int32Rect>? TranslateItem { get; set; }
    /// <summary>加入连续粘贴栈与短提示由 AppController 注入。</summary>
    public Func<IEnumerable<FeedItem>, int>? EnqueuePaste { get; set; }
    public Action<string>? Toast { get; set; }

    public ClipboardPanel(ClipLibrary library)
    {
        InitializeComponent();
        this.library = library;
        vm = new ClipboardPanelViewModel(library);
        DataContext = vm;
        SourceInitialized += (_, _) => Native.SetToolWindow(new WindowInteropHelper(this).Handle, noActivate: false);
        Deactivated += (_, _) =>
        {
            if (!modal && IsVisible) Hide();
        };
        // 建议是独立的 Popup 窗口，不随面板隐藏，要手动收起；隐藏时同时裁剪空闲缩略图缓存
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible)
            {
                vm.DismissSuggestions();
                vm.TrimIdleCache();
            }
        };
        library.Changed += () => Dispatcher.BeginInvoke(() =>
        {
            if (IsVisible) ScheduleReload();
            else reloadPending = true;
        });
        vm.Rows.CollectionChanged += (_, _) => EmptyHint.Visibility = vm.Rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    public void Toggle()
    {
        if (IsVisible && IsActive) Hide();
        else ShowPanel();
    }

    public void ShowPanel()
    {
        target = Native.GetForegroundWindow();
        vm.ResetFilters();
        vm.Reload();
        reloadPending = false;
        Show();
        Activate();
        SearchBox.Focus();
        if (vm.Rows.Count > 0) FeedList.ScrollIntoView(vm.Rows[0]);
        _ = library.ReconcileDeletedFilesAsync();
    }

    private void ScheduleReload()
    {
        if (reloadPending) return;
        reloadPending = true;
        Dispatcher.BeginInvoke(() =>
        {
            reloadPending = false;
            vm.Reload();
        }, System.Windows.Threading.DispatcherPriority.Background);
    }

    // ============================================================
    // MARK: - Keyboard
    // ============================================================

    private void OnSearchKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.ImeProcessed) return;
        if (e.Key == Key.Tab && vm.HasSuggestions)
        {
            ApplySuggestion(vm.Suggestions[0]);
            e.Handled = true;
            return;
        }
        HandleNavigation(e);
    }

    private void OnSuggestion(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Content: string token }) ApplySuggestion(token);
    }

    private void ApplySuggestion(string token)
    {
        vm.ApplySuggestion(token);
        SearchBox.Focus();
        SearchBox.CaretIndex = SearchBox.Text.Length;
    }

    private void OnListKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Delete)
        {
            DeleteSelected();
            e.Handled = true;
            return;
        }
        HandleNavigation(e);
    }

    private void HandleNavigation(KeyEventArgs e)
    {
        var ctrl = Keyboard.Modifiers == ModifierKeys.Control;
        switch (e.Key)
        {
            case Key.Escape:
                Hide();
                break;
            case Key.Down:
                Move(1);
                break;
            case Key.Up:
                Move(-1);
                break;
            case Key.Enter:
                _ = PasteSelectedAsync();
                break;
            case Key.C when ctrl && SearchBox.SelectionLength == 0:
                CopySelected();
                break;
            case Key.S when Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift):
                EnqueueSelected();
                break;
            case Key.D when ctrl:
                OnFavorite(this, new RoutedEventArgs());
                break;
            case Key.E when ctrl:
                OnEdit(this, new RoutedEventArgs());
                break;
            case Key.T when ctrl:
                TranslateSelected();
                break;
            case Key.OemComma when ctrl:
                OnSettings(this, new RoutedEventArgs());
                break;
            case >= Key.D1 and <= Key.D9 when ctrl:
                var index = e.Key - Key.D1;
                if (index < vm.Rows.Count)
                {
                    vm.Selected = vm.Rows[index];
                    CopySelected();
                    Hide();
                }
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    private void Move(int delta)
    {
        if (vm.Rows.Count == 0) return;
        var i = vm.Selected is null ? -1 : vm.Rows.IndexOf(vm.Selected);
        var next = Math.Clamp(i + delta, 0, vm.Rows.Count - 1);
        vm.Selected = vm.Rows[next];
        FeedList.ScrollIntoView(vm.Selected);
    }

    // ============================================================
    // MARK: - Actions
    // ============================================================

    private async Task PasteSelectedAsync()
    {
        if (vm.Selected is not { } row) return;
        Hide();
        if (AppSettings.PasteOnSelect) await library.PasteAsync(row.Item, target);
        else library.Copy(row.Item);
    }

    private void CopySelected()
    {
        if (vm.Selected is { } row) library.Copy(row.Item);
    }

    /// <summary>把多选的条目按列表顺序加入连续粘贴栈，面板收起，胶囊出现在屏幕底部。</summary>
    private void EnqueueSelected()
    {
        var items = FeedList.SelectedItems.OfType<FeedRow>().OrderBy(r => r.Index).Select(r => r.Item).ToList();
        if (items.Count == 0 && vm.Selected is { } one) items.Add(one.Item);
        if (items.Count == 0 || EnqueuePaste is null) return;
        Hide();
        EnqueuePaste(items);
    }

    private async Task CopyAiImageAsync(FeedItem item)
    {
        Hide();
        if (await library.CopyAiImageAsync(item) is { } size)
            Toast?.Invoke(string.Format(L10n.T("panel.aiImageCopied"), size.Width, size.Height));
    }

    private void DeleteSelected()
    {
        var items = FeedList.SelectedItems.OfType<FeedRow>().Select(r => r.Item).ToList();
        if (items.Count == 0) return;
        if (items.Count > 1)
        {
            modal = true;
            var ok = MessageBox.Show(this, string.Format(L10n.T("panel.deleteMany"), items.Count), "Rockshot",
                MessageBoxButton.OKCancel, MessageBoxImage.Warning) == MessageBoxResult.OK;
            modal = false;
            Activate();
            if (!ok) return;
        }
        library.Delete(items);
    }

    private void OnRowLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: FeedRow row })
            vm.EnsureThumbnailLoaded(row);
    }

    private void OnRowDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is FeedRow row)
            vm.EnsureThumbnailLoaded(row);
    }

    private void OnFeedScroll(object sender, ScrollChangedEventArgs e)
    {
        if (e.VerticalChange == 0 && e.ViewportHeightChange == 0) return;
        EnsureRealizedThumbnails(FeedList);
    }

    private void EnsureRealizedThumbnails(DependencyObject parent)
    {
        var count = VisualTreeHelper.GetChildrenCount(parent);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is ListBoxItem { DataContext: FeedRow row })
                vm.EnsureThumbnailLoaded(row);
            else
                EnsureRealizedThumbnails(child);
        }
    }

    private void OnRowDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject d && ItemsControl.ContainerFromElement(FeedList, d) is ListBoxItem)
            _ = PasteSelectedAsync();
    }

    private void OnPaste(object sender, RoutedEventArgs e) => _ = PasteSelectedAsync();

    private void OnCopy(object sender, RoutedEventArgs e)
    {
        CopySelected();
        Hide();
    }

    private bool CanTranslate(FeedItem item) =>
        item is ClipFeedItem { Record.PlainText.Length: > 0 } || library.ImagePathOf(item) is not null;

    private void TranslateSelected()
    {
        if (vm.Selected is not { } row || !CanTranslate(row.Item) || TranslateItem is null) return;
        var cursor = System.Windows.Forms.Cursor.Position;
        var anchor = new Int32Rect(cursor.X - 16, cursor.Y - 16, 32, 32);
        Hide();
        TranslateItem(row.Item, anchor);
    }

    private void OnEdit(object sender, RoutedEventArgs e)
    {
        if (vm.Selected is not { } row || library.ImagePathOf(row.Item) is not { } path) return;
        Hide();
        OpenEditor?.Invoke(path, row.Item);
    }

    private void OnFavorite(object sender, RoutedEventArgs e)
    {
        if (vm.Selected is { } row) library.ToggleFavorite(row.Item);
    }

    private void OnTagsKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        TagsBox.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        e.Handled = true;
    }

    private void OnSettings(object sender, RoutedEventArgs e)
    {
        Hide();
        OpenSettings?.Invoke();
    }

    private void OnClose(object sender, RoutedEventArgs e) => Hide();

    private void OnDragArea(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed && e.OriginalSource is not TextBox) DragMove();
    }

    // ============================================================
    // MARK: - Context menu
    // ============================================================

    private void OnRowMenuOpened(object sender, RoutedEventArgs e)
    {
        RowMenu.Items.Clear();
        if (vm.Selected is not { } row) return;
        void Add(string key, Action action, bool enabled = true)
        {
            var item = new MenuItem { Header = L10n.T(key), IsEnabled = enabled };
            item.Click += (_, _) => action();
            RowMenu.Items.Add(item);
        }
        Add("panel.paste", () => _ = PasteSelectedAsync());
        Add("panel.copy", CopySelected);
        Add("panel.translate", TranslateSelected, CanTranslate(row.Item));
        Add("panel.enqueue", EnqueueSelected, EnqueuePaste is not null);
        Add("panel.copyAiImage", () => _ = CopyAiImageAsync(row.Item), ClipAiExport.CanCopyAsAiImage(row.Item));
        Add("panel.copyMarkdown", () => { if (library.CopyMarkdown(row.Item)) Hide(); });
        Add("panel.edit", () => OnEdit(this, new RoutedEventArgs()), library.ImagePathOf(row.Item) is not null);
        Add(row.IsFavorite ? "panel.unfavorite" : "panel.favorite", () => library.ToggleFavorite(row.Item));
        if (row.Item is CaptureFeedItem cap)
            Add("panel.showInFolder", () => ShellOpen.RevealFile(cap.Record.FilePath));
        if (row.Item is ClipFeedItem { Record.PlainText: { Length: > 0 } text })
        {
            var transforms = new MenuItem { Header = L10n.T("panel.transform") };
            foreach (var t in Enum.GetValues<ClipTextTransform>())
            {
                var mi = new MenuItem { Header = t.Title() };
                mi.Click += (_, _) =>
                {
                    if (t.Apply(text) is { } result) library.CopyText(result);
                };
                transforms.Items.Add(mi);
            }
            RowMenu.Items.Add(transforms);
        }
        if (row.Item is ClipFeedItem { Record: { SourceAppId: { Length: > 0 } appId } rec }
            && !string.Equals(appId, "rockshot.exe", StringComparison.OrdinalIgnoreCase))
        {
            var appLabel = !string.IsNullOrWhiteSpace(rec.SourceAppName) ? rec.SourceAppName : appId;
            var appRules = new MenuItem { Header = string.Format(L10n.T("panel.appRules"), appLabel) };
            var cfg = AppServices.Current.Config.Clipboard;
            var normalizedId = appId.Trim().ToLowerInvariant();
            var imgBlocked = cfg.ImageExcludedApps.Any(x => string.Equals(x, normalizedId, StringComparison.OrdinalIgnoreCase));
            var allBlocked = cfg.ExcludedApps.Any(x => string.Equals(x, normalizedId, StringComparison.OrdinalIgnoreCase));

            var imgItem = new MenuItem
            {
                Header = imgBlocked
                    ? string.Format(L10n.T("panel.allowAppImages"), appLabel)
                    : string.Format(L10n.T("panel.ignoreAppImages"), appLabel),
            };
            imgItem.Click += (_, _) =>
            {
                ToggleAppInList(cfg.ImageExcludedApps, normalizedId);
                AppServices.Current.SaveConfig();
            };
            appRules.Items.Add(imgItem);

            var allItem = new MenuItem
            {
                Header = allBlocked
                    ? string.Format(L10n.T("panel.allowAppAll"), appLabel)
                    : string.Format(L10n.T("panel.ignoreAppAll"), appLabel),
            };
            allItem.Click += (_, _) =>
            {
                ToggleAppInList(cfg.ExcludedApps, normalizedId);
                AppServices.Current.SaveConfig();
            };
            appRules.Items.Add(allItem);

            RowMenu.Items.Add(new Separator());
            RowMenu.Items.Add(appRules);
        }
        RowMenu.Items.Add(new Separator());
        Add("panel.delete", DeleteSelected);
    }

    private static void ToggleAppInList(List<string> list, string normalizedId)
    {
        var idx = list.FindIndex(x => string.Equals(x, normalizedId, StringComparison.OrdinalIgnoreCase));
        if (idx >= 0) list.RemoveAt(idx);
        else list.Add(normalizedId);
    }
}

/// <summary>面板需要读的少量设置；由 AppController 在启动时绑定。</summary>
internal static class AppSettings
{
    public static Func<bool> PasteOnSelectProvider { get; set; } = () => true;
    public static bool PasteOnSelect => PasteOnSelectProvider();
}
