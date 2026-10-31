using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace Buddy.Core.Memory;

/// <summary>
/// SQLite persistence for the three memory layers plus optional history and usage accounting.
/// One connection, guarded by a lock; every statement is parameterized (model output never becomes SQL).
/// The file is NOT encrypted: it relies on the Windows user profile ACLs. secure_delete overwrites deleted content.
/// </summary>
public sealed partial class MemoryStore : IDisposable
{
    public const int SchemaVersion = 1;
    public const int RecentTurnLimit = 12;
    private const int HistoryLimit = 5000;

    private static readonly string[] Migrations =
    [
        // v1
        """
        CREATE TABLE profile(
            key        TEXT PRIMARY KEY,
            value      TEXT NOT NULL,
            source     TEXT NOT NULL,
            created_at INTEGER NOT NULL,
            updated_at INTEGER NOT NULL);

        CREATE TABLE facts(
            id            INTEGER PRIMARY KEY,
            subject       TEXT NOT NULL,
            fact_key      TEXT NOT NULL,
            value         TEXT NOT NULL,
            norm          TEXT NOT NULL,
            category      TEXT NOT NULL DEFAULT 'general',
            source        TEXT NOT NULL,
            status        TEXT NOT NULL DEFAULT 'active' CHECK (status IN ('active','superseded')),
            confidence    REAL NOT NULL DEFAULT 1.0,
            created_at    INTEGER NOT NULL,
            updated_at    INTEGER NOT NULL,
            expires_at    INTEGER,
            superseded_by INTEGER);
        CREATE UNIQUE INDEX ux_facts_active ON facts(subject, fact_key, norm) WHERE status = 'active';
        CREATE INDEX ix_facts_lookup ON facts(status, subject, fact_key);
        CREATE INDEX ix_facts_expiry ON facts(expires_at) WHERE expires_at IS NOT NULL;

        CREATE VIRTUAL TABLE facts_fts USING fts5(
            subject, fact_key, value, content='facts', content_rowid='id', tokenize='porter unicode61');
        CREATE TRIGGER facts_ai AFTER INSERT ON facts BEGIN
            INSERT INTO facts_fts(rowid, subject, fact_key, value) VALUES (new.id, new.subject, new.fact_key, new.value);
        END;
        CREATE TRIGGER facts_ad AFTER DELETE ON facts BEGIN
            INSERT INTO facts_fts(facts_fts, rowid, subject, fact_key, value) VALUES ('delete', old.id, old.subject, old.fact_key, old.value);
        END;
        CREATE TRIGGER facts_au AFTER UPDATE ON facts BEGIN
            INSERT INTO facts_fts(facts_fts, rowid, subject, fact_key, value) VALUES ('delete', old.id, old.subject, old.fact_key, old.value);
            INSERT INTO facts_fts(rowid, subject, fact_key, value) VALUES (new.id, new.subject, new.fact_key, new.value);
        END;

        CREATE TABLE tombstones(
            id         INTEGER PRIMARY KEY,
            subject    TEXT NOT NULL,
            fact_key   TEXT NOT NULL,
            value_hash TEXT NOT NULL,
            deleted_at INTEGER NOT NULL);
        CREATE INDEX ix_tombstones ON tombstones(subject, fact_key, value_hash);

        CREATE TABLE recent_turns(
            id         INTEGER PRIMARY KEY,
            role       TEXT NOT NULL,
            text       TEXT NOT NULL,
            created_at INTEGER NOT NULL);

        CREATE TABLE session_summary(
            id         INTEGER PRIMARY KEY CHECK (id = 1),
            text       TEXT NOT NULL,
            updated_at INTEGER NOT NULL);

        CREATE TABLE history(
            id         INTEGER PRIMARY KEY,
            role       TEXT NOT NULL,
            text       TEXT NOT NULL,
            created_at INTEGER NOT NULL);

        CREATE TABLE usage_log(
            id              INTEGER PRIMARY KEY,
            kind            TEXT NOT NULL,
            prompt_tokens   INTEGER NOT NULL DEFAULT 0,
            response_tokens INTEGER NOT NULL DEFAULT 0,
            total_tokens    INTEGER NOT NULL DEFAULT 0,
            created_at      INTEGER NOT NULL);
        CREATE INDEX ix_usage ON usage_log(created_at);
        """,
    ];

