/**
 * [INPUT]: 依赖 Microsoft.Data.Sqlite；依赖 Clips/ClipRecord、Clips/ClipFeed 的 CaptureRecord
 * [OUTPUT]: LibraryStore（clipRecord / captureHistory / captureFavorite / captureText / captureTag 五表的读写、去重、保留清理、Changed 事件）
 * [POS]: 资料库唯一的数据库入口。剪贴历史与截图历史分表存储、各自保留，
 *        由 App 层 ClipLibrary 合成 feed。表结构见 macOS 仓库 docs/spec/CROSS_PLATFORM.md 第 3 节。
 *        单连接加锁：写入频率低（每次复制或截图一次），换取实现简单。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using Microsoft.Data.Sqlite;
using Rockshot.Core.Clips;

namespace Rockshot.Core.Storage;

public sealed class LibraryStore : IDisposable
{
    private const int SchemaVersion = 2;
    private readonly SqliteConnection db;
    private readonly Lock gate = new();

    /// <summary>任何写入之后触发。订阅方自行切回界面线程。</summary>
    public event Action? Changed;

    public LibraryStore(string databaseFile)
    {
        db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = databaseFile, Pooling = false }.ToString());
        db.Open();
        Exec("PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL; PRAGMA temp_store=MEMORY; PRAGMA busy_timeout=3000;");
        Migrate();
    }

    public void Dispose() => db.Dispose();

    // ============================================================
    // MARK: - Schema
    // ============================================================

    private void Migrate()
    {
        var version = Convert.ToInt32(Scalar("PRAGMA user_version"));
        if (version >= SchemaVersion) return;
        if (version < 1)
        {
            Exec("""
                CREATE TABLE IF NOT EXISTS clipRecord (
                  id TEXT PRIMARY KEY, kind TEXT NOT NULL, title TEXT NOT NULL, plainText TEXT, ocrText TEXT,
                  contentHash TEXT NOT NULL, sourceAppId TEXT, sourceAppName TEXT,
                  createdAt INTEGER NOT NULL, lastUsedAt INTEGER NOT NULL, useCount INTEGER NOT NULL DEFAULT 0,
                  isFavorite INTEGER NOT NULL DEFAULT 0, tagsStorage TEXT NOT NULL DEFAULT '',
                  byteSize INTEGER NOT NULL DEFAULT 0, imageWidth INTEGER, imageHeight INTEGER, filePaths TEXT);
                CREATE UNIQUE INDEX IF NOT EXISTS clipRecord_hash ON clipRecord(contentHash);
                CREATE INDEX IF NOT EXISTS clipRecord_created ON clipRecord(createdAt);
                CREATE TABLE IF NOT EXISTS captureHistory (
                  id TEXT PRIMARY KEY, filePath TEXT NOT NULL, captureType TEXT NOT NULL, capturedAt INTEGER NOT NULL,
                  width INTEGER NOT NULL DEFAULT 0, height INTEGER NOT NULL DEFAULT 0, byteSize INTEGER NOT NULL DEFAULT 0,
                  isTemporary INTEGER NOT NULL DEFAULT 0);
                CREATE TABLE IF NOT EXISTS captureFavorite (captureID TEXT PRIMARY KEY);
                CREATE TABLE IF NOT EXISTS captureText (captureID TEXT PRIMARY KEY, text TEXT NOT NULL);
                """);
        }
        if (version < 2)
        {
            Exec("""
                CREATE TABLE IF NOT EXISTS captureTag (
                  captureID TEXT PRIMARY KEY,
                  tagsStorage TEXT NOT NULL DEFAULT '');
                """);
        }
        Exec($"PRAGMA user_version = {SchemaVersion}");
    }

    // ============================================================
    // MARK: - Clips
    // ============================================================

    /// <summary>
    /// 按 contentHash 去重。已存在则刷新 createdAt 与来源，返回旧记录（IsNew=false）；
    /// 否则插入新记录。
    /// </summary>
    public (ClipRecord Record, bool IsNew) UpsertClip(ClipRecord candidate)
    {
        lock (gate)
        {
            var existing = QueryClips("WHERE contentHash = $h", ("$h", candidate.ContentHash)).FirstOrDefault();
            if (existing is not null)
            {
                var refreshed = existing with
                {
                    CreatedAt = candidate.CreatedAt,
                    LastUsedAt = candidate.CreatedAt,
                    SourceAppId = candidate.SourceAppId ?? existing.SourceAppId,
                    SourceAppName = candidate.SourceAppName ?? existing.SourceAppName,
                };
                Exec("UPDATE clipRecord SET createdAt=$c, lastUsedAt=$c, sourceAppId=$sid, sourceAppName=$sn WHERE id=$id",
                    ("$c", refreshed.CreatedAt.ToUnixTimeMilliseconds()), ("$sid", refreshed.SourceAppId),
                    ("$sn", refreshed.SourceAppName), ("$id", existing.Id.ToString()));
                Notify();
                return (refreshed, false);
            }
            Exec("""
                INSERT INTO clipRecord (id, kind, title, plainText, ocrText, contentHash, sourceAppId, sourceAppName,
                  createdAt, lastUsedAt, useCount, isFavorite, tagsStorage, byteSize, imageWidth, imageHeight, filePaths)
                VALUES ($id, $kind, $title, $text, $ocr, $hash, $sid, $sn, $c, $u, $uc, $fav, $tags, $size, $w, $h, $files)
                """,
                ("$id", candidate.Id.ToString()), ("$kind", candidate.Kind.ToStorage()), ("$title", candidate.Title),
                ("$text", candidate.PlainText), ("$ocr", candidate.OcrText), ("$hash", candidate.ContentHash),
                ("$sid", candidate.SourceAppId), ("$sn", candidate.SourceAppName),
                ("$c", candidate.CreatedAt.ToUnixTimeMilliseconds()), ("$u", candidate.LastUsedAt.ToUnixTimeMilliseconds()),
                ("$uc", candidate.UseCount), ("$fav", candidate.IsFavorite ? 1 : 0), ("$tags", candidate.TagsStorage),
                ("$size", candidate.ByteSize), ("$w", candidate.ImageWidth), ("$h", candidate.ImageHeight),
                ("$files", candidate.FilePaths));
            Notify();
            return (candidate, true);
        }
    }

    public IReadOnlyList<ClipRecord> AllClips()
    {
        lock (gate) return QueryClips("ORDER BY createdAt DESC");
    }

    public ClipRecord? Clip(Guid id)
    {
        lock (gate) return QueryClips("WHERE id = $id", ("$id", id.ToString())).FirstOrDefault();
    }

    public void SetClipFavorite(Guid id, bool favorite) =>
        Mutate("UPDATE clipRecord SET isFavorite=$f WHERE id=$id", ("$f", favorite ? 1 : 0), ("$id", id.ToString()));

    public void SetClipTags(Guid id, IEnumerable<string> tags) =>
        Mutate("UPDATE clipRecord SET tagsStorage=$t WHERE id=$id", ("$t", ClipTags.Encode(tags)), ("$id", id.ToString()));

    public void SetClipOcrText(Guid id, string text) =>
        Mutate("UPDATE clipRecord SET ocrText=$t WHERE id=$id", ("$t", text), ("$id", id.ToString()));

    public void MarkClipUsed(Guid id) =>
        Mutate("UPDATE clipRecord SET lastUsedAt=$u, useCount=useCount+1 WHERE id=$id",
            ("$u", DateTimeOffset.Now.ToUnixTimeMilliseconds()), ("$id", id.ToString()));

    public void DeleteClips(IEnumerable<Guid> ids)
    {
        lock (gate)
        {
            using var tx = db.BeginTransaction();
            foreach (var id in ids) Exec("DELETE FROM clipRecord WHERE id=$id", ("$id", id.ToString()));
            tx.Commit();
            Notify();
        }
    }

    /// <summary>删除非收藏的全部剪贴。返回被删的 id，调用方清理载荷。</summary>
    public IReadOnlyList<Guid> ClearClips()
    {
        lock (gate)
        {
            var ids = QueryClips("WHERE isFavorite = 0").Select(r => r.Id).ToList();
            Exec("DELETE FROM clipRecord WHERE isFavorite = 0");
            Notify();
            return ids;
        }
    }

    /// <summary>仅清理未收藏的外部图片记录，保留全部文本、链接、代码、收藏与截图历史。</summary>
    public IReadOnlyList<Guid> ClearImageClips(bool keepFavorites = true)
    {
        lock (gate)
        {
            var where = keepFavorites ? "WHERE kind = 'image' AND isFavorite = 0" : "WHERE kind = 'image'";
            var ids = QueryClips(where).Select(r => r.Id).ToList();
            if (ids.Count == 0) return ids;
            Exec($"DELETE FROM clipRecord {where}");
            Notify();
            return ids;
        }
    }

    /// <summary>按条数、天数与磁盘总配额清理，收藏永不清理。返回被删的 id。</summary>
    public IReadOnlyList<Guid> PruneClips(int maxCount, int retentionDays, DateTimeOffset now) =>
        PruneClips(maxCount, retentionDays, maxStorageBytes: 0, now);

    /// <summary>按条数、天数与磁盘总配额（字节，0 表示不限）清理，收藏永不清理。返回被删的 id。</summary>
    public IReadOnlyList<Guid> PruneClips(int maxCount, int retentionDays, long maxStorageBytes, DateTimeOffset now)
    {
        lock (gate)
        {
            var victims = new HashSet<Guid>();
            var candidates = QueryClips("WHERE isFavorite = 0 ORDER BY createdAt DESC");
            if (retentionDays > 0)
            {
                var cutoff = now.AddDays(-retentionDays);
                foreach (var r in candidates.Where(r => r.CreatedAt < cutoff)) victims.Add(r.Id);
            }
            if (maxCount > 0)
                foreach (var r in candidates.Skip(maxCount)) victims.Add(r.Id);
            if (maxStorageBytes > 0)
            {
                long accumulated = 0;
                foreach (var r in candidates.Where(r => !victims.Contains(r.Id)))
                {
                    var size = Math.Max(0L, r.ByteSize);
                    if (accumulated + size > maxStorageBytes) victims.Add(r.Id);
                    else accumulated += size;
                }
            }
            if (victims.Count > 0)
            {
                using var tx = db.BeginTransaction();
                foreach (var id in victims) Exec("DELETE FROM clipRecord WHERE id=$id", ("$id", id.ToString()));
                tx.Commit();
                Notify();
            }
            return victims.ToList();
        }
    }

    // ============================================================
    // MARK: - Captures
    // ============================================================

    public void AddCapture(CaptureRecord record) =>
        Mutate("""
            INSERT OR REPLACE INTO captureHistory (id, filePath, captureType, capturedAt, width, height, byteSize, isTemporary)
            VALUES ($id, $p, $t, $c, $w, $h, $s, $tmp)
            """,
            ("$id", record.Id.ToString()), ("$p", record.FilePath),
            ("$t", record.CaptureType == CaptureType.Video ? "video" : "screenshot"),
            ("$c", record.CapturedAt.ToUnixTimeMilliseconds()), ("$w", record.Width), ("$h", record.Height),
            ("$s", record.ByteSize), ("$tmp", record.IsTemporary ? 1 : 0));

    public IReadOnlyList<CaptureRecord> AllCaptures()
    {
        lock (gate) return QueryCaptures("ORDER BY capturedAt DESC");
    }

    public CaptureRecord? Capture(Guid id)
    {
        lock (gate) return QueryCaptures("WHERE id=$id", ("$id", id.ToString())).FirstOrDefault();
    }

    public void UpdateCapturePath(Guid id, string newPath, bool isTemporary) =>
        Mutate("UPDATE captureHistory SET filePath=$p, isTemporary=$t WHERE id=$id",
            ("$p", newPath), ("$t", isTemporary ? 1 : 0), ("$id", id.ToString()));

    public void DeleteCaptures(IEnumerable<Guid> ids)
    {
        lock (gate)
        {
            using var tx = db.BeginTransaction();
            foreach (var id in ids)
            {
                Exec("DELETE FROM captureHistory WHERE id=$id", ("$id", id.ToString()));
                Exec("DELETE FROM captureFavorite WHERE captureID=$id", ("$id", id.ToString()));
                Exec("DELETE FROM captureText WHERE captureID=$id", ("$id", id.ToString()));
                Exec("DELETE FROM captureTag WHERE captureID=$id", ("$id", id.ToString()));
            }
            tx.Commit();
            Notify();
        }
    }

    public IReadOnlySet<Guid> FavoriteCaptureIds()
    {
        lock (gate)
        {
            using var cmd = Command("SELECT captureID FROM captureFavorite");
            using var r = cmd.ExecuteReader();
            var set = new HashSet<Guid>();
            while (r.Read()) set.Add(Guid.Parse(r.GetString(0)));
            return set;
        }
    }

    public void SetCaptureFavorite(Guid id, bool favorite) =>
        Mutate(favorite ? "INSERT OR IGNORE INTO captureFavorite (captureID) VALUES ($id)"
                        : "DELETE FROM captureFavorite WHERE captureID=$id", ("$id", id.ToString()));

    public IReadOnlyDictionary<Guid, string> CaptureTexts()
    {
        lock (gate)
        {
            using var cmd = Command("SELECT captureID, text FROM captureText");
            using var r = cmd.ExecuteReader();
            var map = new Dictionary<Guid, string>();
            while (r.Read()) map[Guid.Parse(r.GetString(0))] = r.GetString(1);
            return map;
        }
    }

    public void SetCaptureText(Guid id, string text) =>
        Mutate("INSERT OR REPLACE INTO captureText (captureID, text) VALUES ($id, $t)", ("$id", id.ToString()), ("$t", text));

    public IReadOnlyDictionary<Guid, IReadOnlyList<string>> CaptureTags()
    {
        lock (gate)
        {
            using var cmd = Command("SELECT captureID, tagsStorage FROM captureTag");
            using var r = cmd.ExecuteReader();
            var map = new Dictionary<Guid, IReadOnlyList<string>>();
            while (r.Read())
            {
                var decoded = ClipTags.Decode(r.GetString(1));
                if (decoded.Count > 0) map[Guid.Parse(r.GetString(0))] = decoded;
            }
            return map;
        }
    }

    public void SetCaptureTags(Guid id, IEnumerable<string> tags)
    {
        var encoded = ClipTags.Encode(tags);
        if (encoded.Length == 0)
            Mutate("DELETE FROM captureTag WHERE captureID=$id", ("$id", id.ToString()));
        else
            Mutate("INSERT OR REPLACE INTO captureTag (captureID, tagsStorage) VALUES ($id, $t)", ("$id", id.ToString()), ("$t", encoded));
    }

    /// <summary>按条数与天数清理截图历史，收藏不清理。返回被删记录，调用方删除临时文件。</summary>
    public IReadOnlyList<CaptureRecord> PruneCaptures(int maxCount, int retentionDays, DateTimeOffset now)
    {
        lock (gate)
        {
            var favorites = FavoriteCaptureIdsUnlocked();
            var candidates = QueryCaptures("ORDER BY capturedAt DESC").Where(c => !favorites.Contains(c.Id)).ToList();
            var victims = new Dictionary<Guid, CaptureRecord>();
            if (retentionDays > 0)
                foreach (var c in candidates.Where(c => c.CapturedAt < now.AddDays(-retentionDays))) victims[c.Id] = c;
            if (maxCount > 0)
                foreach (var c in candidates.Skip(maxCount)) victims[c.Id] = c;
            if (victims.Count > 0)
            {
                using var tx = db.BeginTransaction();
                foreach (var id in victims.Keys)
                {
                    Exec("DELETE FROM captureHistory WHERE id=$id", ("$id", id.ToString()));
                    Exec("DELETE FROM captureText WHERE captureID=$id", ("$id", id.ToString()));
                    Exec("DELETE FROM captureTag WHERE captureID=$id", ("$id", id.ToString()));
                }
                tx.Commit();
                Notify();
            }
            return victims.Values.ToList();
        }
    }

    private HashSet<Guid> FavoriteCaptureIdsUnlocked()
    {
        using var cmd = Command("SELECT captureID FROM captureFavorite");
        using var r = cmd.ExecuteReader();
        var set = new HashSet<Guid>();
        while (r.Read()) set.Add(Guid.Parse(r.GetString(0)));
        return set;
    }

    // ============================================================
    // MARK: - SQL helpers
    // ============================================================

    private List<ClipRecord> QueryClips(string tail, params (string, object?)[] args)
    {
        using var cmd = Command("SELECT id, kind, title, plainText, ocrText, contentHash, sourceAppId, sourceAppName, " +
                                "createdAt, lastUsedAt, useCount, isFavorite, tagsStorage, byteSize, imageWidth, imageHeight, filePaths " +
                                "FROM clipRecord " + tail, args);
        using var r = cmd.ExecuteReader();
        var list = new List<ClipRecord>();
        while (r.Read())
        {
            list.Add(new ClipRecord
            {
                Id = Guid.Parse(r.GetString(0)),
                Kind = ClipKindNames.FromStorage(r.GetString(1)),
                Title = r.GetString(2),
                PlainText = r.IsDBNull(3) ? null : r.GetString(3),
                OcrText = r.IsDBNull(4) ? null : r.GetString(4),
                ContentHash = r.GetString(5),
                SourceAppId = r.IsDBNull(6) ? null : r.GetString(6),
                SourceAppName = r.IsDBNull(7) ? null : r.GetString(7),
                CreatedAt = DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(8)).ToLocalTime(),
                LastUsedAt = DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(9)).ToLocalTime(),
                UseCount = r.GetInt32(10),
                IsFavorite = r.GetInt32(11) != 0,
                TagsStorage = r.GetString(12),
                ByteSize = r.GetInt64(13),
                ImageWidth = r.IsDBNull(14) ? null : r.GetInt32(14),
                ImageHeight = r.IsDBNull(15) ? null : r.GetInt32(15),
                FilePaths = r.IsDBNull(16) ? null : r.GetString(16),
            });
        }
        return list;
    }

    private List<CaptureRecord> QueryCaptures(string tail, params (string, object?)[] args)
    {
        using var cmd = Command("SELECT id, filePath, captureType, capturedAt, width, height, byteSize, isTemporary FROM captureHistory " + tail, args);
        using var r = cmd.ExecuteReader();
        var list = new List<CaptureRecord>();
        while (r.Read())
        {
            list.Add(new CaptureRecord
            {
                Id = Guid.Parse(r.GetString(0)),
                FilePath = r.GetString(1),
                CaptureType = r.GetString(2) == "video" ? CaptureType.Video : CaptureType.Screenshot,
                CapturedAt = DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(3)).ToLocalTime(),
                Width = r.GetInt32(4),
                Height = r.GetInt32(5),
                ByteSize = r.GetInt64(6),
                IsTemporary = r.GetInt32(7) != 0,
            });
        }
        return list;
    }

    private void Mutate(string sql, params (string, object?)[] args)
    {
        lock (gate)
        {
            Exec(sql, args);
            Notify();
        }
    }

    private void Notify() => Changed?.Invoke();

    private SqliteCommand Command(string sql, params (string Name, object? Value)[] args)
    {
        var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return cmd;
    }

    private void Exec(string sql, params (string, object?)[] args)
    {
        using var cmd = Command(sql, args);
        cmd.ExecuteNonQuery();
    }

    private object? Scalar(string sql)
    {
        using var cmd = Command(sql);
        return cmd.ExecuteScalar();
    }
}
