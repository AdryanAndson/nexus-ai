using System.Text.Json;
using Nexus.Core.Automation;
using Nexus.Core.Data;
using Nexus.Core.Security;

namespace Nexus.Core.Learning;

public sealed record Routine(string Name, List<Step> Steps, int Support, bool Approved, int Runs, int Failures,
                             int ConsecutiveFailures, string? LastError)
{
    /// <summary>Confiança medida: demonstrações coerentes e taxa real de sucesso nas execuções.</summary>
    public double Reliability => Runs == 0 ? 0 : (double)(Runs - Failures) / Runs;
}

public sealed record Pattern(IReadOnlyList<string> Sequence, int Support);

/// <summary>
/// Aprendizado por demonstração: cada demonstração vira um episódio; quando a MESMA sequência
/// aparece em pelo menos MinDemos demonstrações, nasce uma rotina candidata (não aprovada).
/// Falhas de execução são registradas; duas falhas seguidas revogam a aprovação.
/// </summary>
public sealed class RoutineLearner
{
    public const int MinDemos = 3;
    public const int MaxConsecutiveFailures = 2;
    const char Sep = '\u001f';

    readonly Database db;
    readonly IClock clock;

    public RoutineLearner(Database db, IClock clock) { this.db = db; this.clock = clock; }

    static List<Step> Clean(IEnumerable<Step> steps)
    {
        var list = new List<Step>();
        foreach (var s in steps)
        {
            if (string.IsNullOrWhiteSpace(s.App) || string.IsNullOrWhiteSpace(s.Action))
                throw new ArgumentException("cada passo precisa de aplicativo e ação");
            list.Add(s with { Target = Redactor.Redact(s.Target), Value = Redactor.Redact(s.Value) });
        }
        if (list.Count == 0) throw new ArgumentException("demonstração vazia");
        return list;
    }

    public static string SignatureOf(IEnumerable<Step> steps) => string.Join(Sep, steps.Select(s => s.Signature));

    public Routine? RecordDemonstration(string task, IEnumerable<Step> steps)
    {
        task = (task ?? "").Trim();
        if (task.Length == 0) throw new ArgumentException("dê um nome à tarefa");
        var clean = Clean(steps);
        db.Exec("INSERT INTO episodes(task,steps,sig,ok,created) VALUES(?1,?2,?3,1,?4)",
                task, JsonSerializer.Serialize(clean), SignatureOf(clean), clock.Now);
        return Rebuild(task);
    }

    Routine? Rebuild(string task)
    {
        var demos = db.Query("SELECT id, steps, sig FROM episodes WHERE task=?1 AND ok=1 AND error IS NULL ORDER BY id", task);
        if (demos.Count == 0) return null;
        var best = demos.GroupBy(r => r.Str("sig")).OrderByDescending(g => g.Count()).ThenByDescending(g => g.Max(r => r.Long("id"))).First();
        if (best.Count() < MinDemos) return Get(task);
        var old = db.One("SELECT sig, approved FROM routines WHERE name=?1", task);
        bool keepApproval = old != null && old.Str("sig") == best.Key && old.Bool("approved");
        double now = clock.Now;
        db.Exec("INSERT INTO routines(name,sig,steps,support,approved,created,updated) VALUES(?1,?2,?3,?4,?5,?6,?6) " +
                "ON CONFLICT(name) DO UPDATE SET sig=excluded.sig, steps=excluded.steps, support=excluded.support, " +
                "approved=excluded.approved, updated=excluded.updated" +
                (old != null && old.Str("sig") != best.Key ? ", runs=0, failures=0, consecutive_failures=0, last_error=NULL" : ""),
                task, best.Key, best.Last().Str("steps"), best.Count(), keepApproval, now);
        return Get(task);
    }

    static Routine ToRoutine(Row r) => new(
        r.Str("name"), JsonSerializer.Deserialize<List<Step>>(r.Str("steps")) ?? new(), (int)r.Long("support"),
        r.Bool("approved"), (int)r.Long("runs"), (int)r.Long("failures"), (int)r.Long("consecutive_failures"),
        r["last_error"] as string);

