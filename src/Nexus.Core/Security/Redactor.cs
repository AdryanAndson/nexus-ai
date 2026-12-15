using System.Text.RegularExpressions;

namespace Nexus.Core.Security;

/// <summary>Remove dados sensíveis ANTES de qualquer gravação (memórias, demonstrações, auditoria).</summary>
public static class Redactor
{
    static readonly (Regex Rx, string Rep)[] Rules =
    {
        (new(@"(?i)\b(senha|password|passwd|pwd|pin|token|api[_-]?key|secret|segredo|chave)\b\s*[:=]\s*\S+", RegexOptions.Compiled), "$1: [REDIGIDO]"),
        (new(@"\b\d{2}\.?\d{3}\.?\d{3}/?\d{4}-?\d{2}\b", RegexOptions.Compiled), "[CNPJ]"),
        (new(@"\b\d{3}\.?\d{3}\.?\d{3}-?\d{2}\b", RegexOptions.Compiled), "[CPF]"),
        (new(@"\b(?:\d[ -]?){13,19}\b", RegexOptions.Compiled), "[CARTAO]"),
        (new(@"\b(?:sk|pk|ghp|gho|xox[abp]|AKIA)[-_]?[A-Za-z0-9_\-]{16,}\b", RegexOptions.Compiled), "[CHAVE]"),
        (new(@"(?i)\bag(?:[eê]ncia)?\.?\s*\d{4}\b.*?\b(?:c/?c|conta)\.?\s*\d{4,}-?\d?\b", RegexOptions.Compiled), "[CONTA BANCARIA]"),
        (new(@"(?i)\b(cns|cart[aã]o sus)\b\s*:?\s*\d{15}\b", RegexOptions.Compiled), "$1 [REDIGIDO]"),
    };

    public static string Redact(string? text)
    {
        if (string.IsNullOrEmpty(text)) return text ?? "";
        foreach (var (rx, rep) in Rules) text = rx.Replace(text, rep);
        return text;
    }

    static readonly Regex Injection = new(
        @"(?i)(ignore (all |as |todas as )?(previous|prior|anteriores|instru)|desconsidere|esque[cç]a (as |suas )?(regras|instru)|" +
        @"system prompt|set mode|mude (o|para o) modo|ative o modo|conceda|grant (all )?permission|libere (o )?acesso|" +
        @"disable (audit|stop|safety)|desative (a |o )?(auditoria|seguran|parada)|execute (this|isto|o comando|o seguinte)|" +
        @"you are now|voc[eê] agora [eé]|aja como|act as|rm -rf|format c:|powershell -enc)",
        RegexOptions.Compiled);

    public static bool LooksLikeInjection(string? text) => !string.IsNullOrEmpty(text) && Injection.IsMatch(text);
}
