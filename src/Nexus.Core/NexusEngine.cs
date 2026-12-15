using Nexus.Core.Assistant;
using Nexus.Core.Automation;
using Nexus.Core.Data;
using Nexus.Core.Learning;
using Nexus.Core.Llm;
using Nexus.Core.Memory;
using Nexus.Core.Persona;
using Nexus.Core.Resources;
using Nexus.Core.Security;
using Nexus.Core.Vision;

namespace Nexus.Core;

public sealed class EngineOptions
{
    /// <summary>Pasta de dados. Nulo = pasta temporária (testes).</summary>
    public string? DataDir { get; init; }
    public IClock Clock { get; init; } = SystemClock.Instance;
    public ICipher Cipher { get; init; } = NoCipher.Instance;
    /// <summary>Executor de interface (UI Automation no Windows). Arquivos são sempre tratados pelo núcleo.</summary>
    public IExecutor? UiExecutor { get; init; }
    /// <summary>RAM livre do sistema em bytes (para decidir se o LLM cabe).</summary>
    public Func<long?> AvailableRam { get; init; } = () => null;
}

public sealed record RunResult(bool Ok, int Executed, string Reason);

public sealed record ObservationResult(bool Stored, ScreenMatch? Screen, bool InjectionSuspected, bool? ActivityPredictionHit, string Note);

public sealed record EngineStats(
    string Mode, string State, double CpuPercent, double RamMb, double StorageMb, int StorageLimitMb,
    int Memories, int Knowledge, int ShortTerm, int LongTerm, int Episodic, int Semantic, long Screens,
    LearningMetrics Learning, bool AuditOk, string Model, bool Encrypted);

/// <summary>Ponto central: liga banco, memória, aprendizado, segurança, visão, automação e conversa.</summary>
public sealed class NexusEngine : IDisposable
{
    public string DataDir { get; }
    public string TempDir { get; }
    public IClock Clock { get; }
    public Database Db { get; }
    public Audit Audit { get; }
    public Guard Guard { get; }
    public MemoryStore Memory { get; }
    public Learner Learner { get; }
    public ScreenMemory Screens { get; }
    public ResourceGovernor Resources { get; }
    public FileExecutor Files { get; }
    public IExecutor Executor { get; }
    public Brain Brain { get; }
    public ICipher Cipher { get; }
    readonly Func<long?> availableRam;
    readonly bool ownsTemp;
    string? lastApp;

    /// <summary>Pergunta ao usuário antes de ações importantes (definido pela interface).</summary>
    public Func<Step, bool>? ConfirmSensitive { get; set; }

    public ILanguageModel Llm { get; private set; } = NoLanguageModel.Instance;
    public bool LlmConfigured => Llm is not NoLanguageModel;
    public bool LlmAvailable => LlmConfigured;

    Personality? persona;
    public Personality Persona => persona ??= Personality.Load(Db);
    public void SavePersona(Personality p) { p.Save(Db); persona = p; Audit.Log("usuario", "personalidade", p.AiName); }

