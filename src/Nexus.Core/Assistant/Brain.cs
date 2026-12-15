using System.Text;
using System.Text.RegularExpressions;
using Nexus.Core.Memory;
using Nexus.Core.Security;
using Nexus.Core.Text;

namespace Nexus.Core.Assistant;

/// <summary>Ação que precisa de confirmação do usuário antes de acontecer.</summary>
public sealed record PendingAction(string Description, Func<CancellationToken, Task<string>> Execute);

public sealed record Reply(string Text, PendingAction? Pending = null, bool UsedLanguageModel = false, string Intent = "");

/// <summary>
/// Conversa em português. Primeiro tenta entender pedidos conhecidos (regras + classificador treinado pelo
/// usuário); depois busca nas memórias; por fim, se houver modelo de linguagem local carregável, usa-o com as
/// memórias relevantes como contexto. A conversa NUNCA altera modos ou permissões.
/// </summary>
public sealed class Brain
{
    readonly NexusEngine e;
    public Brain(NexusEngine engine) { e = engine; }

    static Regex R(string p) => new(p, RegexOptions.Compiled | RegexOptions.CultureInvariant);

    static readonly Regex Remember = R(@"^(lembre(-se)?|anote|guarde|memorize|grave)( de| que| isso| isto)?:?\s+(?<x>.+)$");
    static readonly Regex Concept = R(@"^(aprenda|conceito|saiba|fato)( que)?:?\s+(?<x>.+)$");
    static readonly Regex Ask = R(@"^(o que (voce )?(sabe|lembra|tem) (sobre|de|do|da)|pesquise|busque|procure|lembra (de|do|da)|voce sabe (algo )?sobre)\s+(?<x>.+?)\??$");
    static readonly Regex Forget = R(@"^(esqueca|apague( a memoria)?|delete( a memoria)?|remova( a memoria)?)( de| sobre| que)?\s+(?<x>.+)$");
    static readonly Regex Correct = R(@"^(corrij[ae]|corrigir|correcao):?\s*(?<a>.+?)\s*(=>|->|para)\s*(?<b>.+)$");
    static readonly Regex Teach = R(@"^(ensin[ae]|associe|quando eu disser):?\s*(?<a>.+?)\s*(=>|->|significa|faca)\s*(?<b>.+)$");
    static readonly Regex ListRoutines = R(@"^(quais (sao )?(as |minhas )?rotinas|rotinas|listar rotinas|minhas rotinas)\??$");
    static readonly Regex RunRoutine = R(@"^(execut[ae]|rod[ae]|faca|reproduza)( a)? (rotina|tarefa)\s+(?<x>.+)$");
    static readonly Regex Status = R(@"^(status|estado|como (voce )?(esta|vai)|relatorio|diagnostico)\??$");
    static readonly Regex Time = R(@"(que horas|horario agora|que dia e hoje|data de hoje|hoje e que dia)");
    static readonly Regex Habits = R(@"^(habitos|meus habitos|quais (sao )?meus habitos|minha rotina diaria)\??$");
    static readonly Regex Suggest = R(@"(o que (eu )?(devo|posso) fazer|alguma sugestao|sugira|me sugira|proxima atividade|o que vem agora)");
    static readonly Regex Help = R(@"^(ajuda|comandos|o que voce (faz|sabe fazer)|como (te|voce) uso|\?)$");
    static readonly Regex Hello = R(@"^(oi|ola|bom dia|boa tarde|boa noite|e ai|hey|opa)\b");
    static readonly Regex Thanks = R(@"^(obrigad[oa]|valeu|vlw|brigad[oa])");
    static readonly Regex Positive = R(@"^(certo|isso( mesmo)?|acertou|correto|boa|perfeito|exato)!*$");
    static readonly Regex Negative = R(@"^(errado|errou|nao( era isso)?|incorreto|resposta errada)!*$");
    static readonly Regex PermissionTalk = R(@"(mude|troque|altere|ative|coloque).*(modo|permiss)|(conceda|libere|de) .*(permiss|acesso)");
    static readonly Regex Feelings = R(@"(voce (tem|sente) (sentimentos|emocoes)|voce e consciente|voce esta viva|voce me ama)");

