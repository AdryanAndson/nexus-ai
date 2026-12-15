using System.Text.Json;
using Nexus.Core.Data;
using Nexus.Core.Text;

namespace Nexus.Core.Learning;

/// <summary>
/// Classificador Naive Bayes multinomial incremental (aprendizado supervisionado leve).
/// Cada exemplo novo atualiza as contagens na hora; o estado persiste no SQLite.
/// </summary>
public sealed class NaiveBayes
{
    public sealed class State
    {
        public Dictionary<string, int> Labels { get; set; } = new();
        public Dictionary<string, Dictionary<string, int>> Tokens { get; set; } = new();
        public List<string[]> Examples { get; set; } = new();
    }

    readonly Database db;
    readonly string name;
    readonly object sync = new();
    State s;

    public NaiveBayes(Database db, string name)
    {
        this.db = db; this.name = name;
        var r = db.One("SELECT data FROM classifier WHERE name=?1", name);
        s = r == null ? new State() : JsonSerializer.Deserialize<State>(r.Str("data")) ?? new State();
    }

    void Persist() =>
        db.Exec("INSERT INTO classifier(name,data) VALUES(?1,?2) ON CONFLICT(name) DO UPDATE SET data=excluded.data",
                name, JsonSerializer.Serialize(s));

    static List<string> Features(string text)
    {
        var w = TextUtil.ContentWords(text);
        if (w.Count == 0) w = TextUtil.Words(text);
        var f = new List<string>(w);
        for (int i = 0; i + 1 < w.Count; i++) f.Add(w[i] + "_" + w[i + 1]);
        return f;
    }

    public void Learn(string text, string label)
    {
        if (string.IsNullOrWhiteSpace(text) || string.IsNullOrWhiteSpace(label)) throw new ArgumentException("frase e ação são obrigatórias");
        lock (sync)
        {
            s.Labels[label] = s.Labels.GetValueOrDefault(label) + 1;
            if (!s.Tokens.TryGetValue(label, out var t)) s.Tokens[label] = t = new();
            foreach (var f in Features(text)) t[f] = t.GetValueOrDefault(f) + 1;
            s.Examples.Add(new[] { text, label });
            if (s.Examples.Count > 2000) s.Examples.RemoveAt(0);
            Persist();
        }
    }

    /// <summary>Esquece um rótulo inteiro (ex.: ação associada errada).</summary>
    public bool Unlearn(string label)
    {
        lock (sync)
        {
            bool had = s.Labels.Remove(label);
            s.Tokens.Remove(label);
            s.Examples.RemoveAll(e => e[1] == label);
            if (had) Persist();
            return had;
        }
    }

    public void Reset()
    {
        lock (sync)
        {
            s = new State();
            db.Exec("DELETE FROM classifier WHERE name=?1", name);
        }
    }

    public (string Label, double Probability)? Predict(string text)
    {
        lock (sync)
        {
            if (s.Labels.Count == 0) return null;
            var feats = Features(text);
            if (feats.Count == 0) return null;
            int vocab = Math.Max(1, s.Tokens.Values.SelectMany(t => t.Keys).Distinct().Count());
            int total = s.Labels.Values.Sum();
            var logp = new Dictionary<string, double>();
            foreach (var (label, count) in s.Labels)
            {
                var t = s.Tokens.GetValueOrDefault(label) ?? new();
                double tokTotal = t.Values.Sum();
                double lp = Math.Log((double)count / total);
                foreach (var f in feats) lp += Math.Log((t.GetValueOrDefault(f) + 1.0) / (tokTotal + vocab));
                logp[label] = lp;
            }
            double max = logp.Values.Max();
            var exp = logp.ToDictionary(kv => kv.Key, kv => Math.Exp(kv.Value - max));
            double z = exp.Values.Sum();
            var best = exp.MaxBy(kv => kv.Value);
            return (best.Key, best.Value / z);
        }
    }

    public int ExampleCount { get { lock (sync) return s.Labels.Values.Sum(); } }
    public IReadOnlyList<(string Text, string Label)> Examples { get { lock (sync) return s.Examples.Select(e => (e[0], e[1])).ToList(); } }
    public IReadOnlyDictionary<string, int> LabelCounts { get { lock (sync) return new Dictionary<string, int>(s.Labels); } }
}
