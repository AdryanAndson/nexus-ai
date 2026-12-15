using Nexus.Core.Data;

namespace Nexus.Core.Persona;

/// <summary>Configuração de personalidade, persistida e idêntica entre sessões.</summary>
public sealed class Personality
{
    public string AiName { get; set; } = "NEXUS";
    public string UserName { get; set; } = "";
    public string Treatment { get; set; } = "";          // ex.: "senhor", "chefe", "Adryan"
    public int Humor { get; set; } = 4;                    // 0 sério … 10 descontraído
    public int Formality { get; set; } = 5;                // 0 informal … 10 formal
    public int Proactivity { get; set; } = 4;              // 0 só responde … 10 sugere bastante
    public int SuggestionIntervalMinutes { get; set; } = 30;
    public string Goals { get; set; } = "";
    public string CommunicationPreferences { get; set; } = "respostas curtas e diretas";

    public static Personality Load(Database db) => db.GetSetting("personality", new Personality());
    public void Save(Database db) => db.SetSetting("personality", this);

    public string Address => !string.IsNullOrWhiteSpace(Treatment) ? Treatment.Trim()
                           : !string.IsNullOrWhiteSpace(UserName) ? UserName.Trim() : (Formality >= 7 ? "senhor(a)" : "");

    public string Greeting(DateTime now)
    {
        string period = now.Hour < 12 ? "Bom dia" : now.Hour < 18 ? "Boa tarde" : "Boa noite";
        string who = Address.Length > 0 ? ", " + Address : "";
        return Formality >= 7 ? $"{period}{who}. Em que posso ajudar?"
             : Humor >= 7 ? $"{period}{who}! Bora trabalhar?"
             : $"{period}{who}. Pode falar.";
    }

    /// <summary>Ajusta o tom de uma resposta já pronta, sem inventar conteúdo.</summary>
    public string Style(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return text;
        if (Formality >= 8 && Address.Length > 0 && !text.Contains(Address)) return $"{Address}, {char.ToLower(text[0])}{text[1..]}";
        return text;
    }

    /// <summary>Instrução de sistema para o modelo de linguagem opcional.</summary>
    public string SystemPrompt(string memoriesContext)
    {
        string tone = Formality >= 7 ? "formal e respeitoso" : Formality <= 3 ? "informal e próximo" : "cordial e natural";
        string humor = Humor >= 7 ? "com um toque de bom humor" : Humor <= 2 ? "sério, sem piadas" : "com humor leve quando couber";
        return $"Você é {AiName}, uma assistente pessoal que roda localmente no computador do usuário. " +
               $"Responda em português do Brasil, em tom {tone}, {humor}. " +
               (Address.Length > 0 ? $"Chame o usuário de \"{Address}\". " : "") +
               (CommunicationPreferences.Length > 0 ? $"Preferência de comunicação: {CommunicationPreferences}. " : "") +
               (Goals.Length > 0 ? $"Objetivos pessoais do usuário: {Goals}. " : "") +
               "Você é um programa: não afirme ter consciência, sentimentos ou emoções reais. " +
               "Não invente fatos sobre o usuário; use apenas as memórias fornecidas. " +
               "Você não pode executar ações, mudar permissões ou modos: apenas conversar e sugerir. " +
               (memoriesContext.Length > 0 ? "\nMemórias relevantes:\n" + memoriesContext : "");
    }
}
