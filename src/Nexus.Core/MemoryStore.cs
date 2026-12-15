using System.Text.Encodings.Web;
using System.Text.Json;

namespace Nexus.Core;

public sealed record Memory(long Id, string Kind, string Content, List<string> Tags, double Importance,
                            double Created, double Updated, double? Expires, double Score = 0);

public sealed class MemoryStore
{
    public static readonly string[] Kinds = { "short_term", "long_term", "episodic", "semantic" };
    readonly Database db;
    readonly Func<double> clock;

    public MemoryStore(Database db, Func<double> clock) { this.db = db; this.clock = clock; }

    static Memory ToMem(Dictionary<string, object?> r, double score = 0) =>
        new(r.Lng("id"), r.Str("kind"), r.Str("content"),
            JsonSerializer.Deserialize<List<string>>(r.Str("tags")) ?? new(),
            r.Dbl("importance"), r.Dbl("created"), r.Dbl("updated"), r.DblN("expires"), Math.Round(score, 4));

    static Dictionary<int, double> Vec(Dictionary<string, object?> r) =>
        JsonSerializer.Deserialize<Dictionary<int, double>>(r.Str("vec")) ?? new();

    public long Add(string kind, string content, IEnumerable<string>? tags = null, double importance = 0.5, double? ttl = null)
    {
        if (!Kinds.Contains(kind)) throw new ArgumentException("tipo inválido: " + kind);
        content = (content ?? "").Trim();
        if (content.Length == 0) throw new ArgumentException("conteúdo vazio");
        double now = clock();
        double? exp = kind == "short_term" ? now + (ttl ?? 86400) : null;
        return db.Insert(
            "INSERT INTO memories(kind,content,tags,importance,created,updated,expires,vec) VALUES($0,$1,$2,$3,$4,$5,$6,$7)",
            kind, content, JsonSerializer.Serialize(tags ?? Array.Empty<string>()), importance, now, now, exp,
            JsonSerializer.Serialize(Embed.Vector(content)));
    }

    public Memory? Get(long id)
    {
        var r = db.Query("SELECT * FROM memories WHERE id=$0", id);
        return r.Count == 0 ? null : ToMem(r[0]);
    }

    public bool Update(long id, string? content = null, IEnumerable<string>? tags = null, double? importance = null)
    {
        var cur = Get(id);
        if (cur == null) return false;
        string c = content == null ? cur.Content : content.Trim();
        if (c.Length == 0) throw new ArgumentException("conteúdo vazio");
        db.Exec("UPDATE memories SET content=$0,tags=$1,importance=$2,updated=$3,vec=$4 WHERE id=$5",
                c, JsonSerializer.Serialize(tags ?? cur.Tags), importance ?? cur.Importance, clock(),
                JsonSerializer.Serialize(Embed.Vector(c)), id);
        return true;
    }

    public bool Delete(long id) => db.Exec("DELETE FROM memories WHERE id=$0", id) > 0;

    List<Dictionary<string, object?>> Live(string? kind = null) =>
        kind == null
            ? db.Query("SELECT * FROM memories WHERE (expires IS NULL OR expires>$0)", clock())
            : db.Query("SELECT * FROM memories WHERE (expires IS NULL OR expires>$0) AND kind=$1", clock(), kind);

    public List<Memory> List(string? kind = null, int limit = 200) => Live(kind).Take(limit).Select(r => ToMem(r)).ToList();
    public int Count(string? kind = null) => Live(kind).Count;

    public List<Memory> Search(string query, string? kind = null, int k = 5, double minScore = 0.15)
    {
        var q = Embed.Vector(query);
        return Live(kind)
            .Select(r => (Row: r, Score: Embed.Cosine(q, Vec(r))))
            .Where(x => x.Score >= minScore)
            .OrderByDescending(x => x.Score).ThenByDescending(x => x.Row.Dbl("importance"))
            .Take(k).Select(x => ToMem(x.Row, x.Score)).ToList();
    }

    public int Forget(string? query = null, string? tag = null, string? kind = null, double threshold = 0.3)
    {
        if (string.IsNullOrWhiteSpace(query) && tag == null && kind == null)
            throw new ArgumentException("informe query, tag ou kind");
        var q = string.IsNullOrWhiteSpace(query) ? null : Embed.Vector(query);
        var rows = kind == null ? db.Query("SELECT * FROM memories") : db.Query("SELECT * FROM memories WHERE kind=$0", kind);
        int n = 0;
        foreach (var r in rows)
        {
            if (tag != null && !(JsonSerializer.Deserialize<List<string>>(r.Str("tags")) ?? new()).Contains(tag)) continue;
            if (q != null && Embed.Cosine(q, Vec(r)) < threshold) continue;
            db.Exec("DELETE FROM memories WHERE id=$0", r.Lng("id"));
            n++;
        }
        return n;
    }

    public int Export(string path)
    {
        var data = Live().Select(r => ToMem(r)).ToList();
        File.WriteAllText(path, JsonSerializer.Serialize(data, new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }), new System.Text.UTF8Encoding(false));
        return data.Count;
    }

    public (int Expired, int Merged) Consolidate(double dup = 0.95)
    {
        int expired = db.Exec("DELETE FROM memories WHERE expires IS NOT NULL AND expires<=$0", clock());
        var rows = db.Query("SELECT * FROM memories ORDER BY importance DESC, id");
        var kept = new List<(long Id, string Kind, Dictionary<int, double> V)>();
        int merged = 0;
        foreach (var r in rows)
        {
            var v = Vec(r);
            string kind = r.Str("kind");
            long id = r.Lng("id");
            int di = kept.FindIndex(k => k.Kind == kind && Embed.Cosine(k.V, v) >= dup);
            if (di >= 0)
            {
                db.Exec("DELETE FROM memories WHERE id=$0", id);
                db.Exec("UPDATE memories SET importance=MIN(1.0, importance+0.05) WHERE id=$0", kept[di].Id);
                merged++;
            }
            else kept.Add((id, kind, v));
        }
        return (expired, merged);
    }
}
