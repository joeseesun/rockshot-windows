/**
 * [INPUT]: 依赖 Rockshot.Core.Translate（TranslationText、TranslationProviderCatalog、TranslationResultCache）
 * [OUTPUT]: Bob 式截图翻译与 SubCast 全量模型目录单测：第一/第二语言对、30% 汉字阈值混合中英双向选目标与假名/谚文守卫、
 *           同语种目标引导判定、SubCast 常用推荐 6 项置顶分组与渐进式披露展开规则、Anthropic /v1/messages 请求与解析、
 *           OpenCode 与 Magpie 请求头、14 项环境变量 Key 回退、模型发现 URL 与 OpenAI/Gemini/Ollama JSON 解析、
 *           TTS 分片与无损句界分块、64 条线程安全 LRU 缓存
 * [POS]: 网络请求不在这里测；CI 自检里真机请求一次免费引擎并渲染 TranslationCard。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using Rockshot.Core.Translate;
using Xunit;

namespace Rockshot.Core.Tests;

public class TranslationTests
{
    [Theory]
    [InlineData("system", "en", true, "zh-CN", "en")]
    [InlineData("system", "en", false, "en", "zh-CN")]
    [InlineData("", "", true, "zh-CN", "en")]
    [InlineData("zh-CN", "zh-CN", true, "zh-CN", "en")]
    [InlineData("en", "en", true, "en", "zh-CN")]
    [InlineData("zh-Hans", "ja", true, "zh-CN", "ja")]
    public void ResolvesLanguagePair(string primaryCfg, string secondaryCfg, bool chineseUi, string expectedPrimary, string expectedSecondary)
    {
        var (primary, secondary) = TranslationText.ResolveLanguagePair(primaryCfg, secondaryCfg, chineseUi);
        Assert.Equal(expectedPrimary, primary);
        Assert.Equal(expectedSecondary, secondary);
    }

    [Theory]
    [InlineData("", "system", "en", "你好世界，这是一个测试", true, null, "en")]
    [InlineData("", "system", "en", "我们的 AI 和翻译模型中，应该有常用的 API 支持模型吧", true, null, "en")]
    [InlineData("", "system", "en", "请用ABC模型测试它", true, null, "en")]
    [InlineData("", "system", "en", "用 OpenAI API 做翻译", true, null, "en")]
    [InlineData("", "system", "en", "Translate this sentence into 中文 right now", true, null, "zh-CN")]
    [InlineData("", "system", "en", "Hello world", true, null, "zh-CN")]
    [InlineData("", "system", "en", "Hello world", false, null, "zh-CN")]
    [InlineData("", "system", "en", "你好世界", false, null, "en")]
    [InlineData("ja", "system", "en", "Hello", true, null, "ja")]
    [InlineData("", "system", "en", "人工智能技术改变AB", true, null, "en")]
    [InlineData("", "zh-CN", "en", "利用規約に同意", true, null, "zh-CN")]
    [InlineData("", "zh-CN", "en", "東京タワーへ行きたい", true, null, "zh-CN")]
    [InlineData("", "zh-CN", "en", "韓國語를 공부합니다", true, null, "zh-CN")]
    [InlineData("", "zh-CN", "ja", "今天天气真不错，出去散步吧", true, null, "ja")]
    [InlineData("", "zh-CN", "en", "東京都", true, "ja", "zh-CN")]
    [InlineData("", "zh-CN", "en", "Rockshot AI 翻译", true, "zh-CN", "en")]
    public void ResolvesBidirectionalTargetWithThresholdsAndGuards(
        string configuredTarget,
        string primaryCfg,
        string secondaryCfg,
        string sourceText,
        bool chineseUi,
        string? sourceOverride,
        string expected) =>
        Assert.Equal(expected, TranslationText.ResolveTarget(configuredTarget, primaryCfg, secondaryCfg, sourceText, chineseUi, sourceOverride));

    [Fact]
    public void EvaluatesTargetGuidanceForSameLanguageFixedAndAutoPair()
    {
        var sameFixed = TranslationText.EvaluateGuidance(
            sessionTarget: "zh-CN",
            primaryConfig: "zh-CN",
            secondaryConfig: "en",
            sourceText: "我们的 AI 和翻译模型中，应该有常用的 API 支持模型吧",
            chineseUi: true);
        Assert.Equal(TranslationGuidanceKind.SameLanguageFixedTarget, sameFixed.Kind);
        Assert.Equal("zh-CN", sameFixed.LanguageCode);
        Assert.Equal(["en", "ja", "ko"], sameFixed.SuggestedTargets);
        Assert.True(sameFixed.ShowEnableAutoPair);

        var autoPairToSecondary = TranslationText.EvaluateGuidance(
            sessionTarget: "",
            primaryConfig: "zh-CN",
            secondaryConfig: "en",
            sourceText: "我们的 AI 和翻译模型中，应该有常用的 API 支持模型吧",
            chineseUi: true);
        Assert.Equal(TranslationGuidanceKind.AutoPairPrimaryToSecondary, autoPairToSecondary.Kind);
        Assert.Equal("en", autoPairToSecondary.LanguageCode);
        Assert.Equal(["ja", "ko", "zh-TW"], autoPairToSecondary.SuggestedTargets);
        Assert.False(autoPairToSecondary.ShowEnableAutoPair);

        var normalForeignToPrimary = TranslationText.EvaluateGuidance(
            sessionTarget: "",
            primaryConfig: "zh-CN",
            secondaryConfig: "en",
            sourceText: "Screenshot translation works seamlessly on Windows.",
            chineseUi: true);
        Assert.Equal(TranslationGuidanceKind.None, normalForeignToPrimary.Kind);
    }

    [Fact]
    public void SubCastProviderCatalogCoversAllRelaysProvidersLocalServersAndCustom()
    {
        string[] expectedRelays = ["tokendance", "siliconflow", "openrouter", "opencode-go"];
        Assert.Equal(expectedRelays, TranslationProviderCatalog.ByGroup(TranslationProviderGroup.Relay).Select(p => p.Id));

        string[] expectedProviders =
        [
            "deepseek", "openai", "anthropic", "google-gemini", "moonshot", "kimi-code",
            "zhipu", "glm-coding", "zai", "qwen-cn", "qwen-intl", "bailian-plan",
            "doubao", "doubao-coding", "minimax-cn", "stepfun", "qianfan", "hunyuan",
            "mimo", "xai", "mistral", "groq", "perplexity", "nvidia", "together",
            "fireworks", "cerebras", "bilibili-free",
        ];
        Assert.Equal(expectedProviders, TranslationProviderCatalog.ByGroup(TranslationProviderGroup.Provider).Select(p => p.Id));

        string[] expectedLocals = ["magpie", "ollama", "lmstudio", "mlx-local", "vllm-local"];
        var locals = TranslationProviderCatalog.ByGroup(TranslationProviderGroup.Local);
        Assert.Equal(expectedLocals, locals.Select(p => p.Id));
        Assert.All(locals, p => Assert.False(p.RequiresKey));

        Assert.Equal(
            [TranslationProviderCatalog.CustomOpenAiId, TranslationProviderCatalog.CustomAnthropicId],
            TranslationProviderCatalog.ByGroup(TranslationProviderGroup.Custom).Select(p => p.Id));

        var anthropic = TranslationProviderCatalog.FindById("anthropic")!;
        Assert.Equal(TranslationEndpointProtocol.AnthropicMessages, anthropic.Protocol);
        Assert.Equal("https://api.anthropic.com/v1", anthropic.BaseUrl);

        var bilibili = TranslationProviderCatalog.FindById("bilibili-free")!;
        Assert.False(bilibili.RequiresKey);
        Assert.Equal(TranslationText.BilibiliModel, bilibili.DefaultModel);

        Assert.Equal("magpie", TranslationProviderCatalog.MatchByBaseUrl("http://localhost:3425/v1/").Id);
        Assert.Equal("anthropic", TranslationProviderCatalog.MatchByBaseUrl("https://api.anthropic.com/v1/messages").Id);
        Assert.Equal("custom-anthropic", TranslationProviderCatalog.MatchByBaseUrl("https://my-claude-gateway.example/v1/messages").Id);
        Assert.Equal("custom-openai", TranslationProviderCatalog.MatchByBaseUrl("https://my-gateway.example/v1").Id);
    }

    [Fact]
    public void PickerSectionsPinSixPopularPresetsAndPartitionAllWithoutDuplicates()
    {
        var sections = TranslationProviderCatalog.PickerSections();
        Assert.Equal(
            [
                TranslationPickerSection.Recommended,
                TranslationPickerSection.Account,
                TranslationPickerSection.Relay,
                TranslationPickerSection.Local,
                TranslationPickerSection.MoreProviders,
                TranslationPickerSection.Custom,
            ],
            sections.Select(s => s.Section));

        Assert.Equal(
            ["deepseek", "tokendance", "siliconflow", "openai", "anthropic", "ollama"],
            sections[0].Presets.Select(p => p.Id));

        var flattenedIds = sections.SelectMany(s => s.Presets).Select(p => p.Id).ToList();
        Assert.Equal(TranslationProviderCatalog.All.Count, flattenedIds.Count);
        Assert.Equal(flattenedIds.Count, flattenedIds.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Empty(TranslationProviderCatalog.All.Select(p => p.Id).Except(flattenedIds, StringComparer.OrdinalIgnoreCase));
    }

    [Fact]
    public void ProgressiveDisclosureRulesStayCollapsedByDefaultAndExpandOnlyForAdvancedOverrides()
    {
        Assert.Equal("deepseek", TranslationProviderCatalog.ResolveInitialPreset("").Id);
        Assert.Equal("deepseek", TranslationProviderCatalog.ResolveInitialPreset("   ").Id);
        Assert.Equal("ollama", TranslationProviderCatalog.ResolveInitialPreset("http://localhost:11434/v1").Id);
        Assert.Equal("custom-openai", TranslationProviderCatalog.ResolveInitialPreset("https://my-gateway.example/v1").Id);

        Assert.False(TranslationProviderCatalog.HasCustomBaseUrl(""));
        Assert.False(TranslationProviderCatalog.HasCustomBaseUrl("https://api.deepseek.com/v1"));
        Assert.False(TranslationProviderCatalog.HasCustomBaseUrl("http://127.0.0.1:11434/v1"));
        Assert.True(TranslationProviderCatalog.HasCustomBaseUrl("https://my-gateway.example/v1"));

        Assert.False(TranslationProviderCatalog.ShouldExpandAdvancedOptions(["free:google"], "free:google", "", ""));
        Assert.False(TranslationProviderCatalog.ShouldExpandAdvancedOptions(["endpoint"], "endpoint", "", "https://api.deepseek.com/v1"));

        Assert.True(TranslationProviderCatalog.ShouldExpandAdvancedOptions(["free:google", "free:bilibili"], "free:google", "", ""));
        Assert.True(TranslationProviderCatalog.ShouldExpandAdvancedOptions(["free:google"], "free:google", "ja", ""));
        Assert.True(TranslationProviderCatalog.ShouldExpandAdvancedOptions(["endpoint"], "endpoint", "", "https://my-gateway.example/v1"));
    }

    [Fact]
    public void BuildsAnthropicOpenCodeAndMagpieRequestsWithEnvFallbacks()
    {
        var anthropicSpec = TranslationProviderCatalog.BuildChatEndpointRequest(
            baseUrl: "https://api.anthropic.com/v1",
            model: "claude-3-5-haiku-latest",
            prompt: "Translate",
            storedKey: null,
            openCodeSessionId: "session-123",
            envReader: k => k == "ANTHROPIC_API_KEY" ? "sk-ant-env" : null);

        Assert.Equal(TranslationEndpointProtocol.AnthropicMessages, anthropicSpec.Protocol);
        Assert.Equal("https://api.anthropic.com/v1/messages", anthropicSpec.Url);
        Assert.Contains("\"max_tokens\":4096", anthropicSpec.BodyJson);
        Assert.Contains(("x-api-key", "sk-ant-env"), anthropicSpec.Headers);
        Assert.Contains(("anthropic-version", "2023-06-01"), anthropicSpec.Headers);
        Assert.DoesNotContain(anthropicSpec.Headers, h => h.Name == "Authorization");

        var openCodeSpec = TranslationProviderCatalog.BuildChatEndpointRequest(
            baseUrl: "https://opencode.ai/zen/go/v1",
            model: "glm-4.5-air",
            prompt: "Translate",
            storedKey: "oc-key",
            openCodeSessionId: "7b3e0f10-1234-4abc-9def-000000000001");

        Assert.Equal(TranslationEndpointProtocol.OpenAiCompatible, openCodeSpec.Protocol);
        Assert.Equal("https://opencode.ai/zen/go/v1/chat/completions", openCodeSpec.Url);
        Assert.Contains(("Authorization", "Bearer oc-key"), openCodeSpec.Headers);
        Assert.Contains(("x-opencode-session", "7b3e0f10-1234-4abc-9def-000000000001"), openCodeSpec.Headers);

        var magpieSpec = TranslationProviderCatalog.BuildChatEndpointRequest(
            baseUrl: "http://localhost:3425/v1",
            model: "gpt-4o-mini",
            prompt: "Translate",
            storedKey: "",
            openCodeSessionId: "unused");
        Assert.Contains(("Authorization", "Bearer magpie"), magpieSpec.Headers);

        var ollamaSpec = TranslationProviderCatalog.BuildChatEndpointRequest(
            baseUrl: "http://127.0.0.1:11434/v1",
            model: "qwen2.5:7b",
            prompt: "Translate",
            storedKey: null,
            openCodeSessionId: "unused",
            envReader: _ => "should-not-leak");
        Assert.Empty(ollamaSpec.Headers);

        var envFixtures = new Dictionary<string, (string Url, string KeyValue)>
        {
            ["OPENAI_API_KEY"] = ("https://api.openai.com/v1", "k-openai"),
            ["ANTHROPIC_API_KEY"] = ("https://api.anthropic.com/v1", "k-ant"),
            ["DEEPSEEK_API_KEY"] = ("https://api.deepseek.com/v1", "k-ds"),
            ["OPENROUTER_API_KEY"] = ("https://openrouter.ai/api/v1", "k-or"),
            ["SILICONFLOW_API_KEY"] = ("https://api.siliconflow.cn/v1", "k-sf"),
            ["TOKENDANCE_API_KEY"] = ("https://tokendance.space/gateway/v1", "k-td"),
            ["GEMINI_API_KEY"] = ("https://generativelanguage.googleapis.com/v1beta/openai", "k-gem"),
            ["GROQ_API_KEY"] = ("https://api.groq.com/openai/v1", "k-groq"),
            ["MOONSHOT_API_KEY"] = ("https://api.moonshot.cn/v1", "k-kimi"),
            ["ZHIPU_API_KEY"] = ("https://open.bigmodel.cn/api/paas/v4", "k-glm"),
            ["DASHSCOPE_API_KEY"] = ("https://dashscope.aliyuncs.com/compatible-mode/v1", "k-qwen"),
            ["ARK_API_KEY"] = ("https://ark.cn-beijing.volces.com/api/v3", "k-ark"),
            ["XAI_API_KEY"] = ("https://api.x.ai/v1", "k-xai"),
            ["MISTRAL_API_KEY"] = ("https://api.mistral.ai/v1", "k-mis"),
        };

        foreach (var (envName, (url, expectedVal)) in envFixtures)
        {
            var resolved = TranslationProviderCatalog.ResolveEffectiveApiKey(
                url,
                storedKey: null,
                envReader: k => k == envName ? expectedVal : null);
            Assert.Equal(expectedVal, resolved);
        }
    }

    [Fact]
    public void DiscoversModelsAcrossOpenAiAnthropicGeminiAndOllamaFormats()
    {
        Assert.Equal(
            ["http://127.0.0.1:11434/v1/models", "http://127.0.0.1:11434/api/tags"],
            TranslationText.ModelsDiscoveryUrls("http://127.0.0.1:11434/v1"));
        Assert.Equal(
            ["https://api.anthropic.com/v1/models"],
            TranslationText.ModelsDiscoveryUrls("https://api.anthropic.com/v1/messages"));

        Assert.Equal(
            ["gpt-4o-mini", "gpt-4.1"],
            TranslationText.ParseDiscoveredModels("""{"object":"list","data":[{"id":"gpt-4o-mini"},{"id":"gpt-4.1"},{"id":"GPT-4O-MINI"}]}"""));

        Assert.Equal(
            ["gemini-2.5-flash", "gemini-2.0-flash"],
            TranslationText.ParseDiscoveredModels("""{"models":[{"name":"models/gemini-2.5-flash"},{"name":"models/gemini-2.0-flash"}]}"""));

        Assert.Equal(
            ["qwen2.5:7b", "gemma3:12b"],
            TranslationText.ParseDiscoveredModels("""{"models":[{"name":"qwen2.5:7b"},{"model":"gemma3:12b"}]}"""));
    }

    [Fact]
    public void MergesPdfHardLineBreaksPreservingParagraphs()
    {
        const string englishPdf = "Deep learning is a\r\nsubset of machine\nlearning.\n\nSecond paragraph\nwith multi-\nservice cards.";
        Assert.Equal(
            "Deep learning is a subset of machine learning.\n\nSecond paragraph with multi-service cards.",
            TranslationText.MergeLineBreaks(englishPdf));

        const string chinesePdf = "机器学习是\n人工智能的核心分支，\n广泛应用于视觉与语言。\n \n第二段保留分段\n无缝拼接汉字。";
        Assert.Equal(
            "机器学习是人工智能的核心分支，广泛应用于视觉与语言。\n\n第二段保留分段无缝拼接汉字。",
            TranslationText.MergeLineBreaks(chinesePdf));

        Assert.Equal(string.Empty, TranslationText.MergeLineBreaks("   \n\t  "));
    }

    [Fact]
    public void LruCachePromotesOnHitEvictsOldestAndIsThreadSafe()
    {
        Assert.Equal(64, TranslationResultCache.DefaultCapacity);

        var small = new TranslationResultCache(capacity: 3);
        small.Set("one", "free:google", null, "zh-Hans", "一");
        small.Set("two", "free:google", "auto", "zh-CN", "二");
        small.Set("three", "free:bilibili", "en", "zh-CN", "三");
        Assert.Equal(3, small.Count);

        Assert.True(small.TryGet("one", "FREE:GOOGLE", "auto", "zh-CN", out var hitOne));
        Assert.Equal("一", hitOne);

        small.Set("four", "endpoint", "en", "zh-CN", "四");
        Assert.Equal(3, small.Count);
        Assert.False(small.TryGet("two", "free:google", "auto", "zh-CN", out _));
        Assert.True(small.TryGet("one", "free:google", "auto", "zh-CN", out _));
        Assert.True(small.TryGet("three", "free:bilibili", "en", "zh-CN", out _));
        Assert.True(small.TryGet("four", "endpoint", "en", "zh-CN", out _));

        var full = new TranslationResultCache();
        Parallel.For(0, 200, i =>
        {
            full.Set($"src-{i % 80}", "free:google", "en", "zh-CN", $"dst-{i % 80}");
            _ = full.TryGet($"src-{(i + 7) % 80}", "free:google", "en", "zh-CN", out _);
        });
        Assert.True(full.Count <= TranslationResultCache.DefaultCapacity);
    }

    [Fact]
    public void ResolvesEnabledEnginesWithOrderDedupeAndFallback()
    {
        Assert.Equal(
            [TranslationEngine.FreeGoogle, TranslationEngine.FreeBilibili, TranslationEngine.Endpoint],
            TranslationText.ResolveEnabledEngines(["free:google", "free:bilibili", "free:google", "endpoint"], "free:google"));

        Assert.Equal(
            [TranslationEngine.FreeBilibili],
            TranslationText.ResolveEnabledEngines([], "free:bilibili"));
    }

    [Theory]
    [InlineData("zh-Hans", "zh-CN")]
    [InlineData("zh-Hant-TW", "zh-TW")]
    [InlineData("ja", "ja")]
    public void NormalizesGoogleCodes(string input, string expected) => Assert.Equal(expected, TranslationText.GoogleCode(input));

    [Fact]
    public void ParsesResponses()
    {
        Assert.Equal("你好。世界", TranslationText.ParseGtx("""[[["你好。","Hello.",null,null,10],["世界","World",null]],null,"en"]"""));
        Assert.Null(TranslationText.ParseGtx("not json"));
        Assert.Equal("Bonjour", TranslationText.ParseChat("""{"choices":[{"message":{"role":"assistant","content":" Bonjour \n"}}]}"""));
        Assert.Null(TranslationText.ParseChat("""{"error":{"message":"bad key"}}"""));
        Assert.Equal(
            "你好，世界",
            TranslationText.ParseAnthropic("""{"id":"msg_1","type":"message","content":[{"type":"thinking","thinking":"..."},{"type":"text","text":" 你好，世界 \n"}]}"""));
        Assert.Null(TranslationText.ParseAnthropic("""{"type":"error","error":{"message":"invalid x-api-key"}}"""));
    }

    [Fact]
    public void BuildsPromptRequestAndTtsUrl()
    {
        var prompt = TranslationText.Prompt("Hi", "zh-CN");
        Assert.StartsWith("Translate ONLY the text enclosed between <text> and </text> into Simplified Chinese (zh-CN).", prompt);

        var contextual = TranslationText.Prompt("Commit changes", "zh-CN", sourceAppName: "code.exe", sourceCode: "en");
        Assert.StartsWith("Translate ONLY the text enclosed between <text> and </text> into Simplified Chinese (zh-CN).", contextual);
        Assert.Contains("The source language is English (en).", contextual);
        Assert.Contains("code.exe", contextual);

        var sys = TranslationText.SystemInstructions("zh-CN", sourceAppName: "code.exe", sourceCode: "en");
        Assert.Contains("Output ONLY the translation", sys);
        Assert.Contains("Never echo or translate these instructions", sys);
        Assert.Equal("<text>\nHi\n</text>", TranslationText.UserMessage("Hi"));

        var openAiSysReq = TranslationText.ChatRequest("m", sys, TranslationText.UserMessage("Hi"));
        Assert.Contains("\"role\":\"system\"", openAiSysReq);
        Assert.Contains("\"role\":\"user\"", openAiSysReq);

        var anthropicSysReq = TranslationText.AnthropicRequest("claude-3-5-haiku-latest", sys, TranslationText.UserMessage("Hi"));
        Assert.Contains("\"system\":", anthropicSysReq);
        Assert.Contains("\"role\":\"user\"", anthropicSysReq);

        Assert.Contains("\"model\":\"m\"", TranslationText.ChatRequest("m", prompt));
        Assert.Equal("https://a.b/v1/chat/completions", TranslationText.ChatUrl("https://a.b/v1/"));
        Assert.Equal("https://a.b/v1/chat/completions", TranslationText.ChatUrl("https://a.b/v1/chat/completions"));
        Assert.Equal("https://api.anthropic.com/v1/messages", TranslationText.MessagesUrl("https://api.anthropic.com/v1"));
        Assert.Equal("https://proxy.example/v1/messages", TranslationText.MessagesUrl("https://proxy.example"));

        var ttsUrl = TranslationText.GoogleTtsUrl("Hello world", "zh-Hans");
        Assert.Equal("https://translate.googleapis.com/translate_tts?ie=UTF-8&client=tw-ob&tl=zh-CN&q=Hello%20world", ttsUrl);
    }

    [Fact]
    public void StripsWrapperTagsAndDetectsPromptLeaks()
    {
        Assert.Equal("你好世界", TranslationText.StripWrapperTags("<text>\n你好世界\n</text>"));
        Assert.Equal("你好世界", TranslationText.StripWrapperTags("  <translation>你好世界</translation> "));
        Assert.Equal("你好世界", TranslationText.StripWrapperTags("<TEXT><output>你好世界</output></TEXT>"));
        Assert.Equal("你好世界", TranslationText.StripWrapperTags("<text>\n你好世界"));
        Assert.Equal("你好世界", TranslationText.StripWrapperTags("你好世界\n</text>"));
        Assert.Equal("普通译文", TranslationText.StripWrapperTags("  普通译文  "));

        Assert.True(TranslationText.IsPromptLeak("将 <text> 标签之间的文本译为中文。仅输出译文，不要解释。", "Hello world"));
        Assert.True(TranslationText.IsPromptLeak("Output only the translation, with no explanation.", "Hello world"));
        Assert.True(TranslationText.IsPromptLeak("Here is the result: <text>你好</text>", "Hello"));
        Assert.False(TranslationText.IsPromptLeak("你好世界", "Hello world"));
        // If source genuinely contained <text>, don't false-positive on it
        Assert.False(TranslationText.IsPromptLeak("保留 <text> 标签示例", "Keep <text> tag example"));

        var minimal = TranslationText.MinimalDirectPrompt("Hello world", "zh-CN");
        Assert.Equal("Translate into Simplified Chinese (zh-CN):\n\nHello world", minimal);
    }

    [Fact]
    public void ChunksByLinesAndSentenceBoundariesWithoutTruncation()
    {
        var chunks = TranslationText.Chunk("aaaa\nbbbb\ncc\n" + new string('x', 25), 10);
        Assert.Equal(["aaaa\nbbbb", "cc", "xxxxxxxxxx", "xxxxxxxxxx", "xxxxx"], chunks);
        Assert.All(chunks, c => Assert.True(c.Length <= 10));

        const string prose = "第一句完整保留。第二句也在句号处自然切开！第三句紧随其后不会丢字？最后收尾。";
        var proseChunks = TranslationText.Chunk(prose, 16);
        Assert.All(proseChunks, c => Assert.True(c.Length <= 16));
        Assert.Equal(prose, string.Concat(proseChunks));
    }

    [Theory]
    [InlineData("free:google", TranslationEngine.FreeGoogle)]
    [InlineData("builtin", TranslationEngine.FreeGoogle)]
    [InlineData("custom:1234", TranslationEngine.FreeGoogle)]
    [InlineData("free:bilibili", TranslationEngine.FreeBilibili)]
    [InlineData("endpoint", TranslationEngine.Endpoint)]
    public void MapsEngines(string persisted, TranslationEngine expected) => Assert.Equal(expected, TranslationText.ParseEngine(persisted));
}
