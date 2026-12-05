/**
 * [INPUT]: 依赖 System.Text.Json、System.Globalization
 * [OUTPUT]: ClipTextTransform 12 种变换、ClipTextTransforms.Title / Apply / Words
 * [POS]: 剪贴板面板右键「文本变换」子菜单的实现。纯函数；Apply 返回 null 表示输入不适用。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Rockshot.Core.Clips;

public enum ClipTextTransform
{
    Uppercase, Lowercase, Capitalized, Trim, NoWhitespace, SnakeCase,
    CamelCase, PrettyJson, Base64Encode, Base64Decode, UrlEncode, UrlDecode,
}

public static class ClipTextTransforms
{
    /// <summary>菜单标题。示例形式本身说明了变换结果，不需要翻译。</summary>
    public static string Title(this ClipTextTransform t) => t switch
    {
        ClipTextTransform.Uppercase => "UPPERCASE",
        ClipTextTransform.Lowercase => "lowercase",
        ClipTextTransform.Capitalized => "Capitalized",
        ClipTextTransform.Trim => "Trim",
        ClipTextTransform.NoWhitespace => "NoWhitespace",
        ClipTextTransform.SnakeCase => "snake_case",
        ClipTextTransform.CamelCase => "camelCase",
        ClipTextTransform.PrettyJson => "JSON { }",
        ClipTextTransform.Base64Encode => "Base64 ↑",
        ClipTextTransform.Base64Decode => "Base64 ↓",
        ClipTextTransform.UrlEncode => "URL %20 ↑",
        ClipTextTransform.UrlDecode => "URL %20 ↓",
        _ => t.ToString(),
    };

    public static string? Apply(this ClipTextTransform t, string text)
    {
        switch (t)
        {
            case ClipTextTransform.Uppercase: return text.ToUpperInvariant();
            case ClipTextTransform.Lowercase: return text.ToLowerInvariant();
            case ClipTextTransform.Capitalized: return CultureInfo.InvariantCulture.TextInfo.ToTitleCase(text.ToLowerInvariant());
            case ClipTextTransform.Trim: return text.Trim();
            case ClipTextTransform.NoWhitespace: return string.Concat(text.Where(c => !char.IsWhiteSpace(c)));
            case ClipTextTransform.SnakeCase: return string.Join("_", Words(text).Select(w => w.ToLowerInvariant()));
            case ClipTextTransform.CamelCase:
                var words = Words(text);
                if (words.Count == 0) return "";
                return words[0].ToLowerInvariant()
                    + string.Concat(words.Skip(1).Select(w => char.ToUpperInvariant(w[0]) + w[1..].ToLowerInvariant()));
            case ClipTextTransform.PrettyJson:
                try
                {
                    var node = JsonNode.Parse(text);
                    return node?.ToJsonString(new JsonSerializerOptions
                    {
                        WriteIndented = true,
                        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
                    });
                }
                catch (JsonException) { return null; }
            case ClipTextTransform.Base64Encode: return Convert.ToBase64String(Encoding.UTF8.GetBytes(text));
            case ClipTextTransform.Base64Decode:
                var trimmed = text.Trim();
                var padded = trimmed + new string('=', (4 - trimmed.Length % 4) % 4);
                try
                {
                    var bytes = Convert.FromBase64String(padded);
                    var decoded = new UTF8Encoding(false, true).GetString(bytes);
                    return decoded;
                }
                catch (Exception e) when (e is FormatException or DecoderFallbackException) { return null; }
            case ClipTextTransform.UrlEncode: return Uri.EscapeDataString(text);
            case ClipTextTransform.UrlDecode:
                try { return Uri.UnescapeDataString(text); }
                catch (UriFormatException) { return null; }
            default: return null;
        }
    }

    /// <summary>拆词：按非字母数字分隔，并拆开 camelCase 的大小写边界。</summary>
    public static List<string> Words(string text)
    {
        var words = new List<string>();
        var current = new StringBuilder();
        char? previous = null;
        foreach (var ch in text)
        {
            if (char.IsLetterOrDigit(ch))
            {
                if (previous is { } p && char.IsLower(p) && char.IsUpper(ch) && current.Length > 0)
                {
                    words.Add(current.ToString());
                    current.Clear();
                }
                current.Append(ch);
            }
            else if (current.Length > 0)
            {
                words.Add(current.ToString());
                current.Clear();
            }
            previous = ch;
        }
        if (current.Length > 0) words.Add(current.ToString());
        return words;
    }
}
