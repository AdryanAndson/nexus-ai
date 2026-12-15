using System.Text.Json.Serialization;

namespace Nexus.Core.Automation;

/// <summary>
/// Um passo de demonstração/rotina.
/// Interface (executados por UI Automation): open, focus, click, type.
/// Arquivos (executados dentro de pastas permitidas): organize_folder, create_document, sort_csv.
/// </summary>
public sealed record Step(string App, string Action, string Target = "", string Value = "")
{
    public static readonly string[] UiActions = { "open", "focus", "click", "type" };
    public static readonly string[] FileActions = { "organize_folder", "create_document", "sort_csv" };

    public static bool IsFileAction(string action) => FileActions.Contains(action, StringComparer.OrdinalIgnoreCase);

    [JsonIgnore] public string Signature => $"{App.ToLowerInvariant()}|{Action.ToLowerInvariant()}|{Target}";

    public string Describe() => Action switch
    {
        "open" => $"abrir {(Target.Length > 0 ? Target : App)}",
        "focus" => $"ir para {App}",
        "click" => $"clicar em \"{Target}\" ({App})",
        "type" => $"digitar em \"{Target}\" ({App})",
        "organize_folder" => $"organizar a pasta {Target}",
        "create_document" => $"criar o documento {Path.GetFileName(Target)}",
        "sort_csv" => $"ordenar a planilha {Path.GetFileName(Target)} pela coluna {Value}",
        _ => $"{Action} {Target} ({App})",
    };
}

public interface IExecutor
{
    bool Supports(string action);
    void Execute(Step step, CancellationToken ct);
}

/// <summary>Encaminha cada passo ao executor que o suporta.</summary>
public sealed class CompositeExecutor : IExecutor
{
    readonly IExecutor[] parts;
    public CompositeExecutor(params IExecutor[] parts) { this.parts = parts; }
    public bool Supports(string action) => parts.Any(p => p.Supports(action));
    public void Execute(Step step, CancellationToken ct)
    {
        var p = parts.FirstOrDefault(x => x.Supports(step.Action))
                ?? throw new NotSupportedException("nenhum executor implementa a ação: " + step.Action);
        p.Execute(step, ct);
    }
}

/// <summary>Executor de teste: só registra.</summary>
public sealed class RecordingExecutor : IExecutor
{
    public List<Step> Executed { get; } = new();
    public Action<Step>? OnExecute { get; set; }
    public bool Supports(string action) => true;
    public void Execute(Step step, CancellationToken ct) { Executed.Add(step); OnExecute?.Invoke(step); }
}
