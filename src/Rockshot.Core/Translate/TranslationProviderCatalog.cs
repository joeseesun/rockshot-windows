/**
 * [INPUT]: 依赖 System.Environment（可选默认环境变量读取器）
 * [OUTPUT]: TranslationProviderGroup、TranslationPickerSection、TranslationEndpointProtocol、TranslationProviderPreset、
 *           TranslationEndpointRequestSpec、TranslationProviderCatalog（SubCast / Capwise 常用推荐、中转平台、本机免 Key、更多厂商与自定义接口目录，
 *           以及 BaseUrl 匹配、首屏渐进式披露判定、环境变量 Key 回退、Magpie / OpenCode / Anthropic 请求头构造）
 * [POS]: 截图翻译与 AI 接口预设目录的单一事实源，放在 Core 层零 UI 依赖，供 Settings 预设选择器、TranslationService 请求层与 xUnit 单测共用。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
namespace Rockshot.Core.Translate;

public enum TranslationProviderGroup
{
    Relay,
    Provider,
    Local,
    Custom,
}

public enum TranslationPickerSection
{
    Recommended,
    Relay,
    Local,
    MoreProviders,
    Custom,
}

public enum TranslationEndpointProtocol
{
    OpenAiCompatible,
    AnthropicMessages,
}

public sealed record TranslationProviderPreset(
    string Id,
    string NameZh,
    string NameEn,
    TranslationProviderGroup Group,
    TranslationEndpointProtocol Protocol,
    string BaseUrl,
    string DefaultModel,
    IReadOnlyList<string> RecommendedModels,
    bool RequiresKey = true,
    string? EnvKeyName = null,
    string? ApiKeyUrl = null)
{
    public string DisplayName(bool chineseUi) => chineseUi ? NameZh : NameEn;
    public bool IsLocal => Group == TranslationProviderGroup.Local;
    public bool IsCustom => Group == TranslationProviderGroup.Custom;
}

public sealed record TranslationEndpointRequestSpec(
    string Url,
    TranslationEndpointProtocol Protocol,
    string BodyJson,
    IReadOnlyList<(string Name, string Value)> Headers);

public static class TranslationProviderCatalog
{
    public const string AnthropicVersion = "2023-06-01";
    public const string DefaultRecommendedId = "deepseek";
    public const string CustomOpenAiId = "custom-openai";
    public const string CustomAnthropicId = "custom-anthropic";

    public static readonly IReadOnlyList<string> PopularPresetIds =
    [
        "deepseek",
        "tokendance",
        "siliconflow",
        "openai",
        "anthropic",
        "ollama",
    ];

    public static readonly IReadOnlyList<string> FallbackEnvKeys =
    [
        "OPENAI_API_KEY",
        "ANTHROPIC_API_KEY",
        "DEEPSEEK_API_KEY",
        "OPENROUTER_API_KEY",
        "SILICONFLOW_API_KEY",
        "TOKENDANCE_API_KEY",
        "GEMINI_API_KEY",
        "GROQ_API_KEY",
        "MOONSHOT_API_KEY",
        "ZHIPU_API_KEY",
        "DASHSCOPE_API_KEY",
        "ARK_API_KEY",
        "XAI_API_KEY",
        "MISTRAL_API_KEY",
    ];

    public static readonly IReadOnlyList<TranslationProviderPreset> All =
    [
        new(
            "tokendance",
            "词元跳动 (TokenDance)",
            "TokenDance",
            TranslationProviderGroup.Relay,
            TranslationEndpointProtocol.OpenAiCompatible,
            "https://tokendance.space/gateway/v1",
            "gpt-4o-mini",
            ["gpt-4o-mini", "deepseek-chat", "claude-3-5-haiku-latest", "gemini-2.5-flash"],
            EnvKeyName: "TOKENDANCE_API_KEY",
            ApiKeyUrl: "https://tokendance.space"),
        new(
            "siliconflow",
            "硅基流动 (SiliconFlow)",
            "SiliconFlow",
            TranslationProviderGroup.Relay,
            TranslationEndpointProtocol.OpenAiCompatible,
            "https://api.siliconflow.cn/v1",
            "Qwen/Qwen2.5-7B-Instruct",
            ["Qwen/Qwen2.5-7B-Instruct", "deepseek-ai/DeepSeek-V3", "THUDM/glm-4-9b-chat"],
            EnvKeyName: "SILICONFLOW_API_KEY",
            ApiKeyUrl: "https://cloud.siliconflow.cn/account/ak"),
        new(
            "openrouter",
            "OpenRouter",
            "OpenRouter",
            TranslationProviderGroup.Relay,
            TranslationEndpointProtocol.OpenAiCompatible,
            "https://openrouter.ai/api/v1",
            "google/gemini-2.5-flash",
            ["google/gemini-2.5-flash", "openai/gpt-4o-mini", "anthropic/claude-3.5-haiku", "deepseek/deepseek-chat"],
            EnvKeyName: "OPENROUTER_API_KEY",
            ApiKeyUrl: "https://openrouter.ai/keys"),
        new(
            "opencode-go",
            "OpenCode Go",
            "OpenCode Go",
            TranslationProviderGroup.Relay,
            TranslationEndpointProtocol.OpenAiCompatible,
            "https://opencode.ai/zen/go/v1",
            "glm-4.5-air",
            ["glm-4.5-air", "deepseek-v3", "qwen3-32b"],
            EnvKeyName: "OPENAI_API_KEY",
            ApiKeyUrl: "https://opencode.ai"),
        new(
            "deepseek",
            "DeepSeek",
            "DeepSeek",
            TranslationProviderGroup.Provider,
            TranslationEndpointProtocol.OpenAiCompatible,
            "https://api.deepseek.com/v1",
            "deepseek-chat",
            ["deepseek-chat", "deepseek-reasoner"],
            EnvKeyName: "DEEPSEEK_API_KEY",
            ApiKeyUrl: "https://platform.deepseek.com/api_keys"),
        new(
            "openai",
            "OpenAI",
            "OpenAI",
            TranslationProviderGroup.Provider,
            TranslationEndpointProtocol.OpenAiCompatible,
            "https://api.openai.com/v1",
            "gpt-4o-mini",
            ["gpt-4o-mini", "gpt-4.1-mini", "gpt-4.1-nano", "gpt-4o"],
            EnvKeyName: "OPENAI_API_KEY",
            ApiKeyUrl: "https://platform.openai.com/api-keys"),
        new(
            "anthropic",
            "Claude (Anthropic)",
            "Claude (Anthropic)",
            TranslationProviderGroup.Provider,
            TranslationEndpointProtocol.AnthropicMessages,
            "https://api.anthropic.com/v1",
            "claude-3-5-haiku-latest",
            ["claude-3-5-haiku-latest", "claude-sonnet-4-20250514", "claude-3-7-sonnet-latest"],
            EnvKeyName: "ANTHROPIC_API_KEY",
            ApiKeyUrl: "https://console.anthropic.com/settings/keys"),
        new(
            "google-gemini",
            "Google Gemini",
            "Google Gemini",
            TranslationProviderGroup.Provider,
            TranslationEndpointProtocol.OpenAiCompatible,
            "https://generativelanguage.googleapis.com/v1beta/openai",
            "gemini-2.5-flash",
            ["gemini-2.5-flash", "gemini-2.5-flash-lite", "gemini-2.0-flash"],
            EnvKeyName: "GEMINI_API_KEY",
            ApiKeyUrl: "https://aistudio.google.com/apikey"),
        new(
            "moonshot",
            "Kimi (月之暗面)",
            "Moonshot Kimi",
            TranslationProviderGroup.Provider,
            TranslationEndpointProtocol.OpenAiCompatible,
            "https://api.moonshot.cn/v1",
            "kimi-k2-0711-preview",
            ["kimi-k2-0711-preview", "moonshot-v1-8k", "moonshot-v1-32k"],
            EnvKeyName: "MOONSHOT_API_KEY",
            ApiKeyUrl: "https://platform.moonshot.cn/console/api-keys"),
        new(
            "kimi-code",
            "Kimi Code 套餐",
            "Kimi Code Plan",
            TranslationProviderGroup.Provider,
            TranslationEndpointProtocol.OpenAiCompatible,
            "https://api.kimi.com/coding/v1",
            "kimi-for-coding",
            ["kimi-for-coding"],
            EnvKeyName: "MOONSHOT_API_KEY",
            ApiKeyUrl: "https://www.kimi.com"),
        new(
            "zhipu",
            "智谱 GLM",
            "Zhipu GLM",
            TranslationProviderGroup.Provider,
            TranslationEndpointProtocol.OpenAiCompatible,
            "https://open.bigmodel.cn/api/paas/v4",
            "glm-4-flash",
            ["glm-4-flash", "glm-4.5-air", "glm-4-plus"],
            EnvKeyName: "ZHIPU_API_KEY",
            ApiKeyUrl: "https://open.bigmodel.cn/usercenter/apikeys"),
        new(
            "glm-coding",
            "智谱 GLM Coding Plan",
            "Zhipu GLM Coding Plan",
            TranslationProviderGroup.Provider,
            TranslationEndpointProtocol.OpenAiCompatible,
            "https://open.bigmodel.cn/api/coding/paas/v4",
            "glm-4.5",
            ["glm-4.5", "glm-4.5-air"],
            EnvKeyName: "ZHIPU_API_KEY",
            ApiKeyUrl: "https://open.bigmodel.cn"),
        new(
            "zai",
            "Z.ai (智谱海外)",
            "Z.ai",
            TranslationProviderGroup.Provider,
            TranslationEndpointProtocol.OpenAiCompatible,
            "https://api.z.ai/api/paas/v4",
            "glm-4.5-flash",
            ["glm-4.5-flash", "glm-4.5-air", "glm-4.5"],
            EnvKeyName: "ZHIPU_API_KEY",
            ApiKeyUrl: "https://api.z.ai"),
        new(
            "qwen-cn",
            "通义千问 (阿里百炼国内)",
            "Qwen DashScope (CN)",
            TranslationProviderGroup.Provider,
            TranslationEndpointProtocol.OpenAiCompatible,
            "https://dashscope.aliyuncs.com/compatible-mode/v1",
            "qwen-mt-turbo",
            ["qwen-mt-turbo", "qwen-mt-plus", "qwen-turbo", "qwen-plus"],
            EnvKeyName: "DASHSCOPE_API_KEY",
            ApiKeyUrl: "https://bailian.console.aliyun.com/?apiKey=1"),
        new(
            "qwen-intl",
            "通义千问 (百炼国际)",
            "Qwen DashScope (Intl)",
            TranslationProviderGroup.Provider,
            TranslationEndpointProtocol.OpenAiCompatible,
            "https://dashscope-intl.aliyuncs.com/compatible-mode/v1",
            "qwen-mt-turbo",
            ["qwen-mt-turbo", "qwen-turbo", "qwen-plus"],
            EnvKeyName: "DASHSCOPE_API_KEY",
            ApiKeyUrl: "https://modelstudio.console.alibabacloud.com"),
        new(
            "bailian-plan",
            "阿里百炼 Token Plan",
            "Bailian Token Plan",
            TranslationProviderGroup.Provider,
            TranslationEndpointProtocol.OpenAiCompatible,
            "https://token-plan.cn-beijing.maas.aliyuncs.com/compatible-mode/v1",
            "qwen-plus",
            ["qwen-plus", "qwen-turbo", "deepseek-v3"],
            EnvKeyName: "DASHSCOPE_API_KEY",
            ApiKeyUrl: "https://bailian.console.aliyun.com"),
        new(
            "doubao",
            "豆包 (火山方舟)",
            "Doubao Volcengine Ark",
            TranslationProviderGroup.Provider,
            TranslationEndpointProtocol.OpenAiCompatible,
            "https://ark.cn-beijing.volces.com/api/v3",
            "doubao-1-5-lite-32k-250115",
            ["doubao-1-5-lite-32k-250115", "doubao-1-5-pro-32k-250115", "deepseek-v3-250324"],
            EnvKeyName: "ARK_API_KEY",
            ApiKeyUrl: "https://console.volcengine.com/ark"),
        new(
            "doubao-coding",
            "豆包火山 Coding Plan",
            "Doubao Ark Coding Plan",
            TranslationProviderGroup.Provider,
            TranslationEndpointProtocol.OpenAiCompatible,
            "https://ark.cn-beijing.volces.com/api/coding/v3",
            "ark-code-latest",
            ["ark-code-latest", "doubao-seed-1-6-250615"],
            EnvKeyName: "ARK_API_KEY",
            ApiKeyUrl: "https://console.volcengine.com/ark"),
        new(
            "minimax-cn",
            "MiniMax",
            "MiniMax",
            TranslationProviderGroup.Provider,
            TranslationEndpointProtocol.OpenAiCompatible,
            "https://api.minimax.chat/v1",
            "MiniMax-Text-01",
            ["MiniMax-Text-01", "abab6.5s-chat"],
            ApiKeyUrl: "https://platform.minimaxi.com"),
        new(
            "stepfun",
            "阶跃星辰 (StepFun)",
            "StepFun",
            TranslationProviderGroup.Provider,
            TranslationEndpointProtocol.OpenAiCompatible,
            "https://api.stepfun.com/v1",
            "step-1-8k",
            ["step-1-8k", "step-2-mini"],
            ApiKeyUrl: "https://platform.stepfun.com"),
        new(
            "qianfan",
            "百度千帆 (Qianfan)",
            "Baidu Qianfan",
            TranslationProviderGroup.Provider,
            TranslationEndpointProtocol.OpenAiCompatible,
            "https://qianfan.baidubce.com/v2",
            "ernie-4.5-turbo-32k",
            ["ernie-4.5-turbo-32k", "ernie-speed-128k", "deepseek-v3"],
            ApiKeyUrl: "https://console.bce.baidu.com/iam/#/iam/apikey/list"),
        new(
            "hunyuan",
            "腾讯混元 (Hunyuan)",
            "Tencent Hunyuan",
            TranslationProviderGroup.Provider,
            TranslationEndpointProtocol.OpenAiCompatible,
            "https://api.hunyuan.cloud.tencent.com/v1",
            "hunyuan-turbos-latest",
            ["hunyuan-turbos-latest", "hunyuan-translation", "hunyuan-lite"],
            ApiKeyUrl: "https://console.cloud.tencent.com/hunyuan/api-key"),
        new(
            "mimo",
            "小米 MiMo",
            "Xiaomi MiMo",
            TranslationProviderGroup.Provider,
            TranslationEndpointProtocol.OpenAiCompatible,
            "https://api.xiaomimimo.com/v1",
            "mimo-7b-rl",
            ["mimo-7b-rl"],
            ApiKeyUrl: "https://api.xiaomimimo.com"),
        new(
            "xai",
            "xAI Grok",
            "xAI Grok",
            TranslationProviderGroup.Provider,
            TranslationEndpointProtocol.OpenAiCompatible,
            "https://api.x.ai/v1",
            "grok-3-mini",
            ["grok-3-mini", "grok-3-fast"],
            EnvKeyName: "XAI_API_KEY",
            ApiKeyUrl: "https://console.x.ai"),
        new(
            "mistral",
            "Mistral AI",
            "Mistral AI",
            TranslationProviderGroup.Provider,
            TranslationEndpointProtocol.OpenAiCompatible,
            "https://api.mistral.ai/v1",
            "mistral-small-latest",
            ["mistral-small-latest", "ministral-8b-latest"],
            EnvKeyName: "MISTRAL_API_KEY",
            ApiKeyUrl: "https://console.mistral.ai/api-keys"),
        new(
            "groq",
            "Groq",
            "Groq",
            TranslationProviderGroup.Provider,
            TranslationEndpointProtocol.OpenAiCompatible,
            "https://api.groq.com/openai/v1",
            "llama-3.3-70b-versatile",
            ["llama-3.3-70b-versatile", "llama-3.1-8b-instant", "gemma2-9b-it"],
            EnvKeyName: "GROQ_API_KEY",
            ApiKeyUrl: "https://console.groq.com/keys"),
        new(
            "perplexity",
            "Perplexity",
            "Perplexity",
            TranslationProviderGroup.Provider,
            TranslationEndpointProtocol.OpenAiCompatible,
            "https://api.perplexity.ai",
            "sonar",
            ["sonar", "sonar-pro"],
            ApiKeyUrl: "https://www.perplexity.ai/settings/api"),
        new(
            "nvidia",
            "NVIDIA NIM",
            "NVIDIA NIM",
            TranslationProviderGroup.Provider,
            TranslationEndpointProtocol.OpenAiCompatible,
            "https://integrate.api.nvidia.com/v1",
            "meta/llama-3.3-70b-instruct",
            ["meta/llama-3.3-70b-instruct", "qwen/qwen2.5-7b-instruct"],
            ApiKeyUrl: "https://build.nvidia.com"),
        new(
            "together",
            "Together AI",
            "Together AI",
            TranslationProviderGroup.Provider,
            TranslationEndpointProtocol.OpenAiCompatible,
            "https://api.together.xyz/v1",
            "meta-llama/Llama-3.3-70B-Instruct-Turbo",
            ["meta-llama/Llama-3.3-70B-Instruct-Turbo", "Qwen/Qwen2.5-7B-Instruct-Turbo"],
            ApiKeyUrl: "https://api.together.ai/settings/api-keys"),
        new(
            "fireworks",
            "Fireworks AI",
            "Fireworks AI",
            TranslationProviderGroup.Provider,
            TranslationEndpointProtocol.OpenAiCompatible,
            "https://api.fireworks.ai/inference/v1",
            "accounts/fireworks/models/llama-v3p3-70b-instruct",
            ["accounts/fireworks/models/llama-v3p3-70b-instruct"],
            ApiKeyUrl: "https://fireworks.ai/account/api-keys"),
        new(
            "cerebras",
            "Cerebras",
            "Cerebras",
            TranslationProviderGroup.Provider,
            TranslationEndpointProtocol.OpenAiCompatible,
            "https://api.cerebras.ai/v1",
            "llama-3.3-70b",
            ["llama-3.3-70b", "llama3.1-8b"],
            ApiKeyUrl: "https://cloud.cerebras.ai"),
        new(
            "bilibili-free",
            "Index-Translate 35B (B 站免费免 Key)",
            "Index-Translate 35B (Bilibili Free)",
            TranslationProviderGroup.Provider,
            TranslationEndpointProtocol.OpenAiCompatible,
            TranslationText.BilibiliBaseUrl,
            TranslationText.BilibiliModel,
            [TranslationText.BilibiliModel],
            RequiresKey: false),
        new(
            "magpie",
            "Magpie 本机网关",
            "Magpie Local Gateway",
            TranslationProviderGroup.Local,
            TranslationEndpointProtocol.OpenAiCompatible,
            "http://127.0.0.1:3425/v1",
            "gpt-4o-mini",
            ["gpt-4o-mini", "claude-3-5-haiku-latest", "gemini-2.5-flash"],
            RequiresKey: false),
        new(
            "ollama",
            "Ollama 本机",
            "Ollama Local",
            TranslationProviderGroup.Local,
            TranslationEndpointProtocol.OpenAiCompatible,
            "http://127.0.0.1:11434/v1",
            "qwen2.5:7b",
            ["qwen2.5:7b", "qwen3:8b", "gemma3:12b", "llama3.2:3b"],
            RequiresKey: false),
        new(
            "lmstudio",
            "LM Studio 本机",
            "LM Studio Local",
            TranslationProviderGroup.Local,
            TranslationEndpointProtocol.OpenAiCompatible,
            "http://127.0.0.1:1234/v1",
            "qwen2.5-7b-instruct",
            ["qwen2.5-7b-instruct", "gemma-3-12b-it"],
            RequiresKey: false),
        new(
            "mlx-local",
            "MLX / llama.cpp 本机",
            "MLX / llama.cpp Local",
            TranslationProviderGroup.Local,
            TranslationEndpointProtocol.OpenAiCompatible,
            "http://127.0.0.1:8080/v1",
            "default",
            ["default"],
            RequiresKey: false),
        new(
            "vllm-local",
            "vLLM 本机",
            "vLLM Local",
            TranslationProviderGroup.Local,
            TranslationEndpointProtocol.OpenAiCompatible,
            "http://127.0.0.1:8000/v1",
            "Qwen/Qwen2.5-7B-Instruct",
            ["Qwen/Qwen2.5-7B-Instruct"],
            RequiresKey: false),
        new(
            CustomOpenAiId,
            "自定义 OpenAI 兼容接口",
            "Custom OpenAI-Compatible",
            TranslationProviderGroup.Custom,
            TranslationEndpointProtocol.OpenAiCompatible,
            "",
            "",
            [],
            RequiresKey: false),
        new(
            CustomAnthropicId,
            "自定义 Anthropic Messages 接口",
            "Custom Anthropic Messages",
            TranslationProviderGroup.Custom,
            TranslationEndpointProtocol.AnthropicMessages,
            "",
            "",
            [],
            RequiresKey: true,
            EnvKeyName: "ANTHROPIC_API_KEY"),
    ];

    public static IReadOnlyList<TranslationProviderPreset> ByGroup(TranslationProviderGroup group) =>
        All.Where(p => p.Group == group).ToList();

    public static IReadOnlyList<(TranslationPickerSection Section, IReadOnlyList<TranslationProviderPreset> Presets)> PickerSections()
    {
        var popularSet = PopularPresetIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var recommended = PopularPresetIds.Select(id => FindById(id)!).ToList();
        return
        [
            (TranslationPickerSection.Recommended, recommended),
            (TranslationPickerSection.Relay, All.Where(p => p.Group == TranslationProviderGroup.Relay && !popularSet.Contains(p.Id)).ToList()),
            (TranslationPickerSection.Local, All.Where(p => p.Group == TranslationProviderGroup.Local && !popularSet.Contains(p.Id)).ToList()),
            (TranslationPickerSection.MoreProviders, All.Where(p => p.Group == TranslationProviderGroup.Provider && !popularSet.Contains(p.Id)).ToList()),
            (TranslationPickerSection.Custom, All.Where(p => p.Group == TranslationProviderGroup.Custom).ToList()),
        ];
    }

    public static TranslationProviderPreset ResolveInitialPreset(string? baseUrl) =>
        string.IsNullOrWhiteSpace(baseUrl)
            ? FindById(DefaultRecommendedId)!
            : MatchByBaseUrl(baseUrl);

    public static bool HasCustomBaseUrl(string? baseUrl) =>
        !string.IsNullOrWhiteSpace(baseUrl) && MatchByBaseUrl(baseUrl).IsCustom;

    public static bool ShouldExpandAdvancedOptions(
        IReadOnlyList<string>? enabledEngines,
        string selectedEngine,
        string? targetLanguage,
        string? endpointBaseUrl) =>
        TranslationText.ResolveEnabledEngines(enabledEngines, selectedEngine).Count > 1
        || !string.IsNullOrWhiteSpace(targetLanguage)
        || HasCustomBaseUrl(endpointBaseUrl);

    public static TranslationProviderPreset? FindById(string? id) =>
        string.IsNullOrWhiteSpace(id)
            ? null
            : All.FirstOrDefault(p => p.Id.Equals(id.Trim(), StringComparison.OrdinalIgnoreCase));

    public static TranslationProviderPreset MatchByBaseUrl(string? baseUrl)
    {
        if (string.IsNullOrWhiteSpace(baseUrl))
            return FindById(CustomOpenAiId)!;

        var normalized = NormalizeForMatch(baseUrl);
        foreach (var preset in All)
        {
            if (preset.IsCustom || string.IsNullOrEmpty(preset.BaseUrl)) continue;
            if (NormalizeForMatch(preset.BaseUrl).Equals(normalized, StringComparison.OrdinalIgnoreCase))
                return preset;
        }

        return TranslationText.DetectProtocol(baseUrl) == TranslationEndpointProtocol.AnthropicMessages
            ? FindById(CustomAnthropicId)!
            : FindById(CustomOpenAiId)!;
    }

    public static bool IsMagpieLocal(string? baseUrl)
    {
        if (string.IsNullOrWhiteSpace(baseUrl)) return false;
        if (!Uri.TryCreate(baseUrl.Trim(), UriKind.Absolute, out var uri)) return false;
        return uri.Port == 3425 && (uri.Host.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase)
                                    || uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase));
    }

    public static bool IsOpenCodeEndpoint(string? baseUrl) =>
        !string.IsNullOrWhiteSpace(baseUrl) && baseUrl.Contains("opencode.ai", StringComparison.OrdinalIgnoreCase);

    public static string? ResolveEffectiveApiKey(string? baseUrl, string? storedKey, Func<string, string?>? envReader = null)
    {
        if (!string.IsNullOrWhiteSpace(storedKey))
            return storedKey.Trim();

        if (IsMagpieLocal(baseUrl))
            return "magpie";

        var matched = MatchByBaseUrl(baseUrl);
        if (!matched.IsCustom && !matched.RequiresKey)
            return null;

        envReader ??= Environment.GetEnvironmentVariable;
        foreach (var envKey in CandidateEnvKeys(baseUrl, matched))
        {
            var val = envReader(envKey);
            if (!string.IsNullOrWhiteSpace(val))
                return val.Trim();
        }
        return null;
    }

    public static IReadOnlyList<(string Name, string Value)> BuildEndpointHeaders(
        string baseUrl,
        TranslationEndpointProtocol protocol,
        string? storedKey,
        string openCodeSessionId,
        Func<string, string?>? envReader = null)
    {
        var headers = new List<(string Name, string Value)>();
        var effectiveKey = ResolveEffectiveApiKey(baseUrl, storedKey, envReader);

        if (protocol == TranslationEndpointProtocol.AnthropicMessages)
        {
            if (!string.IsNullOrEmpty(effectiveKey))
                headers.Add(("x-api-key", effectiveKey));
            headers.Add(("anthropic-version", AnthropicVersion));
        }
        else if (!string.IsNullOrEmpty(effectiveKey))
        {
            headers.Add(("Authorization", $"Bearer {effectiveKey}"));
        }

        if (IsOpenCodeEndpoint(baseUrl) && !string.IsNullOrWhiteSpace(openCodeSessionId))
            headers.Add(("x-opencode-session", openCodeSessionId.Trim()));

        return headers;
    }

    public static TranslationEndpointRequestSpec BuildChatEndpointRequest(
        string baseUrl,
        string model,
        string prompt,
        string? storedKey,
        string openCodeSessionId,
        Func<string, string?>? envReader = null)
    {
        var protocol = TranslationText.DetectProtocol(baseUrl);
        var url = protocol == TranslationEndpointProtocol.AnthropicMessages
            ? TranslationText.MessagesUrl(baseUrl)
            : TranslationText.ChatUrl(baseUrl);
        var body = protocol == TranslationEndpointProtocol.AnthropicMessages
            ? TranslationText.AnthropicRequest(model, prompt)
            : TranslationText.ChatRequest(model, prompt);
        var headers = BuildEndpointHeaders(baseUrl, protocol, storedKey, openCodeSessionId, envReader);
        return new TranslationEndpointRequestSpec(url, protocol, body, headers);
    }

    private static IEnumerable<string> CandidateEnvKeys(string? baseUrl, TranslationProviderPreset matched)
    {
        var yielded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(matched.EnvKeyName) && yielded.Add(matched.EnvKeyName))
            yield return matched.EnvKeyName;

        var lower = (baseUrl ?? string.Empty).ToLowerInvariant();
        string? domainMatch = lower switch
        {
            _ when lower.Contains("anthropic.com") => "ANTHROPIC_API_KEY",
            _ when lower.Contains("deepseek.com") => "DEEPSEEK_API_KEY",
            _ when lower.Contains("openrouter.ai") => "OPENROUTER_API_KEY",
            _ when lower.Contains("siliconflow.cn") => "SILICONFLOW_API_KEY",
            _ when lower.Contains("tokendance.space") => "TOKENDANCE_API_KEY",
            _ when lower.Contains("generativelanguage.googleapis.com") => "GEMINI_API_KEY",
            _ when lower.Contains("groq.com") => "GROQ_API_KEY",
            _ when lower.Contains("moonshot.cn") || lower.Contains("kimi.com") => "MOONSHOT_API_KEY",
            _ when lower.Contains("bigmodel.cn") || lower.Contains("api.z.ai") => "ZHIPU_API_KEY",
            _ when lower.Contains("aliyuncs.com") => "DASHSCOPE_API_KEY",
            _ when lower.Contains("volces.com") => "ARK_API_KEY",
            _ when lower.Contains("api.x.ai") => "XAI_API_KEY",
            _ when lower.Contains("mistral.ai") => "MISTRAL_API_KEY",
            _ when lower.Contains("openai.com") || lower.Contains("opencode.ai") => "OPENAI_API_KEY",
            _ => null,
        };
        if (domainMatch is not null && yielded.Add(domainMatch))
            yield return domainMatch;

        if (matched.IsCustom)
        {
            var generic = matched.Protocol == TranslationEndpointProtocol.AnthropicMessages
                ? "ANTHROPIC_API_KEY"
                : "OPENAI_API_KEY";
            if (yielded.Add(generic))
                yield return generic;

            foreach (var fallback in FallbackEnvKeys)
            {
                if (yielded.Add(fallback))
                    yield return fallback;
            }
        }
    }

    private static string NormalizeForMatch(string raw)
    {
        var s = raw.Trim().TrimEnd('/');
        if (s.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
            s = s[..^"/chat/completions".Length];
        else if (s.EndsWith("/v1/messages", StringComparison.OrdinalIgnoreCase))
            s = s[..^"/messages".Length];
        else if (s.EndsWith("/messages", StringComparison.OrdinalIgnoreCase))
            s = s[..^"/messages".Length];
        return s.Replace("://localhost:", "://127.0.0.1:", StringComparison.OrdinalIgnoreCase).TrimEnd('/');
    }
}
