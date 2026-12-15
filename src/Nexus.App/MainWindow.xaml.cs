using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Nexus.Core;

namespace Nexus.App;

public partial class MainWindow : Window
{
    readonly NexusEngine eng = App.Engine;
    readonly ActivityTracker tracker;
    readonly DispatcherTimer dash = new() { Interval = TimeSpan.FromSeconds(2) };
    long lastPrediction;
    bool loading = true;

    public MainWindow()
    {
        InitializeComponent();
        tracker = new ActivityTracker(eng);
        tracker.Changed += _ => Dispatcher.Invoke(RefreshAll);
        eng.Guard.StateChanged += () => Dispatcher.Invoke(RefreshBanner);
        dash.Tick += (_, _) => RefreshDashboard();
        dash.Start();
        LoadPersona();
        foreach (ComboBoxItem it in ModeBox.Items) if ((string)it.Tag == eng.Guard.Mode.ToString()) ModeBox.SelectedItem = it;
        loading = false;
        RefreshAll();
        Loaded += (_, _) =>
        {
            var src = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
            src.AddHook(Hook);
            if (!Native.RegisterHotKey(src.Handle, 1, Native.MOD_CONTROL | Native.MOD_ALT, 0x7B)) // Ctrl+Alt+F12
                MessageBox.Show("Não foi possível registrar o atalho Ctrl+Alt+F12 (já em uso). Use o botão PARAR TUDO.");
        };
        Closed += (_, _) => { try { Native.UnregisterHotKey(new WindowInteropHelper(this).Handle, 1); } catch { } };
    }

    IntPtr Hook(IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled)
    {
        if (msg == Native.WM_HOTKEY && w.ToInt32() == 1) { OnStopAll(null, null!); handled = true; }
        return IntPtr.Zero;
    }

    // ---------- banner / estado
    void RefreshBanner()
    {
        var g = eng.Guard;
        string txt; Color c;
        if (g.Stopped) { txt = "PARADO — captura e automação interrompidas (clique em Retomar)"; c = Color.FromRgb(0xFF, 0x5C, 0x5C); }
        else if (g.Observing && g.Paused) { txt = "OBSERVAÇÃO PAUSADA"; c = Color.FromRgb(0xFF, 0xC1, 0x3D); }
        else if (g.Observing) { txt = "OBSERVANDO apenas aplicativos autorizados (indicador permanente)"; c = Color.FromRgb(0x19, 0xD3, 0xFF); }
        else { txt = "Observação desligada"; c = Color.FromRgb(0x3A, 0x4A, 0x5E); }
        StatusText.Text = $"{txt}   ·   modo: {g.Mode}";
        Dot.Fill = new SolidColorBrush(c);
        BtnObserve.Content = g.Stopped ? "Retomar" : g.Observing ? "Encerrar observação" : "Iniciar observação";
        BtnPause.Content = g.Paused ? "Continuar" : "Pausar";
        BtnPause.IsEnabled = g.Observing && !g.Stopped;
    }

    void OnObserve(object s, RoutedEventArgs e)
    {
        var g = eng.Guard;
        if (g.Stopped) g.Resume();
        else if (g.Observing) g.StopObservation();
        else g.StartObservation();
    }
    void OnPause(object s, RoutedEventArgs e) => eng.Guard.Pause(!eng.Guard.Paused);
    void OnStopAll(object? s, RoutedEventArgs e) { eng.Guard.EmergencyStop(); tracker.StopRecording(); RefreshAll(); }

    void RefreshAll() { RefreshBanner(); RefreshDashboard(); RefreshRoutines(); RefreshPerms(); }