    private readonly object _gate = new();
    private readonly SqliteConnection _db;
    private readonly Func<DateTimeOffset> _clock;

    public MemoryStore(string path, Func<DateTimeOffset>? clock = null)
    {
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        _db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        _db.Open();
        Exec("PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL; PRAGMA secure_delete=ON; PRAGMA cache_size=-512; PRAGMA temp_store=MEMORY;");
        Migrate();
        PurgeExpired();
    }

    public string DatabasePath => _db.DataSource;

    private long Now => _clock().ToUnixTimeMilliseconds();

    // ---------- schema ----------

    private void Migrate()
    {
        var version = Convert.ToInt32(Scalar("PRAGMA user_version"));
        if (version > Migrations.Length)
            throw new InvalidOperationException($"memory.db schema v{version} is newer than this app supports (v{Migrations.Length}).");
        for (int v = version; v < Migrations.Length; v++)
        {
            using var tx = _db.BeginTransaction();
            Exec(Migrations[v], tx);
            Exec($"PRAGMA user_version = {v + 1}", tx);
            tx.Commit();
        }
    }

    public int GetSchemaVersion() { lock (_gate) return Convert.ToInt32(Scalar("PRAGMA user_version")); }

    public string IntegrityCheck() { lock (_gate) return Convert.ToString(Scalar("PRAGMA integrity_check")) ?? "unknown"; }

    // ---------- profile ----------

    public IReadOnlyDictionary<string, ProfileEntry> GetProfile()
    {
        lock (_gate)
        {
            var result = new Dictionary<string, ProfileEntry>();
            using var cmd = Command("SELECT key, value, source, updated_at FROM profile");
            using var r = cmd.ExecuteReader();
            while (r.Read())
                result[r.GetString(0)] = new ProfileEntry(r.GetString(0), r.GetString(1), r.GetString(2), FromMs(r.GetInt64(3)));
            return result;
        }
    }

    public string? GetProfileValue(string key)
    {
        lock (_gate) return Scalar("SELECT value FROM profile WHERE key = $k", ("$k", key)) as string;
    }

    public ProfileWriteResult SetProfile(string key, string value, string source)
    {
        lock (_gate)
        {
            var old = Scalar("SELECT value FROM profile WHERE key = $k", ("$k", key)) as string;
            if (old is not null && MemoryText.NormalizeValue(old) == MemoryText.NormalizeValue(value) && old == value)
                return new ProfileWriteResult(WriteOutcome.Unchanged, old);
            Exec("""
                 INSERT INTO profile(key, value, source, created_at, updated_at) VALUES ($k, $v, $s, $now, $now)
                 ON CONFLICT(key) DO UPDATE SET value = excluded.value, source = excluded.source, updated_at = excluded.updated_at
                 """, null, ("$k", key), ("$v", value), ("$s", source), ("$now", Now));
            return new ProfileWriteResult(old is null ? WriteOutcome.Created : WriteOutcome.Updated, old);
        }
    }

    public ProfileEntry? DeleteProfile(string key)
    {
        lock (_gate)
        {
            using var tx = _db.BeginTransaction();
            ProfileEntry? entry = null;
            using (var cmd = Command("SELECT key, value, source, updated_at FROM profile WHERE key = $k", tx, ("$k", key)))
            using (var r = cmd.ExecuteReader())
                if (r.Read()) entry = new ProfileEntry(r.GetString(0), r.GetString(1), r.GetString(2), FromMs(r.GetInt64(3)));
            if (entry is null) return null;
            Exec("DELETE FROM profile WHERE key = $k", tx, ("$k", key));
            AddTombstone(Subjects.User, key, entry.Value, tx);
            tx.Commit();
            return entry;
        }
    }

    // ---------- long-term facts ----------

