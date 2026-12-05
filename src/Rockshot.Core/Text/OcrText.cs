/**
 * [INPUT]: 无
 * [OUTPUT]: OcrText.JoinLines（拼行并去掉中日韩字间空格）、OcrText.IsCjk
 * [POS]: OCR 结果的规范化，纯函数。Windows OCR 把中日韩文字按单字分词，行文本形如「你 好 世 界」；
 *        这里只删除两个中日韩字符之间的空格，英文词间空格保留。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Text;

namespace Rockshot.Core.Text;

public static class OcrText
{
    public static string JoinLines(IEnumerable<string> lines) =>
        string.Join("\n", lines.Select(CollapseCjkSpaces).Where(l => l.Length > 0)).Trim();

    public static string CollapseCjkSpaces(string line)
    {
        var sb = new StringBuilder(line.Length);
        for (var i = 0; i < line.Length; i++)
        {
            var ch = line[i];
            if (ch == ' ' && sb.Length > 0 && IsCjk(sb[^1]))
            {
                var j = i;
                while (j < line.Length && line[j] == ' ') j++;
                if (j < line.Length && IsCjk(line[j]))
                {
                    i = j - 1;
                    continue;
                }
            }
            sb.Append(ch);
        }
        return sb.ToString().Trim();
    }

    /// <summary>中日韩统一表意文字、假名、谚文与全角标点。</summary>
    public static bool IsCjk(char c) =>
        c is >= '一' and <= '鿿'
        or >= '㐀' and <= '䶿'
        or >= '぀' and <= 'ヿ'
        or >= '가' and <= '힯'
        or >= '　' and <= '〿'
        or >= '＀' and <= '￯';
}
