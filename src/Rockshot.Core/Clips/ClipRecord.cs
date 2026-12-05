/**
 * [INPUT]: 依赖 Clips/ClipKind
 * [OUTPUT]: ClipRecord 记录、ClipTags（标签规范化与 ",a,b," 编码）
 * [POS]: 剪贴历史的一行。ClipStore 读写它，PayloadStore 按 Id 存原始表示，界面只读。
 *        原始字节不进数据库；数据库只存检索与展示字段。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
namespace Rockshot.Core.Clips;

public sealed record ClipRecord
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public ClipKind Kind { get; init; }
    /// <summary>单行摘要，最长 280 字符。</summary>
    public string Title { get; init; } = "";
    /// <summary>完整纯文本。图片与文件为 null。</summary>
    public string? PlainText { get; init; }
    /// <summary>图片识别文字，供搜索使用。</summary>
    public string? OcrText { get; init; }
    /// <summary>全部表示的 SHA-256，去重键。</summary>
    public string ContentHash { get; init; } = "";
    /// <summary>来源进程 exe 名，小写，如 code.exe。</summary>
    public string? SourceAppId { get; init; }
    public string? SourceAppName { get; init; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.Now;
    public DateTimeOffset LastUsedAt { get; init; } = DateTimeOffset.Now;
    public int UseCount { get; init; }
    public bool IsFavorite { get; init; }
    /// <summary>规范化标签，存为 ",design,code,"，便于 LIKE 精确匹配。</summary>
    public string TagsStorage { get; init; } = "";
    public long ByteSize { get; init; }
    public int? ImageWidth { get; init; }
    public int? ImageHeight { get; init; }
    /// <summary>文件类剪贴的原始路径，换行分隔。</summary>
    public string? FilePaths { get; init; }

    // ------------------------------------------------------------
    // 派生属性
    // ------------------------------------------------------------

    public IReadOnlyList<string> Tags => ClipTags.Decode(TagsStorage);

    public IReadOnlyList<string> FileList =>
        string.IsNullOrEmpty(FilePaths) ? [] : FilePaths.Split('\n', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>搜索与预览使用的全部文字。</summary>
    public string SearchableText =>
        string.Join("\n", new[] { PlainText, OcrText, FilePaths }.Where(s => !string.IsNullOrEmpty(s)));
}

public static class ClipTags
{
    /// <summary>去掉首尾空白与 #，小写，逗号与空格换成连字符。</summary>
    public static string Normalize(string raw) =>
        raw.Trim().Trim('#').ToLowerInvariant().Replace(',', '-').Replace(' ', '-');

    public static string Encode(IEnumerable<string> tags)
    {
        var unique = tags.Select(Normalize).Where(t => t.Length > 0).Distinct().ToList();
        return unique.Count == 0 ? "" : "," + string.Join(",", unique) + ",";
    }

    public static IReadOnlyList<string> Decode(string storage) =>
        storage.Split(',', StringSplitOptions.RemoveEmptyEntries);
}
