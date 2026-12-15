using Nexus.Core.Automation;
using Nexus.Core.Data;

namespace Nexus.Core.Security;

public enum Mode { Observer = 1, Learner = 2, Assistant = 3, Supervised = 4 }

public static class ModeText
{
    public static string Pt(this Mode m) => m switch
    {
        Mode.Observer => "Observador",
        Mode.Learner => "Aprendiz",
        Mode.Assistant => "Assistente",
        Mode.Supervised => "Automação supervisionada",
        _ => m.ToString(),
    };
}

public sealed class AppPermission
{
    public bool Observe { get; set; }
    public bool Automate { get; set; }
}

public sealed class PermissionSet
{
    public Dictionary<string, AppPermission> Apps { get; set; } = new();
    public List<string> Excluded { get; set; } = new()
    {
        "keepass", "keepassxc", "bitwarden", "1password", "lastpass", "dashlane", "authenticator",
        "banco", "bank", "itau", "bradesco", "santander", "caixa", "nubank", "inter", "sicoob", "sicredi",
    };
    public List<string> AllowedFolders { get; set; } = new();
}

/// <summary>
/// Guardião: modos, permissões por aplicativo e pasta, observação iniciada pelo usuário,
/// pausa, parada de emergência e autorização de cada passo de automação.
/// Nenhum método aceita texto vindo da tela: só a interface (ação do usuário) altera permissões.
/// </summary>
public sealed class Guard
{
    public static readonly HashSet<string> SensitiveActions = new(StringComparer.OrdinalIgnoreCase)
    {
        "delete", "remove", "overwrite", "format", "move", "organize_folder", "sort_csv",
        "pay", "transfer", "purchase", "send_message", "send_email", "post", "install", "uninstall",
    };
    public static readonly HashSet<string> ForbiddenActions = new(StringComparer.OrdinalIgnoreCase)
    {
        "change_permissions", "change_mode", "grant_permission", "disable_audit", "disable_stop", "run_shell", "elevate",
    };
    static readonly string[] SensitiveTitleWords =
    {
        "senha", "password", "login", "entrar na conta", "prontuario", "prontuário", "paciente", "exame", "laudo",
        "cartao", "cartão", "cvv", "token", "internet banking", "pix", "boleto", "extrato",
    };

    readonly Database db;
    readonly Audit audit;
    volatile bool stopped, observing, paused;
    public event Action? Changed;

    public Guard(Database db, Audit audit) { this.db = db; this.audit = audit; }

    void Raise() => Changed?.Invoke();

    // ---------------- modo
    public Mode Mode => db.GetSetting("mode", Mode.Observer);
    public void SetMode(Mode m)
    {
        db.SetSetting("mode", m);
        audit.Log("usuario", "modo", m.Pt());
        Raise();
    }

    // ---------------- permissões
    public PermissionSet Permissions => db.GetSetting("permissions", new PermissionSet());
    void Save(PermissionSet p) { db.SetSetting("permissions", p); Raise(); }

    static string Key(string app) => app.Trim().ToLowerInvariant();

    public void AllowApp(string app, bool observe, bool automate)
    {
        if (string.IsNullOrWhiteSpace(app)) throw new ArgumentException("informe o aplicativo");
        var p = Permissions;
        p.Apps[Key(app)] = new AppPermission { Observe = observe, Automate = automate };
        Save(p);
        audit.Log("usuario", "permitir_app", $"{app}: observar={observe} automatizar={automate}");
    }

    public void RevokeApp(string app)
    {
        var p = Permissions;
        if (p.Apps.Remove(Key(app))) { Save(p); audit.Log("usuario", "revogar_app", app); }
    }

    public void ExcludeApp(string app)
    {
        var p = Permissions;
        if (!p.Excluded.Contains(Key(app))) { p.Excluded.Add(Key(app)); Save(p); audit.Log("usuario", "excluir_app", app); }
    }

    public void UnexcludeApp(string app)
    {
        var p = Permissions;
        if (p.Excluded.Remove(Key(app))) { Save(p); audit.Log("usuario", "remover_exclusao", app); }
    }