    public FactWriteResult UpsertFact(FactInput input)
    {
        var norm = MemoryText.NormalizeValue(input.Value);
        bool multi = MemoryText.MultiValuedKeys.Contains(input.Key);
        lock (_gate)
        {
            using var tx = _db.BeginTransaction();
            var existing = Scalar("SELECT id FROM facts WHERE subject = $s AND fact_key = $k AND norm = $n AND status = 'active'", tx,
                ("$s", input.Subject), ("$k", input.Key), ("$n", norm));
            if (existing is long existingId)
            {
                // Same fact again: refresh instead of duplicating. Keep the stronger confidence and the latest wording.
                Exec("""
                     UPDATE facts SET value = $v, updated_at = $now, confidence = MAX(confidence, $c),
                         expires_at = CASE WHEN $e IS NULL THEN NULL ELSE MAX(COALESCE(expires_at, 0), $e) END
                     WHERE id = $id
                     """, tx, ("$v", input.Value), ("$now", Now), ("$c", input.Confidence), ("$e", ToMs(input.ExpiresAt)), ("$id", existingId));
                tx.Commit();
                return new FactWriteResult(WriteOutcome.Unchanged, existingId, []);
            }

            var superseded = new List<long>();
            if (!multi)
            {
                using var find = Command("SELECT id FROM facts WHERE subject = $s AND fact_key = $k AND status = 'active'", tx,
                    ("$s", input.Subject), ("$k", input.Key));
                using var r = find.ExecuteReader();
                while (r.Read()) superseded.Add(r.GetInt64(0));
            }

            var id = Convert.ToInt64(Scalar("""
                INSERT INTO facts(subject, fact_key, value, norm, category, source, status, confidence, created_at, updated_at, expires_at)
                VALUES ($s, $k, $v, $n, $cat, $src, 'active', $c, $now, $now, $e);
                SELECT last_insert_rowid();
                """, tx, ("$s", input.Subject), ("$k", input.Key), ("$v", input.Value), ("$n", norm), ("$cat", input.Category),
                ("$src", input.Source), ("$c", input.Confidence), ("$now", Now), ("$e", ToMs(input.ExpiresAt))));

            foreach (var old in superseded)
                Exec("UPDATE facts SET status = 'superseded', superseded_by = $new, updated_at = $now WHERE id = $id", tx,
                    ("$new", id), ("$now", Now), ("$id", old));
            tx.Commit();
            return new FactWriteResult(superseded.Count > 0 ? WriteOutcome.Updated : WriteOutcome.Created, id, superseded);
        }
    }

    public bool UpdateFactValue(long id, string value, string source)
    {
        lock (_gate)
        {
            var norm = MemoryText.NormalizeValue(value);
            try
            {
                return Exec("UPDATE facts SET value = $v, norm = $n, source = $s, updated_at = $now WHERE id = $id AND status = 'active'", null,
                    ("$v", value), ("$n", norm), ("$s", source), ("$now", Now), ("$id", id)) > 0;
            }
            catch (SqliteException ex) when (ex.SqliteErrorCode == 19) // constraint: identical active fact exists
            {
                return false;
            }
        }
    }

    public MemoryFact? GetFact(long id)
    {
        lock (_gate) return QueryFacts("SELECT * FROM facts WHERE id = $id", ("$id", id)).FirstOrDefault();
    }

    public IReadOnlyList<MemoryFact> ListFacts(bool includeSuperseded = false, int limit = 500)
    {
        lock (_gate)
        {
            var sql = includeSuperseded
                ? "SELECT * FROM facts WHERE (expires_at IS NULL OR expires_at > $now) ORDER BY status, updated_at DESC LIMIT $lim"
                : "SELECT * FROM facts WHERE status = 'active' AND (expires_at IS NULL OR expires_at > $now) ORDER BY updated_at DESC LIMIT $lim";
            return QueryFacts(sql, ("$now", Now), ("$lim", limit));
        }
    }

    public IReadOnlyList<MemoryFact> FindFacts(string subject, string key, bool includeSuperseded = false)
    {
        lock (_gate)
        {
            return QueryFacts(includeSuperseded
                    ? "SELECT * FROM facts WHERE subject = $s AND fact_key = $k ORDER BY updated_at DESC"
                    : "SELECT * FROM facts WHERE subject = $s AND fact_key = $k AND status = 'active' AND (expires_at IS NULL OR expires_at > $now) ORDER BY updated_at DESC",
                ("$s", subject), ("$k", key), ("$now", Now));
        }
    }

