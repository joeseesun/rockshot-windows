/**
 * [INPUT]: 依赖 Clips/ClipFeed（FeedItem、ClipFeedItem、CaptureFeedItem）、Clips/ClipKind
 * [OUTPUT]: ClipAiExport（MaxPixel、TargetSize 等比缩到长边 ≤ 1568、CanCopyAsAiImage、Markdown 条目转 Markdown）
 * [POS]: 面板「复制为 AI 优化图」「复制为 Markdown」的纯规则，照抄 macOS ClipAIExport。
 *        1568 px 是 Claude 视觉输入的长边上限，超过会被服务端再缩，白白多传字节。
 *        Markdown 里的本地图片用 file:/// 链接；识别文字做成引用块，最多 4000 字。像素缩放与写剪贴板在 App 层。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
namespace Rockshot.Core.Clips;

public static class ClipAiExport
{
    public const int MaxPixel = 1568;
    /// <summary>附带的识别文字上限，避免整页文档把 Markdown 撑爆。</summary>
    public const int MaxRecognizedTextLength = 4000;

    /// <summary>等比缩到长边 ≤ maxPixel，绝不放大。</summary>
    public static (int Width, int Height) TargetSize(int width, int height, int maxPixel = MaxPixel)
    {
        var longSide = Math.Max(width, height);
        if (longSide <= maxPixel || width <= 0 || height <= 0 || maxPixel <= 0) return (width, height);
        var scale = (double)maxPixel / longSide;
        return (Math.Max(1, (int)Math.Round(width * scale, MidpointRounding.AwayFromZero)),
                Math.Max(1, (int)Math.Round(height * scale, MidpointRounding.AwayFromZero)));
    }

    /// <summary>只有图片剪贴与截图（不含视频）提供 AI 优化图。</summary>
    public static bool CanCopyAsAiImage(FeedItem item) => item switch
    {
        ClipFeedItem c => c.Record.Kind == ClipKind.Image,
        CaptureFeedItem c => c.Record.CaptureType == CaptureType.Screenshot,
        _ => false,
    };

    /// <summary>条目转 Markdown。imagePath 为图片条目可引用的本地文件。没有可写内容时返回 null。</summary>
    public static string? Markdown(FeedItem item, string? imagePath = null)
    {
        switch (item)
        {
            case CaptureFeedItem c:
                var name = EscapeAlt(c.Record.FileName);
                return c.Record.CaptureType == CaptureType.Video
                    ? $"[{name}]({FileUri(c.Record.FilePath)})"
                    : ImageBlock(name, imagePath ?? c.Record.FilePath, c.RecognizedText);
            case ClipFeedItem c:
                return Markdown(c.Record, imagePath);
            default:
                return null;
        }
    }

    private static string? Markdown(ClipRecord record, string? imagePath)
    {
        var text = record.PlainText?.Trim();
        switch (record.Kind)
        {
            case ClipKind.Text or ClipKind.RichText:
                return string.IsNullOrEmpty(text) ? null : text;
            case ClipKind.Link:
                if (string.IsNullOrEmpty(text)) return null;
                var title = record.Title.Trim();
                return title.Length == 0 || title == text ? $"<{text}>" : $"[{EscapeAlt(title)}]({text})";
            case ClipKind.Code:
                if (string.IsNullOrEmpty(text)) return null;
                var fence = text.Contains("```") ? "~~~~" : "```";
                return $"{fence}\n{text}\n{fence}";
            case ClipKind.Color:
                return string.IsNullOrEmpty(text) ? null : $"`{text}`";
            case ClipKind.Image:
                var path = imagePath ?? record.FileList.FirstOrDefault();
                return path is null ? Quote(record.OcrText) : ImageBlock(EscapeAlt(record.Title), path, record.OcrText);
            case ClipKind.File:
                var files = record.FileList;
                return files.Count == 0 ? null
                    : string.Join("\n", files.Select(f => $"- [{EscapeAlt(WinPath.FileName(f))}]({FileUri(f)})"));
            default:
                return null;
        }
    }

    private static string ImageBlock(string alt, string path, string? recognizedText)
    {
        var block = $"![{alt}]({FileUri(path)})";
        return Quote(recognizedText) is { } quoted ? block + "\n\n" + quoted : block;
    }

    /// <summary>识别文字做成引用块，每行加 "> "。空文本返回 null。</summary>
    private static string? Quote(string? text)
    {
        var trimmed = text?.Trim();
        if (string.IsNullOrEmpty(trimmed)) return null;
        var clipped = trimmed.Length > MaxRecognizedTextLength ? trimmed[..MaxRecognizedTextLength] + "…" : trimmed;
        return string.Join("\n", clipped.ReplaceLineEndings("\n").Split('\n').Select(l => "> " + l));
    }

    private static string EscapeAlt(string text) => text.Replace('[', '(').Replace(']', ')').Replace('\n', ' ');

    /// <summary>本地路径 → file:/// 链接（反斜杠转正斜杠、空格等转义）。</summary>
    public static string FileUri(string path) =>
        Uri.TryCreate(path, UriKind.Absolute, out var uri) && uri.IsFile ? uri.AbsoluteUri : path;
}
