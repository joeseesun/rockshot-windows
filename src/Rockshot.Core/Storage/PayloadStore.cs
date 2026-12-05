/**
 * [INPUT]: 依赖 Clips/ClipboardSnapshot 的 ClipRepresentation、System.Text.Json
 * [OUTPUT]: PayloadStore（按条写入、读回、缩略图路径、删除、清理孤儿目录）
 * [POS]: 剪贴资料库的磁盘层。每条一个目录 <uuid>/：manifest.json + 0.bin… + thumb.png。
 *        数据库只存索引字段，回写剪贴板时从这里原样读回全部表示。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Text.Json;
using Rockshot.Core.Clips;

namespace Rockshot.Core.Storage;

public sealed class PayloadStore
{
    private sealed record ManifestEntry(string Format, string File);

    private readonly string root;

    public PayloadStore(string root)
    {
        this.root = root;
        Directory.CreateDirectory(root);
    }

    public string DirectoryOf(Guid id) => Path.Combine(root, id.ToString("D"));
    public string ThumbnailPath(Guid id) => Path.Combine(DirectoryOf(id), "thumb.png");
    public string ImagePath(Guid id) => Path.Combine(DirectoryOf(id), "image.png");

    /// <summary>写入全部表示；有图片时另存 image.png 供预览与标注直接打开。</summary>
    public void Write(Guid id, IReadOnlyList<ClipRepresentation> representations, byte[]? imagePng, byte[]? thumbnailPng)
    {
        var dir = DirectoryOf(id);
        Directory.CreateDirectory(dir);
        var manifest = new List<ManifestEntry>();
        for (var i = 0; i < representations.Count; i++)
        {
            var file = $"{i}.bin";
            File.WriteAllBytes(Path.Combine(dir, file), representations[i].Data);
            manifest.Add(new ManifestEntry(representations[i].Format, file));
        }
        File.WriteAllText(Path.Combine(dir, "manifest.json"), JsonSerializer.Serialize(manifest));
        if (imagePng is { Length: > 0 }) File.WriteAllBytes(ImagePath(id), imagePng);
        if (thumbnailPng is { Length: > 0 }) File.WriteAllBytes(ThumbnailPath(id), thumbnailPng);
    }

    public IReadOnlyList<ClipRepresentation> Read(Guid id)
    {
        var dir = DirectoryOf(id);
        var manifestPath = Path.Combine(dir, "manifest.json");
        if (!File.Exists(manifestPath)) return [];
        var manifest = JsonSerializer.Deserialize<List<ManifestEntry>>(File.ReadAllText(manifestPath)) ?? [];
        return manifest
            .Where(e => File.Exists(Path.Combine(dir, e.File)))
            .Select(e => new ClipRepresentation(e.Format, File.ReadAllBytes(Path.Combine(dir, e.File))))
            .ToList();
    }

    public void Delete(Guid id)
    {
        var dir = DirectoryOf(id);
        if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
    }

    /// <summary>删除数据库里已不存在的条目目录。</summary>
    public int RemoveOrphans(IReadOnlySet<Guid> liveIds)
    {
        var removed = 0;
        foreach (var dir in Directory.EnumerateDirectories(root))
        {
            if (Guid.TryParse(Path.GetFileName(dir), out var id) && !liveIds.Contains(id))
            {
                Directory.Delete(dir, recursive: true);
                removed++;
            }
        }
        return removed;
    }
}
