/**
 * [INPUT]: 依赖 System.Text.Json、Text/OcrText.IsCjk
 * [OUTPUT]: TranslationLanguage（目标语言表）、TranslationEngine、TranslationText（自动选目标语言、Google 语言码、
 *           gtx 响应解析、Chat Completions 请求与响应、提示词、按长度分块）
 * [POS]: 截图翻译的纯逻辑，网络请求在 App 层 TranslationService。规则与 macOS 版 FreeWebTranslator、
 *        RemoteTranslationProvider 一致：同一提示词、同一 Google 语言码规范、直连失败走 elon.qiaomu.ai 中转。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Rockshot.Core.Translate;

public sealed record TranslationLanguage(string Code, string EnglishName, string NativeName)
{
    public static readonly IReadOnlyList<TranslationLanguage> All =
    [
        new("zh-CN", "Simplified Chinese", "简体中文"),
        new("zh-TW", "Traditional Chinese", "繁體中文"),
        new("en", "English", "English"),
        new("ja", "Japanese", "日本語"),
        new("ko", "Korean", "한국어"),
        new("fr", "French", "Français"),
        new("de", "German", "Deutsch"),
        new("es", "Spanish", "Español"),
        new("ru", "Russian", "Русский"),
    ];

    public static TranslationLanguage Find(string code) =>
        All.FirstOrDefault(l => l.Code.Equals(code, StringComparison.OrdinalIgnoreCase)) ?? new(code, code, code);
}

/// <summary>config 里的 selected_engine。mac 的 builtin / global 在 Windows 上等同免费 Google。</summary>
public enum TranslationEngine { FreeGoogle, FreeBilibili, Endpoint }

public static class TranslationText
{
    public const string GoogleEndpoint = "https://translate.googleapis.com/translate_a/single";
    public const string RelayEndpoint = "https://elon.qiaomu.ai/api/tr";
    public const string BilibiliBaseUrl = "https://index-translate.bilibili.com/v1";
    public const string BilibiliModel = "Index-Translate-35B-A3B";
    public const int DirectChunkLimit = 3200;
    public const int RelayChunkLimit = 280;

    public static TranslationEngine ParseEngine(string persisted) => persisted switch
    {
        "free:bilibili" => TranslationEngine.FreeBilibili,
        "endpoint" => TranslationEngine.Endpoint,
        _ => TranslationEngine.FreeGoogle,
    };

    public static string EngineKey(TranslationEngine e) => e switch
    {
        TranslationEngine.FreeBilibili => "free:bilibili",
        TranslationEngine.Endpoint => "endpoint",
        _ => "free:google",
    };

    /// <summary>
    /// 目标语言。配置为空表示自动：原文以中文为主就译成英文，否则译成界面语言（中文界面 → 简体中文，其他 → 英文）。
    /// </summary>
    public static string ResolveTarget(string configured, string text, bool chineseUi)
    {
        if (!string.IsNullOrWhiteSpace(configured)) return configured;
        var letters = text.Count(char.IsLetter);
        var cjk = text.Count(Text.OcrText.IsCjk);
        var mostlyChinese = letters > 0 && cjk * 2 >= letters;
        if (mostlyChinese) return "en";
        return chineseUi ? "zh-CN" : "en";
    }

    public static string GoogleCode(string code)
    {
        var lower = code.ToLowerInvariant();
        if (lower.StartsWith("zh-hant") || lower.StartsWith("zh-tw") || lower.StartsWith("zh-hk")) return "zh-TW";
        if (lower.StartsWith("zh")) return "zh-CN";
        return code;
    }

    /// <summary>gtx 响应形如 [[["译文","原文",...],...],...]，拼接第一层每段的第 0 项。</summary>
    public static string? ParseGtx(string json)
    {
        try
        {
            if (JsonNode.Parse(json) is not JsonArray root || root.Count == 0 || root[0] is not JsonArray parts) return null;
            var joined = string.Concat(parts.OfType<JsonArray>().Select(p => p.Count > 0 && p[0] is JsonValue v && v.TryGetValue<string>(out var s) ? s : ""));
            return joined.Length == 0 ? null : joined;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>与 macOS 版同一提示词。</summary>
    public static string Prompt(string text, string targetCode)
    {
        var target = TranslationLanguage.Find(targetCode);
        return $"Translate the text between <text> tags into {target.EnglishName} ({target.Code}). " +
               "Keep the original line breaks and paragraph structure. " +
               "Output only the translation, with no explanation, no quotes, and no tags.\n<text>\n" + text + "\n</text>";
    }

    public static string ChatRequest(string model, string prompt) => new JsonObject
    {
        ["model"] = model,
        ["temperature"] = 0.2,
        ["messages"] = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = prompt }),
    }.ToJsonString();

    public static string? ParseChat(string json)
    {
        try
        {
            var content = JsonNode.Parse(json)?["choices"]?[0]?["message"]?["content"]?.GetValue<string>();
            return string.IsNullOrWhiteSpace(content) ? null : content.Trim();
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException) { return null; }
    }

    /// <summary>按行切块，每块不超过 limit 个字符；超长的单行按 limit 硬切。</summary>
    public static List<string> Chunk(string text, int limit)
    {
        var chunks = new List<string>();
        var current = new System.Text.StringBuilder();
        foreach (var raw in text.Split('\n'))
        {
            var line = raw;
            while (line.Length > limit)
            {
                if (current.Length > 0) { chunks.Add(current.ToString()); current.Clear(); }
                chunks.Add(line[..limit]);
                line = line[limit..];
            }
            if (current.Length > 0 && current.Length + 1 + line.Length > limit)
            {
                chunks.Add(current.ToString());
                current.Clear();
            }
            if (current.Length > 0) current.Append('\n');
            current.Append(line);
        }
        if (current.Length > 0) chunks.Add(current.ToString());
        return chunks;
    }

    /// <summary>OpenAI 兼容地址补成 …/chat/completions。</summary>
    public static string ChatUrl(string baseUrl)
    {
        var trimmed = baseUrl.Trim().TrimEnd('/');
        return trimmed.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase) ? trimmed : trimmed + "/chat/completions";
    }
}
