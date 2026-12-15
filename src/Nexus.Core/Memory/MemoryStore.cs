using System.Text.Encodings.Web;
using System.Text.Json;
using Nexus.Core.Data;
using Nexus.Core.Security;
using Nexus.Core.Text;

namespace Nexus.Core.Memory;

public enum MemoryKind { ShortTerm = 0, LongTerm = 1, Episodic = 2, Semantic = 3 }

public static class MemoryKindText
{
    public static string Pt(this MemoryKind k) => k switch
    {
        MemoryKind.ShortTerm => "Curto prazo",
        MemoryKind.LongTerm => "Longo prazo",
        MemoryKind.Episodic => "Episódica",
        MemoryKind.Semantic => "Semântica",
        _ => k.ToString(),
    };
}

public sealed record MemoryItem(long Id, MemoryKind Kind, string Content, IReadOnlyList<string> Tags, double Importance,
                                string Source, double Created, double Updated, double? Expires, long AccessCount, double Score = 0);

/// <summary>
/// Memória de curto prazo (expira), longo prazo, episódica e semântica, em SQLite.
/// Busca por similaridade com vetores esparsos mantidos em cache (sem servidor vetorial).
/// O texto é cifrado no disco quando um ICipher ativo é fornecido.
/// </summary>
public sealed class MemoryStore
{
    public const double DefaultShortTermTtl = 24 * 3600;
    readonly Database db;
    readonly IClock clock;
    readonly ICipher cipher;
    readonly object cacheLock = new();
    Dictionary<long, (MemoryKind Kind, SparseVector Vec)>? cache;

    public MemoryStore(Database db, IClock clock, ICipher cipher)
    {
        this.db = db; this.clock = clock; this.cipher = cipher;
    }

    static string JoinTags(IEnumerable<string>? tags) =>
        string.Join(",", (tags ?? Array.Empty<string>()).Select(t => t.Trim().ToLowerInvariant().Replace(",", " ")).Where(t => t.Length > 0).Distinct());

    static IReadOnlyList<string> SplitTags(string s) => s.Length == 0 ? Array.Empty<string>() : s.Split(',');

    MemoryItem ToItem(Row r, double score = 0) =>
        new(r.Long("id"), (MemoryKind)r.Long("kind"), cipher.Unprotect(r.Str("content")), SplitTags(r.Str("tags")),
            r.Dbl("importance"), r.Str("source"), r.Dbl("created"), r.Dbl("updated"), r.DblOrNull("expires"),
            r.Long("access_count"), Math.Round(score, 4));

    Dictionary<long, (MemoryKind Kind, SparseVector Vec)> Cache()
    {
        lock (cacheLock)
        {
            if (cache != null) return cache;
            cache = new();
            foreach (var r in db.Query("SELECT id, kind, vec FROM memories"))
                cache[r.Long("id")] = ((MemoryKind)r.Long("kind"), SparseVector.FromBytes(r.Blob("vec")));
            return cache;
        }
    }

    void Invalidate() { lock (cacheLock) cache = null; }

    public long Add(MemoryKind kind, string content, IEnumerable<string>? tags = null, double importance = 0.5,
                    double? ttlSeconds = null, string source = "usuario")
    {
        content = Redactor.Redact((content ?? "").Trim());
        if (content.Length == 0) throw new ArgumentException("conteúdo vazio");
        if (content.Length > 20000) content = content[..20000];
        double now = clock.Now;
        double? exp = kind == MemoryKind.ShortTerm ? now + (ttlSeconds ?? DefaultShortTermTtl) : null;
        var vec = Embedding.Of(content);
        long id = db.Insert(
            "INSERT INTO memories(kind,content,tags,importance,source,created,updated,expires,vec) VALUES(?1,?2,?3,?4,?5,?6,?6,?7,?8)",
            (int)kind, cipher.Protect(content), JoinTags(tags), Math.Clamp(importance, 0, 1), source, now, exp, vec.ToBytes());
        lock (cacheLock) cache?.Add(id, (kind, vec));
        return id;
    }

