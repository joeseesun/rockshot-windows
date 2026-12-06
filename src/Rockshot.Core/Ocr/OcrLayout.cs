/**
 * [INPUT]: 无
 * [OUTPUT]: OcrBox（像素矩形，原点左上）、OcrWord、OcrLine（单词与按空格拼成的行文本、每个单词的字符偏移、字符区间到像素框）
 * [POS]: Ocr 子系统的输入模型。App 层把 Windows.Media.Ocr 的结果换算到原图像素后装进这里，
 *        表格、代码、敏感信息三个分析器都只读它，不碰 WinRT。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
namespace Rockshot.Core.Ocr;

/// <summary>原图像素坐标，y 向下增长。</summary>
public readonly record struct OcrBox(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;
    public double Bottom => Y + Height;
    public double MidX => X + Width / 2;
    public double MidY => Y + Height / 2;
    public bool IsEmpty => Width <= 0 || Height <= 0;

    public static OcrBox Union(IEnumerable<OcrBox> boxes)
    {
        var list = boxes.Where(b => !b.IsEmpty).ToList();
        if (list.Count == 0) return default;
        var x = list.Min(b => b.X);
        var y = list.Min(b => b.Y);
        return new OcrBox(x, y, list.Max(b => b.Right) - x, list.Max(b => b.Bottom) - y);
    }

    public OcrBox Inflate(double dx, double dy) => new(X - dx, Y - dy, Width + 2 * dx, Height + 2 * dy);

    public OcrBox Clamp(double width, double height)
    {
        var x = Math.Max(0, X);
        var y = Math.Max(0, Y);
        return new OcrBox(x, y, Math.Max(0, Math.Min(width, Right) - x), Math.Max(0, Math.Min(height, Bottom) - y));
    }

    public bool Intersects(OcrBox o) => X < o.Right && o.X < Right && Y < o.Bottom && o.Y < Bottom;
}

public sealed record OcrWord(string Text, OcrBox Box);

/// <summary>一行识别结果。Text 由单词以单个空格连接，WordStarts[i] 是第 i 个单词在 Text 里的起点。</summary>
public sealed class OcrLine
{
    public IReadOnlyList<OcrWord> Words { get; }
    public string Text { get; }
    public IReadOnlyList<int> WordStarts { get; }
    public OcrBox Box { get; }

    public OcrLine(IReadOnlyList<OcrWord> words)
    {
        Words = words;
        var starts = new List<int>(words.Count);
        var offset = 0;
        foreach (var w in words)
        {
            starts.Add(offset);
            offset += w.Text.Length + 1;
        }
        WordStarts = starts;
        Text = string.Join(" ", words.Select(w => w.Text));
        Box = OcrBox.Union(words.Select(w => w.Box));
    }

    /// <summary>
    /// 字符区间 [start, start+length) 覆盖到的单词框的并集。
    /// 只覆盖单词的一部分时（如 token=AKIA… 里的令牌），按字符比例横向截取该单词框。
    /// </summary>
    public OcrBox BoxOfRange(int start, int length)
    {
        var end = start + length;
        var hit = new List<OcrBox>();
        for (var i = 0; i < Words.Count; i++)
        {
            var w = Words[i];
            int ws = WordStarts[i], we = ws + w.Text.Length;
            if (ws >= end || we <= start || w.Text.Length == 0) continue;
            var from = (double)(Math.Max(start, ws) - ws) / w.Text.Length;
            var to = (double)(Math.Min(end, we) - ws) / w.Text.Length;
            hit.Add(new OcrBox(w.Box.X + w.Box.Width * from, w.Box.Y, w.Box.Width * (to - from), w.Box.Height));
        }
        return OcrBox.Union(hit);
    }
}