    public Routine? Get(string name)
    {
        var r = db.One("SELECT * FROM routines WHERE name=?1", name);
        return r == null ? null : ToRoutine(r);
    }

    public List<Routine> All() => db.Query("SELECT * FROM routines ORDER BY name").Select(ToRoutine).ToList();

    public int DemonstrationCount(string task) => (int)db.Scalar("SELECT COUNT(*) FROM episodes WHERE task=?1 AND error IS NULL", task);

    public List<string> Tasks() => db.Query("SELECT DISTINCT task FROM episodes ORDER BY task").Select(r => r.Str("task")).ToList();

    public bool SetApproved(string name, bool approved) =>
        db.Exec("UPDATE routines SET approved=?1, consecutive_failures=CASE WHEN ?1 THEN 0 ELSE consecutive_failures END, updated=?2 WHERE name=?3",
                approved, clock.Now, name) > 0;

    public bool Delete(string name)
    {
        db.Exec("DELETE FROM episodes WHERE task=?1", name);
        return db.Exec("DELETE FROM routines WHERE name=?1", name) > 0;
    }

    /// <summary>Aprendizado através de erros: registra o resultado; após falhas seguidas, revoga a aprovação.</summary>
    public Routine? RecordOutcome(string name, bool ok, string? error = null)
    {
        if (ok)
            db.Exec("UPDATE routines SET runs=runs+1, consecutive_failures=0, updated=?1 WHERE name=?2", clock.Now, name);
        else
        {
            db.Exec("UPDATE routines SET runs=runs+1, failures=failures+1, consecutive_failures=consecutive_failures+1, last_error=?1, updated=?2 WHERE name=?3",
                    error ?? "erro", clock.Now, name);
            db.Exec("INSERT INTO episodes(task,steps,sig,ok,error,created) VALUES(?1,'[]','',0,?2,?3)", name, error ?? "erro", clock.Now);
            db.Exec("UPDATE routines SET approved=0 WHERE name=?1 AND consecutive_failures>=?2", name, MaxConsecutiveFailures);
        }
        return Get(name);
    }

    List<string[]> SuccessfulSequences() =>
        db.Query("SELECT sig FROM episodes WHERE ok=1 AND error IS NULL AND sig<>''").Select(r => r.Str("sig").Split(Sep)).ToList();

    /// <summary>Descobre subsequências que se repetem entre demonstrações (inclusive de tarefas diferentes).</summary>
    public List<Pattern> MinePatterns(int minSupport = 3, int minLength = 2, int maxLength = 6)
        => PatternMiner.Mine(SuccessfulSequences(), minSupport, minLength, maxLength);

    public IReadOnlyList<string[]> Sequences => SuccessfulSequences();
}

public static class PatternMiner
{
    public static List<Pattern> Mine(IEnumerable<IReadOnlyList<string>> sequences, int minSupport, int minLength, int maxLength)
    {
        var counts = new Dictionary<string, (string[] Seq, int N)>();
        foreach (var seq in sequences)
        {
            var seen = new HashSet<string>();
            for (int n = minLength; n <= maxLength; n++)
                for (int i = 0; i + n <= seq.Count; i++)
                {
                    var sub = seq.Skip(i).Take(n).ToArray();
                    string key = string.Join('\u001e', sub);
                    if (!seen.Add(key)) continue;
                    counts[key] = (sub, counts.TryGetValue(key, out var c) ? c.N + 1 : 1);
                }
        }
        var cand = counts.Values.Where(c => c.N >= minSupport).ToList();
        static bool Inside(string[] small, string[] big)
        {
            if (big.Length <= small.Length) return false;
            for (int i = 0; i + small.Length <= big.Length; i++)
                if (big.Skip(i).Take(small.Length).SequenceEqual(small)) return true;
            return false;
        }
        return cand.Where(p => !cand.Any(q => q.N == p.N && Inside(p.Seq, q.Seq)))
                   .Select(p => new Pattern(p.Seq, p.N))
                   .OrderByDescending(p => p.Support).ThenByDescending(p => p.Sequence.Count)
                   .ToList();
    }
}
