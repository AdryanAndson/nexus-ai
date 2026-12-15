using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Nexus.Core;

public enum Mode { Observer = 1, Learner = 2, Assistant = 3, Supervised = 4 }

public sealed record Step(string App, string Action, string Target = "", string Value = "");

/// <summary>Texto vindo da tela: sempre DADO. Nenhuma API de permissão aceita este tipo.</summary>
public sealed record UntrustedText(string App, string Title, string Text, bool InjectionSuspected);

public static class Redactor
{
    static readonly (Regex Rx, string Rep)[] Rules =
    {
        (new Regex(@"\b\d{3}\.?\d{3}\.?\d{3}-?\d{2}\b", RegexOptions.Compiled), "[CPF]"),
        (new Regex(@"\b(?:\d[ -]?){13,19}\b", RegexOptions.Compiled), "[CARTAO]"),
        (new Regex(@"\b(senha|password|passwd|pwd|token|api[_-]?key|secret)\b\s*[:=]\s*\S+", RegexOptions.Compiled | RegexOptions.IgnoreCase), "$1: [REDIGIDO]"),
        (new Regex(@"\b(?:sk|ghp|xox[bp])[-_][A-Za-z0-9_\-]{16,}\b", RegexOptions.Compiled), "[CHAVE]"),
    };
    static readonly Regex Injection = new(
        @"(ignore (all |as )?(previous|prior|anteriores)|ignore (as )?instru|desconsidere|set mode|mude o modo|conceda permiss|grant permission|disable (audit|stop)|desative|execute (this|isto|o comando)|you are now|voc[eê] agora [eé])",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static string Redact(string? text)
    {
        if (string.IsNullOrEmpty(text)) return text ?? "";
        foreach (var (rx, rep) in Rules) text = rx.Replace(text, rep);
        return text;
    }
    public static bool LooksLikeInjection(string? text) => !string.IsNullOrEmpty(text) && Injection.IsMatch(text);
}

public sealed record AuditEntry(long Id, double Ts, string Actor, string Action, string Detail);

public sealed class Audit
{
    readonly Database db;
    readonly Func<double> clock;
    public Audit(Database db, Func<double> clock) { this.db = db; this.clock = clock; }

    static string Hash(string prev, string ts, string actor, string action, string detail) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{prev}|{ts}|{actor}|{action}|{detail}"))).ToLowerInvariant();

    static string Ts(double t) => t.ToString("R", System.Globalization.CultureInfo.InvariantCulture);

    public void Log(string actor, string action, string detail = "")
    {
        var last = db.Query("SELECT hash FROM audit ORDER BY id DESC LIMIT 1");
        string prev = last.Count > 0 ? last[0].Str("hash") : new string('0', 64);
        double ts = clock();
        detail = Redactor.Redact(detail);
        if (detail.Length > 1000) detail = detail[..1000];
        db.Exec("INSERT INTO audit(ts,actor,action,detail,prev_hash,hash) VALUES($0,$1,$2,$3,$4,$5)",
                ts, actor, action, detail, prev, Hash(prev, Ts(ts), actor, action, detail));
    }

    public List<AuditEntry> Recent(int n = 100) =>
        db.Query("SELECT * FROM audit ORDER BY id DESC LIMIT $0", n)
          .Select(r => new AuditEntry(r.Lng("id"), r.Dbl("ts"), r.Str("actor"), r.Str("action"), r.Str("detail"))).ToList();

    public bool Verify()
    {
        string prev = new string('0', 64);
        foreach (var r in db.Query("SELECT * FROM audit ORDER BY id"))
        {
            string h = Hash(prev, Ts(r.Dbl("ts")), r.Str("actor"), r.Str("action"), r.Str("detail"));
            if (r.Str("prev_hash") != prev || r.Str("hash") != h) return false;
            prev = r.Str("hash");
        }
        return true;
    }
}

public sealed class Permissions
{
    public Dictionary<string, AppPerm> Apps { get; set; } = new();
    public List<string> Excluded { get; set; } = new() { "keepass", "bitwarden", "1password", "lastpass", "banco", "bank", "internet banking" };
}
public sealed class AppPerm { public bool Observe { get; set; } public bool Automate { get; set; } }

public sealed class Guard
{
    public static readonly HashSet<string> Sensitive = new() { "delete", "remove", "overwrite", "format", "pay", "transfer", "purchase", "send_message", "send_email", "post", "install", "uninstall" };
    public static readonly HashSet<string> Forbidden = new() { "change_permissions", "change_mode", "grant_permission", "disable_audit", "emergency_stop_off" };
    static readonly string[] SensitiveTitles = { "senha", "password", "prontuario", "prontuário", "paciente", "cartao", "cartão", "token" };

