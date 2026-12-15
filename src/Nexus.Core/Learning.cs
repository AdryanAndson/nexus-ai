using System.Text.Json;

namespace Nexus.Core;

public sealed class NaiveBayes
{
    sealed class State
    {
        public Dictionary<string, int> Labels { get; set; } = new();
        public Dictionary<string, Dictionary<string, int>> Tok { get; set; } = new();
    }
    readonly Database db; readonly string name; State s;

    public NaiveBayes(Database db, string name)
    {
        this.db = db; this.name = name;
        var r = db.Query("SELECT data FROM classifier_state WHERE name=$0", name);
        s = r.Count > 0 ? JsonSerializer.Deserialize<State>(r[0].Str("data")) ?? new() : new();
    }

    public void PartialFit(string text, string label)
    {
        s.Labels[label] = s.Labels.GetValueOrDefault(label) + 1;
        if (!s.Tok.TryGetValue(label, out var t)) s.Tok[label] = t = new();
        foreach (var w in Embed.Words(text)) t[w] = t.GetValueOrDefault(w) + 1;
        db.Exec("INSERT INTO classifier_state(name,data) VALUES($0,$1) ON CONFLICT(name) DO UPDATE SET data=excluded.data",
                name, JsonSerializer.Serialize(s));
    }

    public (string Label, double Prob)? Predict(string text)
    {
        if (s.Labels.Count == 0) return null;
        var ws = Embed.Words(text);
        int vocab = s.Tok.Values.SelectMany(t => t.Keys).Distinct().Count();
        int n = s.Labels.Values.Sum();
        var logp = new Dictionary<string, double>();
        foreach (var (lab, c) in s.Labels)
        {
            var t = s.Tok.GetValueOrDefault(lab) ?? new();
            int tot = t.Values.Sum();
            double lp = Math.Log((double)c / n);
            foreach (var w in ws) lp += Math.Log((t.GetValueOrDefault(w) + 1.0) / (tot + vocab + 1.0));
            logp[lab] = lp;
        }
        double m = logp.Values.Max();
        var ex = logp.ToDictionary(k => k.Key, k => Math.Exp(k.Value - m));
        double z = ex.Values.Sum();
        var best = ex.OrderByDescending(k => k.Value).First();
        return (best.Key, best.Value / z);
    }

    public int Examples => s.Labels.Values.Sum();
}

public sealed record Routine(string Name, string Sig, List<Step> Steps, int Support, double Confidence, bool Approved);
public sealed record Prediction(long Id, string Next, double Confidence, int Evidence, int Order, bool Suggest);
public sealed record Pattern(List<string> Sequence, int Support);
public sealed record LearningMetrics(long Episodes, long Routines, long PredictionsResolved, double? PredictionAccuracy,
                                     int CommandExamples, double? CommandAccuracy);

public sealed class Learner
{
    public const int MinDemos = 3;
    const string Sep = "\u001f";
    readonly Database db; readonly Func<double> clock;
    public NaiveBayes Commands { get; }

    public Learner(Database db, Func<double> clock) { this.db = db; this.clock = clock; Commands = new NaiveBayes(db, "commands"); }

    public static string StepSig(Step s) => $"{s.App}|{s.Action}|{s.Target}";

    public Routine? RecordDemo(string task, IList<Step> steps, bool ok = true)
    {
        if (steps.Count == 0) throw new ArgumentException("demonstração vazia");
        var clean = steps.Select(s =>
        {
            if (string.IsNullOrWhiteSpace(s.App) || string.IsNullOrWhiteSpace(s.Action)) throw new ArgumentException("passo precisa de App e Action");
            return s with { Target = Redactor.Redact(s.Target), Value = Redactor.Redact(s.Value) };
        }).ToList();
        db.Exec("INSERT INTO episodes(task,steps,sig,ok,created) VALUES($0,$1,$2,$3,$4)",
                task, JsonSerializer.Serialize(clean), string.Join(Sep, clean.Select(StepSig)), ok ? 1 : 0, clock());
        return UpdateRoutine(task);
    }

    Routine? UpdateRoutine(string task)
    {
        var rows = db.Query("SELECT * FROM episodes WHERE task=$0 ORDER BY id", task);
        var good = rows.Where(r => r.Lng("ok") == 1).ToList();
        if (good.Count == 0) return null;
        var top = good.GroupBy(r => r.Str("sig")).OrderByDescending(g => g.Count()).First();
        if (top.Count() < MinDemos) return null;
        string steps = top.Last().Str("steps");
        var old = db.Query("SELECT * FROM routines WHERE name=$0", task);
        long approved = old.Count > 0 && old[0].Str("sig") == top.Key ? old[0].Lng("approved") : 0; // padrão mudou => reaprovar
        db.Exec("INSERT INTO routines(name,sig,steps,support,confidence,approved,created) VALUES($0,$1,$2,$3,$4,$5,$6) " +
                "ON CONFLICT(name) DO UPDATE SET sig=excluded.sig,steps=excluded.steps,support=excluded.support,confidence=excluded.confidence,approved=excluded.approved",
                task, top.Key, steps, top.Count(), (double)top.Count() / rows.Count, approved, clock());
        return GetRoutine(task);
    }