    public MemoryItem? Get(long id)
    {
        var r = db.One("SELECT * FROM memories WHERE id=?1", id);
        return r == null ? null : ToItem(r);
    }

    public bool Update(long id, string? content = null, IEnumerable<string>? tags = null, double? importance = null, MemoryKind? kind = null)
    {
        var cur = Get(id);
        if (cur == null) return false;
        string c = content == null ? cur.Content : Redactor.Redact(content.Trim());
        if (c.Length == 0) throw new ArgumentException("conteúdo vazio");
        var k = kind ?? cur.Kind;
        double? exp = k == MemoryKind.ShortTerm ? (cur.Expires ?? clock.Now + DefaultShortTermTtl) : null;
        db.Exec("UPDATE memories SET content=?1, tags=?2, importance=?3, kind=?4, expires=?5, updated=?6, vec=?7 WHERE id=?8",
                cipher.Protect(c), tags == null ? string.Join(",", cur.Tags) : JoinTags(tags),
                Math.Clamp(importance ?? cur.Importance, 0, 1), (int)k, exp, clock.Now, Embedding.Of(c).ToBytes(), id);
        Invalidate();
        return true;
    }

    public bool Delete(long id)
    {
        bool ok = db.Exec("DELETE FROM memories WHERE id=?1", id) > 0;
        if (ok) Invalidate();
        return ok;
    }

    const string LiveFilter = "(expires IS NULL OR expires > ?1)";

    public List<MemoryItem> List(MemoryKind? kind = null, int limit = 500, int offset = 0)
    {
        var rows = kind == null
            ? db.Query($"SELECT * FROM memories WHERE {LiveFilter} ORDER BY updated DESC LIMIT ?2 OFFSET ?3", clock.Now, limit, offset)
            : db.Query($"SELECT * FROM memories WHERE {LiveFilter} AND kind=?4 ORDER BY updated DESC LIMIT ?2 OFFSET ?3", clock.Now, limit, offset, (int)kind);
        return rows.Select(r => ToItem(r)).ToList();
    }

    public int Count(MemoryKind? kind = null) => (int)(kind == null
        ? db.Scalar($"SELECT COUNT(*) FROM memories WHERE {LiveFilter}", clock.Now)
        : db.Scalar($"SELECT COUNT(*) FROM memories WHERE {LiveFilter} AND kind=?2", clock.Now, (int)kind));

    /// <summary>Busca por significado. Registra o acesso (memórias muito usadas são promovidas na consolidação).</summary>
    public List<MemoryItem> Search(string query, MemoryKind? kind = null, int k = 5, double minScore = 0.12, bool touch = true)
    {
        var q = Embedding.Of(query ?? "");
        if (q.Count == 0) return new();
        var scored = Cache()
            .Where(kv => kind == null || kv.Value.Kind == kind)
            .Select(kv => (Id: kv.Key, Score: q.Dot(kv.Value.Vec)))
            .Where(x => x.Score >= minScore)
            .OrderByDescending(x => x.Score)
            .Take(k * 3)
            .ToList();
        var result = new List<MemoryItem>();
        double now = clock.Now;
        foreach (var (id, score) in scored)
        {
            var r = db.One($"SELECT * FROM memories WHERE id=?2 AND {LiveFilter}", now, id);
            if (r == null) continue;
            result.Add(ToItem(r, score * (0.85 + 0.15 * r.Dbl("importance"))));
            if (result.Count >= k) break;
        }
        result = result.OrderByDescending(m => m.Score).ToList();
        if (touch && result.Count > 0)
            db.Transaction(() =>
            {
                foreach (var m in result)
                    db.Exec("UPDATE memories SET access_count=access_count+1, last_access=?1 WHERE id=?2", now, m.Id);
            });
        return result;
    }

