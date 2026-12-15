using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Nexus.App.Services;
using Nexus.Core;
using Nexus.Core.Assistant;
using Nexus.Core.Automation;
using Nexus.Core.Learning;
using Nexus.Core.Llm;
using Nexus.Core.Memory;
using Nexus.Core.Persona;
using Nexus.Core.Platform;
using Nexus.Core.Resources;
using Nexus.Core.Security;

namespace Nexus.App;

public sealed record MemRow(long Id, string Tipo, string Conteudo, string Etiquetas, string Importancia, string Origem, long Acessos, string Atualizada);
public sealed record RoutineRow(string Nome, int Passos, int Demonstracoes, string Aprovada, int Execucoes, int Falhas, string Confiabilidade, string UltimoErro);
public sealed record AuditRow(long Id, string Quando, string Quem, string Acao, string Detalhe);
public sealed record PermRow(string Aplicativo, string Observar, string Automatizar);
public sealed record CmdRow(string Acao, int Exemplos);

public partial class MainWindow : Window
{
    const int HotkeyId = 0x4E58; // "NX"
    const uint VK_F12 = 0x7B;

    readonly NexusEngine eng = App.Engine;
    readonly DispatcherTimer uiTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    readonly DispatcherTimer maintenanceTimer = new() { Interval = TimeSpan.FromHours(1) };
    readonly DispatcherTimer suggestionTimer = new() { Interval = TimeSpan.FromMinutes(30) };
    readonly List<Step> recSteps = new();
    List<Habit> habits = new();
    bool loading = true;
    bool dashboardBusy;
    PendingAction? pending;
    DemoRecorder? recorder;
    CancellationTokenSource? runCts;
    string? csvPath;
    Storyboard? spin, pulse;
    IntPtr hwnd;
    string lastSuggestion = "";

    public MainWindow()
    {
        InitializeComponent();
        eng.ConfirmSensitive = ConfirmStep;
        eng.Guard.Changed += () => Dispatcher.InvokeAsync(RefreshBanner);
        App.Observer.Observed += snap => Dispatcher.InvokeAsync(() => OnObserved(snap));
        App.Observer.AppChanged += app => Dispatcher.InvokeAsync(() => OnAppChanged(app));
        App.Observer.Failed += msg => Dispatcher.InvokeAsync(() => { DWarnings.Text = "Observação: " + msg; });
        App.Voice.Heard += text => Dispatcher.InvokeAsync(() => { ChatInput.Text = text; _ = SendChatAsync(); });
        App.Voice.MicrophoneChanged += on => Dispatcher.InvokeAsync(() =>
        {
            MicBadge.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            BtnMic.Content = on ? "🎤 Parar" : "🎤 Falar";
        });

        PHumor.ValueChanged += (_, _) => PHumorLabel.Text = $"Humor: {PHumor.Value:0}  (0 sério … 10 descontraído)";
        PFormal.ValueChanged += (_, _) => PFormalLabel.Text = $"Formalidade: {PFormal.Value:0}  (0 informal … 10 formal)";
        PProact.ValueChanged += (_, _) => PProactLabel.Text = $"Proatividade: {PProact.Value:0}  (0 só responde … 10 sugere bastante)";
        SCpu.ValueChanged += (_, _) => SCpuLabel.Text = $"Limite de CPU do NEXUS: {SCpu.Value:0}%  (acima disso a análise fica mais espaçada)";
        VRate.ValueChanged += (_, _) => VRateLabel.Text = $"Velocidade: {VRate.Value:0}";
        VVolume.ValueChanged += (_, _) => VVolumeLabel.Text = $"Volume: {VVolume.Value:0}";

        uiTimer.Tick += async (_, _) => await RefreshDashboardAsync();
        maintenanceTimer.Tick += async (_, _) => { try { await Task.Run(() => eng.Maintain()); } catch (Exception ex) { App.Log(ex); } };
        suggestionTimer.Tick += (_, _) => ProactiveSuggestion();

        LoadEverything();
        loading = false;
        Nav.SelectedIndex = 0;

        Loaded += OnLoaded;
        Closing += (_, _) => OnClosingWindow();
        uiTimer.Start();
        maintenanceTimer.Start();
        suggestionTimer.Start();
    }

    // =====================================================================================
    // Inicialização, atalho de emergência, animações
    // =====================================================================================
    void OnLoaded(object sender, RoutedEventArgs e)
    {
        hwnd = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(hwnd)?.AddHook(WndProc);
        if (!Win32.RegisterHotKey(hwnd, HotkeyId, Win32.MOD_CONTROL | Win32.MOD_ALT | Win32.MOD_NOREPEAT, VK_F12))
            DWarnings.Text = "O atalho Ctrl+Alt+F12 já está em uso por outro programa. Use o botão PARAR TUDO.";
        spin = (Storyboard)FindResource("CoreSpin");
        pulse = (Storyboard)FindResource("CorePulse");
        ApplyAnimations();
        RefreshBanner();
        if (App.EncryptionWarning != null) DWarnings.Text = App.EncryptionWarning;
        _ = RefreshDashboardAsync();
        AddChat($"{eng.Persona.AiName}: {eng.Persona.Greeting(DateTime.Now)} (digite \"ajuda\" para ver o que sei fazer)");
    }

