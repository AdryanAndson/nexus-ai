using Nexus.Core;
using Nexus.Core.Automation;
using Nexus.Core.Data;
using Nexus.Core.Security;

namespace Nexus.Tests;

/// <summary>Motor isolado por teste: banco próprio em pasta temporária e relógio controlado.</summary>
public abstract class Fixture : IDisposable
{
    protected readonly ManualClock Clock = new(new DateTime(2026, 3, 2, 9, 0, 0)); // segunda-feira, 9h
    protected NexusEngine N;
    protected readonly List<string> TempDirs = new();

    protected Fixture() { N = Make(); }

    protected NexusEngine Make(ICipher? cipher = null, string? dir = null, IExecutor? ui = null) =>
        new(new EngineOptions { Clock = Clock, Cipher = cipher ?? NoCipher.Instance, DataDir = dir, UiExecutor = ui });

    protected string NewTempDir()
    {
        var d = Path.Combine(Path.GetTempPath(), "nexus_t_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(d);
        TempDirs.Add(d);
        return d;
    }

    protected static readonly Step[] Plan =
    {
        new("excel", "open", "planilha.xlsx"),
        new("excel", "click", "Classificar"),
        new("excel", "click", "Salvar"),
    };

    protected void Ready(Mode mode, bool automate = false)
    {
        N.Guard.AllowApp("excel", true, automate);
        N.Guard.SetMode(mode);
    }

    public virtual void Dispose()
    {
        N.Dispose();
        foreach (var d in TempDirs) try { Directory.Delete(d, true); } catch { }
    }
}
