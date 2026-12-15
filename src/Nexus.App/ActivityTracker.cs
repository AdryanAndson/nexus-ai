using System.Windows.Threading;
using Nexus.Core;

namespace Nexus.App;

/// <summary>
/// Observa SOMENTE a janela ativa (nome do programa + título), SOMENTE se o usuário iniciou a observação e o app foi autorizado.
/// Frequência adaptativa: dobra o intervalo (até 10 s) enquanto nada muda e volta a 1 s ao detectar mudança.
/// Também grava demonstrações: cada troca de janela autorizada vira um passo "focus".
/// </summary>
public sealed class ActivityTracker
{
    readonly NexusEngine eng;
    readonly DispatcherTimer timer = new();
    string last = "";
    int interval = 1000;
    public bool Recording { get; private set; }
    public List<Step> Recorded { get; } = new();
    public event Action<string>? Changed;

    public ActivityTracker(NexusEngine eng)
    {
        this.eng = eng;
        timer.Interval = TimeSpan.FromMilliseconds(interval);
        timer.Tick += (_, _) => Tick();
        timer.Start();
    }

    public void StartRecording() { Recorded.Clear(); Recording = true; last = ""; }
    public List<Step> StopRecording() { Recording = false; return Recorded.ToList(); }

    void Tick()
    {
        var fg = Native.Foreground();
        string sig = fg == null ? "" : fg.Value.App + "|" + fg.Value.Title;
        if (fg != null && sig != last && eng.Guard.Observing && !eng.Guard.Paused && !eng.Guard.Stopped)
        {
            var r = eng.Observe(fg.Value.App, fg.Value.Title, fg.Value.Title);
            if (r != null)
            {
                interval = 1000;
                if (Recording && eng.Guard.CanObserve(fg.Value.App))
                    Recorded.Add(new Step(fg.Value.App.ToLowerInvariant(), "focus", ""));
                Changed?.Invoke($"{fg.Value.App}: {r.Title}");
            }
        }
        else interval = Math.Min(10000, interval * 2);
        last = sig;
        timer.Interval = TimeSpan.FromMilliseconds(interval);
    }
}
