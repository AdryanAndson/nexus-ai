using System.Diagnostics;

namespace Nexus.Core;

public interface IExecutor { void Execute(Step step); }

public sealed class RecordingExecutor : IExecutor
{
    public List<Step> Steps { get; } = new();
    public void Execute(Step step) => Steps.Add(step);
}

public sealed record RunResult(bool Ok, int Executed, string Reason);

public sealed record EngineStats(string Mode, double RamMb, double CpuPercent, double StorageMb, int Knowledge, int Memories,
                                 LearningMetrics Learning, bool AuditOk, string ModelLoaded);

public sealed class NexusEngine : IDisposable
{
    public Database Db { get; }
    public Audit Audit { get; }
    public Guard Guard { get; }
    public MemoryStore Memory { get; }
    public Learner Learner { get; }
    readonly string path;
    TimeSpan lastCpu = TimeSpan.Zero; DateTime lastCpuAt = DateTime.UtcNow;

    public NexusEngine(string? dataDir = null, Func<double>? clock = null)
    {
        clock ??= () => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
        if (dataDir != null) Directory.CreateDirectory(dataDir);
        path = dataDir == null ? Path.Combine(Path.GetTempPath(), "nexus_" + Guid.NewGuid().ToString("N") + ".db") : Path.Combine(dataDir, "nexus.db");
        Db = new Database(path);
        Audit = new Audit(Db, clock);
        Guard = new Guard(Db, Audit);
        Memory = new MemoryStore(Db, clock);
        Learner = new Learner(Db, clock);
    }

    public UntrustedText? Observe(string app, string title, string text)
    {
        var r = Guard.FilterScreenText(app, title, text);
        if (r == null) return null;
        Memory.Add("short_term", $"[{app}] {(r.Text.Length > 500 ? r.Text[..500] : r.Text)}", new[] { "observado" }, ttl: 3600);
        Audit.Log("nexus", "observe", $"{app}: {r.Text.Length} caracteres (injeção suspeita={r.InjectionSuspected})");
        return r;
    }

    public Routine? Teach(string task, IList<Step> steps)
    {
        if (Guard.Mode < Mode.Learner) throw new InvalidOperationException("modo Observador não aprende");
        if (Guard.Stopped) throw new InvalidOperationException("parada de emergência ativa");
        foreach (var s in steps)
            if (!Guard.CanObserve(s.App)) throw new InvalidOperationException("app não autorizado para aprendizado: " + s.App);
        var routine = Learner.RecordDemo(task, steps);
        Audit.Log("user", "demo", $"{task} ({steps.Count} passos)");
        if (routine != null)
            Memory.Add("episodic", $"Rotina aprendida: {task} ({routine.Support} demonstrações)", new[] { "rotina" }, 0.7);
        return routine;
    }

    public Prediction? Suggest(IList<string> history) =>
        Guard.Mode < Mode.Assistant || Guard.Stopped ? null : Learner.PredictNext(history);

    public bool ApproveRoutine(string name) { var ok = Learner.ApproveRoutine(name); Audit.Log("user", "approve_routine", name); return ok; }

    public RunResult RunRoutine(string name, IExecutor ex, Func<Step, bool>? confirm = null)
    {
        var r = Learner.GetRoutine(name);
        if (r == null) return new(false, 0, "rotina inexistente");
        if (!r.Approved) return new(false, 0, "rotina não aprovada pelo usuário");
        int done = 0;
        foreach (var step in r.Steps)
        {
            var (ok, why) = Guard.AuthorizeStep(step, confirm);
            if (!ok) { Audit.Log("nexus", "run_blocked", $"{name}: {why}"); return new(false, done, why); }
            ex.Execute(step); done++;
            Audit.Log("nexus", "run_step", $"{name}: {step.App}.{step.Action}");
        }
        return new(true, done, "");
    }

    public int Forget(string? query = null, string? tag = null, string? kind = null)
    {
        int n = Memory.Forget(query, tag, kind);
        Audit.Log("user", "forget", $"query={query} tag={tag} kind={kind} -> {n}");
        return n;
    }

    public EngineStats Stats()
    {
        var p = Process.GetCurrentProcess();
        var now = DateTime.UtcNow;
        double cpu = 0;
        if (lastCpu != TimeSpan.Zero)
        {
            double dt = (now - lastCpuAt).TotalSeconds;
            if (dt > 0) cpu = Math.Min(100, (p.TotalProcessorTime - lastCpu).TotalSeconds / dt / Environment.ProcessorCount * 100);
        }
        lastCpu = p.TotalProcessorTime; lastCpuAt = now;
        double storage = File.Exists(path) ? new FileInfo(path).Length / 1048576.0 : 0;
        return new EngineStats(Guard.Mode.ToString(), p.WorkingSet64 / 1048576.0, cpu, storage,
                               Memory.Count("semantic") + Memory.Count("long_term"), Memory.Count(), Learner.Metrics(),
                               Audit.Verify(), "nenhum (módulo LLM não incluído nesta versão)");
    }

    public void Dispose() => Db.Dispose();
}
