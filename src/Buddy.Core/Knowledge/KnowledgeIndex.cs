using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using Buddy.Core.Common;
using Buddy.Core.Memory;
using Microsoft.Data.Sqlite;

namespace Buddy.Core.Knowledge;

public sealed record KnowledgeStats(string? Folder, int Files, long TextBytes, long CapBytes, int Skipped, bool CapReached, DateTimeOffset? LastIndexed);

public sealed record KnowledgeHit(string File, string Excerpt);

public sealed record IndexResult(int Added, int Updated, int Removed, int Unchanged, int Skipped, bool CapReached, long TextBytes);

/// <summary>
/// Local, bounded full-text index of ONE folder the user chose (SQLite FTS5, no embeddings, nothing leaves the PC
/// except excerpts returned for a question). Restrictions: only allow-listed text formats, files ≤ 5 MB, no hidden,
/// build or dependency folders, sensitive file names skipped, secret-looking strings redacted, and a hard cap on the
/// amount of text stored.
/// </summary>
public sealed partial class KnowledgeIndex : IDisposable
{
    public const long MaxFileBytes = 5 * 1024 * 1024;
    private const int ChunkChars = 1200;
    private const int MaxFiles = 20000;

    private static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".markdown", ".rst", ".csv", ".tsv", ".json", ".xml", ".yaml", ".yml", ".toml", ".ini", ".log",
        ".html", ".htm", ".docx", ".cs", ".py", ".js", ".ts", ".tsx", ".jsx", ".java", ".kt", ".c", ".h", ".cpp", ".hpp",
        ".go", ".rs", ".rb", ".php", ".swift", ".sql", ".css", ".scss", ".sh", ".ps1", ".bat", ".xaml", ".vue", ".svelte",
    };

    private static readonly HashSet<string> SkippedDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".svn", ".hg", "node_modules", "bin", "obj", ".vs", ".idea", ".vscode", "__pycache__", "venv", ".venv",
        "dist", "build", "target", "packages", ".gradle", ".next", ".cache",
    };

    [GeneratedRegex(@"(^\.env(\..*)?$|\.(pem|key|pfx|p12|kdbx|keystore|jks|ppk|ovpn)$|^id_(rsa|dsa|ecdsa|ed25519)|credential|secret|password|passwd|\.netrc$|\.npmrc$|\.pypirc$)", RegexOptions.IgnoreCase)]
    private static partial Regex SensitiveFileName();

    private readonly object _gate = new();
    private readonly SqliteConnection _db;

    public KnowledgeIndex(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        _db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        _db.Open();
        Exec("PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL; PRAGMA secure_delete=ON; PRAGMA cache_size=-512;");
        Exec("""
             CREATE TABLE IF NOT EXISTS meta(key TEXT PRIMARY KEY, value TEXT);
             CREATE TABLE IF NOT EXISTS files(path TEXT PRIMARY KEY, size INTEGER NOT NULL, mtime INTEGER NOT NULL, bytes INTEGER NOT NULL, indexed_at INTEGER NOT NULL);
             CREATE VIRTUAL TABLE IF NOT EXISTS chunks USING fts5(path UNINDEXED, ordinal UNINDEXED, text, tokenize='porter unicode61');
             """);
    }

    public bool HasContent { get { lock (_gate) return Convert.ToInt64(Scalar("SELECT COUNT(*) FROM files")) > 0; } }

    /// <summary>Incrementally (re)indexes <paramref name="folder"/>. Changing the folder clears the old index first.</summary>
    public IndexResult Index(string folder, long capBytes, CancellationToken ct = default, IProgress<string>? progress = null)
    {
        if (!Directory.Exists(folder)) throw new DirectoryNotFoundException(folder);
        folder = Path.GetFullPath(folder);
        lock (_gate)
        {
            if (!string.Equals(Meta("folder"), folder, StringComparison.OrdinalIgnoreCase)) ClearLocked();
            SetMeta("folder", folder);
        }

        var onDisk = EnumerateFiles(folder, out int skipped).Take(MaxFiles).ToList();
        var present = new HashSet<string>(onDisk.Select(f => f.FullName), StringComparer.OrdinalIgnoreCase);
        int added = 0, updated = 0, removed = 0, unchanged = 0;
        bool capReached = false;

        lock (_gate)
        {
            var known = new Dictionary<string, (long Size, long Mtime, long Bytes)>(StringComparer.OrdinalIgnoreCase);
            using (var cmd = Command("SELECT path, size, mtime, bytes FROM files"))
            using (var r = cmd.ExecuteReader())
                while (r.Read()) known[r.GetString(0)] = (r.GetInt64(1), r.GetInt64(2), r.GetInt64(3));

            foreach (var gone in known.Keys.Where(p => !present.Contains(p)).ToList())
            {
                RemoveFile(gone);
                known.Remove(gone);
                removed++;
            }

            long total = known.Values.Sum(v => v.Bytes);
            foreach (var file in onDisk)
            {
                ct.ThrowIfCancellationRequested();
                long mtime = file.LastWriteTimeUtc.Ticks;
                if (known.TryGetValue(file.FullName, out var k) && k.Size == file.Length && k.Mtime == mtime) { unchanged++; continue; }

                string? text;
                try { text = Extract(file); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or XmlException)
                {
                    skipped++;
                    continue;
                }
                if (string.IsNullOrWhiteSpace(text)) { skipped++; continue; }
                text = SecretDetector.Redact(text);
                long bytes = Encoding.UTF8.GetByteCount(text);
                long oldBytes = known.TryGetValue(file.FullName, out var old) ? old.Bytes : 0;
                if (total - oldBytes + bytes > capBytes) { capReached = true; skipped++; continue; }

                using var tx = _db.BeginTransaction();
                Exec("DELETE FROM chunks WHERE path = $p", tx, ("$p", file.FullName));
                int ordinal = 0;
                foreach (var chunk in Chunk(text))
                    Exec("INSERT INTO chunks(path, ordinal, text) VALUES ($p, $o, $t)", tx, ("$p", file.FullName), ("$o", ordinal++), ("$t", chunk));
                Exec("""
                     INSERT INTO files(path, size, mtime, bytes, indexed_at) VALUES ($p, $s, $m, $b, $now)
                     ON CONFLICT(path) DO UPDATE SET size = excluded.size, mtime = excluded.mtime, bytes = excluded.bytes, indexed_at = excluded.indexed_at
                     """, tx, ("$p", file.FullName), ("$s", file.Length), ("$m", mtime), ("$b", bytes), ("$now", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
                tx.Commit();
                total += bytes - oldBytes;
                if (oldBytes > 0) updated++; else added++;
                if ((added + updated) % 25 == 0) progress?.Report($"Indexed {added + updated} file(s)…");
            }
            SetMeta("last_indexed", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString());
            SetMeta("skipped", skipped.ToString());
            SetMeta("cap_reached", capReached ? "1" : "0");
            SetMeta("cap_bytes", capBytes.ToString());
            Exec("INSERT INTO chunks(chunks) VALUES ('optimize');");
            Log.Info($"Knowledge index: +{added} ~{updated} -{removed} ={unchanged} skipped {skipped}, {total / 1024} KB text{(capReached ? ", cap reached" : "")}");
            return new IndexResult(added, updated, removed, unchanged, skipped, capReached, total);
        }
    }

    /// <summary>Best excerpts for a question, bounded by count and characters.</summary>
    public IReadOnlyList<KnowledgeHit> Search(string query, int limit = 5, int charBudget = 1800)
    {
        var match = MemoryStore.BuildMatch(query);
        if (match is null) return [];
        var hits = new List<KnowledgeHit>();
        lock (_gate)
        {
            using var cmd = Command("""
                SELECT path, snippet(chunks, 2, '', '', ' … ', 48) FROM chunks
                WHERE chunks MATCH $q ORDER BY bm25(chunks) LIMIT $lim
                """, null, ("$q", match), ("$lim", limit * 2));
            using var r = cmd.ExecuteReader();
            int used = 0;
            var root = Meta("folder") ?? "";
            while (r.Read() && hits.Count < limit)
            {
                var excerpt = Regex.Replace(r.GetString(1), @"\s+", " ").Trim();
                if (used + excerpt.Length > charBudget) break;
                used += excerpt.Length;
                hits.Add(new KnowledgeHit(Path.GetRelativePath(root, r.GetString(0)), excerpt));
            }
        }
        return hits;
    }

    public KnowledgeStats Stats()
    {
        lock (_gate)
        {
            long files = Convert.ToInt64(Scalar("SELECT COUNT(*) FROM files"));
            long bytes = Convert.ToInt64(Scalar("SELECT COALESCE(SUM(bytes), 0) FROM files"));
            DateTimeOffset? last = long.TryParse(Meta("last_indexed"), out var ms) ? DateTimeOffset.FromUnixTimeMilliseconds(ms) : null;
            return new KnowledgeStats(Meta("folder"), (int)files, bytes, long.TryParse(Meta("cap_bytes"), out var cap) ? cap : 0,
                int.TryParse(Meta("skipped"), out var s) ? s : 0, Meta("cap_reached") == "1", last);
        }
    }

    public void Clear()
    {
        lock (_gate) ClearLocked();
    }

    private void ClearLocked()
    {
        Exec("DELETE FROM chunks; DELETE FROM files; DELETE FROM meta;");
        Exec("VACUUM;");
    }

    // ---------------- files and text ----------------

    private static IEnumerable<FileInfo> EnumerateFiles(string root, out int skipped)
    {
        var result = new List<FileInfo>();
        int skip = 0;
        var stack = new Stack<DirectoryInfo>();
        stack.Push(new DirectoryInfo(root));
        while (stack.Count > 0 && result.Count < MaxFiles)
        {
            var dir = stack.Pop();
            IEnumerable<FileSystemInfo> entries;
            try { entries = dir.EnumerateFileSystemInfos(); }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException) { skip++; continue; }
            foreach (var entry in entries)
            {
                if ((entry.Attributes & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint)) != 0) continue;
                if (entry is DirectoryInfo sub)
                {
                    if (!SkippedDirectories.Contains(sub.Name)) stack.Push(sub);
                    continue;
                }
                if (entry is not FileInfo file) continue;
                if (!TextExtensions.Contains(file.Extension) || file.Length == 0) continue;
                if (file.Length > MaxFileBytes || SensitiveFileName().IsMatch(file.Name)) { skip++; continue; }
                result.Add(file);
            }
        }
        skipped = skip;
        return result;
    }

    internal static string? Extract(FileInfo file)
    {
        var ext = file.Extension.ToLowerInvariant();
        if (ext == ".docx") return ExtractDocx(file.FullName);
        var text = File.ReadAllText(file.FullName);
        if (text.Contains('\0')) return null; // binary disguised as text
        if (ext is ".html" or ".htm")
        {
            text = Regex.Replace(text, @"<(script|style)[^>]*>.*?</\1>", " ", RegexOptions.Singleline | RegexOptions.IgnoreCase);
            text = WebUtility.HtmlDecode(Regex.Replace(text, "<[^>]+>", " "));
        }
        return text;
    }

    private static string ExtractDocx(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        var entry = zip.GetEntry("word/document.xml") ?? throw new InvalidDataException("not a Word document");
        using var stream = entry.Open();
        using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        var sb = new StringBuilder();
        while (reader.Read())
        {
            if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "t") sb.Append(reader.ReadElementContentAsString());
            else if (reader.NodeType == XmlNodeType.EndElement && reader.LocalName == "p") sb.Append('\n');
            else if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "tab") sb.Append('\t');
        }
        return sb.ToString();
    }

    internal static IEnumerable<string> Chunk(string text)
    {
        var paragraphs = Regex.Split(text.Replace("\r\n", "\n"), @"\n\s*\n");
        var current = new StringBuilder();
        foreach (var raw in paragraphs)
        {
            var p = raw.Trim();
            if (p.Length == 0) continue;
            for (int start = 0; start < p.Length; start += ChunkChars)
            {
                var piece = p.Substring(start, Math.Min(ChunkChars, p.Length - start));
                if (current.Length + piece.Length > ChunkChars && current.Length > 0)
                {
                    yield return current.ToString();
                    current.Clear();
                }
                current.Append(piece).Append("\n\n");
            }
        }
        if (current.Length > 0) yield return current.ToString();
    }

    // ---------------- sql helpers ----------------

    private void RemoveFile(string path)
    {
        Exec("DELETE FROM chunks WHERE path = $p", null, ("$p", path));
        Exec("DELETE FROM files WHERE path = $p", null, ("$p", path));
    }

    private string? Meta(string key) => Scalar("SELECT value FROM meta WHERE key = $k", ("$k", key)) as string;

    private void SetMeta(string key, string value) =>
        Exec("INSERT INTO meta(key, value) VALUES ($k, $v) ON CONFLICT(key) DO UPDATE SET value = excluded.value", null, ("$k", key), ("$v", value));

    private SqliteCommand Command(string sql, SqliteTransaction? tx = null, params (string, object?)[] args)
    {
        var cmd = _db.CreateCommand();
        cmd.CommandText = sql;
        cmd.Transaction = tx;
        foreach (var (n, v) in args) cmd.Parameters.AddWithValue(n, v ?? DBNull.Value);
        return cmd;
    }

    private void Exec(string sql, SqliteTransaction? tx = null, params (string, object?)[] args)
    {
        using var cmd = Command(sql, tx, args);
        cmd.ExecuteNonQuery();
    }

    private object? Scalar(string sql, params (string, object?)[] args)
    {
        using var cmd = Command(sql, null, args);
        var v = cmd.ExecuteScalar();
        return v is DBNull ? null : v;
    }

    public void Dispose()
    {
        lock (_gate) _db.Dispose();
    }
}
