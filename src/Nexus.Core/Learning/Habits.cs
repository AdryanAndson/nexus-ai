using Nexus.Core.Data;

namespace Nexus.Core.Learning;

public sealed record Habit(string App, int Hour, bool Weekend, int DaysObserved, double Share)
{
    public string Describe() => $"{(Weekend ? "Fins de semana" : "Dias úteis")}, por volta das {Hour:00}h: {App} ({DaysObserved} dias, {Share:P0} do tempo nesse horário)";
    public string Key => $"{App}|{Hour}|{(Weekend ? 1 : 0)}";
}

public sealed record ActivityPrediction(string App, double Confidence, int Evidence, string Basis);

/// <summary>
/// Modelo de hábitos: registra trocas de aplicativo (só de apps autorizados), descobre hábitos por
/// horário/dia e prevê o próximo aplicativo combinando a sequência recente (Markov) com o horário.
/// A taxa de acerto é medida de forma "prequential": antes de registrar cada atividade nova, o modelo
/// tenta prevê-la, e o acerto ou erro entra na métrica. Assim a métrica reflete o aprendizado real.
/// </summary>
public sealed class HabitModel
{
    readonly Database db;
    readonly IClock clock;
    string? lastApp;

    public HabitModel(Database db, IClock clock)
    {
        this.db = db; this.clock = clock;
        lastApp = db.One("SELECT app FROM activity ORDER BY id DESC LIMIT 1")?.Str("app");
    }

    static bool IsWeekend(DayOfWeek d) => d is DayOfWeek.Saturday or DayOfWeek.Sunday;

    /// <summary>Registra uma troca de aplicativo. Retorna se a previsão feita antes acertou (null se não havia previsão).</summary>
    public bool? Record(string app)
    {
        app = app.Trim().ToLowerInvariant();
        if (app.Length == 0 || app == lastApp) return null;
        var now = clock.LocalNow;
        bool? hit = null;
        var pred = Predict(now, lastApp);
        if (pred != null)
        {
            hit = pred.App == app;
            db.Bump("habit_seen");
            if (hit == true) db.Bump("habit_hit");
        }
        db.Exec("INSERT INTO activity(ts,app,day,hour,dow) VALUES(?1,?2,?3,?4,?5)",
                clock.Now, app, (int)(now.Date - DateTime.UnixEpoch.Date).TotalDays, now.Hour, (int)now.DayOfWeek);
        lastApp = app;
        return hit;
    }

    public ActivityPrediction? Predict(DateTime when, string? previousApp)
    {
        var scores = new Dictionary<string, double>();
        int evidence = 0;
        string basis = "";
        if (previousApp != null)
        {
            var trans = db.Query(
                "SELECT b.app AS app, COUNT(*) AS n FROM activity a JOIN activity b ON b.id = (SELECT MIN(id) FROM activity WHERE id > a.id) " +
                "WHERE a.app=?1 GROUP BY b.app", previousApp);
            int tot = trans.Sum(r => (int)r.Long("n"));
            if (tot > 0)
            {
                evidence += tot; basis = $"depois de {previousApp}";
                foreach (var r in trans) scores[r.Str("app")] = scores.GetValueOrDefault(r.Str("app")) + 0.6 * r.Long("n") / tot;
            }
        }
        bool weekend = IsWeekend(when.DayOfWeek);
        var byHour = db.Query(
            "SELECT app, COUNT(*) AS n FROM activity WHERE hour=?1 AND ((dow IN (0,6)) = ?2) GROUP BY app", when.Hour, weekend);
        int hourTot = byHour.Sum(r => (int)r.Long("n"));
        if (hourTot > 0)
        {
            evidence += hourTot; basis = basis.Length > 0 ? basis + " e no horário" : "no horário";
            foreach (var r in byHour) scores[r.Str("app")] = scores.GetValueOrDefault(r.Str("app")) + 0.4 * r.Long("n") / hourTot;
        }
        if (previousApp != null) scores.Remove(previousApp);
        if (scores.Count == 0) return null;
        var best = scores.MaxBy(kv => kv.Value);
        double total = scores.Values.Sum();
        double conf = best.Value / total * evidence / (evidence + 3.0); // pouca evidência => pouca confiança
        return new ActivityPrediction(best.Key, Math.Round(conf, 4), evidence, basis);
    }

    public ActivityPrediction? PredictNow() => Predict(clock.LocalNow, lastApp);

    /// <summary>Hábitos: app dominante num horário, observado em vários dias diferentes.</summary>
    public List<Habit> Habits(int minDays = 3, double minShare = 0.4)
    {
        var rows = db.Query("SELECT app, hour, (dow IN (0,6)) AS we, COUNT(DISTINCT day) AS days, COUNT(*) AS n FROM activity GROUP BY app, hour, we");
        var totals = rows.GroupBy(r => (r.Long("hour"), r.Long("we"))).ToDictionary(g => g.Key, g => g.Sum(r => r.Long("n")));
        return rows.Select(r => new Habit(r.Str("app"), (int)r.Long("hour"), r.Long("we") == 1, (int)r.Long("days"),
                                          (double)r.Long("n") / totals[(r.Long("hour"), r.Long("we"))]))
                   .Where(h => h.DaysObserved >= minDays && h.Share >= minShare)
                   .OrderByDescending(h => h.DaysObserved).ThenBy(h => h.Hour).ToList();
    }

    public List<(string App, long Count)> TopApps(int n = 10) =>
        db.Query("SELECT app, COUNT(*) AS n FROM activity GROUP BY app ORDER BY n DESC LIMIT ?1", n)
          .Select(r => (r.Str("app"), r.Long("n"))).ToList();

    public long Count => db.Scalar("SELECT COUNT(*) FROM activity");

    public int Purge(TimeSpan olderThan) => db.Exec("DELETE FROM activity WHERE ts < ?1", clock.Now - olderThan.TotalSeconds);
}
