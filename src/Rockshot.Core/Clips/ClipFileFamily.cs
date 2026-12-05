/**
 * [INPUT]: 依赖 Clips/ClipClassifier.Extension
 * [OUTPUT]: ClipFileFamily 文件细分与 ClipFileFamilies.Of / SearchAliases
 * [POS]: 读取侧计算，不入库；改规则无需迁移。扩展名表与 macOS ClipFileFamily.swift 同步，
 *        Windows 没有 UTType，补了常见音视频扩展名。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
namespace Rockshot.Core.Clips;

public enum ClipFileFamily
{
    Video,
    Audio,
    Pdf,
    Document,
    Spreadsheet,
    Presentation,
    Webpage,
    Archive,
    Other,
}

public static class ClipFileFamilies
{
    private static readonly Dictionary<string, ClipFileFamily> ByExtension = Build();

    private static Dictionary<string, ClipFileFamily> Build()
    {
        var groups = new (ClipFileFamily, string[])[]
        {
            (ClipFileFamily.Pdf, ["pdf"]),
            (ClipFileFamily.Document, ["doc", "docx", "pages", "rtf", "rtfd", "odt", "txt", "md", "markdown", "epub", "wps"]),
            (ClipFileFamily.Spreadsheet, ["xls", "xlsx", "xlsm", "numbers", "csv", "tsv", "ods", "et"]),
            (ClipFileFamily.Presentation, ["ppt", "pptx", "key", "odp", "dps"]),
            (ClipFileFamily.Webpage, ["html", "htm", "xhtml", "mhtml", "webarchive"]),
            (ClipFileFamily.Archive, ["zip", "rar", "7z", "tar", "gz", "tgz", "bz2", "xz", "dmg", "pkg", "iso", "cab", "msi"]),
            (ClipFileFamily.Video, ["mp4", "mov", "m4v", "mkv", "avi", "wmv", "webm", "flv", "mpg", "mpeg", "3gp", "ts"]),
            (ClipFileFamily.Audio, ["mp3", "wav", "m4a", "aac", "flac", "ogg", "opus", "wma", "aiff", "aif", "mid", "midi"]),
        };
        var table = new Dictionary<string, ClipFileFamily>(StringComparer.OrdinalIgnoreCase);
        foreach (var (family, exts) in groups)
            foreach (var ext in exts) table[ext] = family;
        return table;
    }

    public static ClipFileFamily Of(string path) =>
        ByExtension.TryGetValue(ClipClassifier.Extension(path), out var f) ? f : ClipFileFamily.Other;

    /// <summary>多文件全同族才取该族，否则 Other。</summary>
    public static ClipFileFamily Of(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0) return ClipFileFamily.Other;
        var first = Of(paths[0]);
        return paths.Skip(1).All(p => Of(p) == first) ? first : ClipFileFamily.Other;
    }

    public static IReadOnlyList<string> SearchAliases(this ClipFileFamily family) => family switch
    {
        ClipFileFamily.Video => ["video", "movie"],
        ClipFileFamily.Audio => ["audio", "music", "sound"],
        ClipFileFamily.Pdf => ["pdf"],
        ClipFileFamily.Document => ["document", "doc", "word"],
        ClipFileFamily.Spreadsheet => ["spreadsheet", "sheet", "excel"],
        ClipFileFamily.Presentation => ["presentation", "slides", "ppt", "keynote"],
        ClipFileFamily.Webpage => ["webpage", "html", "web"],
        ClipFileFamily.Archive => ["archive", "zip"],
        _ => [],
    };
}
