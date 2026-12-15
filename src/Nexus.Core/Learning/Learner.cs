using System.Text.Json;
using Nexus.Core.Data;

namespace Nexus.Core.Learning;

public sealed record StepPrediction(long Id, string Next, double Confidence, int Evidence, int Order, bool WorthSuggesting);

public sealed record LearningMetrics(
    long Demonstrations, long Routines, long ApprovedRoutines, long RoutineRuns, double? RoutineSuccessRate,
    long StepPredictionsResolved, double? StepPredictionAccuracy,
    long HabitPredictions, double? HabitPredictionAccuracy,
    long CommandExamples, long CommandPredictions, double? CommandAccuracy,
    long Corrections, long FeedbackPositive, long FeedbackNegative, long Activities);

/// <summary>
/// Agrupa o aprendizado contínuo. Três coisas diferentes, sem misturar:
///  1) MEMÓRIA: fatos guardados (MemoryStore) — nada é "treinado".
///  2) CLASSIFICADORES/MODELOS ESTATÍSTICOS: Naive Bayes de comandos, cadeias de passos, hábitos —
///     são de fato treinados aqui, de forma incremental, a cada exemplo.
///  3) PARÂMETROS DO MODELO DE LINGUAGEM (LLM): nunca são alterados por este programa. O LLM opcional
///     só recebe memórias relevantes como contexto (recuperação), não aprende pesos novos.
/// </summary>
public sealed class Learner
{
    readonly Database db;
    readonly IClock clock;
    public RoutineLearner Routines { get; }
    public HabitModel Habits { get; }
    public NaiveBayes Commands { get; }

    public Learner(Database db, IClock clock)
    {
        this.db = db; this.clock = clock;
        Routines = new RoutineLearner(db, clock);
        Habits = new HabitModel(db, clock);
        Commands = new NaiveBayes(db, "commands");
    }

    // ---------- previsão do próximo passo (cadeia de ordem 2 → 1 sobre demonstrações)
    public StepPrediction? PredictNextStep(IList<string> history, double minConfidence = 0.5)
    {
        var seqs = Routines.Sequences;
        foreach (int order in new[] { 2, 1 })
        {
            if (history.Count < order) continue;
            var ctx = history.Skip(history.Count - order).ToArray();
            var next = new Dictionary<string, int>();
            foreach (var seq in seqs)
                for (int i = order; i < seq.Length; i++)
                {
                    bool match = true;
                    for (int k = 0; k < order; k++) if (seq[i - order + k] != ctx[k]) { match = false; break; }
                    if (match) next[seq[i]] = next.GetValueOrDefault(seq[i]) + 1;
                }
            if (next.Count == 0) continue;
            int total = next.Values.Sum();
            var best = next.MaxBy(kv => kv.Value);
            double conf = (double)best.Value / (total + 1); // +1: pouca evidência nunca dá 100%
            long id = db.Insert("INSERT INTO predictions(kind,context,predicted,confidence,created) VALUES('passo',?1,?2,?3,?4)",
                                JsonSerializer.Serialize(ctx), best.Key, conf, clock.Now);
            return new StepPrediction(id, best.Key, Math.Round(conf, 4), total, order, conf >= minConfidence);
        }
        return null;
    }

    public bool ResolvePrediction(long id, string actual)
    {
        var r = db.One("SELECT predicted FROM predictions WHERE id=?1", id) ?? throw new KeyNotFoundException("previsão " + id);
        bool hit = r.Str("predicted") == actual;
        db.Exec("UPDATE predictions SET outcome=?1 WHERE id=?2", hit, id);
        return hit;
    }

    /// <summary>Feedback explícito do usuário (positivo/negativo) sobre uma previsão ou sugestão.</summary>
    public void Feedback(long predictionId, bool positive)
    {
        db.Exec("UPDATE predictions SET feedback=?1, outcome=COALESCE(outcome, ?1) WHERE id=?2", positive, predictionId);
        db.Bump(positive ? "feedback_pos" : "feedback_neg");
    }

    /// <summary>Feedback geral (por exemplo, sobre uma resposta da conversa).</summary>
    public void Feedback(bool positive) => db.Bump(positive ? "feedback_pos" : "feedback_neg");

    // ---------- associação comando → ação (supervisionado, incremental)
    public void TeachCommand(string phrase, string action)
    {
        var before = Commands.Predict(phrase); // testa antes de treinar (avaliação prequential)
        if (before != null)
        {
            db.Bump("cmd_seen");
            if (before.Value.Label == action) db.Bump("cmd_hit");
        }
        Commands.Learn(phrase, action);
    }

    public (string Action, double Probability, bool Confident)? ClassifyCommand(string text, double minProbability = 0.6)
    {
        var p = Commands.Predict(text);
        return p == null ? null : (p.Value.Label, Math.Round(p.Value.Probability, 4), p.Value.Probability >= minProbability);
    }

    static double? Rate(long hit, long total) => total > 0 ? (double)hit / total : null;

    public LearningMetrics Metrics()
    {
        var pr = db.One("SELECT COUNT(outcome) AS n, COALESCE(SUM(outcome),0) AS h FROM predictions WHERE kind='passo'")!;
        var rt = db.One("SELECT COUNT(*) AS n, COALESCE(SUM(approved),0) AS a, COALESCE(SUM(runs),0) AS runs, COALESCE(SUM(failures),0) AS f FROM routines")!;
        long runs = rt.Long("runs");
        return new LearningMetrics(
            db.Scalar("SELECT COUNT(*) FROM episodes WHERE ok=1 AND error IS NULL"),
            rt.Long("n"), rt.Long("a"), runs, Rate(runs - rt.Long("f"), runs),
            pr.Long("n"), Rate(pr.Long("h"), pr.Long("n")),
            db.Counter("habit_seen"), Rate(db.Counter("habit_hit"), db.Counter("habit_seen")),
            Commands.ExampleCount, db.Counter("cmd_seen"), Rate(db.Counter("cmd_hit"), db.Counter("cmd_seen")),
            db.Counter("corrections"), db.Counter("feedback_pos"), db.Counter("feedback_neg"), Habits.Count);
    }
}
