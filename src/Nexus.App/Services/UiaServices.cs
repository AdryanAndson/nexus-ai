using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using Nexus.Core.Automation;
using Nexus.Core.Platform;
using Nexus.Core.Vision;

namespace Nexus.App.Services;

/// <summary>Lê os elementos de interface (botões, menus, campos) de uma janela autorizada via UI Automation.</summary>
public static class UiaInspector
{
    static readonly ControlType[] Interesting =
    {
        ControlType.Button, ControlType.MenuItem, ControlType.Edit, ControlType.ComboBox, ControlType.CheckBox,
        ControlType.RadioButton, ControlType.Hyperlink, ControlType.TabItem, ControlType.ListItem, ControlType.SplitButton,
    };

    static readonly Condition InterestingCondition =
        new OrCondition(Interesting.Select(t => (Condition)new PropertyCondition(AutomationElement.ControlTypeProperty, t)).ToArray());

    public static List<UiElementInfo> Elements(IntPtr hwnd, int max = 60)
    {
        var list = new List<UiElementInfo>();
        if (hwnd == IntPtr.Zero) return list;
        try
        {
            var root = AutomationElement.FromHandle(hwnd);
            var found = root.FindAll(TreeScope.Descendants, InterestingCondition);
            foreach (AutomationElement el in found)
            {
                if (list.Count >= max) break;
                try
                {
                    var c = el.Current;
                    if (c.IsOffscreen || c.IsPassword) continue; // campos de senha nunca são lidos
                    string type = c.ControlType.ProgrammaticName.Replace("ControlType.", "");
                    list.Add(new UiElementInfo(type, c.Name ?? "", c.AutomationId ?? ""));
                }
                catch (ElementNotAvailableException) { }
            }
        }
        catch (ElementNotAvailableException) { }
        catch (InvalidOperationException) { }
        catch (COMException) { }
        catch (ArgumentException) { }
        return list;
    }
}

/// <summary>
/// Executa passos de interface com Windows UI Automation. Ações: open, focus, click, type.
/// Qualquer outra ação é recusada (nunca simulada). Verifica a parada de emergência durante as esperas.
/// </summary>
public sealed class UiaExecutor : IExecutor
{
    readonly Func<bool> stopped;
    public UiaExecutor(Func<bool> stopped) { this.stopped = stopped; }

    public bool Supports(string action) => Step.UiActions.Contains(action);

    void Check(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (stopped()) throw new OperationCanceledException("parada de emergência");
    }