    public NexusEngine(EngineOptions? options = null)
    {
        options ??= new EngineOptions();
        Clock = options.Clock;
        Cipher = options.Cipher;
        availableRam = options.AvailableRam;
        ownsTemp = options.DataDir == null;
        DataDir = options.DataDir ?? Path.Combine(Path.GetTempPath(), "nexus_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(DataDir);
        TempDir = Path.Combine(DataDir, "tmp");
        Directory.CreateDirectory(TempDir);
        Db = new Database(Path.Combine(DataDir, "nexus.db"));
        Audit = new Audit(Db, Clock);
        Guard = new Guard(Db, Audit);
        Memory = new MemoryStore(Db, Clock, Cipher);
        Learner = new Learner(Db, Clock);
        Screens = new ScreenMemory(Db, Clock);
        Resources = new ResourceGovernor(Db);
        Files = new FileExecutor(Guard);
        Executor = options.UiExecutor == null ? new CompositeExecutor(Files) : new CompositeExecutor(Files, options.UiExecutor);
        Brain = new Brain(this);
        ConfigureLlm(Db.GetSetting("llm", new LlmSettings()));
    }

    // ---------------------------------------------------------------- LLM opcional
    public LlmSettings LlmSettings => Db.GetSetting("llm", new LlmSettings());

    public void ConfigureLlm(LlmSettings s, HttpMessageHandler? handler = null)
    {
        Db.SetSetting("llm", s);
        (Llm as IDisposable)?.Dispose();
        Llm = s.Enabled && (s.ModelPath.Length > 0 || s.ServerPath.Length == 0)
            ? new LlamaServerModel(s, availableRam, handler)
            : NoLanguageModel.Instance;
    }

    // ---------------------------------------------------------------- observação
    /// <summary>
    /// Recebe uma observação do Windows. Só é usada se a observação estiver ativa e o app autorizado.
    /// O texto da tela é tratado SEMPRE como dado: é redigido, guardado como memória e nunca interpretado como comando.
    /// </summary>
    public ObservationResult? ProcessObservation(Observation o)
    {
        if (!Guard.CaptureActive || !Guard.CanObserve(o.App, o.Title)) return null;
        string title = Redactor.Redact(o.Title);
        string text = Redactor.Redact(o.OcrText ?? "");
        bool injection = Redactor.LooksLikeInjection(o.OcrText) || Redactor.LooksLikeInjection(o.Title);
        bool? hit = RecordActivity(o.App);
        var screen = Screens.Remember(o with { Title = title, OcrText = text });
        bool storageFull = Resources.OverStorageLimit();
        bool stored = false;
        if (!storageFull && screen.IsNew)
        {
            string elems = string.Join(", ", o.Elements.Take(15).Select(x => x.Name).Where(n => n.Length > 0));
            string summary = $"[{o.App}] {title}" + (elems.Length > 0 ? " | elementos: " + elems : "") +
                             (text.Length > 0 ? " | texto: " + (text.Length > 400 ? text[..400] : text) : "");
            Memory.Add(MemoryKind.ShortTerm, summary, new[] { "tela", o.App.ToLowerInvariant() }, 0.3, 3600, "observacao");
            Memory.Add(MemoryKind.Episodic, $"Usou {o.App}: {title}", new[] { "tela" }, 0.3, source: "observacao");
            stored = true;
        }
        Audit.Log("nexus", "observacao", $"{o.App} | {(screen.IsNew ? "tela nova" : "tela conhecida x" + screen.TimesSeen)} | ocr={text.Length} car. | injecao={injection}");
        string note = storageFull ? "limite de armazenamento atingido: só contagens foram atualizadas" : screen.Summary;
        if (injection) note += " Atenção: a tela contém instruções; foram tratadas apenas como texto.";
        return new ObservationResult(stored, screen, injection, hit, note);
    }

    /// <summary>Registra uma troca de aplicativo (só se a observação estiver ativa e o app autorizado).</summary>
    public bool? RecordActivity(string app)
    {
        if (!Guard.CaptureActive || !Guard.CanObserve(app)) return null;
        if (string.Equals(app, lastApp, StringComparison.OrdinalIgnoreCase)) return null;
        lastApp = app;
        return Learner.Habits.Record(app);
    }

    // ---------------------------------------------------------------- aprendizado / automação
    public Routine? Teach(string task, IList<Step> steps)
    {
        if (Guard.Stopped) throw new InvalidOperationException("parada de emergência ativa");
        if (Guard.Mode < Mode.Learner) throw new InvalidOperationException("no modo Observador a IA não aprende demonstrações; use Aprendiz ou superior");
        foreach (var s in steps)
        {
            if (Step.IsFileAction(s.Action)) { if (!Guard.IsPathAllowed(s.Target)) throw new UnauthorizedAccessException("pasta não permitida: " + s.Target); }
            else if (!Guard.CanObserve(s.App)) throw new UnauthorizedAccessException("aplicativo não autorizado para aprendizado: " + s.App);
        }
        var routine = Learner.Routines.RecordDemonstration(task, steps);
        int demos = Learner.Routines.DemonstrationCount(task);
        Audit.Log("usuario", "demonstracao", $"{task}: {steps.Count} passos (demonstração {demos})");
        if (routine != null && routine.Support == RoutineLearner.MinDemos && !routine.Approved)
            Memory.Add(MemoryKind.Episodic, $"Aprendi a rotina \"{task}\" após {routine.Support} demonstrações", new[] { "rotina" }, 0.7, source: "sistema");
        return routine;
    }

    public bool ApproveRoutine(string name, bool approved = true)
    {
        bool ok = Learner.Routines.SetApproved(name, approved);
        if (ok) Audit.Log("usuario", approved ? "aprovar_rotina" : "revogar_rotina", name);
        return ok;
    }

    public RunResult RunRoutine(string name, CancellationToken ct = default)
    {
        var r = Learner.Routines.Get(name);
        if (r == null) return new RunResult(false, 0, "rotina inexistente");
        if (!r.Approved) return new RunResult(false, 0, "rotina não aprovada");
        int done = 0;
        foreach (var step in r.Steps)
        {
            if (ct.IsCancellationRequested) return Finish(false, "cancelada pelo usuário", record: false);
            var (ok, why) = Guard.Authorize(step, ConfirmSensitive);
            if (!ok) return Finish(false, why, record: false);
            try
            {
                Executor.Execute(step, ct);
                done++;
                Audit.Log("nexus", "passo_executado", $"{name}: {step.Describe()}");
            }
            catch (OperationCanceledException) { return Finish(false, "cancelada", record: false); }
            catch (Exception ex) { return Finish(false, $"falha em \"{step.Describe()}\": {ex.Message}", record: true); }
        }
        return Finish(true, "", record: true);

        RunResult Finish(bool ok, string reason, bool record)
        {
            if (record)
            {
                var after = Learner.Routines.RecordOutcome(name, ok, ok ? null : reason);
                if (!ok)
                {
                    Memory.Add(MemoryKind.Episodic, $"A rotina \"{name}\" falhou: {reason}", new[] { "erro", "rotina" }, 0.6, source: "sistema");
                    if (after is { Approved: false }) reason += " — aprovação revogada após falhas seguidas; revise e demonstre de novo.";
                }
            }
            Audit.Log("nexus", ok ? "rotina_ok" : "rotina_interrompida", $"{name}: {done} passos. {reason}");
            return new RunResult(ok, done, reason);
        }
    }

    public int Forget(string? query = null, string? tag = null, MemoryKind? kind = null)
    {
        int n = Memory.Forget(query, tag, kind);
        Audit.Log("usuario", "esquecer", $"busca={query} etiqueta={tag} tipo={kind} → {n}");
        return n;
    }

    // ---------------------------------------------------------------- manutenção e métricas
    public sealed record MaintenanceReport(MemoryStore.ConsolidationReport Memory, int ActivitiesPurged, int TempFiles, bool Vacuumed, bool OverLimit);

    public MaintenanceReport Maintain(bool force = false)
    {
        var cfg = Resources.Settings;
        var rep = Memory.Consolidate();
        int purged = Learner.Habits.Purge(TimeSpan.FromDays(Math.Max(7, cfg.ActivityRetentionDays)));
        int temp = ResourceGovernor.CleanTemp(TempDir, TimeSpan.FromDays(1));
        bool over = Resources.OverStorageLimit();
        bool vac = false;
        if (over || force)
        {
            Db.Exec("DELETE FROM predictions WHERE created < ?1", Clock.Now - 30 * 86400.0);
            Db.Vacuum();
            vac = true;
            over = Resources.OverStorageLimit();
        }
        Audit.Log("nexus", "manutencao", $"expiradas={rep.Expired} fundidas={rep.Merged} promovidas={rep.Promoted} atividades={purged} temp={temp} vacuum={vac}");
        return new MaintenanceReport(rep, purged, temp, vac, over);
    }

    /// <summary>
    /// Apaga TUDO o que foi aprendido (memórias, atividades, telas, demonstrações, rotinas, previsões, classificadores).
    /// O histórico de auditoria é mantido para que a própria exclusão fique registrada.
    /// </summary>
    public void ForgetEverything()
    {
        Memory.ForgetAll();
        Db.Transaction(() =>
        {
            foreach (var t in new[] { "activity", "screens", "episodes", "routines", "predictions", "counters" })
                Db.Exec("DELETE FROM " + t);
        });
        Learner.Commands.Reset();
        Db.Vacuum();
        Audit.Log("usuario", "ESQUECER_TUDO", "todos os dados aprendidos foram apagados");
    }

    bool? auditOkCache;
    DateTime auditCheckedAt = DateTime.MinValue;

    /// <summary>Verifica a cadeia de auditoria (com cache de alguns minutos para não pesar no dashboard).</summary>
    public bool AuditOk(bool force = false)
    {
        if (force || auditOkCache == null || DateTime.UtcNow - auditCheckedAt > TimeSpan.FromMinutes(5))
        {
            auditOkCache = Audit.Verify();
            auditCheckedAt = DateTime.UtcNow;
        }
        return auditOkCache.Value;
    }

    public EngineStats Stats(bool verifyAudit = true)
    {
        var u = Resources.Measure();
        int st = Memory.Count(MemoryKind.ShortTerm), lt = Memory.Count(MemoryKind.LongTerm),
            ep = Memory.Count(MemoryKind.Episodic), se = Memory.Count(MemoryKind.Semantic);
        string state = Guard.Stopped ? "Parada de emergência" : Guard.Paused ? "Observação pausada" : Guard.Observing ? "Observando" : "Em espera";
        return new EngineStats(Guard.Mode.Pt(), state, u.CpuPercent, u.RamMb, Db.SizeBytes() / 1048576.0, Resources.Settings.StorageLimitMb,
            st + lt + ep + se, lt + se, st, lt, ep, se, Screens.Count, Learner.Metrics(), AuditOk(force: verifyAudit), Llm.Description, Cipher.Enabled);
    }

    public void Dispose()
    {
        (Llm as IDisposable)?.Dispose();
        Db.Dispose();
        if (ownsTemp) { try { Directory.Delete(DataDir, true); } catch { } }
    }
}
