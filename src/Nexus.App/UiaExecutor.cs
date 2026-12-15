using System.Diagnostics;
using System.Windows.Automation;
using Nexus.Core;

namespace Nexus.App;

/// <summary>
/// Executor real baseado em Windows UI Automation. Ações suportadas (qualquer outra é recusada, nunca simulada):
///   open  : inicia o programa (Target = nome do executável ou caminho)
///   focus : traz para frente a janela do processo App
///   click : aciona (InvokePattern) o controle cujo Name = Target na janela do processo App
///   type  : define o texto (ValuePattern) do controle cujo Name = Target com Value
/// </summary>
public sealed class UiaExecutor : IExecutor
{
    public void Execute(Step s)
    {
        switch (s.Action)
        {
            case "open": Process.Start(new ProcessStartInfo(s.Target.Length > 0 ? s.Target : s.App) { UseShellExecute = true }); break;
            case "focus": Native.SetForegroundWindow(MainWindowOf(s.App)); break;
            case "click":
                if (Find(s).GetCurrentPattern(InvokePattern.Pattern) is InvokePattern ip) ip.Invoke();
                else throw new NotSupportedException("controle não suporta clique");
                break;
            case "type":
                if (Find(s).GetCurrentPattern(ValuePattern.Pattern) is ValuePattern vp) vp.SetValue(s.Value);
                else throw new NotSupportedException("controle não aceita texto");
                break;
            default: throw new NotSupportedException("ação não implementada no executor: " + s.Action);
        }
    }
    static IntPtr MainWindowOf(string app)
    {
        var p = Process.GetProcessesByName(app).FirstOrDefault(x => x.MainWindowHandle != IntPtr.Zero)
                ?? throw new InvalidOperationException("janela não encontrada: " + app);
        return p.MainWindowHandle;
    }

    static AutomationElement Find(Step s)
    {
        var win = AutomationElement.FromHandle(MainWindowOf(s.App));
        var el = win.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.NameProperty, s.Target));
        return el ?? throw new InvalidOperationException($"controle '{s.Target}' não encontrado em {s.App}");
    }
}