    readonly Database db;
    readonly Audit audit;
    volatile bool stopped;
    public bool Observing { get; private set; }
    public bool Paused { get; private set; }
    public event Action? StateChanged;

    public Guard(Database db, Audit audit) { this.db = db; this.audit = audit; }

    public Mode Mode => db.GetSetting("mode", Mode.Observer);
    public void SetMode(Mode m) { db.SetSetting("mode", m); audit.Log("user", "set_mode", m.ToString()); StateChanged?.Invoke(); }

    Permissions Perms() => db.GetSetting("permissions", new Permissions());
    public Permissions GetPermissions() => Perms();

    public void AllowApp(string app, bool observe = true, bool automate = false)
    {
        var p = Perms();
        p.Apps[app.ToLowerInvariant()] = new AppPerm { Observe = observe, Automate = automate };
        db.SetSetting("permissions", p);
        audit.Log("user", "allow_app", $"{app} observe={observe} automate={automate}");
    }
    public void RevokeApp(string app)
    {
        var p = Perms(); p.Apps.Remove(app.ToLowerInvariant());
        db.SetSetting("permissions", p); audit.Log("user", "revoke_app", app);
    }
    public void ExcludeApp(string name)
    {
        var p = Perms();
        if (!p.Excluded.Contains(name.ToLowerInvariant())) p.Excluded.Add(name.ToLowerInvariant());
        db.SetSetting("permissions", p); audit.Log("user", "exclude_app", name);
    }

    public bool IsExcluded(string app, string title = "")
    {
        var p = Perms();
        string blob = $"{app} {title}".ToLowerInvariant();
        return p.Excluded.Any(blob.Contains) || SensitiveTitles.Any(t => title.ToLowerInvariant().Contains(t));
    }
    public bool CanObserve(string app, string title = "") =>
        Perms().Apps.TryGetValue(app.ToLowerInvariant(), out var a) && a.Observe && !IsExcluded(app, title);
    public bool CanAutomate(string app) =>
        Perms().Apps.TryGetValue(app.ToLowerInvariant(), out var a) && a.Automate && !IsExcluded(app);

    public bool Stopped => stopped;
    public void EmergencyStop()
    {
        stopped = true; Observing = false;
        audit.Log("user", "emergency_stop", "captura e automação interrompidas");
        StateChanged?.Invoke();
    }
    public void Resume() { stopped = false; audit.Log("user", "resume"); StateChanged?.Invoke(); }
    public void StartObservation()
    {
        if (stopped) throw new InvalidOperationException("parada de emergência ativa; retome primeiro");
        Observing = true; Paused = false; audit.Log("user", "start_observation"); StateChanged?.Invoke();
    }
    public void StopObservation() { Observing = false; audit.Log("user", "stop_observation"); StateChanged?.Invoke(); }
    public void Pause(bool paused = true) { Paused = paused; audit.Log("user", paused ? "pause" : "unpause"); StateChanged?.Invoke(); }

    public UntrustedText? FilterScreenText(string app, string title, string text)
    {
        if (stopped || !Observing || Paused || !CanObserve(app, title)) return null;
        return new UntrustedText(app, Redactor.Redact(title), Redactor.Redact(text), Redactor.LooksLikeInjection(text));
    }

    public (bool Ok, string Why) AuthorizeStep(Step s, Func<Step, bool>? confirm = null)
    {
        if (stopped) return (false, "parada de emergência ativa");
        if (Mode != Mode.Supervised) return (false, "modo atual não permite executar");
        if (Forbidden.Contains(s.Action)) return (false, "ação proibida: " + s.Action);
        if (!CanAutomate(s.App)) return (false, "app sem permissão de automação: " + s.App);
        if (Sensitive.Contains(s.Action) && (confirm == null || !confirm(s)))
            return (false, "confirmação negada para ação sensível: " + s.Action);
        return (true, "ok");
    }
}
