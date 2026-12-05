/**
 * [INPUT]: 依赖 System.Globalization 的 Unicode 分解
 * [OUTPUT]: TextFold.Fold（大小写与变音不敏感的折叠）
 * [POS]: 搜索的唯一折叠入口。FeedItem.FoldedText 与 ClipSearchQuery 都走它，保证两侧一致。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Globalization;
using System.Text;

namespace Rockshot.Core.Text;

public static class TextFold
{
    public static string Fold(string text)
    {
        if (text.Length == 0) return text;
        var decomposed = text.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (var ch in decomposed)
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
                sb.Append(char.ToLowerInvariant(ch));
        return sb.ToString().Normalize(NormalizationForm.FormC);
    }
}