    static Routine ToRoutine(Dictionary<string, object?> r) =>
        new(r.Str("name"), r.Str("sig"), JsonSerializer.Deserialize<List<Step>>(r.Str("steps")) ?? new(),
            (int)r.Lng("support"), r.Dbl("confidence"), r.Lng("approved") == 1);

    public Routine? GetRoutine(string name)
    {
        var r = db.Query("SELECT * FROM routines WHERE name=$0", name);
        return r.Count == 0 ? null : ToRoutine(r[0]);
    }
    public List<Routine> ListRoutines() => db.Query("SELECT * FROM routines ORDER BY name").Select(ToRoutine).ToList();
    public bool ApproveRoutine(string name, bool approved = true) =>
        db.Exec("UPDATE routines SET approved=$0 WHERE name=$1", approved ? 1 : 0, name) > 0;

    List<string[]> Sequences() => db.Query("SELECT sig FROM episodes WHERE ok=1").Select(r => r.Str("sig").Split(Sep)).ToList();

    public List<Pattern> MinePatterns(int minSupport = 3, int minLen = 2, int maxLen = 5)
    {
        var cnt = new Dictionary<string, (List<string> Seq, int N)>();
        foreach (var seq in Sequences())
        {
            var seen = new HashSet<string>();
            for (int n = minLen; n <= maxLen; n++)
                for (int i = 0; i + n <= seq.Length; i++)
                {
                    var sub = seq.Skip(i).Take(n).ToList();
                    string key = string.Join(Sep, sub);
                    if (seen.Add(key)) cnt[key] = (sub, cnt.GetValueOrDefault(key).N + 1);
                }
        }
        var cand = cnt.Where(kv => kv.Value.N >= minSupport).ToList();
        static bool Contained(List<string> p, List<string> q) =>
            q.Count > p.Count && Enumerable.Range(0, q.Count - p.Count + 1).Any(i => q.Skip(i).Take(p.Count).SequenceEqual(p));
        return cand.Where(p => !cand.Any(q => Contained(p.Value.Seq, q.Value.Seq) && q.Value.N == p.Value.N))
                   .Select(p => new Pattern(p.Value.Seq, p.Value.N))
                   .OrderByDescending(p => p.Support).ThenByDescending(p => p.Sequence.Count).ToList();
    }

    public Prediction? PredictNext(IList<string> history, double minConfidence = 0.5)
    {
        foreach (int order in new[] { 2, 1 })
        {
            if (history.Count < order) continue;
            var ctx = history.Skip(history.Count - order).ToList();
            var nxt = new Dictionary<string, int>();
            foreach (var seq in Sequences())
                for (int i = order; i < seq.Length; i++)
                    if (seq.Skip(i - order).Take(order).SequenceEqual(ctx)) nxt[seq[i]] = nxt.GetValueOrDefault(seq[i]) + 1;
            if (nxt.Count == 0) continue;
            int total = nxt.Values.Sum();
            var best = nxt.OrderByDescending(k => k.Value).First();
            double conf = (double)best.Value / (total + 1); // penaliza pouca evidência
            long id = db.Insert("INSERT INTO predictions(context,predicted,confidence,created) VALUES($0,$1,$2,$3)",
                                JsonSerializer.Serialize(ctx), best.Key, conf, clock());
            return new Prediction(id, best.Key, Math.Round(conf, 4), total, order, conf >= minConfidence);
        }
        return null;
    }

    public bool ResolvePrediction(long id, string actual)
    {
        var r = db.Query("SELECT predicted FROM predictions WHERE id=$0", id);
        if (r.Count == 0) throw new KeyNotFoundException(id.ToString());
        bool hit = r[0].Str("predicted") == actual;
        db.Exec("UPDATE predictions SET outcome=$0 WHERE id=$1", hit ? 1 : 0, id);
        return hit;
    }

    public void Feedback(long id, bool positive) =>
        db.Exec("UPDATE predictions SET feedback=$0, outcome=COALESCE(outcome,$0) WHERE id=$1", positive ? 1 : 0, id);

    public void TrainCommand(string text, string action)
    {
        var p = Commands.Predict(text); // avaliação prequential: testa antes de treinar
        if (p != null) { db.Bump("cmd_seen"); if (p.Value.Label == action) db.Bump("cmd_hit"); }
        Commands.PartialFit(text, action);
    }

    public (string Action, double Probability, bool Accepted)? ClassifyCommand(string text, double minProb = 0.6)
    {
        var p = Commands.Predict(text);
        return p == null ? null : (p.Value.Label, Math.Round(p.Value.Prob, 4), p.Value.Prob >= minProb);
    }

    /// <summary>Métricas reais. Null quando não há dados (nunca inventadas).</summary>
    public LearningMetrics Metrics()
    {
        var r = db.Query("SELECT COUNT(outcome) n, COALESCE(SUM(outcome),0) h FROM predictions")[0];
        long n = r.Lng("n"), h = r.Lng("h");
        long seen = db.Counter("cmd_seen"), hit = db.Counter("cmd_hit");
        return new LearningMetrics(db.ScalarLong("SELECT COUNT(*) FROM episodes"), db.ScalarLong("SELECT COUNT(*) FROM routines"),
                                   n, n > 0 ? (double)h / n : null, Commands.Examples, seen > 0 ? (double)hit / seen : null);
    }
}
