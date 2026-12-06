/**
 * [INPUT]: 无（纯正则与校验算法）
 * [OUTPUT]: SensitiveKind、SensitiveMatch、SensitiveDataDetector.Detect
 * [POS]: 自动打码的文字规则，移植自 macOS 版 AnnotateSensitiveDataDetector，规则逐条对应。
 *        只回答「这段文字哪些字符区间是敏感的」；映射到像素框由 SensitiveRegions 负责。
 *        macOS 用 NSDataDetector 找链接与电话，这里用等价正则替代。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Text.RegularExpressions;

namespace Rockshot.Core.Privacy;

public enum SensitiveKind { Email, CardNumber, Phone, NationalId, Ssn, IpAddress, Credential, AccessToken, Link }

/// <summary>Start、Length 是在被检测文本里的字符区间。</summary>
public readonly record struct SensitiveMatch(SensitiveKind Kind, int Start, int Length, double Confidence)
{
    public int End => Start + Length;
    public bool Overlaps(SensitiveMatch o) => Start < o.End && o.Start < End;
}

public static partial class SensitiveDataDetector
{
    [GeneratedRegex(@"[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}")]
    private static partial Regex Email();

    [GeneratedRegex(@"\b(?:\d[ -]?){13,19}\b")]
    private static partial Regex CardCandidate();

    [GeneratedRegex(@"^\d{4}(?:[ -]\d{4}){2,4}$")]
    private static partial Regex GroupedCard();

    [GeneratedRegex(@"(?<!\d)(?:\+?86[\s-]?)?1[3-9]\d(?:[\s-]?\d{4}){2}(?!\d)")]
    private static partial Regex CnMobile();

    [GeneratedRegex(@"(?<![\w.])\+\d{1,3}[\s-]?(?:\(?\d{1,4}\)?[\s-]?){2,5}\d{2,4}(?![\w.])|(?<![\w.])\(?\d{3}\)?[\s.-]\d{3}[\s.-]\d{4}(?![\w.])")]
    private static partial Regex IntlPhone();

    [GeneratedRegex(@"(?<![\dA-Za-z])\d{17}[\dXx](?![\dA-Za-z])")]
    private static partial Regex CnId();

    [GeneratedRegex(@"(?<!\d)\d{3}-\d{2}-\d{4}(?!\d)")]
    private static partial Regex Ssn();

    [GeneratedRegex(@"(?<![\d.])(?:(?:25[0-5]|2[0-4]\d|1?\d?\d)\.){3}(?:25[0-5]|2[0-4]\d|1?\d?\d)(?![\d.])")]
    private static partial Regex Ipv4();

    [GeneratedRegex(@"(?i)\b(?:password|passwd|pwd|secret|token|api[_-]?key|access[_-]?key|private[_-]?key|client[_-]?secret|密码|口令|密钥)\s*[:=：]\s*[""']?([^\s""',;]{4,})")]
    private static partial Regex Credential();

    [GeneratedRegex(@"(?i)\bauthorization\s*[:=]\s*bearer\s+([A-Za-z0-9\-._~+/]+=*)|(?i)\bbearer\s+([A-Za-z0-9\-._~+/]{16,}=*)")]
    private static partial Regex Bearer();

    [GeneratedRegex(@"\b(?:(?:AKIA|ASIA)[A-Z0-9]{16}|gh[pousr]_[A-Za-z0-9]{30,}|github_pat_[A-Za-z0-9_]{40,}|xox[abposr]-[A-Za-z0-9-]{10,}|(?:sk|pk|rk)_(?:live|test)_[A-Za-z0-9]{16,}|sk-(?:proj-|ant-)?[A-Za-z0-9_-]{20,}|AIza[A-Za-z0-9_-]{35}|(?:hf|ntn)_[A-Za-z0-9]{20,}|eyJ[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,})")]
    private static partial Regex AccessToken();

    [GeneratedRegex(@"(?i)\b(?:https?://|www\.)[^\s<>""]+")]
    private static partial Regex Url();

    private static readonly int[] IdWeights = [7, 9, 10, 5, 8, 4, 2, 1, 6, 3, 7, 9, 10, 5, 8, 4, 2];
    private const string IdCheck = "10X98765432";

    /// <param name="includeLinks">链接默认不打码；用户可在全部模式里一并打掉。</param>
    public static List<SensitiveMatch> Detect(string text, bool includeLinks = false)
    {
        var found = new List<SensitiveMatch>();
        var urls = Url().Matches(text).Select(m => (m.Index, m.Length)).ToList();

        foreach (Match m in AccessToken().Matches(text)) AppendUnique(found, new(SensitiveKind.AccessToken, m.Index, m.Length, 0.98));
        foreach (Match m in Bearer().Matches(text))
        {
            var g = m.Groups[1].Success ? m.Groups[1] : m.Groups[2];
            AppendUnique(found, new(SensitiveKind.AccessToken, g.Index, g.Length, 0.95));
        }
        foreach (Match m in Credential().Matches(text)) AppendUnique(found, new(SensitiveKind.Credential, m.Groups[1].Index, m.Groups[1].Length, 0.9));
        foreach (Match m in Email().Matches(text)) AppendUnique(found, new(SensitiveKind.Email, m.Index, m.Length, 0.95));
        foreach (Match m in CnId().Matches(text))
            if (IsValidCnId(m.Value)) AppendUnique(found, new(SensitiveKind.NationalId, m.Index, m.Length, 0.97));

        var cards = new List<SensitiveMatch>();
        foreach (Match m in CardCandidate().Matches(text))
        {
            var value = m.Value.TrimEnd(' ', '-');
            var digits = new string(value.Where(char.IsAsciiDigit).ToArray());
            if (digits.Length is < 13 or > 19) continue;
            var grouped = GroupedCard().IsMatch(value);
            if (!(Luhn(digits) && (grouped || HasIssuerPrefix(digits)))) continue;
            var match = new SensitiveMatch(SensitiveKind.CardNumber, m.Index, value.Length, grouped ? 0.95 : 0.85);
            cards.Add(match);
            AppendUnique(found, match);
        }
        foreach (Match m in CnMobile().Matches(text))
        {
            var match = new SensitiveMatch(SensitiveKind.Phone, m.Index, m.Length, 0.9);
            if (!cards.Any(match.Overlaps)) AppendUnique(found, match);
        }
        foreach (Match m in IntlPhone().Matches(text))
        {
            var digits = m.Value.Count(char.IsAsciiDigit);
            if (digits is >= 8 and <= 15) AppendUnique(found, new(SensitiveKind.Phone, m.Index, m.Length, 0.75));
        }
        foreach (Match m in Ssn().Matches(text)) AppendUnique(found, new(SensitiveKind.Ssn, m.Index, m.Length, 0.85));
        foreach (Match m in Ipv4().Matches(text))
            if (!urls.Any(u => m.Index < u.Index + u.Length && u.Index < m.Index + m.Length))
                AppendUnique(found, new(SensitiveKind.IpAddress, m.Index, m.Length, 0.8));
        if (includeLinks)
            foreach (var (index, length) in urls) AppendUnique(found, new(SensitiveKind.Link, index, length, 0.6));

        return found.OrderBy(m => m.Start).ToList();
    }

    /// <summary>重叠时保留置信度高的；置信度相同保留更长的。</summary>
    private static void AppendUnique(List<SensitiveMatch> list, SensitiveMatch candidate)
    {
        if (candidate.Length <= 0) return;
        var overlapping = list.Where(candidate.Overlaps).ToList();
        if (overlapping.Any(o => o.Confidence > candidate.Confidence || (o.Confidence == candidate.Confidence && o.Length >= candidate.Length))) return;
        foreach (var o in overlapping) list.Remove(o);
        list.Add(candidate);
    }

    public static bool Luhn(string digits)
    {
        var sum = 0;
        var doubled = false;
        for (var i = digits.Length - 1; i >= 0; i--)
        {
            var d = digits[i] - '0';
            if (doubled && (d *= 2) > 9) d -= 9;
            sum += d;
            doubled = !doubled;
        }
        return sum % 10 == 0;
    }

    /// <summary>Visa、万事达、美运、发现、JCB、银联、大来的号段。</summary>
    private static bool HasIssuerPrefix(string d) =>
        d[0] == '4'
        || d.StartsWith("34") || d.StartsWith("37") || d.StartsWith("62") || d.StartsWith("6011") || d.StartsWith("65")
        || (int.Parse(d[..2]) is >= 51 and <= 55) || (int.Parse(d[..4]) is >= 2221 and <= 2720)
        || (int.Parse(d[..4]) is >= 3528 and <= 3589) || d.StartsWith("36") || d.StartsWith("300") || d.StartsWith("305");

    public static bool IsValidCnId(string id)
    {
        if (id.Length != 18) return false;
        var sum = 0;
        for (var i = 0; i < 17; i++)
        {
            if (!char.IsAsciiDigit(id[i])) return false;
            sum += (id[i] - '0') * IdWeights[i];
        }
        return char.ToUpperInvariant(id[17]) == IdCheck[sum % 11];
    }
}