    IntPtr WndProc(IntPtr h, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Win32.WM_HOTKEY && wParam.ToInt32() == HotkeyId)
        {
            EmergencyStop("atalho Ctrl+Alt+F12");
            handled = true;
        }
        return IntPtr.Zero;
    }

    void OnClosingWindow()
    {
        try { recorder?.Stop(); } catch { }
        try { runCts?.Cancel(); } catch { }
        if (hwnd != IntPtr.Zero) Win32.UnregisterHotKey(hwnd, HotkeyId);
    }

    void ApplyAnimations()
    {
        if (spin == null || pulse == null) return;
        if (eng.Resources.Settings.EcoMode)
        {
            spin.Stop(this);
            pulse.Stop(this);
        }
        else
        {
            spin.Begin(this, true);
            pulse.Begin(this, true);
        }
    }

    void EmergencyStop(string origin)
    {
        eng.Guard.EmergencyStop(origin);
        try { runCts?.Cancel(); } catch { }
        if (recorder?.Active == true) { recorder.Stop(); RecBadge.Visibility = Visibility.Collapsed; BtnRecStart.IsEnabled = true; BtnRecStop.IsEnabled = false; }
        App.Voice.StopListening();
        App.Voice.StopSpeaking();
        RefreshBanner();
    }

    // =====================================================================================
    // Utilidades
    // =====================================================================================
    void Info(string msg) => MessageBox.Show(this, msg, "NEXUS AI", MessageBoxButton.OK, MessageBoxImage.Information);
    void Warn(string msg) => MessageBox.Show(this, msg, "NEXUS AI", MessageBoxButton.OK, MessageBoxImage.Warning);
    bool Ask(string msg) => MessageBox.Show(this, msg, "NEXUS AI", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;

    static int ParseInt(string text, int fallback, int min, int max) =>
        int.TryParse(text.Trim(), out int v) ? Math.Clamp(v, min, max) : fallback;

    static string Pct(double? v) => v is double d ? $"{d:P0}" : "sem dados";

    /// <summary>Chamado pelo motor (possivelmente de outra thread) antes de ações importantes.</summary>
    bool ConfirmStep(Step s) => Dispatcher.Invoke(() =>
        MessageBox.Show(this, $"Ação importante: {s.Describe()}\n\nPermitir que o NEXUS faça isso agora?", "Confirmação necessária",
                        MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes);

    void Guarded(Action a)
    {
        try { a(); }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or UnauthorizedAccessException
                                      or IOException or NotSupportedException or KeyNotFoundException)
        {
            Warn(ex.Message);
        }
    }

    // =====================================================================================
    // Faixa de estado
    // =====================================================================================
    void RefreshBanner()
    {
        var g = eng.Guard;
        string text;
        Color c;
        if (g.Stopped) { text = "PARADO — captura e automação interrompidas"; c = Color.FromRgb(0xFF, 0x5C, 0x6C); }
        else if (g.Observing && g.Paused) { text = "OBSERVAÇÃO PAUSADA"; c = Color.FromRgb(0xFF, 0xC2, 0x4B); }
        else if (g.Observing) { text = "OBSERVANDO somente aplicativos autorizados"; c = Color.FromRgb(0x19, 0xD3, 0xFF); }
        else { text = "Observação desligada"; c = Color.FromRgb(0x4A, 0x6A, 0x8E); }
        StatusText.Text = $"{text}   ·   modo {g.Mode.Pt()}";
        StatusDot.Fill = new SolidColorBrush(c);
        Banner.BorderBrush = new SolidColorBrush(c);
        BtnObserve.Content = g.Stopped ? "Retomar" : g.Observing ? "Encerrar observação" : "Iniciar observação";
        BtnPause.Content = g.Paused ? "Continuar" : "Pausar";
        BtnPause.IsEnabled = g.Observing && !g.Stopped;
        CoreStopOut.Color = c;
        GlowStop.Color = Color.FromArgb(0x55, c.R, c.G, c.B);
        Ring1.Stroke = new SolidColorBrush(c);
        AiStateText.Text = g.Stopped ? "parada" : g.Paused ? "pausada" : g.Observing ? "observando" : "em espera";
    }

    void OnObserveClick(object sender, RoutedEventArgs e) => Guarded(() =>
    {
        var g = eng.Guard;
        if (g.Stopped) g.Resume();
        else if (g.Observing) g.StopObservation();
        else
        {
            if (g.Permissions.Apps.Values.All(a => !a.Observe))
            {
                Warn("Nenhum aplicativo está autorizado para observação. Autorize em \"Privacidade e permissões\".");
                SelectPage("PagePrivacy");
                return;
            }
            g.StartObservation();
        }
    });

    void OnPauseClick(object sender, RoutedEventArgs e) => eng.Guard.SetPaused(!eng.Guard.Paused);
    void OnStopAllClick(object sender, RoutedEventArgs e) => EmergencyStop("botão PARAR TUDO");

    // =====================================================================================
    // Navegação
    // =====================================================================================
    void SelectPage(string tag)
    {
        foreach (var item in Nav.Items)
            if (item is ListBoxItem li && (string)li.Tag == tag) { Nav.SelectedItem = li; return; }
    }

    void OnNavChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Nav.SelectedItem is not ListBoxItem li) return;
        string tag = (string)li.Tag;
        foreach (UIElement child in Pages.Children) child.Visibility = Visibility.Collapsed;
        if (FindName(tag) is UIElement page) page.Visibility = Visibility.Visible;
        try
        {
            switch (tag)
            {
                case "PageDashboard": _ = RefreshDashboardAsync(); break;
                case "PageVision": RefreshScreens(); break;
                case "PageLearning": RefreshLearning(); break;
                case "PageMemories": RefreshMemories(); break;
                case "PageKnowledge": RefreshKnowledge(); break;
                case "PageAutomations": RefreshRoutines(); RefreshFolders(); break;
                case "PageHistory": RefreshAudit(); break;
                case "PageStats": RefreshStats(); break;
                case "PagePrivacy": RefreshPermissions(); break;
            }
        }
        catch (Exception ex) { App.Log(ex); Warn(ex.Message); }
    }

    void LoadEverything()
    {
        LoadPersona();
        LoadSettings();
        LoadLlm();
        LoadVoice();
        var mode = eng.Guard.Mode;
        foreach (var item in ModeBox.Items)
            if (item is ComboBoxItem ci && (string)ci.Tag == ((int)mode).ToString()) ModeBox.SelectedItem = ci;
        RefreshPermissions();
        RefreshFolders();
        foreach (var t in eng.Learner.Routines.Tasks()) TaskName.Items.Add(t);
    }

    // =====================================================================================
    // Dashboard
    // =====================================================================================
    async Task RefreshDashboardAsync()
    {
        if (dashboardBusy || PageDashboard.Visibility != Visibility.Visible) return;
        dashboardBusy = true;
        try
        {
            var data = await Task.Run(() =>
            {
                var st0 = eng.Stats(verifyAudit: false);
                int hc = eng.Learner.Habits.Habits().Count;
                string sug = eng.Brain.SuggestionText();
                return (Stats: st0, Habits: hc, Suggestion: sug);
            });
            var s = data.Stats;
            int habitCount = data.Habits;
            string suggestion = data.Suggestion;
            var m = s.Learning;
            DashGreeting.Text = $"{eng.Persona.Greeting(DateTime.Now)}";
            DCpu.Text = $"{s.CpuPercent:0.0}%";
            DRam.Text = $"{s.RamMb:0} MB";
            DStorage.Text = $"{s.StorageMb:0.0} / {s.StorageLimitMb} MB";
            DKnowledge.Text = $"{s.Knowledge}";
            DLearned.Text = $"{m.Routines} rotinas · {habitCount} hábitos";
            DAccuracy.Text = m.HabitPredictionAccuracy != null ? $"{m.HabitPredictionAccuracy:P0}"
                           : m.CommandAccuracy != null ? $"{m.CommandAccuracy:P0}"
                           : m.StepPredictionAccuracy != null ? $"{m.StepPredictionAccuracy:P0}" : "sem dados";
            DAccuracy.ToolTip = $"Atividades: {Pct(m.HabitPredictionAccuracy)} ({m.HabitPredictions} medições)\n" +
                                $"Comandos: {Pct(m.CommandAccuracy)} ({m.CommandPredictions})\nPassos: {Pct(m.StepPredictionAccuracy)} ({m.StepPredictionsResolved})";
            DState.Text = $"{s.State} · {s.Mode}";
            DModel.Text = s.Model;
            DSuggestion.Text = suggestion;
            AiNameText.Text = eng.Persona.AiName;
            if (!s.AuditOk) DWarnings.Text = "ATENÇÃO: o histórico de auditoria foi alterado fora do programa.";
        }
        catch (Exception ex) { App.Log(ex); }
        finally { dashboardBusy = false; }
    }

    void ProactiveSuggestion()
    {
        var p = eng.Persona;
        suggestionTimer.Interval = TimeSpan.FromMinutes(Math.Max(5, p.SuggestionIntervalMinutes));
        if (p.Proactivity == 0 || eng.Guard.Mode < Mode.Assistant || !eng.Guard.CaptureActive) return;
        var pred = eng.Learner.Habits.PredictNow();
        double threshold = 0.75 - p.Proactivity * 0.045;
        if (pred == null || pred.Confidence < threshold) return;
        string text = $"Sugestão: pelo seu histórico {pred.Basis}, você costuma abrir {pred.App} agora ({pred.Confidence:P0} de confiança).";
        if (text == lastSuggestion) return;
        lastSuggestion = text;
        AddChat($"{p.AiName}: {text}");
        if (ChkSpeak.IsChecked == true) App.Voice.Speak(text);
    }

    // =====================================================================================
    // Conversa
    // =====================================================================================
    void AddChat(string line)
    {
        ChatList.Items.Add(line);
        if (ChatList.Items.Count > 400) ChatList.Items.RemoveAt(0);
        ChatList.ScrollIntoView(ChatList.Items[^1]);
    }

    void OnChatKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { e.Handled = true; _ = SendChatAsync(); }
    }

    void OnChatSend(object sender, RoutedEventArgs e) => _ = SendChatAsync();

    async Task SendChatAsync()
    {
        string text = ChatInput.Text.Trim();
        if (text.Length == 0) return;
        ChatInput.Clear();
        string user = string.IsNullOrWhiteSpace(eng.Persona.UserName) ? "Você" : eng.Persona.UserName;
        AddChat($"{user}: {text}");
        ChatHint.Text = "pensando…";
        try
        {
            var reply = await Task.Run(() => eng.Brain.RespondAsync(text));
            AddChat($"{eng.Persona.AiName}: {reply.Text}");
            ChatHint.Text = reply.UsedLanguageModel ? "resposta do modelo local" : "";
            if (reply.Pending != null)
            {
                pending = reply.Pending;
                PendingText.Text = reply.Pending.Description + "?";
                PendingPanel.Visibility = Visibility.Visible;
            }
            if (ChkSpeak.IsChecked == true) App.Voice.Speak(reply.Text);
        }
        catch (Exception ex)
        {
            ChatHint.Text = "";
            App.Log(ex);
            AddChat($"{eng.Persona.AiName}: erro — {ex.Message}");
        }
    }

    async void OnPendingYes(object sender, RoutedEventArgs e)
    {
        var p = pending;
        pending = null;
        PendingPanel.Visibility = Visibility.Collapsed;
        if (p == null) return;
        runCts = new CancellationTokenSource();
        try { AddChat($"{eng.Persona.AiName}: {await p.Execute(runCts.Token)}"); }
        catch (Exception ex) { AddChat($"{eng.Persona.AiName}: não concluído — {ex.Message}"); }
    }

    void OnPendingNo(object sender, RoutedEventArgs e)
    {
        pending = null;
        PendingPanel.Visibility = Visibility.Collapsed;
        AddChat($"{eng.Persona.AiName}: Cancelado.");
    }

    void OnFeedbackGood(object sender, RoutedEventArgs e) { eng.Learner.Feedback(true); ChatHint.Text = "feedback positivo registrado"; }
    void OnFeedbackBad(object sender, RoutedEventArgs e) { eng.Learner.Feedback(false); ChatHint.Text = "feedback negativo registrado — corrija com \"corrija: X => Y\""; }

    void OnMicClick(object sender, RoutedEventArgs e)
    {
        if (App.Voice.Listening) { App.Voice.StopListening(); return; }
        if (eng.Guard.Stopped) { Warn("Parada de emergência ativa."); return; }
        var problem = App.Voice.StartListening();
        if (problem != null) ChatHint.Text = problem;
        if (problem != null && !App.Voice.Listening) Warn(problem);
    }

    void OnSpeakToggle(object sender, RoutedEventArgs e)
    {
        if (loading) return;
        var v = eng.Db.GetSetting("voice", new VoiceSettings());
        v.SpeakReplies = ChkSpeak.IsChecked == true;
        eng.Db.SetSetting("voice", v);
    }

    // =====================================================================================
    // Visão
    // =====================================================================================
    void OnObserved(ObservationSnapshot snap)
    {
        string note = snap.Result?.Note ?? "";
        VInfo.Text = $"Aplicativo: {snap.App}\nJanela:     {Redactor.Redact(snap.Title)}\n" +
                     $"Mudança visual: {snap.Difference:P0}   ·   próxima análise em ~{App.Observer.Interval.TotalSeconds:0} s   ·   {snap.At:HH:mm:ss}\n" +
                     $"OCR: {App.Ocr.Language}\n{note}";
        VOcr.Text = Redactor.Redact(snap.OcrText);
        VElements.ItemsSource = snap.Elements.Select(x => $"{x.ControlType}: {(x.Name.Length > 0 ? x.Name : x.AutomationId)}").ToList();
    }

    void OnAppChanged(string app)
    {
        if (recorder?.Active == true) AddRecordedStep(new Step(app.ToLowerInvariant(), "focus"));
    }

    void RefreshScreens() =>
        VScreens.ItemsSource = eng.Screens.MostSeen(15).Select(s => $"{s.Seen}×  {s.App}: {s.Title}").ToList();

    void OnVisionToggle(object sender, RoutedEventArgs e)
    {
        if (loading) return;
        var s = eng.Resources.Settings;
        s.OcrEnabled = ChkOcr.IsChecked == true;
        s.ElementsEnabled = ChkElements.IsChecked == true;
        eng.Resources.Save(s);
    }

    // =====================================================================================
    // Aprendizado
    // =====================================================================================
    void RefreshLearning()
    {
        habits = eng.Learner.Habits.Habits();
        HabitList.ItemsSource = habits.Select(h => h.Describe()).ToList();
        var p = eng.Learner.Habits.PredictNow();
        var m = eng.Learner.Metrics();
        PredText.Text = (p == null ? "Ainda sem dados suficientes para prever a próxima atividade."
                                   : $"Provável próxima atividade: {p.App} ({p.Confidence:P0} de confiança, baseada {p.Basis}, {p.Evidence} registros).") +
                        $"\nAcerto medido das previsões de atividade: {Pct(m.HabitPredictionAccuracy)} em {m.HabitPredictions} previsões.";
        PatternList.ItemsSource = eng.Learner.Routines.MinePatterns(minSupport: 2)
            .Take(15).Select(x => $"{x.Support}×  " + string.Join("  →  ", x.Sequence.Select(s => s.Replace("|", " ")))).ToList();
        RecInfo.Text = $"Demonstrações gravadas: {m.Demonstrations}. Rotinas: {m.Routines} ({m.ApprovedRoutines} aprovadas).";
    }

    void OnLearningRefresh(object sender, RoutedEventArgs e) => RefreshLearning();

    void OnHabitConfirm(object sender, RoutedEventArgs e) => Guarded(() =>
    {
        int i = HabitList.SelectedIndex;
        if (i < 0 || i >= habits.Count) { Info("Selecione um hábito."); return; }
        eng.Memory.Add(MemoryKind.LongTerm, "Hábito confirmado: " + habits[i].Describe(), new[] { "habito" }, 0.8);
        eng.Audit.Log("usuario", "confirmar_habito", habits[i].Key);
        Info("Hábito confirmado e guardado na memória de longo prazo.");
    });

    void RefreshRecSteps()
    {
        RecSteps.ItemsSource = null;
        RecSteps.ItemsSource = recSteps.Select((s, i) => $"{i + 1}. {s.Describe()}" + (s.Action == "type" && s.Value.Length > 0 ? $" = \"{s.Value}\"" : "")).ToList();
    }

    void AddRecordedStep(Step s)
    {
        if (recSteps.Count > 0)
        {
            var last = recSteps[^1];
            if (last == s) return;
            if (s.Action == "type" && last.Action == "type" && last.App == s.App && last.Target == s.Target)
            {
                recSteps[^1] = s; // junta digitação contínua num passo só
                RefreshRecSteps();
                return;
            }
        }
        recSteps.Add(s);
        RefreshRecSteps();
    }

    void OnRecStart(object sender, RoutedEventArgs e) => Guarded(() =>
    {
        if (string.IsNullOrWhiteSpace(TaskName.Text)) { Info("Dê um nome à tarefa."); return; }
        if (eng.Guard.Mode < Mode.Learner) { Warn("Mude para o modo Aprendiz (ou superior) em Privacidade e permissões."); return; }
        if (!eng.Guard.CaptureActive) { Warn("Inicie a observação (botão no topo) antes de gravar."); return; }
        recSteps.Clear();
        RefreshRecSteps();
        recorder = new DemoRecorder(app => eng.Guard.CaptureActive && eng.Guard.CanObserve(app),
                                    step => Dispatcher.InvokeAsync(() => AddRecordedStep(step)));
        recorder.Start();
        RecBadge.Visibility = Visibility.Visible;
        BtnRecStart.IsEnabled = false;
        BtnRecStop.IsEnabled = true;
        eng.Audit.Log("usuario", "gravar_demonstracao", TaskName.Text);
    });

    void StopRecording()
    {
        recorder?.Stop();
        recorder = null;
        RecBadge.Visibility = Visibility.Collapsed;
        BtnRecStart.IsEnabled = true;
        BtnRecStop.IsEnabled = false;
    }

    void OnRecStop(object sender, RoutedEventArgs e) => StopRecording();

    void OnRecSave(object sender, RoutedEventArgs e) => Guarded(() =>
    {
        StopRecording();
        string task = TaskName.Text.Trim();
        if (recSteps.Count == 0) { Info("Nenhum passo gravado. Confira se os aplicativos usados estão autorizados."); return; }
        var routine = eng.Teach(task, recSteps.ToList());
        int demos = eng.Learner.Routines.DemonstrationCount(task);
        if (!TaskName.Items.Contains(task)) TaskName.Items.Add(task);
        recSteps.Clear();
        RefreshRecSteps();
        RefreshLearning();
        if (routine == null)
            Info($"Demonstração {demos} de \"{task}\" registrada. Faça mais {Math.Max(0, RoutineLearner.MinDemos - demos)} vez(es) igual para formar a rotina.");
        else if (!routine.Approved)
            Info($"Rotina \"{task}\" identificada após {routine.Support} demonstrações iguais. Revise e aprove em Automações.");
        else
            Info($"Demonstração registrada. A rotina \"{task}\" continua aprovada.");
    });

    void OnRecDiscard(object sender, RoutedEventArgs e)
    {
        StopRecording();
        recSteps.Clear();
        RefreshRecSteps();
    }

    void OnRecRemoveStep(object sender, RoutedEventArgs e)
    {
        int i = RecSteps.SelectedIndex;
        if (i >= 0 && i < recSteps.Count) { recSteps.RemoveAt(i); RefreshRecSteps(); }
    }

    void OnRecAddStep(object sender, RoutedEventArgs e)
    {
        string action = (StepAction.SelectedItem as ComboBoxItem)?.Content as string ?? "click";
        string app = StepApp.Text.Trim().ToLowerInvariant();
        if (Step.IsFileAction(action)) app = app.Length > 0 ? app : "arquivos";
        if (app.Length == 0) { Info("Informe o aplicativo (nome do processo)."); return; }
        if (StepTarget.Text.Trim().Length == 0 && action is not ("focus" or "open")) { Info("Informe o alvo."); return; }
        recSteps.Add(new Step(app, action, StepTarget.Text.Trim(), StepValue.Text));
        RefreshRecSteps();
    }

    // =====================================================================================
    // Memórias
    // =====================================================================================
    MemoryKind? FilterKind => MemFilter.SelectedIndex switch
    {
        1 => MemoryKind.ShortTerm, 2 => MemoryKind.LongTerm, 3 => MemoryKind.Episodic, 4 => MemoryKind.Semantic, _ => null,
    };

    MemoryKind NewKind => MemKind.SelectedIndex switch
    {
        0 => MemoryKind.ShortTerm, 2 => MemoryKind.Episodic, 3 => MemoryKind.Semantic, _ => MemoryKind.LongTerm,
    };

    static MemRow Row(MemoryItem m) => new(m.Id, m.Kind.Pt(), m.Content, string.Join(", ", m.Tags), m.Score > 0 ? $"{m.Importance:0.00} (rel. {m.Score:0.00})" : $"{m.Importance:0.00}",
        m.Source, m.AccessCount, DateTimeOffset.FromUnixTimeMilliseconds((long)(m.Updated * 1000)).LocalDateTime.ToString("g"));

    void ShowMemories(IEnumerable<MemoryItem> items)
    {
        MemGrid.ItemsSource = items.Select(Row).ToList();
        MemInfo.Text = $"{eng.Memory.Count()} memórias no total · curto {eng.Memory.Count(MemoryKind.ShortTerm)} · longo {eng.Memory.Count(MemoryKind.LongTerm)} · " +
                       $"episódicas {eng.Memory.Count(MemoryKind.Episodic)} · semânticas {eng.Memory.Count(MemoryKind.Semantic)}";
    }

    void RefreshMemories() => ShowMemories(eng.Memory.List(FilterKind, 500));
    void OnMemList(object sender, RoutedEventArgs e) => RefreshMemories();
    void OnMemFilterChanged(object sender, SelectionChangedEventArgs e) { if (!loading) RefreshMemories(); }

    void OnMemSearch(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(MemQuery.Text)) { RefreshMemories(); return; }
        ShowMemories(eng.Memory.Search(MemQuery.Text, FilterKind, 50, 0.1));
    }

    long? SelectedMemoryId => (MemGrid.SelectedItem as MemRow)?.Id;

    void OnMemSelected(object sender, SelectionChangedEventArgs e)
    {
        if (MemGrid.SelectedItem is MemRow r) { MemText.Text = r.Conteudo; MemTags.Text = r.Etiquetas; }
    }

    static string[] Tags(string text) => text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    void OnMemAdd(object sender, RoutedEventArgs e) => Guarded(() =>
    {
        long id = eng.Memory.Add(NewKind, MemText.Text, Tags(MemTags.Text), 0.6);
        eng.Audit.Log("usuario", "adicionar_memoria", "#" + id);
        MemText.Clear();
        RefreshMemories();
    });

    void OnMemEdit(object sender, RoutedEventArgs e) => Guarded(() =>
    {
        if (SelectedMemoryId is not long id) { Info("Selecione uma memória na tabela."); return; }
        eng.Memory.Update(id, MemText.Text, Tags(MemTags.Text));
        eng.Audit.Log("usuario", "editar_memoria", "#" + id);
        RefreshMemories();
    });

    void OnMemDelete(object sender, RoutedEventArgs e)
    {
        if (SelectedMemoryId is not long id) { Info("Selecione uma memória na tabela."); return; }
        if (!Ask("Excluir a memória selecionada?")) return;
        eng.Memory.Delete(id);
        eng.Audit.Log("usuario", "excluir_memoria", "#" + id);
        RefreshMemories();
    }

    void OnMemForget(object sender, RoutedEventArgs e) => Guarded(() =>
    {
        string q = MemQuery.Text.Trim();
        if (q.Length == 0) { Info("Digite o assunto na caixa de busca."); return; }
        int n = eng.Memory.Search(q, null, 200, 0.35, touch: false).Count;
        if (n == 0) { Info("Nenhuma memória parecida encontrada."); return; }
        if (!Ask($"Esquecer {n} memória(s) parecidas com \"{q}\"? Isso não pode ser desfeito.")) return;
        Info($"{eng.Forget(query: q)} memória(s) esquecida(s).");
        RefreshMemories();
    });

    async void OnMemConsolidate(object sender, RoutedEventArgs e)
    {
        var r = await Task.Run(() => eng.Memory.Consolidate());
        eng.Audit.Log("usuario", "consolidar", $"{r.Expired}/{r.Merged}/{r.Promoted}");
        Info($"Consolidação: {r.Expired} expirada(s) removida(s), {r.Merged} duplicata(s) fundida(s), {r.Promoted} promovida(s) para longo prazo.");
        RefreshMemories();
    }

    void OnMemExport(object sender, RoutedEventArgs e) => Guarded(() =>
    {
        var d = new Microsoft.Win32.SaveFileDialog { Filter = "JSON|*.json", FileName = $"memorias-nexus-{DateTime.Now:yyyy-MM-dd}.json" };
        if (d.ShowDialog(this) != true) return;
        int n = eng.Memory.Export(d.FileName);
        eng.Audit.Log("usuario", "exportar_memorias", $"{n} → {d.FileName}");
        Info($"{n} memória(s) exportada(s).");
    });

    // =====================================================================================
    // Conhecimentos
    // =====================================================================================
    void RefreshKnowledge()
    {
        KnowList.ItemsSource = eng.Memory.List(MemoryKind.Semantic, 300).Select(m => m.Content).ToList();
        CmdGrid.ItemsSource = eng.Learner.Commands.LabelCounts.Select(kv => new CmdRow(kv.Key, kv.Value)).OrderBy(r => r.Acao).ToList();
        var m = eng.Learner.Metrics();
        CmdInfo.Text = $"{m.CommandExamples} exemplos · acerto medido antes de cada treino: {Pct(m.CommandAccuracy)} ({m.CommandPredictions} medições) · correções feitas: {m.Corrections}";
    }

    void OnKnowAdd(object sender, RoutedEventArgs e) => Guarded(() =>
    {
        long id = eng.Memory.Add(MemoryKind.Semantic, KnowText.Text, new[] { "conceito" }, 0.6);
        eng.Audit.Log("usuario", "aprender_conceito", "#" + id);
        KnowText.Clear();
        RefreshKnowledge();
    });

    void OnKnowFix(object sender, RoutedEventArgs e) => Guarded(() =>
    {
        var r = eng.Memory.Correct(FixAbout.Text, FixNew.Text);
        eng.Audit.Log("usuario", "corrigir", r == null ? "sem correspondência" : "#" + r.Id);
        Info(r == null ? "Não encontrei esse conhecimento." : $"Corrigido: {r.Content}");
        RefreshKnowledge();
    });

    void OnCmdTeach(object sender, RoutedEventArgs e) => Guarded(() =>
    {
        eng.Learner.TeachCommand(CmdPhrase.Text.Trim(), CmdAction.Text.Trim());
        eng.Audit.Log("usuario", "ensinar_comando", CmdAction.Text.Trim());
        CmdPhrase.Clear();
        RefreshKnowledge();
    });

    void OnCmdUnlearn(object sender, RoutedEventArgs e)
    {
        if (CmdGrid.SelectedItem is not CmdRow r) { Info("Selecione uma ação."); return; }
        if (!Ask($"Esquecer todos os exemplos da ação \"{r.Acao}\"?")) return;
        eng.Learner.Commands.Unlearn(r.Acao);
        eng.Audit.Log("usuario", "esquecer_comando", r.Acao);
        RefreshKnowledge();
    }

    // =====================================================================================
    // Automações
    // =====================================================================================
    void RefreshRoutines()
    {
        RoutineGrid.ItemsSource = eng.Learner.Routines.All().Select(r => new RoutineRow(r.Name, r.Steps.Count, r.Support,
            r.Approved ? "sim" : "não", r.Runs, r.Failures, r.Runs == 0 ? "sem execuções" : $"{r.Reliability:P0}", r.LastError ?? "")).ToList();
        RoutineSteps.Text = "";
    }

    string? SelectedRoutine => (RoutineGrid.SelectedItem as RoutineRow)?.Nome;

    void OnRoutineSelected(object sender, SelectionChangedEventArgs e)
    {
        var r = SelectedRoutine == null ? null : eng.Learner.Routines.Get(SelectedRoutine);
        RoutineSteps.Text = r == null ? "" : string.Join("\n", r.Steps.Select((s, i) => $"{i + 1}. {s.Describe()}{(Guard.SensitiveActions.Contains(s.Action) ? "  [pede confirmação]" : "")}"));
    }

    void OnRoutineApprove(object sender, RoutedEventArgs e)
    {
        if (SelectedRoutine is not string n) { Info("Selecione uma rotina."); return; }
        var r = eng.Learner.Routines.Get(n)!;
        if (!Ask($"Aprovar a rotina \"{n}\"?\n\n{string.Join("\n", r.Steps.Select((s, i) => $"{i + 1}. {s.Describe()}"))}\n\nEla só executará no modo Automação supervisionada e quando você pedir.")) return;
        eng.ApproveRoutine(n);
        RefreshRoutines();
    }

    void OnRoutineRevoke(object sender, RoutedEventArgs e)
    {
        if (SelectedRoutine is string n) { eng.ApproveRoutine(n, false); RefreshRoutines(); }
    }

    async void OnRoutineRun(object sender, RoutedEventArgs e)
    {
        if (SelectedRoutine is not string n) { Info("Selecione uma rotina."); return; }
        if (eng.Guard.Mode != Mode.Supervised) { Warn("Para executar, mude para o modo 4 (Automação supervisionada) em Privacidade e permissões."); return; }
        runCts = new CancellationTokenSource();
        var r = await Task.Run(() => eng.RunRoutine(n, runCts.Token));
        RefreshRoutines();
        if (r.Ok) Info($"Rotina \"{n}\" concluída: {r.Executed} passo(s).");
        else Warn($"Rotina \"{n}\" interrompida após {r.Executed} passo(s):\n{r.Reason}");
    }

    void OnRoutineDelete(object sender, RoutedEventArgs e)
    {
        if (SelectedRoutine is not string n) return;
        if (!Ask($"Excluir a rotina \"{n}\" e todas as suas demonstrações?")) return;
        eng.Learner.Routines.Delete(n);
        eng.Audit.Log("usuario", "excluir_rotina", n);
        RefreshRoutines();
    }

    void RefreshFolders()
    {
        var folders = eng.Guard.Permissions.AllowedFolders;
        FolderList.ItemsSource = folders.ToList();
        FileFolder.ItemsSource = folders.ToList();
        if (FileFolder.SelectedIndex < 0 && folders.Count > 0) FileFolder.SelectedIndex = 0;
    }

    string? SelectedFolder => FileFolder.SelectedItem as string;

    void OnOrganizePreview(object sender, RoutedEventArgs e) => Guarded(() =>
    {
        if (SelectedFolder is not string f) { Info("Adicione uma pasta permitida em Privacidade e permissões."); return; }
        var plan = eng.Files.PlanOrganize(f);
        OrganizePreview.ItemsSource = plan.Count == 0 ? new List<string> { "Nada para organizar." }
            : plan.Select(m => $"{Path.GetFileName(m.From)}  →  {Path.GetFileName(Path.GetDirectoryName(m.To))}").ToList();
    });

    void OnOrganizeRun(object sender, RoutedEventArgs e) => Guarded(() =>
    {
        if (SelectedFolder is not string f) return;
        int count = eng.Files.PlanOrganize(f).Count;
        if (count == 0) { Info("Nada para organizar."); return; }
        if (!Ask($"Mover {count} arquivo(s) para subpastas por tipo em:\n{f}\n\nNenhum arquivo será apagado ou sobrescrito.")) return;
        int n = eng.Files.Organize(f);
        eng.Audit.Log("usuario", "organizar_pasta", $"{f}: {n} arquivos");
        Info($"{n} arquivo(s) organizados.");
        OrganizePreview.ItemsSource = null;
    });

    void OnCreateDoc(object sender, RoutedEventArgs e) => Guarded(() =>
    {
        if (SelectedFolder is not string f) { Info("Escolha uma pasta permitida."); return; }
        if (string.IsNullOrWhiteSpace(DocName.Text)) { Info("Dê um nome ao documento."); return; }
        string path = eng.Files.CreateDocument(Path.Combine(f, DocName.Text.Trim()), DocContent.Text);
        eng.Audit.Log("usuario", "criar_documento", path);
        Info("Documento criado: " + path);
    });

    void OnPickCsv(object sender, RoutedEventArgs e)
    {
        var d = new Microsoft.Win32.OpenFileDialog { Filter = "Planilhas CSV|*.csv" };
        if (d.ShowDialog(this) == true) { csvPath = d.FileName; CsvPath.Text = Path.GetFileName(csvPath); }
    }

    void OnSortCsv(object sender, RoutedEventArgs e) => Guarded(() =>
    {
        if (csvPath == null) { Info("Escolha uma planilha CSV."); return; }
        string outPath = eng.Files.SortCsv(csvPath, CsvColumn.Text, CsvDesc.IsChecked == true);
        eng.Audit.Log("usuario", "ordenar_csv", outPath);
        Info("Planilha ordenada salva como:\n" + outPath);
    });

    // =====================================================================================
    // Histórico e estatísticas
    // =====================================================================================
    void RefreshAudit()
    {
        AuditGrid.ItemsSource = eng.Audit.Recent(500).Select(a => new AuditRow(a.Id,
            DateTimeOffset.FromUnixTimeMilliseconds((long)(a.Ts * 1000)).LocalDateTime.ToString("dd/MM HH:mm:ss"), a.Actor, a.Action, a.Detail)).ToList();
        bool ok = eng.AuditOk(force: true);
        AuditStatus.Text = ok ? $"Cadeia íntegra ({eng.Audit.Count} registros)." : "ATENÇÃO: o histórico foi alterado fora do programa.";
        AuditStatus.Foreground = ok ? (Brush)FindResource("Cyan") : (Brush)FindResource("Danger");
    }

    void OnAuditRefresh(object sender, RoutedEventArgs e) => RefreshAudit();

    void RefreshStats()
    {
        var s = eng.Stats(verifyAudit: false);
        var m = s.Learning;
        var total = Win32.TotalRam();
        StatsText.Text =
            $"Processo NEXUS ........ CPU {s.CpuPercent:0.0}%  ·  RAM {s.RamMb:0} MB" + (total is long t ? $" de {t / 1048576} MB do sistema" : "") + "\n" +
            $"Banco de dados ........ {s.StorageMb:0.00} MB (limite {s.StorageLimitMb} MB) · criptografia: {(s.Encrypted ? "ativa (AES-256 + DPAPI)" : "desativada")}\n" +
            $"Memórias .............. {s.Memories} (curto {s.ShortTerm}, longo {s.LongTerm}, episódicas {s.Episodic}, semânticas {s.Semantic})\n" +
            $"Telas conhecidas ...... {s.Screens}\n" +
            $"Atividades registradas  {m.Activities}\n" +
            $"Demonstrações ......... {m.Demonstrations}  ·  rotinas {m.Routines} ({m.ApprovedRoutines} aprovadas)\n" +
            $"Execuções de rotinas .. {m.RoutineRuns}  ·  sucesso {Pct(m.RoutineSuccessRate)}\n" +
            $"Previsão de atividade . {Pct(m.HabitPredictionAccuracy)} em {m.HabitPredictions} previsões\n" +
            $"Previsão de passos .... {Pct(m.StepPredictionAccuracy)} em {m.StepPredictionsResolved} conferidas\n" +
            $"Comandos .............. {m.CommandExamples} exemplos · acerto {Pct(m.CommandAccuracy)} em {m.CommandPredictions}\n" +
            $"Correções ............. {m.Corrections}  ·  feedback +{m.FeedbackPositive} / -{m.FeedbackNegative}\n" +
            $"Modelo de linguagem ... {s.Model}\n" +
            $"OCR ................... {App.Ocr.Language}";
        TopApps.ItemsSource = eng.Learner.Habits.TopApps(15).Select(x => $"{x.App}: {x.Count} vezes").ToList();
    }

    void OnStatsRefresh(object sender, RoutedEventArgs e) => RefreshStats();

    // =====================================================================================
    // Personalidade
    // =====================================================================================
    void LoadPersona()
    {
        var p = eng.Persona;
        PName.Text = p.AiName; PUser.Text = p.UserName; PTreat.Text = p.Treatment;
        PHumor.Value = p.Humor; PFormal.Value = p.Formality; PProact.Value = p.Proactivity;
        PFreq.Text = p.SuggestionIntervalMinutes.ToString();
        PGoals.Text = p.Goals; PPrefs.Text = p.CommunicationPreferences;
        AiNameText.Text = p.AiName;
        Title = $"{p.AiName} — NEXUS AI";
    }

    void OnPersonaSave(object sender, RoutedEventArgs e)
    {
        var p = new Personality
        {
            AiName = string.IsNullOrWhiteSpace(PName.Text) ? "NEXUS" : PName.Text.Trim(),
            UserName = PUser.Text.Trim(),
            Treatment = PTreat.Text.Trim(),
            Humor = (int)PHumor.Value,
            Formality = (int)PFormal.Value,
            Proactivity = (int)PProact.Value,
            SuggestionIntervalMinutes = ParseInt(PFreq.Text, 30, 5, 600),
            Goals = PGoals.Text.Trim(),
            CommunicationPreferences = PPrefs.Text.Trim(),
        };
        eng.SavePersona(p);
        LoadPersona();
        PPreview.Text = "Prévia: " + p.Greeting(DateTime.Now);
    }

    // =====================================================================================
    // Configurações
    // =====================================================================================
    void LoadSettings()
    {
        var s = eng.Resources.Settings;
        SEco.IsChecked = s.EcoMode;
        SCpu.Value = s.CpuLimitPercent;
        SMin.Text = s.CaptureMinSeconds.ToString();
        SMax.Text = s.CaptureMaxSeconds.ToString();
        SStorage.Text = s.StorageLimitMb.ToString();
        SRetention.Text = s.ActivityRetentionDays.ToString();
        ChkOcr.IsChecked = s.OcrEnabled;
        ChkElements.IsChecked = s.ElementsEnabled;
        try { SStartup.IsChecked = StartupRegistration.IsEnabled(); } catch { SStartup.IsEnabled = false; }
        SInfo.Text = $"Versão 1.0.0 · dados em: {App.DataDir}{(App.Portable ? " (modo portátil)" : "")} · " +
                     $"criptografia do banco: {(eng.Cipher.Enabled ? "ativa" : "desativada")} · sem telemetria e sem envio de dados.";
    }

    void OnResourcesSave(object sender, RoutedEventArgs e)
    {
        var s = eng.Resources.Settings;
        s.EcoMode = SEco.IsChecked == true;
        s.CpuLimitPercent = (int)SCpu.Value;
        s.CaptureMinSeconds = ParseInt(SMin.Text, 1, 1, 60);
        s.CaptureMaxSeconds = ParseInt(SMax.Text, 15, s.CaptureMinSeconds, 300);
        s.StorageLimitMb = ParseInt(SStorage.Text, 500, 50, 100000);
        s.ActivityRetentionDays = ParseInt(SRetention.Text, 180, 7, 3650);
        eng.Resources.Save(s);
        eng.Audit.Log("usuario", "configurar_desempenho", $"eco={s.EcoMode} cpu={s.CpuLimitPercent}% armazenamento={s.StorageLimitMb}MB");
        LoadSettings();
        ApplyAnimations();
        Info("Configurações de desempenho salvas.");
    }

    async void OnMaintain(object sender, RoutedEventArgs e)
    {
        var r = await Task.Run(() => eng.Maintain(force: true));
        Info($"Manutenção concluída: {r.Memory.Expired} memórias expiradas, {r.Memory.Merged} fundidas, {r.Memory.Promoted} promovidas, " +
             $"{r.ActivitiesPurged} atividades antigas e {r.TempFiles} temporários removidos. Banco compactado." +
             (r.OverLimit ? "\nAinda acima do limite de armazenamento: aumente o limite ou esqueça dados antigos." : ""));
    }

    void LoadLlm()
    {
        var s = eng.LlmSettings;
        LEnabled.IsChecked = s.Enabled;
        LServer.Text = s.ServerPath; LModel.Text = s.ModelPath;
        LThreads.Text = s.Threads.ToString(); LCtx.Text = s.ContextSize.ToString(); LTokens.Text = s.MaxTokens.ToString();
        LIdle.Text = s.IdleUnloadMinutes.ToString(); LPort.Text = s.Port.ToString();
        LInfo.Text = eng.Llm.Description;
    }

    void OnPickServer(object sender, RoutedEventArgs e)
    {
        var d = new Microsoft.Win32.OpenFileDialog { Filter = "llama-server|llama-server.exe|Programas|*.exe" };
        if (d.ShowDialog(this) == true) LServer.Text = d.FileName;
    }

    void OnPickModel(object sender, RoutedEventArgs e)
    {
        var d = new Microsoft.Win32.OpenFileDialog { Filter = "Modelos GGUF|*.gguf" };
        if (d.ShowDialog(this) == true) LModel.Text = d.FileName;
    }

    void OnLlmSave(object sender, RoutedEventArgs e)
    {
        var s = new LlmSettings
        {
            Enabled = LEnabled.IsChecked == true,
            ServerPath = LServer.Text.Trim(),
            ModelPath = LModel.Text.Trim(),
            Threads = ParseInt(LThreads.Text, 4, 1, Environment.ProcessorCount),
            ContextSize = ParseInt(LCtx.Text, 2048, 512, 32768),
            MaxTokens = ParseInt(LTokens.Text, 256, 16, 4096),
            IdleUnloadMinutes = ParseInt(LIdle.Text, 5, 0, 600),
            Port = ParseInt(LPort.Text, 8089, 1024, 65535),
        };
        eng.ConfigureLlm(s);
        eng.Audit.Log("usuario", "configurar_llm", $"ativo={s.Enabled} modelo={Path.GetFileName(s.ModelPath)}");
        string check = eng.Llm is LlamaServerModel m ? m.CheckResources().Why : "modelo desativado";
        LInfo.Text = $"{eng.Llm.Description} — verificação: {check}";
    }

    async void OnLlmTest(object sender, RoutedEventArgs e)
    {
        if (!eng.LlmConfigured) { Info("Ative e salve a configuração do modelo primeiro."); return; }
        LInfo.Text = "carregando o modelo e testando… (pode levar até 1 minuto na primeira vez)";
        var sw = Stopwatch.StartNew();
        try
        {
            string r = await eng.Llm.ChatAsync(eng.Persona.SystemPrompt(""), "Responda em uma frase curta: você está funcionando?", CancellationToken.None);
            LInfo.Text = $"OK em {sw.Elapsed.TotalSeconds:0.0} s: {r}";
        }
        catch (Exception ex) { LInfo.Text = "Falhou: " + ex.Message; }
    }

    void OnLlmUnload(object sender, RoutedEventArgs e)
    {
        eng.Llm.Unload();
        LInfo.Text = eng.Llm.Description;
    }

    void LoadVoice()
    {
        var v = eng.Db.GetSetting("voice", new VoiceSettings());
        VVoice.ItemsSource = App.Voice.Voices;
        VVoice.SelectedItem = App.Voice.Voices.Contains(v.Voice) ? v.Voice : null;
        VRate.Value = v.Rate;
        VVolume.Value = v.Volume;
        VWake.IsChecked = v.UseWakeWord;
        VWakeWord.Text = v.WakeWord;
        ChkSpeak.IsChecked = v.SpeakReplies;
        App.Voice.Configure(v);
        var recs = App.Voice.Recognizers;
        VInfoText.Text = (App.Voice.Voices.Count == 0 ? "Nenhuma voz de síntese instalada. " : $"{App.Voice.Voices.Count} voz(es) instalada(s). ") +
                         (recs.Count == 0 ? "Reconhecimento de fala offline: nenhum reconhecedor instalado no Windows (o botão Falar avisará)."
                                          : "Reconhecedores: " + string.Join("; ", recs));
    }

    void OnVoiceSave(object sender, RoutedEventArgs e)
    {
        var v = new VoiceSettings
        {
            Voice = VVoice.SelectedItem as string ?? "",
            Rate = (int)VRate.Value,
            Volume = (int)VVolume.Value,
            UseWakeWord = VWake.IsChecked == true,
            WakeWord = string.IsNullOrWhiteSpace(VWakeWord.Text) ? "nexus" : VWakeWord.Text.Trim(),
            SpeakReplies = ChkSpeak.IsChecked == true,
        };
        eng.Db.SetSetting("voice", v);
        App.Voice.Configure(v);
        Info("Voz salva.");
    }

    void OnVoiceTest(object sender, RoutedEventArgs e)
    {
        OnVoiceSave(sender, e);
        App.Voice.Speak($"Olá. Eu sou {eng.Persona.AiName}, rodando localmente no seu computador.");
    }

    void OnStartupToggle(object sender, RoutedEventArgs e)
    {
        if (loading) return;
        try
        {
            bool on = SStartup.IsChecked == true;
            StartupRegistration.Set(on, Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "NexusAI.exe"));
            eng.Audit.Log("usuario", "iniciar_com_windows", on ? "ativado" : "desativado");
        }
        catch (Exception ex) { Warn("Não foi possível alterar a inicialização: " + ex.Message); }
    }

    void OnOpenData(object sender, RoutedEventArgs e)
    {
        try { using (Process.Start(new ProcessStartInfo("explorer.exe", $"\"{App.DataDir}\"") { UseShellExecute = true })) { } }
        catch (Exception ex) { Warn(ex.Message); }
    }

    // =====================================================================================
    // Privacidade e permissões
    // =====================================================================================
    void OnModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (loading || ModeBox.SelectedItem is not ComboBoxItem ci) return;
        var mode = (Mode)int.Parse((string)ci.Tag);
        if (mode == eng.Guard.Mode) return;
        if (mode == Mode.Supervised && !Ask("No modo Automação supervisionada o NEXUS pode executar rotinas que você aprovou, nos apps com permissão de automação. Continuar?"))
        {
            loading = true;
            foreach (var item in ModeBox.Items)
                if (item is ComboBoxItem c2 && (string)c2.Tag == ((int)eng.Guard.Mode).ToString()) ModeBox.SelectedItem = c2;
            loading = false;
            return;
        }
        eng.Guard.SetMode(mode);
    }

    void OnPermAppsOpen(object? sender, EventArgs e)
    {
        var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in Process.GetProcesses())
        {
            try { if (p.MainWindowHandle != IntPtr.Zero && p.Id != Environment.ProcessId) names.Add(p.ProcessName.ToLowerInvariant()); }
            catch { }
            finally { p.Dispose(); }
        }
        string current = PermApp.Text;
        PermApp.ItemsSource = names.ToList();
        PermApp.Text = current;
    }

    void RefreshPermissions()
    {
        var p = eng.Guard.Permissions;
        PermGrid.ItemsSource = p.Apps.OrderBy(a => a.Key).Select(a => new PermRow(a.Key, a.Value.Observe ? "sim" : "não", a.Value.Automate ? "sim" : "não")).ToList();
        ExcludedText.Text = "Nunca observados: " + string.Join(", ", p.Excluded) +
                            ". Também são ignoradas janelas com senha, login, paciente, prontuário, exame, cartão, PIX, boleto ou extrato no título.";
        PrivacyInfo.Text = $"Tudo fica neste computador, em {App.DataDir}. Nenhuma telemetria, nenhum envio automático. " +
                           $"Texto das memórias {(eng.Cipher.Enabled ? "criptografado com AES-256, chave protegida pela sua conta do Windows (DPAPI)" : "SEM criptografia")}. " +
                           "Imagens de tela não são gravadas. CPF, CNPJ, cartões, senhas e tokens são removidos antes de gravar. " +
                           "Texto lido na tela é tratado só como dado e não muda permissões. O histórico de auditoria registra cada ação.";
    }

    void OnPermSelected(object sender, SelectionChangedEventArgs e)
    {
        if (PermGrid.SelectedItem is not PermRow r) return;
        PermApp.Text = r.Aplicativo;
        PermObserve.IsChecked = r.Observar == "sim";
        PermAutomate.IsChecked = r.Automatizar == "sim";
    }

    string PermName => PermApp.Text.Trim().ToLowerInvariant().Replace(".exe", "");

    void OnPermAllow(object sender, RoutedEventArgs e) => Guarded(() =>
    {
        if (PermName.Length == 0) { Info("Informe o aplicativo."); return; }
        if (eng.Guard.IsExcluded(PermName)) { Warn($"\"{PermName}\" está na lista de exclusão (ex.: bancos e gerenciadores de senha). Remova da exclusão antes, se tiver certeza."); return; }
        eng.Guard.AllowApp(PermName, PermObserve.IsChecked == true, PermAutomate.IsChecked == true);
        RefreshPermissions();
    });

    void OnPermRevoke(object sender, RoutedEventArgs e) { eng.Guard.RevokeApp(PermName); RefreshPermissions(); }

    void OnPermExclude(object sender, RoutedEventArgs e)
    {
        if (PermName.Length == 0) return;
        eng.Guard.RevokeApp(PermName);
        eng.Guard.ExcludeApp(PermName);
        RefreshPermissions();
    }

    void OnPermUnexclude(object sender, RoutedEventArgs e)
    {
        if (PermName.Length == 0) return;
        if (!Ask($"Remover \"{PermName}\" da lista de exclusão? Ele continuará sem permissão até você autorizar.")) return;
        eng.Guard.UnexcludeApp(PermName);
        RefreshPermissions();
    }

    void OnFolderAdd(object sender, RoutedEventArgs e) => Guarded(() =>
    {
        var d = new Microsoft.Win32.OpenFolderDialog { Title = "Pasta que o NEXUS poderá organizar" };
        if (d.ShowDialog(this) != true) return;
        eng.Guard.AllowFolder(d.FolderName);
        RefreshFolders();
    });

    void OnFolderRemove(object sender, RoutedEventArgs e)
    {
        if (FolderList.SelectedItem is string f) { eng.Guard.RevokeFolder(f); RefreshFolders(); }
    }

    async void OnForgetAll(object sender, RoutedEventArgs e)
    {
        if (!Ask("Apagar TODAS as memórias, hábitos, telas, demonstrações, rotinas e treinamentos?")) return;
        if (!Ask("Tem certeza? Isso não pode ser desfeito. (O histórico de auditoria é mantido.)")) return;
        await Task.Run(() => eng.ForgetEverything());
        Info("Tudo foi esquecido.");
        RefreshPermissions();
    }
}
