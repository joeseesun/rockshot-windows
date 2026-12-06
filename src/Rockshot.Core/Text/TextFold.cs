/**
 * [INPUT]: 依赖 System.Buffers.Binary 与 System.Globalization 的 Unicode 分解
 * [OUTPUT]: TextFold.Fold（大小写与变音不敏感折叠，含纯 ASCII/CJK 单遍快路径）、PngHeader.TryReadDimensions（零解码读取 PNG 宽高）
 * [POS]: 搜索折叠与图像头解析的纯函数入口。FeedItem.FoldedText 与 ClipSearchQuery 共用 TextFold，剪贴板读取优先走 PngHeader 避免整图解码。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace Rockshot.Core.Text;

public static class TextFold
{
    public static string Fold(string text)
    {
        if (text.Length == 0) return text;

        var hasUpperAscii = false;
        var needsUnicodeFold = false;
        foreach (var ch in text)
        {
            if (ch < 0x80)
            {
                if ((uint)(ch - 'A') <= ('Z' - 'A')) hasUpperAscii = true;
            }
            else if ((ch >= 0x00C0 && ch <= 0x1FFF) || ch >= 0xFB00 || char.IsSurrogate(ch))
            {
                needsUnicodeFold = true;
                break;
            }
        }

        if (needsUnicodeFold)
        {
            var decomposed = text.Normalize(NormalizationForm.FormD);
            var sb = new StringBuilder(decomposed.Length);
            foreach (var ch in decomposed)
                if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
                    sb.Append(char.ToLowerInvariant(ch));
            return sb.ToString().Normalize(NormalizationForm.FormC);
        }

        if (!hasUpperAscii) return text;

        return string.Create(text.Length, text, static (dst, src) =>
        {
            for (var i = 0; i < src.Length; i++)
            {
                var c = src[i];
                dst[i] = (uint)(c - 'A') <= ('Z' - 'A') ? (char)(c | 0x20) : c;
            }
        });
    }
}

public static class PngHeader
{
    private static ReadOnlySpan<byte> Signature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private static ReadOnlySpan<byte> Ihdr => "IHDR"u8;

    /// <summary>直接从 PNG 前 24 字节读取像素宽高，避免为拿尺寸而解码整张位图。</summary>
    public static bool TryReadDimensions(ReadOnlySpan<byte> bytes, out int width, out int height)
    {
        width = 0;
        height = 0;
        if (bytes.Length < 24) return false;
        if (!bytes[..8].SequenceEqual(Signature)) return false;
        if (!bytes.Slice(12, 4).SequenceEqual(Ihdr)) return false;
        var w = BinaryPrimitives.ReadInt32BigEndian(bytes.Slice(16, 4));
        var h = BinaryPrimitives.ReadInt32BigEndian(bytes.Slice(20, 4));
        if (w <= 0 || h <= 0) return false;
        width = w;
        height = h;
        return true;
    }
}