    public int CountActiveFacts() { lock (_gate) return Convert.ToInt32(Scalar("SELECT COUNT(*) FROM facts WHERE status = 'active'")); }

    /// <summary>Full-text search over active, unexpired facts, best matches first.</summary>
    public IReadOnlyList<MemoryFact> SearchFacts(string query, int limit, bool includeSuperseded = false)
    {
        var match = BuildMatch(query);
        if (match is null) return [];
        lock (_gate)
        {
            return QueryFacts($"""
                SELECT f.* FROM facts_fts JOIN facts f ON f.id = facts_fts.rowid
                WHERE facts_fts MATCH $q {(includeSuperseded ? "" : "AND f.status = 'active'")}
                  AND (f.expires_at IS NULL OR f.expires_at > $now)
                ORDER BY bm25(facts_fts) LIMIT $lim
                """, ("$q", match), ("$now", Now), ("$lim", limit));
        }
    }

    /// <summary>Hard-deletes facts (active or superseded) and records tombstones so they are not re-extracted.</summary>
    public IReadOnlyList<MemoryFact> DeleteFacts(IEnumerable<long> ids)
    {
        var deleted = new List<MemoryFact>();
        lock (_gate)
        {
            using var tx = _db.BeginTransaction();
            foreach (var id in ids.Distinct())
            {
                var fact = QueryFacts("SELECT * FROM facts WHERE id = $id", tx, ("$id", id)).FirstOrDefault();
                if (fact is null) continue;
                Exec("DELETE FROM facts WHERE id = $id", tx, ("$id", id));
                AddTombstone(fact.Subject, fact.Key, fact.Value, tx);
                deleted.Add(fact);
            }
            tx.Commit();
        }
        return deleted;
    }

    public int PurgeExpired()
    {
        lock (_gate) return Exec("DELETE FROM facts WHERE expires_at IS NOT NULL AND expires_at <= $now", null, ("$now", Now));
    }

    // ---------- tombstones ----------

    public bool IsTombstoned(string subject, string key, string value)
    {
        lock (_gate)
            return Scalar("SELECT 1 FROM tombstones WHERE subject = $s AND fact_key = $k AND value_hash = $h LIMIT 1",
                ("$s", subject), ("$k", key), ("$h", MemoryText.Hash(value))) is not null;
    }

    public DateTimeOffset? LastDeletionTime()
    {
        lock (_gate) return Scalar("SELECT MAX(deleted_at) FROM tombstones") is long ms ? FromMs(ms) : null;
    }

    public void ClearTombstone(string subject, string key, string value)
    {
        lock (_gate)
            Exec("DELETE FROM tombstones WHERE subject = $s AND fact_key = $k AND value_hash = $h", null,
                ("$s", subject), ("$k", key), ("$h", MemoryText.Hash(value)));
    }

    private void AddTombstone(string subject, string key, string value, SqliteTransaction tx) =>
        Exec("INSERT INTO tombstones(subject, fact_key, value_hash, deleted_at) VALUES ($s, $k, $h, $now)", tx,
            ("$s", subject), ("$k", key), ("$h", MemoryText.Hash(value)), ("$now", Now));

    // ---------- short-term context ----------

    public void AddTurn(string role, string text)
    {
        lock (_gate)
        {
            using var tx = _db.BeginTransaction();
            Exec("INSERT INTO recent_turns(role, text, created_at) VALUES ($r, $t, $now)", tx, ("$r", role), ("$t", text), ("$now", Now));
            Exec($"DELETE FROM recent_turns WHERE id NOT IN (SELECT id FROM recent_turns ORDER BY id DESC LIMIT {RecentTurnLimit})", tx);
            tx.Commit();
        }
    }

    public IReadOnlyList<RecentTurn> GetRecentTurns()
    {
        lock (_gate)
        {
            var list = new List<RecentTurn>();
            using var cmd = Command("SELECT role, text, created_at FROM recent_turns ORDER BY id");
            using var r = cmd.ExecuteReader();
            while (r.Read()) list.Add(new RecentTurn(r.GetString(0), r.GetString(1), FromMs(r.GetInt64(2))));
            return list;
        }
    }

