/**
 * [INPUT]: 依赖 System.Security.Cryptography.SHA256、Translate/TranslationText.GoogleCode
 * [OUTPUT]: TranslationCacheKey、TranslationResultCache（线程安全 64 条目 LRU 内存缓存）
 * [POS]: 多服务并发翻译与源语言/目标语言往返切换的纯内存缓存，避免同一段 OCR 原文在切换语种或重开服务时重复请求网络。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Security.Cryptography;
using System.Text;

namespace Rockshot.Core.Translate;

public readonly record struct TranslationCacheKey(string TextHash, string EngineKey, string SourceCode, string TargetCode);

public sealed class TranslationResultCache
{
    public const int DefaultCapacity = 64;

    private readonly int capacity;
    private readonly object sync = new();
    private readonly Dictionary<TranslationCacheKey, LinkedListNode<(TranslationCacheKey Key, string Value)>> index = [];
    private readonly LinkedList<(TranslationCacheKey Key, string Value)> order = new();

    public TranslationResultCache(int capacity = DefaultCapacity)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        this.capacity = capacity;
    }

    public int Capacity => capacity;

    public int Count
    {
        get
        {
            lock (sync) return index.Count;
        }
    }

    public static TranslationCacheKey MakeKey(string text, string engineKey, string? sourceCode, string targetCode)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text ?? string.Empty)));
        var normalizedEngine = (engineKey ?? string.Empty).Trim().ToLowerInvariant();
        var normalizedSource = string.IsNullOrWhiteSpace(sourceCode) || sourceCode.Trim().Equals("auto", StringComparison.OrdinalIgnoreCase)
            ? "auto"
            : TranslationText.GoogleCode(sourceCode).ToLowerInvariant();
        var normalizedTarget = TranslationText.GoogleCode(targetCode ?? string.Empty).ToLowerInvariant();
        return new TranslationCacheKey(hash, normalizedEngine, normalizedSource, normalizedTarget);
    }

    public bool TryGet(string text, string engineKey, string? sourceCode, string targetCode, out string translation)
    {
        var key = MakeKey(text, engineKey, sourceCode, targetCode);
        lock (sync)
        {
            if (!index.TryGetValue(key, out var node))
            {
                translation = string.Empty;
                return false;
            }
            if (node != order.First)
            {
                order.Remove(node);
                order.AddFirst(node);
            }
            translation = node.Value.Value;
            return true;
        }
    }

    public void Set(string text, string engineKey, string? sourceCode, string targetCode, string translation)
    {
        if (string.IsNullOrEmpty(text) || string.IsNullOrWhiteSpace(translation)) return;
        var key = MakeKey(text, engineKey, sourceCode, targetCode);
        lock (sync)
        {
            if (index.TryGetValue(key, out var existing))
            {
                existing.Value = (key, translation);
                if (existing != order.First)
                {
                    order.Remove(existing);
                    order.AddFirst(existing);
                }
                return;
            }
            if (index.Count >= capacity && order.Last is { } oldest)
            {
                index.Remove(oldest.Value.Key);
                order.RemoveLast();
            }
            var added = order.AddFirst((key, translation));
            index[key] = added;
        }
    }

    public void Clear()
    {
        lock (sync)
        {
            index.Clear();
            order.Clear();
        }
    }
}