    // ---------- dashboard (dados reais)
    void RefreshDashboard()
    {
        var st = eng.Stats(); var m = st.Learning;
        string P(double? v) => v == null ? "sem dados" : $"{v * 100:0.0}% (medida)";
        DashTitle.Text = $"{PName.Text.Trim().DefaultIfEmpty("NEXUS AI")} · {(eng.Guard.Stopped ? "parada" : eng.Guard.Observing ? "observando" : "ociosa")}";
        DashBody.Text =
            $"CPU do processo ........ {st.CpuPercent:0.0}%\nRAM do processo ........ {st.RamMb:0} MB (meta repouso < 300 MB)\n" +
            $"Banco de dados ......... {st.StorageMb:0.00} MB\nConhecimentos .......... {st.Knowledge}\nMemórias (total) ....... {st.Memories}\n" +
            $"Episódios gravados ..... {m.Episodes}\nRotinas aprendidas ..... {m.Routines}\n" +
            $"Acerto das previsões ... {P(m.PredictionAccuracy)}  [{m.PredictionsResolved} resolvidas]\n" +
            $"Acerto de comandos ..... {P(m.CommandAccuracy)}  [{m.CommandExamples} exemplos]\n" +
            $"Modo ................... {st.Mode}\nModelo de linguagem .... {st.ModelLoaded}\nAuditoria íntegra ...... {(st.AuditOk ? "sim" : "NÃO — adulteração detectada")}";
        CfgInfo.Text = $"Pasta de dados: {App.DataDir}\nBanco: {eng.Db.FilePath}\nModo portátil: {File.Exists(Path.Combine(AppContext.BaseDirectory, "portable.flag"))}";
    }

    // ---------- conversa
    string AiName => eng.Db.GetSetting("p_name", "NEXUS");
    void Say(string who, string text) { ChatList.Items.Add($"{who}: {text}"); ChatList.ScrollIntoView(ChatList.Items[^1]); }
    void OnChatKey(object s, KeyEventArgs e) { if (e.Key == Key.Enter) OnChat(s, e); }
    void OnChat(object s, RoutedEventArgs e)
    {
        string t = ChatInput.Text.Trim(); if (t.Length == 0) return; ChatInput.Clear();
        string user = eng.Db.GetSetting("p_user", "você");
        Say(user, t);
        try
        {
            if (t.StartsWith("lembre:", StringComparison.OrdinalIgnoreCase))
            { long id = eng.Memory.Add("long_term", Redactor.Redact(t[7..]), new[] { "conversa" }); eng.Audit.Log("user", "remember", $"#{id}"); Say(AiName, $"Guardado (memória #{id})."); }
            else if (t.StartsWith("ensinar:", StringComparison.OrdinalIgnoreCase) && t.Contains("=>"))
            { var p = t[8..].Split("=>", 2); eng.Learner.TrainCommand(p[0].Trim(), p[1].Trim()); eng.Audit.Log("user", "train_command", p[1].Trim()); Say(AiName, $"Aprendi: \"{p[0].Trim()}\" → {p[1].Trim()}. Exemplos: {eng.Learner.Commands.Examples}."); }
            else if (t.StartsWith("feedback", StringComparison.OrdinalIgnoreCase) && lastPrediction > 0)
            { eng.Learner.Feedback(lastPrediction, !t.Contains('-')); Say(AiName, "Feedback registrado nas métricas."); }
            else
            {
                var c = eng.Learner.ClassifyCommand(t);
                var mem = eng.Memory.Search(t, null, 3);
                var sb = new StringBuilder();
                if (c != null) sb.Append($"Intenção provável: {c.Value.Action} ({c.Value.Probability:P0}{(c.Value.Accepted ? "" : ", baixa confiança")}). ");
                if (mem.Count > 0) sb.Append("Lembro: " + string.Join(" | ", mem.Select(m => m.Content)));
                if (sb.Length == 0) sb.Append("Não encontrei nada relacionado. Use 'lembre:' ou 'ensinar:' para eu aprender.");
                Say(AiName, sb.ToString());
            }
        }
        catch (Exception ex) { Say(AiName, "Erro: " + ex.Message); }
    }