    public int PurgeTurnsMatching(IReadOnlyCollection<string> terms) => PurgeMatching("recent_turns", terms);
    public int PurgeHistoryMatching(IReadOnlyCollection<string> terms) => PurgeMatching("history", terms);

    public void ClearTurns() { lock (_gate) Exec("DELETE FROM recent_turns"); }

    public string? GetSummary() { lock (_gate) return Scalar("SELECT text FROM session_summary WHERE id = 1") as string; }

    public void SetSummary(string? text)
    {
        lock (_gate)
        {
            if (string.IsNullOrWhiteSpace(text)) Exec("DELETE FROM session_summary");
            else Exec("INSERT INTO session_summary(id, text, updated_at) VALUES (1, $t, $now) ON CONFLICT(id) DO UPDATE SET text = excluded.text, updated_at = excluded.updated_at",
                null, ("$t", text), ("$now", Now));
        }
    }

    // ---------- optional raw history (off by default) ----------

    public void AddHistory(string role, string text)
    {
        lock (_gate)
        {
            Exec("INSERT INTO history(role, text, created_at) VALUES ($r, $t, $now)", null, ("$r", role), ("$t", text), ("$now", Now));
            Exec($"DELETE FROM history WHERE id <= (SELECT MAX(id) FROM history) - {HistoryLimit}");
        }
    }

    public int CountHistory() { lock (_gate) return Convert.ToInt32(Scalar("SELECT COUNT(*) FROM history")); }
    public void ClearHistory() { lock (_gate) Exec("DELETE FROM history"); }

    // ---------- usage ----------

    public void AddUsage(string kind, int prompt, int response, int total)
    {
        lock (_gate)
            Exec("INSERT INTO usage_log(kind, prompt_tokens, response_tokens, total_tokens, created_at) VALUES ($k, $p, $r, $t, $now)", null,
                ("$k", kind), ("$p", prompt), ("$r", response), ("$t", total), ("$now", Now));
    }

    public IReadOnlyDictionary<string, (long Events, long Tokens)> UsageSince(DateTimeOffset since)
    {
        lock (_gate)
        {
            var result = new Dictionary<string, (long, long)>();
            using var cmd = Command("SELECT kind, COUNT(*), COALESCE(SUM(total_tokens), 0) FROM usage_log WHERE created_at >= $since GROUP BY kind",
                ("$since", since.ToUnixTimeMilliseconds()));
            using var r = cmd.ExecuteReader();
            while (r.Read()) result[r.GetString(0)] = (r.GetInt64(1), r.GetInt64(2));
            return result;
        }
    }

    // ---------- bulk ----------

    /// <summary>Removes everything remembered about the user. Companion preferences survive unless asked.</summary>
    public void ClearAll(bool keepCompanionPreferences = true)
    {
        lock (_gate)
        {
            using (var tx = _db.BeginTransaction())
            {
                foreach (var f in QueryFacts("SELECT * FROM facts", tx)) AddTombstone(f.Subject, f.Key, f.Value, tx);
                using (var cmd = Command("SELECT key, value FROM profile", tx))
                using (var r = cmd.ExecuteReader())
                {
                    var rows = new List<(string, string)>();
                    while (r.Read()) rows.Add((r.GetString(0), r.GetString(1)));
                    r.Close();
                    foreach (var (k, v) in rows)
                        if (!keepCompanionPreferences || !ProfileKeys.CompanionKeys.Contains(k)) AddTombstone(Subjects.User, k, v, tx);
                }
                Exec("DELETE FROM facts; DELETE FROM recent_turns; DELETE FROM session_summary; DELETE FROM history;", tx);
                Exec(keepCompanionPreferences
                    ? "DELETE FROM profile WHERE key NOT IN ('companion_name', 'companion_personality')"
                    : "DELETE FROM profile", tx);
                tx.Commit();
            }
            Exec("INSERT INTO facts_fts(facts_fts) VALUES ('rebuild');");
            Exec("PRAGMA wal_checkpoint(TRUNCATE);");
            Exec("VACUUM;");
        }
    }

    // ---------- helpers ----------

    [GeneratedRegex(@"[\p{L}\p{N}][\p{L}\p{N}']*")]
    private static partial Regex Word();

