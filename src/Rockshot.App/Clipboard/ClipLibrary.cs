/**
 * [INPUT]: 依赖 Rockshot.Core（LibraryStore、PayloadStore、ClipClassifier、FeedBuilder）、Clipboard/ClipboardIO、Capture/ImageCodec、Ocr/OcrService、Infrastructure/Native
 * [OUTPUT]: ClipLibrary（Ingest 入库、Feed 合成、Copy / Paste 回写、AI 优化图与 Markdown 复制、收藏、标签、删除、OCR 索引、FileChanged 广播）、
 *           Paster（PasteIntoAsync 还焦点后粘贴、SendCtrlV 直接发 Ctrl+V）
 * [POS]: 资料库的应用层门面。剪贴板监听、截图后处理、面板与标注都只通过它读写资料库，
 *        不直接碰数据库。OCR 在后台串行队列里跑，一次只识别一张。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Threading.Channels;
using System.Windows;
using System.Windows.Media.Imaging;
using Rockshot.App.Capture;
using Rockshot.App.Infrastructure;
using Rockshot.App.Ocr;
using Rockshot.Core.Clips;
using Rockshot.Core.Config;
using Rockshot.Core.Storage;

namespace Rockshot.App.Clipboard;

internal sealed class ClipLibrary
{
    private readonly LibraryStore store;
    private readonly Func<RockshotConfig> config;
    private readonly Channel<(Guid Id, bool IsCapture, string? Path)> ocrQueue = Channel.CreateUnbounded<(Guid, bool, string?)>();

    public PayloadStore Payloads { get; }

    /// <summary>资料库内容变了（任意线程触发）。</summary>
    public event Action? Changed;
    /// <summary>某个图片文件被标注改写；缩略图缓存与快速访问卡片据此刷新。</summary>
    public event Action<string>? FileChanged;

    public ClipLibrary(LibraryStore store, PayloadStore payloads, Func<RockshotConfig> config)
    {
        this.store = store;
        Payloads = payloads;
        this.config = config;
        store.Changed += () => Changed?.Invoke();
        _ = Task.Run(RunOcrQueueAsync);
    }

    public LibraryStore Store => store;

    // ============================================================
    // MARK: - Ingest
    // ============================================================

    /// <summary>收录一次剪贴板内容。返回入库或刷新的记录。</summary>
    public ClipRecord Ingest(ClipboardSnapshot snapshot)
    {
        var kind = ClipClassifier.Classify(snapshot);
        var record = new ClipRecord
        {
            Kind = kind,
            Title = ClipTitleBuilder.Title(snapshot, kind),
            PlainText = kind is ClipKind.Image or ClipKind.File ? null : snapshot.PlainText,
            ContentHash = snapshot.ContentHash(),
            SourceAppId = snapshot.SourceAppId,
            SourceAppName = snapshot.SourceAppName,
            ByteSize = snapshot.ByteSize,
            ImageWidth = snapshot.ImageWidth,
            ImageHeight = snapshot.ImageHeight,
            FilePaths = snapshot.FilePaths.Count > 0 ? string.Join("\n", snapshot.FilePaths) : null,
        };
        var (saved, isNew) = store.UpsertClip(record);
        if (isNew)
        {
            byte[]? thumb = null;
            BitmapSource? image = null;
            try
            {
                if (snapshot.ImagePng is { } png) image = ImageCodec.Decode(png);
                else if (kind == ClipKind.Image && snapshot.FilePaths.Count > 0) image = ImageCodec.LoadThumbnail(snapshot.FilePaths[0], 480);
                if (image is not null) thumb = ImageCodec.Thumbnail(image);
            }
            catch (Exception e) when (e is IOException or NotSupportedException or InvalidDataException or System.Runtime.InteropServices.COMException)
            {
                Log.Warn($"Thumbnail failed: {e.Message}");
            }
            Payloads.Write(saved.Id, snapshot.Representations, snapshot.ImagePng, thumb);
            if (kind == ClipKind.Image && config().Clipboard.RecognizeImageText)
                ocrQueue.Writer.TryWrite((saved.Id, false, snapshot.ImagePng is null ? snapshot.FilePaths.FirstOrDefault() : Payloads.ImagePath(saved.Id)));
            Log.Info($"Clip ingested kind={kind.ToStorage()} app={snapshot.SourceAppId}");
        }
        Prune();
        return saved;
    }

    /// <summary>截图入历史。截图文件本身就是载荷，不复制。</summary>
    public CaptureRecord AddCapture(string path, int width, int height, bool isTemporary)
    {
        var record = new CaptureRecord
        {
            FilePath = path,
            Width = width,
            Height = height,
            ByteSize = new FileInfo(path).Length,
            IsTemporary = isTemporary,
        };
        store.AddCapture(record);
        if (config().Clipboard.RecognizeImageText) ocrQueue.Writer.TryWrite((record.Id, true, path));
        Prune();
        return record;
    }

    public void Prune()
    {
        var c = config();
        var now = DateTimeOffset.Now;
        var maxStorageBytes = c.Clipboard.MaxStorageMb > 0 ? (long)c.Clipboard.MaxStorageMb * 1024L * 1024L : 0L;
        foreach (var id in store.PruneClips(c.Clipboard.MaxCount, c.Clipboard.RetentionDays, maxStorageBytes, now)) Payloads.Delete(id);
        foreach (var cap in store.PruneCaptures(c.History.MaxCount, c.History.RetentionDays, now))
            if (cap.IsTemporary) TryDelete(cap.FilePath);
    }

    /// <summary>仅清理未收藏的外部复制图片及磁盘载荷，保留文本、收藏与截图历史。</summary>
    public int ClearImages()
    {
        var removed = store.ClearImageClips(keepFavorites: true);
        foreach (var id in removed) Payloads.Delete(id);
        return removed.Count;
    }

    // ============================================================
    // MARK: - Feed
    // ============================================================

    public List<FeedItem> Feed()
    {
        var c = config();
        var captures = c.History.Enabled ? store.AllCaptures().Where(r => File.Exists(r.FilePath)) : [];
        return FeedBuilder.Build(store.AllClips(), captures, store.FavoriteCaptureIds(), store.CaptureTexts(), c.Clipboard.IncludeCaptures, store.CaptureTags());
    }

    /// <summary>面板打开时调用：删掉磁盘上已不存在的截图与本地文件剪贴。</summary>
    public void ReconcileDeletedFiles()
    {
        var missingCaptures = store.AllCaptures().Where(r => !File.Exists(r.FilePath)).Select(r => r.Id).ToList();
        if (missingCaptures.Count > 0) store.DeleteCaptures(missingCaptures);
    }

    // ============================================================
    // MARK: - Write back
    // ============================================================

    /// <summary>把条目写回剪贴板。面板回写不再入库。</summary>
    public bool Copy(FeedItem item)
    {
        switch (item)
        {
            case ClipFeedItem clip:
                var reps = Payloads.Read(clip.Id);
                var ok = reps.Count > 0
                    ? ClipboardWriter.WriteRepresentations(reps, ingest: false)
                    : clip.Record.PlainText is { } t && ClipboardWriter.WriteText(t, ingest: false);
                if (ok) store.MarkClipUsed(clip.Id);
                return ok;
            case CaptureFeedItem cap when File.Exists(cap.Record.FilePath):
                return ClipboardWriter.WriteImage(ImageCodec.Load(cap.Record.FilePath), cap.Record.FilePath, ingest: false);
            default:
                return false;
        }
    }

    public bool CopyText(string text) => ClipboardWriter.WriteText(text, ingest: true);

    /// <summary>复制长边 ≤ 1568 的 PNG（Claude 视觉输入上限）。解码与缩放在后台线程，写剪贴板回界面线程，不入库。</summary>
    public async Task<(int Width, int Height)?> CopyAiImageAsync(FeedItem item)
    {
        if (!ClipAiExport.CanCopyAsAiImage(item) || ImagePathOf(item) is not { } path) return null;
        var image = await Task.Run(() =>
        {
            var full = ImageCodec.Load(path);
            var (w, h) = ClipAiExport.TargetSize(full.PixelWidth, full.PixelHeight);
            var result = w == full.PixelWidth ? full : ImageCodec.LoadThumbnail(path, w) ?? full;
            if (!result.IsFrozen) result.Freeze();
            return result;
        });
        if (!ClipboardWriter.WriteImage(image, null, ingest: false)) return null;
        if (item is ClipFeedItem c) store.MarkClipUsed(c.Id);
        return (image.PixelWidth, image.PixelHeight);
    }

    /// <summary>复制为 Markdown（图片引用本地文件，附识别文字）。没有可写内容时返回 false。</summary>
    public bool CopyMarkdown(FeedItem item)
    {
        var markdown = ClipAiExport.Markdown(item, ImagePathOf(item));
        if (string.IsNullOrEmpty(markdown) || !ClipboardWriter.WriteText(markdown, ingest: false)) return false;
        if (item is ClipFeedItem c) store.MarkClipUsed(c.Id);
        return true;
    }

    /// <summary>写剪贴板，把焦点还给目标窗口，再发 Ctrl+V。</summary>
    public async Task<bool> PasteAsync(FeedItem item, IntPtr target)
    {
        if (!Copy(item)) return false;
        await Paster.PasteIntoAsync(target);
        return true;
    }

    // ============================================================
    // MARK: - Edit
    // ============================================================

    public void ToggleFavorite(FeedItem item)
    {
        switch (item)
        {
            case ClipFeedItem clip: store.SetClipFavorite(clip.Id, !clip.IsFavorite); break;
            case CaptureFeedItem cap: store.SetCaptureFavorite(cap.Id, !cap.IsFavorite); break;
        }
    }

    public void SetTags(FeedItem item, IEnumerable<string> tags)
    {
        switch (item)
        {
            case ClipFeedItem clip: store.SetClipTags(clip.Id, tags); break;
            case CaptureFeedItem cap: store.SetCaptureTags(cap.Id, tags); break;
        }
    }

    /// <summary>删除条目。临时截图连文件一起删；已保存的截图只从历史移除。</summary>
    public void Delete(IEnumerable<FeedItem> items)
    {
        var list = items.ToList();
        var clipIds = list.OfType<ClipFeedItem>().Select(c => c.Id).ToList();
        if (clipIds.Count > 0)
        {
            store.DeleteClips(clipIds);
            foreach (var id in clipIds) Payloads.Delete(id);
        }
        var caps = list.OfType<CaptureFeedItem>().ToList();
        if (caps.Count > 0)
        {
            store.DeleteCaptures(caps.Select(c => c.Id));
            foreach (var c in caps.Where(c => c.Record.IsTemporary)) TryDelete(c.Record.FilePath);
        }
    }

    public void ClearAll()
    {
        foreach (var id in store.ClearClips()) Payloads.Delete(id);
    }

    /// <summary>条目对应的图片文件：截图为原文件，剪贴图片为载荷 image.png 或原文件。</summary>
    public string? ImagePathOf(FeedItem item) => item switch
    {
        CaptureFeedItem cap when cap.Record.CaptureType == CaptureType.Screenshot => cap.Record.FilePath,
        ClipFeedItem clip when clip.Record.Kind == ClipKind.Image =>
            File.Exists(Payloads.ImagePath(clip.Id)) ? Payloads.ImagePath(clip.Id) : clip.Record.FileList.FirstOrDefault(File.Exists),
        _ => null,
    };

    public string? ThumbnailPathOf(FeedItem item) => item switch
    {
        CaptureFeedItem cap => cap.Record.FilePath,
        ClipFeedItem clip when File.Exists(Payloads.ThumbnailPath(clip.Id)) => Payloads.ThumbnailPath(clip.Id),
        _ => null,
    };

    /// <summary>标注保存后调用：广播文件变化，并重新识别文字。</summary>
    public void NotifyFileChanged(string path)
    {
        FileChanged?.Invoke(path);
        var cap = store.AllCaptures().FirstOrDefault(c => string.Equals(c.FilePath, path, StringComparison.OrdinalIgnoreCase));
        if (cap is not null && config().Clipboard.RecognizeImageText) ocrQueue.Writer.TryWrite((cap.Id, true, path));
    }

    // ============================================================
    // MARK: - OCR queue
    // ============================================================

    private async Task RunOcrQueueAsync()
    {
        await foreach (var (id, isCapture, path) in ocrQueue.Reader.ReadAllAsync())
        {
            if (path is null || !File.Exists(path)) continue;
            try
            {
                // WinRT OCR 与 WPF 位图都要求在 STA 外也可用；这里在线程池上解码与识别
                var image = ImageCodec.Load(path);
                var text = await OcrService.RecognizeAsync(image);
                if (text.Length == 0) continue;
                if (isCapture) store.SetCaptureText(id, text);
                else store.SetClipOcrText(id, text);
            }
            catch (Exception e)
            {
                Log.Warn($"OCR index failed for {id}: {e.Message}");
            }
        }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

internal static class Paster
{
    /// <summary>把焦点还给目标窗口，等它接住焦点后发 Ctrl+V。先松开用户可能仍按着的修饰键。</summary>
    public static async Task PasteIntoAsync(IntPtr target)
    {
        if (target != IntPtr.Zero) Native.SetForegroundWindow(target);
        await Task.Delay(90);
        SendCtrlV();
    }

    /// <summary>向当前前台窗口发 Ctrl+V（粘贴栈的「粘贴下一项」直接用它，不切换焦点）。</summary>
    public static void SendCtrlV()
    {
        var inputs = new List<Native.INPUT>();
        foreach (var vk in new[] { Native.VK_SHIFT, Native.VK_MENU, Native.VK_LWIN })
            if ((Native.GetAsyncKeyState(vk) & 0x8000) != 0) inputs.Add(Native.Key(vk, up: true));
        inputs.Add(Native.Key(Native.VK_CONTROL, up: false));
        inputs.Add(Native.Key(Native.VK_V, up: false));
        inputs.Add(Native.Key(Native.VK_V, up: true));
        inputs.Add(Native.Key(Native.VK_CONTROL, up: true));
        Native.SendInput((uint)inputs.Count, inputs.ToArray(), System.Runtime.InteropServices.Marshal.SizeOf<Native.INPUT>());
    }
}