    // ---------- memórias
    void ShowMem(IEnumerable<Memory> l) => MemGrid.ItemsSource = l.Select(m => new { m.Id, m.Kind, m.Content, Tags = string.Join(",", m.Tags), m.Importance, Score = m.Score }).ToList();
    void OnMemList(object s, RoutedEventArgs e) => ShowMem(eng.Memory.List());
    void OnMemSearch(object s, RoutedEventArgs e) => ShowMem(eng.Memory.Search(MemQuery.Text, null, 20));
    void OnMemAdd(object s, RoutedEventArgs e)
    {
        try { eng.Memory.Add(((ComboBoxItem)MemKind.SelectedItem).Content.ToString()!, Redactor.Redact(MemText.Text)); MemText.Clear(); OnMemList(s, e); }
        catch (Exception ex) { MessageBox.Show(ex.Message); }
    }
    long? SelId() => MemGrid.SelectedItem?.GetType().GetProperty("Id")?.GetValue(MemGrid.SelectedItem) is long id ? id : null;
    void OnMemEdit(object s, RoutedEventArgs e)
    {
        if (SelId() is not long id) return;
        if (string.IsNullOrWhiteSpace(MemText.Text)) { MessageBox.Show("Digite o novo texto no campo ao lado de 'Adicionar' e clique em Editar."); return; }
        eng.Memory.Update(id, Redactor.Redact(MemText.Text)); eng.Audit.Log("user", "edit_memory", $"#{id}"); OnMemList(s, e);
    }
    void OnMemDelete(object s, RoutedEventArgs e)
    {
        if (SelId() is long id && MessageBox.Show("Excluir a memória selecionada?", "Confirmar", MessageBoxButton.YesNo) == MessageBoxResult.Yes)
        { eng.Memory.Delete(id); eng.Audit.Log("user", "delete_memory", $"#{id}"); OnMemList(s, e); }
    }
    void OnMemForget(object s, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(MemQuery.Text)) { MessageBox.Show("Digite uma busca no campo da esquerda."); return; }
        if (MessageBox.Show($"Esquecer TODAS as memórias semelhantes a \"{MemQuery.Text}\"?", "Confirmar", MessageBoxButton.YesNo) == MessageBoxResult.Yes)
        { int n = eng.Forget(query: MemQuery.Text); MessageBox.Show($"{n} memória(s) esquecida(s)."); OnMemList(s, e); }
    }
    void OnMemConsolidate(object s, RoutedEventArgs e) { var r = eng.Memory.Consolidate(); eng.Audit.Log("user", "consolidate", $"{r.Expired} expiradas, {r.Merged} fundidas"); MessageBox.Show($"{r.Expired} expirada(s) removida(s); {r.Merged} duplicata(s) fundida(s)."); }
    void OnMemExport(object s, RoutedEventArgs e)
    {
        var d = new SaveFileDialog { Filter = "JSON|*.json", FileName = "memorias.json" };
        if (d.ShowDialog() == true) MessageBox.Show($"{eng.Memory.Export(d.FileName)} memória(s) exportada(s).");
    }

    // ---------- aprendizado
    void RefreshRoutines()
    {
        RoutineGrid.ItemsSource = eng.Learner.ListRoutines().Select(r => new { r.Name, Passos = r.Steps.Count, Demonstracoes = r.Support, Confianca = r.Confidence.ToString("P0"), Aprovada = r.Approved ? "sim" : "não" }).ToList();
        LearnInfo.Text = tracker.Recording
            ? "GRAVANDO: troque entre janelas de aplicativos autorizados; cada troca vira um passo. Exige modo Aprendiz+ e observação ligada."
            : $"São necessárias {Learner.MinDemos} demonstrações idênticas para formar uma rotina; ela só executa depois de aprovada e no modo Automação supervisionada.";
    }
    void OnRecStart(object s, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(TaskName.Text)) { MessageBox.Show("Dê um nome à tarefa."); return; }
        if (!eng.Guard.Observing) { MessageBox.Show("Inicie a observação antes."); return; }
        tracker.StartRecording(); RefreshRoutines();
    }
    void OnRecStop(object s, RoutedEventArgs e)
    {
        var steps = tracker.StopRecording();
        if (steps.Count == 0) { MessageBox.Show("Nenhum passo foi gravado (apps autorizados?)."); RefreshRoutines(); return; }
        try { var r = eng.Teach(TaskName.Text.Trim(), steps); MessageBox.Show(r == null ? $"Demonstração registrada ({steps.Count} passos). Ainda sem rotina." : $"Rotina formada! {r.Support} demonstrações."); }
        catch (Exception ex) { MessageBox.Show(ex.Message); }
        RefreshAll();
    }
    string? SelRoutine() => RoutineGrid.SelectedItem?.GetType().GetProperty("Name")?.GetValue(RoutineGrid.SelectedItem) as string;
    void OnApprove(object s, RoutedEventArgs e) { if (SelRoutine() is string n && MessageBox.Show($"Aprovar a rotina \"{n}\" para execução?", "Aprovação", MessageBoxButton.YesNo) == MessageBoxResult.Yes) { eng.ApproveRoutine(n); RefreshRoutines(); } }
    void OnRevoke(object s, RoutedEventArgs e) { if (SelRoutine() is string n) { eng.Learner.ApproveRoutine(n, false); eng.Audit.Log("user", "revoke_routine", n); RefreshRoutines(); } }
    void OnRun(object s, RoutedEventArgs e)
    {
        if (SelRoutine() is not string n) return;
        bool Confirm(Step st) => MessageBox.Show($"Ação sensível: {st.App}.{st.Action} {st.Target}\nPermitir?", "Confirmação", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes;
        var r = eng.RunRoutine(n, new UiaExecutor(), Confirm);
        MessageBox.Show(r.Ok ? $"Executados {r.Executed} passo(s)." : $"Bloqueado/interrompido após {r.Executed} passo(s): {r.Reason}");
    }
    void OnPatterns(object s, RoutedEventArgs e)
    {
        var p = eng.Learner.MinePatterns();
        MessageBox.Show(p.Count == 0 ? "Nenhum padrão recorrente ainda." : string.Join("\n", p.Take(10).Select(x => $"{x.Support}× {string.Join(" → ", x.Sequence)}")));
    }

    // ---------- privacidade
    void OnModeChanged(object s, SelectionChangedEventArgs e)
    {
        if (loading || ModeBox.SelectedItem is not ComboBoxItem it) return;
        eng.Guard.SetMode(Enum.Parse<Mode>((string)it.Tag)); RefreshBanner();
    }
    void RefreshPerms()
    {
        var p = eng.Guard.GetPermissions();
        PermText.Text = "Autorizados: " + (p.Apps.Count == 0 ? "(nenhum)" : string.Join("; ", p.Apps.Select(a => $"{a.Key} [{(a.Value.Observe ? "observar" : "")}{(a.Value.Automate ? " automatizar" : "")}]"))) +
                        "\nExcluídos: " + string.Join(", ", p.Excluded);
    }
    void OnAllow(object s, RoutedEventArgs e) { if (AppName.Text.Trim().Length > 0) { eng.Guard.AllowApp(AppName.Text.Trim(), AppObs.IsChecked == true, AppAuto.IsChecked == true); RefreshPerms(); } }
    void OnRevokeApp(object s, RoutedEventArgs e) { eng.Guard.RevokeApp(AppName.Text.Trim()); RefreshPerms(); }
    void OnExclude(object s, RoutedEventArgs e) { if (AppName.Text.Trim().Length > 0) { eng.Guard.ExcludeApp(AppName.Text.Trim()); RefreshPerms(); } }

    // ---------- histórico
    void OnAudit(object s, RoutedEventArgs e)
    {
        AuditGrid.ItemsSource = eng.Audit.Recent(300).Select(a => new { a.Id, Quando = DateTimeOffset.FromUnixTimeSeconds((long)a.Ts).LocalDateTime.ToString("g"), a.Actor, a.Action, a.Detail }).ToList();
        AuditStatus.Text = eng.Audit.Verify() ? "Cadeia de auditoria íntegra." : "ATENÇÃO: a cadeia de auditoria foi adulterada.";
    }

    // ---------- personalidade
    void LoadPersona()
    {
        PName.Text = eng.Db.GetSetting("p_name", "NEXUS"); PUser.Text = eng.Db.GetSetting("p_user", ""); PTreat.Text = eng.Db.GetSetting("p_treat", "");
        PHumor.Value = eng.Db.GetSetting("p_humor", 5.0); PFormal.Value = eng.Db.GetSetting("p_formal", 5.0); PProact.Value = eng.Db.GetSetting("p_proact", 3.0);
        PGoals.Text = eng.Db.GetSetting("p_goals", "");
    }
    void OnSavePersona(object s, RoutedEventArgs e)
    {
        eng.Db.SetSetting("p_name", PName.Text); eng.Db.SetSetting("p_user", PUser.Text); eng.Db.SetSetting("p_treat", PTreat.Text);
        eng.Db.SetSetting("p_humor", PHumor.Value); eng.Db.SetSetting("p_formal", PFormal.Value); eng.Db.SetSetting("p_proact", PProact.Value);
        eng.Db.SetSetting("p_goals", PGoals.Text); eng.Audit.Log("user", "save_persona"); RefreshDashboard();
    }
    void OnOpenData(object s, RoutedEventArgs e) => Process.Start(new ProcessStartInfo(App.DataDir) { UseShellExecute = true });
}

static class StrExt
{
    public static string DefaultIfEmpty(this string s, string d) => string.IsNullOrWhiteSpace(s) ? d : s;
}
