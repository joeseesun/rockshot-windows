/**
 * [INPUT]: 依赖 Clips/ClipboardSnapshot 的 ClipRepresentation、System.Text.Json
 * [OUTPUT]: PayloadStore（按条去重写入、读回、缩略图路径、磁盘占用统计、删除、清理孤儿目录）
 * [POS]: 剪贴资料库的磁盘层。每条一个目录 <uuid>/：manifest.json + N.bin / image.png + thumb.png。
 *        PNG 表示与预览原图内容相同时共用同一个 image.png 文件，消除双倍原图落盘。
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

    /// <summary>写入全部表示；PNG 表示与 imagePng 一致时直接共用 image.png，避免存双份原图。</summary>
    public void Write(Guid id, IReadOnlyList<ClipRepresentation> representations, byte[]? imagePng, byte[]? thumbnailPng)
    {
        var dir = DirectoryOf(id);
        Directory.CreateDirectory(dir);
        var manifest = new List<ManifestEntry>();
        var sharedImageWritten = false;
        for (var i = 0; i < representations.Count; i++)
        {
            var rep = representations[i];
            if (!sharedImageWritten
                && string.Equals(rep.Format, "PNG", StringComparison.OrdinalIgnoreCase)
                && imagePng is { Length: > 0 }
                && (ReferenceEquals(rep.Data, imagePng) || rep.Data.AsSpan().SequenceEqual(imagePng)))
            {
                File.WriteAllBytes(ImagePath(id), imagePng);
                manifest.Add(new ManifestEntry(rep.Format, "image.png"));
                sharedImageWritten = true;
                continue;
            }
            var file = $"{i}.bin";
            File.WriteAllBytes(Path.Combine(dir, file), rep.Data);
            manifest.Add(new ManifestEntry(rep.Format, file));
        }
        File.WriteAllText(Path.Combine(dir, "manifest.json"), JsonSerializer.Serialize(manifest));
        if (!sharedImageWritten && imagePng is { Length: > 0 }) File.WriteAllBytes(ImagePath(id), imagePng);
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

    /// <summary>统计剪贴载荷目录总字节数。</summary>
    public long DiskUsageBytes()
    {
        if (!Directory.Exists(root)) return 0;
        long total = 0;
        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            try { total += new FileInfo(file).Length; }
            catch (IOException) { }
        }
        return total;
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
