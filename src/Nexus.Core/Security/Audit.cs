using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Nexus.Core.Data;

namespace Nexus.Core.Security;

public sealed record AuditEntry(long Id, double Ts, string Actor, string Action, string Detail);

/// <summary>Histórico auditável: cada entrada guarda o hash da anterior (qualquer adulteração quebra a cadeia).</summary>
public sealed class Audit
{
    readonly Database db;
    readonly IClock clock;
    readonly object sync = new();
    public event Action<AuditEntry>? Logged;

    public Audit(Database db, IClock clock) { this.db = db; this.clock = clock; }

    static string Ts(double t) => t.ToString("R", CultureInfo.InvariantCulture);

    static string Hash(string prev, string ts, string actor, string action, string detail) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{prev}|{ts}|{actor}|{action}|{detail}"))).ToLowerInvariant();

    public void Log(string actor, string action, string detail = "")
    {
        AuditEntry e;
        lock (sync)
        {
            var last = db.One("SELECT hash FROM audit ORDER BY id DESC LIMIT 1");
            string prev = last?.Str("hash") ?? new string('0', 64);
            double ts = clock.Now;
            detail = Redactor.Redact(detail ?? "");
            if (detail.Length > 1000) detail = detail[..1000];
            long id = db.Insert("INSERT INTO audit(ts,actor,action,detail,prev_hash,hash) VALUES(?1,?2,?3,?4,?5,?6)",
                                ts, actor, action, detail, prev, Hash(prev, Ts(ts), actor, action, detail));
            e = new AuditEntry(id, ts, actor, action, detail);
        }
        Logged?.Invoke(e);
    }

    public List<AuditEntry> Recent(int n = 200) =>
        db.Query("SELECT * FROM audit ORDER BY id DESC LIMIT ?1", n)
          .Select(r => new AuditEntry(r.Long("id"), r.Dbl("ts"), r.Str("actor"), r.Str("action"), r.Str("detail"))).ToList();

    public long Count => db.Scalar("SELECT COUNT(*) FROM audit");

    public bool Verify()
    {
        string prev = new('0', 64);
        foreach (var r in db.Query("SELECT * FROM audit ORDER BY id"))
        {
            if (r.Str("prev_hash") != prev) return false;
            if (r.Str("hash") != Hash(prev, Ts(r.Dbl("ts")), r.Str("actor"), r.Str("action"), r.Str("detail"))) return false;
            prev = r.Str("hash");
        }
        return true;
    }
}