    private static readonly HashSet<string> StopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "a", "an", "the", "is", "are", "was", "were", "be", "to", "of", "and", "or", "in", "on", "at", "for", "with", "about",
        "my", "me", "i", "you", "your", "what", "do", "does", "did", "remember", "know", "tell", "it", "that", "this", "s",
    };

    /// <summary>Turns free text into a safe FTS5 MATCH expression of quoted prefix terms, or null if nothing searchable.</summary>
    internal static string? BuildMatch(string query)
    {
        var terms = Word().Matches(query.ToLowerInvariant())
            .Select(m => m.Value.Replace("'", ""))
            .Where(t => t.Length > 1 && !StopWords.Contains(t))
            .Distinct()
            .Take(8)
            .Select(t => $"\"{t}\"*")
            .ToList();
        return terms.Count == 0 ? null : string.Join(" OR ", terms);
    }

    private int PurgeMatching(string table, IReadOnlyCollection<string> terms)
    {
        var clean = terms.Where(t => !string.IsNullOrWhiteSpace(t) && t.Trim().Length >= 2).Select(t => t.Trim()).Distinct().ToList();
        if (clean.Count == 0) return 0;
        lock (_gate)
        {
            int removed = 0;
            using var tx = _db.BeginTransaction();
            foreach (var term in clean)
                removed += Exec($"DELETE FROM {table} WHERE instr(lower(text), lower($t)) > 0", tx, ("$t", term));
            tx.Commit();
            return removed;
        }
    }

    private List<MemoryFact> QueryFacts(string sql, params (string, object?)[] args) => QueryFacts(sql, null, args);

    private List<MemoryFact> QueryFacts(string sql, SqliteTransaction? tx, params (string, object?)[] args)
    {
        var list = new List<MemoryFact>();
        using var cmd = Command(sql, tx, args);
        using var r = cmd.ExecuteReader();
        int id = r.GetOrdinal("id"), subj = r.GetOrdinal("subject"), key = r.GetOrdinal("fact_key"), val = r.GetOrdinal("value"),
            cat = r.GetOrdinal("category"), src = r.GetOrdinal("source"), st = r.GetOrdinal("status"), conf = r.GetOrdinal("confidence"),
            cr = r.GetOrdinal("created_at"), up = r.GetOrdinal("updated_at"), ex = r.GetOrdinal("expires_at");
        while (r.Read())
            list.Add(new MemoryFact(r.GetInt64(id), r.GetString(subj), r.GetString(key), r.GetString(val), r.GetString(cat), r.GetString(src),
                r.GetString(st), r.GetDouble(conf), FromMs(r.GetInt64(cr)), FromMs(r.GetInt64(up)), r.IsDBNull(ex) ? null : FromMs(r.GetInt64(ex))));
        return list;
    }

    private SqliteCommand Command(string sql, params (string, object?)[] args) => Command(sql, null, args);

    private SqliteCommand Command(string sql, SqliteTransaction? tx, params (string, object?)[] args)
    {
        var cmd = _db.CreateCommand();
        cmd.CommandText = sql;
        cmd.Transaction = tx;
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return cmd;
    }

    private int Exec(string sql, SqliteTransaction? tx = null, params (string, object?)[] args)
    {
        using var cmd = Command(sql, tx, args);
        return cmd.ExecuteNonQuery();
    }

    private object? Scalar(string sql, params (string, object?)[] args) => Scalar(sql, null, args);

    private object? Scalar(string sql, SqliteTransaction? tx, params (string, object?)[] args)
    {
        using var cmd = Command(sql, tx, args);
        var v = cmd.ExecuteScalar();
        return v is DBNull ? null : v;
    }

    private static DateTimeOffset FromMs(long ms) => DateTimeOffset.FromUnixTimeMilliseconds(ms);
    private static long? ToMs(DateTimeOffset? t) => t?.ToUnixTimeMilliseconds();

    public void Dispose()
    {
        lock (_gate)
        {
            try { Exec("PRAGMA wal_checkpoint(TRUNCATE);"); } catch (SqliteException) { }
            _db.Dispose();
        }
        SqliteConnection.ClearAllPools();
    }
}
