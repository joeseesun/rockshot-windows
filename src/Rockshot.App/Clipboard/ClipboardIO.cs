/**
 * [INPUT]: 依赖 WPF Clipboard / DataObject、Infrastructure/Native、Capture/ImageCodec、Capture/WindowFinder、Rockshot.Core.Clips
 * [OUTPUT]: ClipFormats（格式名常量）、ClipboardReader.Read（剪贴板 → ClipboardSnapshot）、ClipboardWriter（写回、写图片/WriteImageFile 复用已有 PNG 字节免二次编码、写文本、写表格；记录自写序号）
 * [POS]: 本应用读写系统剪贴板的唯一出口。读取时跳过声明不入历史的内容（CROSS_PLATFORM.md 第 6 节）；
 *        写入时记下剪贴板序号，ClipboardMonitor 据此跳过「不该入库」的自写。
 *        剪贴板被别的进程占用时会抛 COMException，这里统一重试。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Collections.Specialized;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Media.Imaging;
using Rockshot.App.Capture;
using Rockshot.App.Infrastructure;
using Rockshot.Core.Clips;
using Rockshot.Core.Config;
using Rockshot.Core.Storage;

namespace Rockshot.App.Clipboard;

internal static class ClipFormats
{
    public const string UnicodeText = "UnicodeText";
    public const string Rtf = "Rich Text Format";
    public const string Html = "HTML Format";
    public const string Png = "PNG";
    public const string FileDrop = "FileDrop";
}

internal static class ClipboardReader
{
    private static readonly uint ExcludeFormat = Native.RegisterClipboardFormat("ExcludeClipboardContentFromMonitorProcessing");
    private static readonly uint ViewerIgnoreFormat = Native.RegisterClipboardFormat("Clipboard Viewer Ignore");
    private const string CanIncludeInHistory = "CanIncludeInClipboardHistory";

    /// <summary>读当前剪贴板。应跳过（隐私声明、来源规则过滤、空内容）时返回 null。</summary>
    public static ClipboardSnapshot? Read(RockshotConfig.ClipboardSection cfg, bool isOwnWrite = false)
    {
        if (Native.IsClipboardFormatAvailable(ExcludeFormat) || Native.IsClipboardFormatAvailable(ViewerIgnoreFormat))
            return null;

        var (appId, appName) = SourceApp();
        if (!ClipboardCapturePolicy.ShouldReadSourceApp(appId, cfg, isOwnWrite)) return null;

        var data = Retry(System.Windows.Clipboard.GetDataObject);
        if (data is null) return null;
        try
        {
            if (data.GetDataPresent(CanIncludeInHistory) && data.GetData(CanIncludeInHistory) is MemoryStream flag)
            {
                var bytes = flag.ToArray();
                if (bytes.Length >= 4 && BitConverter.ToInt32(bytes, 0) == 0) return null;
            }

            var reps = new List<ClipRepresentation>();
            long total = 0;
            void Add(string format, byte[] bytes)
            {
                if (bytes.Length == 0 || bytes.Length > ClipboardSnapshot.MaxRepresentationBytes) return;
                if (total + bytes.Length > ClipboardSnapshot.MaxSnapshotBytes) return;
                total += bytes.Length;
                reps.Add(new ClipRepresentation(format, bytes));
            }

            string[] files = data.GetDataPresent(DataFormats.FileDrop) && data.GetData(DataFormats.FileDrop) is string[] f ? f : [];
            var text = data.GetDataPresent(DataFormats.UnicodeText) ? data.GetData(DataFormats.UnicodeText) as string : null;
            var rtf = data.GetDataPresent(DataFormats.Rtf) ? data.GetData(DataFormats.Rtf) as string : null;
            var html = data.GetDataPresent(DataFormats.Html) ? data.GetData(DataFormats.Html) as string : null;

            byte[]? png = null;
            int? w = null, h = null;
            if (files.Length == 0)
            {
                if (data.GetDataPresent(ClipFormats.Png) && data.GetData(ClipFormats.Png) is MemoryStream pngStream)
                    png = pngStream.ToArray();
                else if (data.GetDataPresent(DataFormats.Bitmap) && Retry(System.Windows.Clipboard.GetImage) is { } bmp)
                    png = ImageCodec.EncodePng(bmp);
                if (png is not null)
                {
                    if (Rockshot.Core.Text.PngHeader.TryReadDimensions(png, out var pw, out var ph))
                    {
                        w = pw;
                        h = ph;
                    }
                    else
                    {
                        try
                        {
                            var decoded = ImageCodec.Decode(png);
                            w = decoded.PixelWidth;
                            h = decoded.PixelHeight;
                        }
                        catch (Exception e) when (e is NotSupportedException or InvalidDataException or COMException or FileFormatException)
                        {
                            png = null;
                        }
                    }
                }
            }

            if (text is not null) Add(ClipFormats.UnicodeText, Encoding.Unicode.GetBytes(text));
            if (rtf is not null) Add(ClipFormats.Rtf, Encoding.UTF8.GetBytes(rtf));
            if (html is not null) Add(ClipFormats.Html, Encoding.UTF8.GetBytes(html));
            if (png is not null) Add(ClipFormats.Png, png);
            if (files.Length > 0) Add(ClipFormats.FileDrop, Encoding.UTF8.GetBytes(string.Join("\n", files)));

            var snapshot = new ClipboardSnapshot
            {
                PlainText = text,
                HasRichText = rtf is not null || html is not null,
                ImagePng = png,
                ImageWidth = w,
                ImageHeight = h,
                FilePaths = files,
                SourceAppId = appId,
                SourceAppName = appName,
                Representations = reps,
            };
            return snapshot.IsEmpty ? null : snapshot;
        }
        catch (COMException e)
        {
            Log.Warn($"Clipboard read failed: {e.Message}");
            return null;
        }
    }

    /// <summary>剪贴板属主进程；属主是隐藏窗口时退回前台窗口。</summary>
    private static (string? Id, string? Name) SourceApp()
    {
        var path = Native.ProcessPath(Native.GetClipboardOwner()) ?? Native.ProcessPath(Native.GetForegroundWindow());
        if (path is null) return (null, null);
        return (Path.GetFileName(path).ToLowerInvariant(), WindowFinder.AppNameOf(path));
    }

    internal static T? Retry<T>(Func<T?> read) where T : class
    {
        for (var i = 0; i < 6; i++)
        {
            try { return read(); }
            catch (COMException) { Thread.Sleep(25); }
            catch (ExternalException) { Thread.Sleep(25); }
        }
        return null;
    }
}

internal static class ClipboardWriter
{
    /// <summary>自写且不应入库的剪贴板序号。ClipboardMonitor 读到相同序号即跳过。</summary>
    public static uint SuppressedSequence { get; private set; }

    /// <summary>本应用主动复制且需要入库的剪贴板序号（如 OCR 复制、标注复制），免受外部应用过滤限制。</summary>
    public static uint OwnedIngestSequence { get; private set; }

    /// <summary>写入数据对象。ingest=false 时资料库不收录这次写入。</summary>
    public static bool Write(DataObject data, bool ingest)
    {
        for (var i = 0; i < 6; i++)
        {
            try
            {
                System.Windows.Clipboard.SetDataObject(data, copy: true);
                var seq = Native.GetClipboardSequenceNumber();
                if (!ingest) SuppressedSequence = seq;
                else OwnedIngestSequence = seq;
                return true;
            }
            catch (COMException) { Thread.Sleep(30); }
            catch (ExternalException) { Thread.Sleep(30); }
        }
        Log.Warn("Clipboard write failed after retries");
        return false;
    }

    public static bool WriteText(string text, bool ingest)
    {
        var data = new DataObject();
        data.SetText(text, TextDataFormat.UnicodeText);
        return Write(data, ingest);
    }

    /// <summary>写表格：TSV 纯文本 + CF_HTML。Excel、WPS、飞书粘贴为多格表格，记事本粘贴为制表符文本。</summary>
    public static bool WriteTable(string tsv, string htmlFragment, bool ingest)
    {
        var data = new DataObject();
        data.SetText(tsv, TextDataFormat.UnicodeText);
        data.SetData(DataFormats.Html, Rockshot.Core.Clips.CfHtml.Wrap(htmlFragment));
        return Write(data, ingest);
    }

    /// <summary>写图片：位图 + PNG 流（保留透明，已有 PNG 字节时直接复用免二次编码）+ 可选的文件，粘到聊天软件与资源管理器都能用。</summary>
    public static bool WriteImage(BitmapSource image, string? filePath, bool ingest, byte[]? preEncodedPng = null)
    {
        var data = new DataObject();
        data.SetImage(image);
        data.SetData(ClipFormats.Png, new MemoryStream(preEncodedPng ?? ImageCodec.EncodePng(image)), autoConvert: false);
        if (filePath is not null && (AppPaths.IsUncPath(filePath) || File.Exists(filePath)))
            data.SetFileDropList(new StringCollection { filePath });
        return Write(data, ingest);
    }

    /// <summary>从磁盘图片文件写剪贴板：单次读取字节，若原文件已是 PNG 则直接复用字节跳过二次编码。</summary>
    public static bool WriteImageFile(string path, bool ingest)
    {
        var bytes = File.ReadAllBytes(path);
        var image = ImageCodec.Decode(bytes);
        var preEncodedPng = ImageCodec.FormatFor(path) == ImageFormat.Png ? bytes : null;
        return WriteImage(image, path, ingest, preEncodedPng);
    }

    public static bool WriteFiles(IEnumerable<string> paths, bool ingest)
    {
        var list = new StringCollection();
        foreach (var p in paths.Where(File.Exists)) list.Add(p);
        if (list.Count == 0) return false;
        var data = new DataObject();
        data.SetFileDropList(list);
        return Write(data, ingest);
    }

    /// <summary>把资料库里存的全部表示原样写回。</summary>
    public static bool WriteRepresentations(IReadOnlyList<ClipRepresentation> reps, bool ingest)
    {
        var data = new DataObject();
        foreach (var rep in reps)
        {
            switch (rep.Format)
            {
                case ClipFormats.UnicodeText:
                    data.SetText(Encoding.Unicode.GetString(rep.Data), TextDataFormat.UnicodeText);
                    break;
                case ClipFormats.Rtf:
                    data.SetData(DataFormats.Rtf, Encoding.UTF8.GetString(rep.Data));
                    break;
                case ClipFormats.Html:
                    data.SetData(DataFormats.Html, Encoding.UTF8.GetString(rep.Data));
                    break;
                case ClipFormats.Png:
                    data.SetData(ClipFormats.Png, new MemoryStream(rep.Data), autoConvert: false);
                    try { data.SetImage(ImageCodec.Decode(rep.Data)); }
                    catch (Exception e) when (e is NotSupportedException or InvalidDataException or COMException or FileFormatException) { }
                    break;
                case ClipFormats.FileDrop:
                    var files = new StringCollection();
                    foreach (var p in Encoding.UTF8.GetString(rep.Data).Split('\n', StringSplitOptions.RemoveEmptyEntries)) files.Add(p);
                    if (files.Count > 0) data.SetFileDropList(files);
                    break;
            }
        }
        return Write(data, ingest);
    }
}