    IntPtr WaitWindow(string app, CancellationToken ct, int timeoutMs = 10000)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            Check(ct);
            var h = Win32.MainWindowOf(app);
            if (h != IntPtr.Zero) return h;
            Thread.Sleep(200);
        }
        throw new TimeoutException($"a janela de {app} não apareceu");
    }

    AutomationElement Find(Step s, CancellationToken ct)
    {
        var hwnd = WaitWindow(s.App, ct);
        Win32.BringToFront(hwnd);
        var cond = new OrCondition(
            new PropertyCondition(AutomationElement.NameProperty, s.Target),
            new PropertyCondition(AutomationElement.AutomationIdProperty, s.Target));
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < 5000)
        {
            Check(ct);
            var root = AutomationElement.FromHandle(hwnd);
            var el = root.FindFirst(TreeScope.Descendants, cond);
            if (el != null) return el;
            Thread.Sleep(250);
        }
        throw new InvalidOperationException($"controle \"{s.Target}\" não encontrado em {s.App}");
    }

    public void Execute(Step s, CancellationToken ct)
    {
        Check(ct);
        switch (s.Action)
        {
            case "open":
                {
                    string target = string.IsNullOrWhiteSpace(s.Target) ? s.App : s.Target;
                    using (Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })) { }
                    WaitWindow(s.App, ct, 20000);
                    break;
                }
            case "focus":
                Win32.BringToFront(WaitWindow(s.App, ct));
                break;
            case "click":
                {
                    var el = Find(s, ct);
                    if (el.TryGetCurrentPattern(InvokePattern.Pattern, out object p1)) ((InvokePattern)p1).Invoke();
                    else if (el.TryGetCurrentPattern(TogglePattern.Pattern, out object p2)) ((TogglePattern)p2).Toggle();
                    else if (el.TryGetCurrentPattern(SelectionItemPattern.Pattern, out object p3)) ((SelectionItemPattern)p3).Select();
                    else if (el.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out object p4)) ((ExpandCollapsePattern)p4).Expand();
                    else throw new NotSupportedException($"\"{s.Target}\" não aceita clique por automação");
                    Thread.Sleep(300);
                    break;
                }
            case "type":
                {
                    var el = Find(s, ct);
                    if (el.Current.IsPassword) throw new UnauthorizedAccessException("o NEXUS não preenche campos de senha");
                    if (!el.TryGetCurrentPattern(ValuePattern.Pattern, out object pv)) throw new NotSupportedException($"\"{s.Target}\" não aceita texto");
                    var vp = (ValuePattern)pv;
                    if (vp.Current.IsReadOnly) throw new InvalidOperationException($"\"{s.Target}\" é somente leitura");
                    vp.SetValue(s.Value);
                    break;
                }
            default:
                throw new NotSupportedException("ação de interface não implementada: " + s.Action);
        }
    }
}

/// <summary>
/// Grava demonstrações: cliques (evento Invoke) e textos digitados (mudança de valor) em apps autorizados.
/// Campos de senha são ignorados. As trocas de janela chegam pelo serviço de observação.
/// </summary>
public sealed class DemoRecorder : IDisposable
{
    readonly Func<string, bool> isAllowed;
    readonly Action<Step> onStep;
    AutomationEventHandler? invokeHandler;
    AutomationPropertyChangedEventHandler? valueHandler;
    public bool Active { get; private set; }

    public DemoRecorder(Func<string, bool> isAllowed, Action<Step> onStep)
    {
        this.isAllowed = isAllowed;
        this.onStep = onStep;
    }

    public void Start()
    {
        if (Active) return;
        invokeHandler = (s, _) => { if (s is AutomationElement el) Capture(el, "click", ""); };
        valueHandler = (s, e) => { if (s is AutomationElement el) Capture(el, "type", e.NewValue as string ?? ""); };
        // Registro em thread de segundo plano (recomendação do UI Automation).
        Task.Run(() =>
        {
            Automation.AddAutomationEventHandler(InvokePattern.InvokedEvent, AutomationElement.RootElement, TreeScope.Subtree, invokeHandler);
            Automation.AddAutomationPropertyChangedEventHandler(AutomationElement.RootElement, TreeScope.Subtree, valueHandler, ValuePattern.ValueProperty);
        }).Wait(5000);
        Active = true;
    }

    void Capture(AutomationElement el, string action, string value)
    {
        if (!Active) return;
        try
        {
            var c = el.Current;
            if (c.IsPassword || c.ProcessId == Environment.ProcessId) return;
            string app;
            using (var p = Process.GetProcessById(c.ProcessId)) app = p.ProcessName.ToLowerInvariant();
            if (!isAllowed(app)) return;
            string target = !string.IsNullOrWhiteSpace(c.Name) ? c.Name : c.AutomationId;
            if (string.IsNullOrWhiteSpace(target)) return;
            onStep(new Step(app, action, target, value));
        }
        catch (ElementNotAvailableException) { }
        catch (ArgumentException) { }
        catch (InvalidOperationException) { }
        catch (COMException) { }
    }

    public void Stop()
    {
        if (!Active) return;
        Active = false;
        Task.Run(() => { try { Automation.RemoveAllEventHandlers(); } catch { } });
    }

    public void Dispose() => Stop();
}