    public int Forget(string? query = null, string? tag = null, MemoryKind? kind = null, double threshold = 0.35)
    {
        if (string.IsNullOrWhiteSpace(query) && string.IsNullOrWhiteSpace(tag) && kind == null)
            throw new ArgumentException("informe uma busca, uma etiqueta ou um tipo");
        var q = string.IsNullOrWhiteSpace(query) ? null : Embedding.Of(query);
        string? t = tag?.Trim().ToLowerInvariant();
        var ids = new List<long>();
        foreach (var r in db.Query("SELECT id, kind, tags, vec FROM memories"))
        {
            if (kind != null && (MemoryKind)r.Long("kind") != kind) continue;
            if (t != null && !SplitTags(r.Str("tags")).Contains(t)) continue;
            if (q != null && q.Dot(SparseVector.FromBytes(r.Blob("vec"))) < threshold) continue;
            ids.Add(r.Long("id"));
        }
        db.Transaction(() => { foreach (var id in ids) db.Exec("DELETE FROM memories WHERE id=?1", id); });
        Invalidate();
        return ids.Count;
    }

    public int ForgetAll()
    {
        int n = db.Exec("DELETE FROM memories");
        Invalidate();
        return n;
    }

    /// <summary>Corrige um conhecimento: atualiza o texto e registra a correção como memória episódica.</summary>
    public MemoryItem? Correct(string about, string corrected)
    {
        var hit = Search(about, null, 1, 0.3, touch: false).FirstOrDefault(m => m.Kind != MemoryKind.Episodic);
        if (hit == null) return null;
        Update(hit.Id, corrected, importance: Math.Min(1, hit.Importance + 0.1));
        Add(MemoryKind.Episodic, $"Correção: \"{hit.Content}\" passou a ser \"{corrected}\"", new[] { "correcao" }, 0.6, source: "sistema");
        db.Bump("corrections");
        return Get(hit.Id);
    }

    public int Export(string path)
    {
        var data = List(null, int.MaxValue).Select(m => new
        {
            m.Id, Tipo = m.Kind.Pt(), Conteudo = m.Content, Etiquetas = m.Tags, Importancia = m.Importance,
            Origem = m.Source, Criada = DateTimeOffset.FromUnixTimeMilliseconds((long)(m.Created * 1000)).ToString("u"),
        }).ToList();
        var opts = new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        File.WriteAllText(path, JsonSerializer.Serialize(data, opts), new System.Text.UTF8Encoding(false));
        return data.Count;
    }

    public sealed record ConsolidationReport(int Expired, int Merged, int Promoted);

    /// <summary>
    /// Consolidação periódica: remove expiradas, promove para longo prazo as memórias de curto prazo
    /// consultadas 3+ vezes e funde duplicatas quase idênticas (mantém a mais importante).
    /// </summary>
    public ConsolidationReport Consolidate(double duplicateThreshold = 0.97)
    {
        double now = clock.Now;
        int promoted = db.Exec("UPDATE memories SET kind=?1, expires=NULL, importance=MIN(1.0, importance+0.1), updated=?2 " +
                               "WHERE kind=?3 AND access_count>=3 AND (expires IS NULL OR expires>?2)",
                               (int)MemoryKind.LongTerm, now, (int)MemoryKind.ShortTerm);
        int expired = db.Exec("DELETE FROM memories WHERE expires IS NOT NULL AND expires<=?1", now);
        var rows = db.Query("SELECT id, kind, vec FROM memories ORDER BY importance DESC, access_count DESC, id");
        var kept = new List<(long Id, long Kind, SparseVector Vec)>();
        var drop = new List<(long Drop, long Keep)>();
        foreach (var r in rows)
        {
            var v = SparseVector.FromBytes(r.Blob("vec"));
            long kind = r.Long("kind");
            int i = kept.FindIndex(x => x.Kind == kind && x.Vec.Dot(v) >= duplicateThreshold);
            if (i >= 0) drop.Add((r.Long("id"), kept[i].Id));
            else kept.Add((r.Long("id"), kind, v));
        }
        db.Transaction(() =>
        {
            foreach (var (d, k) in drop)
            {
                db.Exec("DELETE FROM memories WHERE id=?1", d);
                db.Exec("UPDATE memories SET importance=MIN(1.0, importance+0.05), access_count=access_count+1 WHERE id=?1", k);
            }
        });
        Invalidate();
        return new ConsolidationReport(expired, drop.Count, promoted);
    }
}