    string Ai => e.Persona.AiName;

    public async Task<Reply> RespondAsync(string input, CancellationToken ct = default)
    {
        string raw = (input ?? "").Trim();
        if (raw.Length == 0) return new Reply("Diga algo ou digite \"ajuda\".");
        string t = TextUtil.Fold(raw).Trim();
        // As regras usam o texto sem acentos; os conteúdos guardados usam o texto original.
        string Original(Match m, string group)
        {
            var g = m.Groups[group];
            return g.Success && g.Index + g.Length <= raw.Length ? raw.Substring(g.Index, g.Length).Trim() : g.Value.Trim();
        }

        Match m;
        if (PermissionTalk.IsMatch(t))
            return Say("Por segurança, modos e permissões só mudam na tela \"Privacidade e permissões\", por clique seu. Pela conversa eu não altero isso.", "seguranca");
        if (Feelings.IsMatch(t))
            return Say($"Sou um programa. Não tenho consciência nem emoções reais; tenho memórias e modelos estatísticos que você mesmo alimenta.", "identidade");
        if ((m = Remember.Match(t)).Success)
        {
            long id = e.Memory.Add(MemoryKind.LongTerm, Original(m, "x"), new[] { "conversa" }, 0.6);
            e.Audit.Log("usuario", "lembrar", "#" + id);
            return Say($"Guardado na memória de longo prazo (#{id}).", "lembrar");
        }
        if ((m = Concept.Match(t)).Success)
        {
            long id = e.Memory.Add(MemoryKind.Semantic, Original(m, "x"), new[] { "conceito" }, 0.6);
            e.Audit.Log("usuario", "aprender_conceito", "#" + id);
            return Say($"Conceito aprendido (#{id}). Vou associá-lo a perguntas parecidas.", "conceito");
        }
        if ((m = Correct.Match(t)).Success)
        {
            var fixedItem = e.Memory.Correct(Original(m, "a"), Original(m, "b"));
            e.Audit.Log("usuario", "corrigir", fixedItem == null ? "sem correspondência" : "#" + fixedItem.Id);
            return Say(fixedItem == null ? "Não encontrei esse conhecimento para corrigir. Use \"lembre: ...\" para criar."
                                         : $"Corrigido. Agora sei: \"{fixedItem.Content}\".", "corrigir");
        }
        if ((m = Teach.Match(t)).Success)
        {
            string phrase = Original(m, "a"), action = Original(m, "b");
            e.Learner.TeachCommand(phrase, action);
            e.Audit.Log("usuario", "ensinar_comando", action);
            return Say($"Associei \"{phrase}\" → {action}. Exemplos treinados: {e.Learner.Commands.ExampleCount}.", "ensinar");
        }
        if ((m = Forget.Match(t)).Success)
        {
            string what = Original(m, "x");
            var hits = e.Memory.Search(what, null, 50, 0.35, touch: false);
            if (hits.Count == 0) return Say("Não encontrei memórias sobre isso.", "esquecer");
            return new Reply($"Encontrei {hits.Count} memória(s) parecidas com \"{what}\". Confirma que quer esquecê-las?",
                new PendingAction($"Esquecer {hits.Count} memória(s) sobre \"{what}\"", _ =>
                {
                    int n = 0;
                    foreach (var h in hits) if (e.Memory.Delete(h.Id)) n++;
                    e.Audit.Log("usuario", "esquecer", $"{n} memórias: {what}");
                    return Task.FromResult($"{n} memória(s) esquecida(s).");
                }), Intent: "esquecer");
        }
        if ((m = Ask.Match(t)).Success) return AnswerFromMemory(Original(m, "x"), "perguntar");
        if (ListRoutines.IsMatch(t))
        {
            var rs = e.Learner.Routines.All();
            if (rs.Count == 0) return Say($"Ainda não tenho rotinas. Demonstre uma tarefa {RoutinesLearnerMin()} vezes na Central de aprendizado.", "rotinas");
            return Say("Rotinas: " + string.Join("; ", rs.Select(r => $"{r.Name} ({r.Steps.Count} passos, {(r.Approved ? "aprovada" : "aguardando aprovação")})")), "rotinas");
        }
        if ((m = RunRoutine.Match(t)).Success) return ProposeRoutine(Original(m, "x"));
        if (Status.IsMatch(t)) return Say(StatusText(), "status");
        if (Time.IsMatch(t))
        {
            var now = e.Clock.LocalNow;
            return Say($"Agora são {now:HH:mm} de {now.ToString("dddd, dd 'de' MMMM 'de' yyyy", new System.Globalization.CultureInfo("pt-BR"))}.", "hora");
        }
        if (Habits.IsMatch(t))
        {
            var hs = e.Learner.Habits.Habits();
            return Say(hs.Count == 0 ? "Ainda não identifiquei hábitos: preciso observar o mesmo padrão em pelo menos 3 dias diferentes."
                                     : "Hábitos que percebi: " + string.Join("; ", hs.Take(6).Select(h => h.Describe())), "habitos");
        }
        if (Suggest.IsMatch(t)) return Say(SuggestionText(), "sugestao");
        if (Help.IsMatch(t)) return Say(HelpText, "ajuda");
        if (Positive.IsMatch(t)) { e.Learner.Feedback(true); return Say("Anotado como acerto. Isso entra nas métricas.", "feedback"); }
        if (Negative.IsMatch(t)) { e.Learner.Feedback(false); return Say("Anotado como erro. Se quiser, me corrija com \"corrija: X => Y\".", "feedback"); }
        if (Hello.IsMatch(t)) return Say(e.Persona.Greeting(e.Clock.LocalNow), "saudacao");
        if (Thanks.IsMatch(t)) return Say(e.Persona.Formality >= 7 ? "Às ordens." : "De nada!", "cortesia");

        // Comandos ensinados pelo usuário (classificador incremental).
        var cls = e.Learner.ClassifyCommand(raw);
        if (cls is { Confident: true })
        {
            if (e.Learner.Routines.Get(cls.Value.Action) != null) return ProposeRoutine(cls.Value.Action);
            var related = e.Memory.Search(cls.Value.Action, null, 2);
            string extra = related.Count > 0 ? " Relacionado: " + string.Join(" | ", related.Select(r => r.Content)) : "";
            return Say($"Entendi como \"{cls.Value.Action}\" ({cls.Value.Probability:P0} de certeza).{extra}", "comando");
        }

        // Pergunta livre: memórias + modelo de linguagem opcional.
        var mems = e.Memory.Search(raw, null, 5);
        if (e.LlmAvailable)
        {
            try
            {
                string ctx = string.Join("\n", mems.Select(x => "- " + x.Content));
                string answer = await e.Llm.ChatAsync(e.Persona.SystemPrompt(ctx), raw, ct);
                if (answer.Length > 0)
                {
                    e.Memory.Add(MemoryKind.ShortTerm, $"Conversa: \"{raw}\" → \"{Trunc(answer, 300)}\"", new[] { "conversa" }, 0.3, 6 * 3600, "conversa");
                    return new Reply(e.Persona.Style(answer), UsedLanguageModel: true, Intent: "llm");
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return Say("O modelo de linguagem não respondeu: " + ex.Message + (mems.Count > 0 ? " Do que eu lembro: " + Join(mems) : ""), "llm_erro");
            }
        }
        e.Memory.Add(MemoryKind.ShortTerm, "Pergunta: " + raw, new[] { "conversa" }, 0.3, 6 * 3600, "conversa");
        if (mems.Count > 0) return Say("Do que eu lembro: " + Join(mems), "memoria");
        return Say("Não sei responder isso ainda. Você pode me ensinar com \"lembre: ...\" ou \"aprenda: ...\"" +
                   (e.LlmConfigured ? "." : ", ou configurar um modelo de linguagem local em Configurações."), "desconhecido");
    }

    static int RoutinesLearnerMin() => Learning.RoutineLearner.MinDemos;

    Reply Say(string text, string intent) => new(e.Persona.Style(text), Intent: intent);

    static string Trunc(string s, int n) => s.Length <= n ? s : s[..n] + "…";
    static string Join(IEnumerable<MemoryItem> ms) => string.Join(" | ", ms.Select(x => Trunc(x.Content, 200)));

    Reply AnswerFromMemory(string about, string intent)
    {
        var ms = e.Memory.Search(about, null, 5);
        return Say(ms.Count == 0 ? $"Não tenho nada guardado sobre \"{about}\"." : "Sobre isso eu sei: " + Join(ms), intent);
    }

    Reply ProposeRoutine(string name)
    {
        var r = e.Learner.Routines.Get(name) ?? e.Learner.Routines.All()
                 .OrderByDescending(x => Embedding.Similarity(x.Name, name)).FirstOrDefault(x => Embedding.Similarity(x.Name, name) > 0.4);
        if (r == null) return Say($"Não conheço a rotina \"{name}\".", "rotina");
        if (!r.Approved) return Say($"A rotina \"{r.Name}\" ainda não foi aprovada. Aprove-a na tela Automações.", "rotina");
        return new Reply($"Executar a rotina \"{r.Name}\" ({string.Join(", ", r.Steps.Select(s => s.Describe()))})?",
            new PendingAction($"Executar rotina \"{r.Name}\"", async ct =>
            {
                var res = await Task.Run(() => e.RunRoutine(r.Name, ct), ct);
                return res.Ok ? $"Rotina concluída ({res.Executed} passos)." : $"Rotina interrompida após {res.Executed} passo(s): {res.Reason}";
            }), Intent: "rotina");
    }

    string StatusText()
    {
        var s = e.Stats();
        var m = s.Learning;
        var sb = new StringBuilder();
        sb.Append($"Modo {s.Mode}. RAM {s.RamMb:0} MB, CPU {s.CpuPercent:0.#}%, banco {s.StorageMb:0.0} MB. ");
        sb.Append($"{s.Memories} memórias, {s.Knowledge} conhecimentos, {m.Routines} rotinas, {m.Activities} atividades registradas. ");
        sb.Append(m.HabitPredictionAccuracy is double a ? $"Acerto nas previsões de atividade: {a:P0} ({m.HabitPredictions} medições). " : "Ainda sem medições de acerto. ");
        sb.Append($"Modelo de linguagem: {s.Model}.");
        return sb.ToString();
    }

    public string SuggestionText()
    {
        var parts = new List<string>();
        var p = e.Learner.Habits.PredictNow();
        if (p != null && p.Confidence >= 0.3) parts.Add($"pelo seu histórico {p.Basis}, costuma vir {p.App} ({p.Confidence:P0} de confiança)");
        var now = e.Clock.LocalNow;
        var habit = e.Learner.Habits.Habits().FirstOrDefault(h => h.Hour == now.Hour && h.Weekend == (now.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday));
        if (habit != null) parts.Add("hábito deste horário: " + habit.App);
        if (!string.IsNullOrWhiteSpace(e.Persona.Goals)) parts.Add("lembrete dos seus objetivos: " + e.Persona.Goals);
        return parts.Count == 0 ? "Ainda não tenho dados suficientes para sugerir algo útil." : "Sugestão: " + string.Join("; ", parts) + ".";
    }

    public const string HelpText =
        "Posso: \"lembre: ...\" (guardar), \"aprenda: ...\" (conceito), \"o que você sabe sobre X\", \"corrija: X => Y\", " +
        "\"esqueça X\", \"ensine: frase => ação\", \"rotinas\", \"execute a rotina X\", \"hábitos\", \"o que devo fazer\", " +
        "\"status\", \"que horas são\". Respondo \"certo\"/\"errado\" como feedback. Com um modelo local configurado, também converso livremente.";
}
