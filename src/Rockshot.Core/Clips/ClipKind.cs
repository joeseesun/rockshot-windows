/**
 * [INPUT]: 无
 * [OUTPUT]: ClipKind 七类枚举、ClipKindNames（存储名与 type: 别名）
 * [POS]: Clips 的分类词表。分类器、存储、搜索与界面图标都只认这一个枚举。存储名与 macOS 版一致。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
namespace Rockshot.Core.Clips;

public enum ClipKind
{
    Text,
    RichText,
    Link,
    Code,
    Color,
    Image,
    File,
}

public static class ClipKindNames
{
    // ============================================================
    // 存储名：camelCase，与 macOS ClipKind.rawValue 相同
    // ============================================================

    public static string ToStorage(this ClipKind kind) => kind switch
    {
        ClipKind.Text => "text",
        ClipKind.RichText => "richText",
        ClipKind.Link => "link",
        ClipKind.Code => "code",
        ClipKind.Color => "color",
        ClipKind.Image => "image",
        ClipKind.File => "file",
        _ => "text",
    };

    public static ClipKind FromStorage(string value) => value switch
    {
        "richText" => ClipKind.RichText,
        "link" => ClipKind.Link,
        "code" => ClipKind.Code,
        "color" => ClipKind.Color,
        "image" => ClipKind.Image,
        "file" => ClipKind.File,
        _ => ClipKind.Text,
    };

    /// <summary>`type:` 搜索接受的别名。第一个是规范名。</summary>
    public static IReadOnlyList<string> SearchAliases(this ClipKind kind) => kind switch
    {
        ClipKind.Text => ["text", "txt"],
        ClipKind.RichText => ["rich", "richtext", "rtf", "html"],
        ClipKind.Link => ["link", "url"],
        ClipKind.Code => ["code"],
        ClipKind.Color => ["color", "colour"],
        ClipKind.Image => ["image", "img", "png", "jpg", "jpeg"],
        ClipKind.File => ["file", "pdf", "doc"],
        _ => [],
    };
}
