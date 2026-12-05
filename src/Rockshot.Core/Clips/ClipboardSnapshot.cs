/**
 * [INPUT]: 依赖 System.Security.Cryptography 的 SHA256
 * [OUTPUT]: ClipboardSnapshot（一次剪贴板内容的平台无关表示）与 ClipRepresentation
 * [POS]: 平台层读剪贴板后交给 Core 的唯一形态。App/Clipboard/ClipboardReader 产出它，
 *        ClipClassifier 判定类别，ClipLibrary 入库，PayloadStore 落盘全部表示以便原样回写。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Security.Cryptography;

namespace Rockshot.Core.Clips;

/// <summary>剪贴板里的一种表示。Format 是 Windows 剪贴板格式名（如 "PNG"、"Rich Text Format"）。</summary>
public sealed record ClipRepresentation(string Format, byte[] Data);

public sealed class ClipboardSnapshot
{
    /// <summary>单个表示上限 32 MB，整次上限 64 MB，与 macOS 一致。</summary>
    public const long MaxRepresentationBytes = 32L * 1024 * 1024;
    public const long MaxSnapshotBytes = 64L * 1024 * 1024;

    public string? PlainText { get; init; }
    public bool HasRichText { get; init; }
    /// <summary>PNG 编码的图片像素；没有位图时为 null。</summary>
    public byte[]? ImagePng { get; init; }
    public int? ImageWidth { get; init; }
    public int? ImageHeight { get; init; }
    public IReadOnlyList<string> FilePaths { get; init; } = [];
    public string? SourceAppId { get; init; }
    public string? SourceAppName { get; init; }
    /// <summary>需要原样回写的全部表示（文本、RTF、HTML、PNG）。</summary>
    public IReadOnlyList<ClipRepresentation> Representations { get; init; } = [];

    public bool HasImageData => ImagePng is { Length: > 0 };

    public bool IsEmpty =>
        string.IsNullOrWhiteSpace(PlainText) && !HasImageData && FilePaths.Count == 0;

    public long ByteSize =>
        Representations.Sum(r => (long)r.Data.Length)
        + (FilePaths.Count > 0 ? FilePaths.Sum(p => (long)p.Length * 2) : 0);

    /// <summary>
    /// 去重键。文本按纯文本，文件按路径，图片按像素。
    /// 同一内容不同富文本外衣算同一条，避免浏览器每次复制都新增一条。
    /// </summary>
    public string ContentHash()
    {
        using var sha = SHA256.Create();
        void Feed(string tag, byte[] bytes)
        {
            var t = System.Text.Encoding.UTF8.GetBytes(tag);
            sha.TransformBlock(t, 0, t.Length, null, 0);
            sha.TransformBlock(bytes, 0, bytes.Length, null, 0);
        }
        if (FilePaths.Count > 0)
            Feed("files", System.Text.Encoding.UTF8.GetBytes(string.Join("\n", FilePaths)));
        if (!string.IsNullOrEmpty(PlainText))
            Feed("text", System.Text.Encoding.UTF8.GetBytes(PlainText));
        if (ImagePng is { Length: > 0 } && FilePaths.Count == 0 && string.IsNullOrEmpty(PlainText))
            Feed("image", ImagePng);
        sha.TransformFinalBlock([], 0, 0);
        return Convert.ToHexStringLower(sha.Hash!);
    }
}