    public void AllowFolder(string folder)
    {
        string full = Path.GetFullPath(folder);
        if (!Directory.Exists(full)) throw new DirectoryNotFoundException(full);
        var p = Permissions;
        if (!p.AllowedFolders.Contains(full, StringComparer.OrdinalIgnoreCase)) { p.AllowedFolders.Add(full); Save(p); }
        audit.Log("usuario", "permitir_pasta", full);
    }

    public void RevokeFolder(string folder)
    {
        var p = Permissions;
        p.AllowedFolders.RemoveAll(f => string.Equals(f, Path.GetFullPath(folder), StringComparison.OrdinalIgnoreCase));
        Save(p);
        audit.Log("usuario", "revogar_pasta", folder);
    }

    /// <summary>Verdadeiro apenas se o caminho (resolvido) estiver DENTRO de uma pasta permitida.</summary>
    public bool IsPathAllowed(string path)
    {
        string full;
        try { full = Path.GetFullPath(path); } catch { return false; }
        var cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        foreach (var root in Permissions.AllowedFolders)
        {
            string r = Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar;
            if (full.StartsWith(r, cmp) || string.Equals(Path.TrimEndingDirectorySeparator(full), Path.TrimEndingDirectorySeparator(root), cmp))
                return true;
        }
        return false;
    }

    public bool IsExcluded(string app, string title = "")
    {
        var p = Permissions;
        string a = Key(app), t = (title ?? "").ToLowerInvariant();
        if (p.Excluded.Any(x => a == x || a.Contains(x) || t.Contains(x))) return true;
        return SensitiveTitleWords.Any(t.Contains);
    }

    public bool CanObserve(string app, string title = "") =>
        Permissions.Apps.TryGetValue(Key(app), out var a) && a.Observe && !IsExcluded(app, title);

    public bool CanAutomate(string app) =>
        Permissions.Apps.TryGetValue(Key(app), out var a) && a.Automate && !IsExcluded(app);

    // ---------------- observação / parada
    public bool Stopped => stopped;
    public bool Observing => observing;
    public bool Paused => paused;
    public bool CaptureActive => observing && !paused && !stopped;

    public void StartObservation()
    {
        if (stopped) throw new InvalidOperationException("Parada de emergência ativa. Clique em Retomar primeiro.");
        observing = true; paused = false;
        audit.Log("usuario", "iniciar_observacao");
        Raise();
    }

    public void StopObservation() { observing = false; paused = false; audit.Log("usuario", "encerrar_observacao"); Raise(); }

    public void SetPaused(bool value)
    {
        if (!observing) return;
        paused = value;
        audit.Log("usuario", value ? "pausar" : "continuar");
        Raise();
    }

    public void EmergencyStop(string origin = "usuario")
    {
        stopped = true; observing = false; paused = false;
        audit.Log(origin, "PARADA_DE_EMERGENCIA", "captura e automação interrompidas");
        Raise();
    }

    public void Resume() { stopped = false; audit.Log("usuario", "retomar"); Raise(); }

    // ---------------- autorização de passos
    public (bool Ok, string Why) Authorize(Step s, Func<Step, bool>? confirm)
    {
        if (stopped) return (false, "parada de emergência ativa");
        if (Mode != Mode.Supervised) return (false, $"o modo atual ({Mode.Pt()}) não executa automações");
        if (ForbiddenActions.Contains(s.Action)) return (false, "ação proibida: " + s.Action);
        if (Step.IsFileAction(s.Action))
        {
            if (!IsPathAllowed(s.Target)) return (false, "pasta não permitida: " + s.Target);
        }
        else if (!CanAutomate(s.App)) return (false, "aplicativo sem permissão de automação: " + s.App);
        if (SensitiveActions.Contains(s.Action) && (confirm == null || !confirm(s)))
            return (false, "confirmação negada para ação importante: " + s.Action);
        return (true, "ok");
    }
}
