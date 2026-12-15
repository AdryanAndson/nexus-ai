using System.Diagnostics;
using Nexus.Core.Data;

namespace Nexus.Core.Resources;

public sealed class ResourceSettings
{
    public bool EcoMode { get; set; }
    /// <summary>Limite de CPU do NEXUS (porcentagem do total do processador).</summary>
    public int CpuLimitPercent { get; set; } = 15;
    public int StorageLimitMb { get; set; } = 500;
    public bool OcrEnabled { get; set; } = true;
    public bool ElementsEnabled { get; set; } = true;
    public int CaptureMinSeconds { get; set; } = 1;
    public int CaptureMaxSeconds { get; set; } = 15;
    public int ActivityRetentionDays { get; set; } = 180;
}

public sealed record ProcessUsage(double CpuPercent, double RamMb, double ManagedMb);

/// <summary>
/// Controle de recursos: mede CPU/RAM reais do processo, reduz a frequência de análise quando a CPU
/// passa do limite (ou no modo econômico) e aplica o limite de armazenamento.
/// </summary>
public sealed class ResourceGovernor
{
    readonly Database db;
    TimeSpan lastCpu;
    DateTime lastAt = DateTime.MinValue;
    double lastCpuPercent;

    public ResourceGovernor(Database db) { this.db = db; }

    public ResourceSettings Settings => db.GetSetting("resources", new ResourceSettings());
    public void Save(ResourceSettings s) => db.SetSetting("resources", s);

    public ProcessUsage Measure()
    {
        using var p = Process.GetCurrentProcess();
        var now = DateTime.UtcNow;
        var cpu = p.TotalProcessorTime;
        if (lastAt != DateTime.MinValue)
        {
            double wall = (now - lastAt).TotalSeconds;
            if (wall > 0.2) lastCpuPercent = Math.Clamp((cpu - lastCpu).TotalSeconds / wall / Environment.ProcessorCount * 100, 0, 100);
        }
        if (lastAt == DateTime.MinValue || (now - lastAt).TotalSeconds > 0.2) { lastCpu = cpu; lastAt = now; }
        return new ProcessUsage(Math.Round(lastCpuPercent, 1), p.WorkingSet64 / 1048576.0, GC.GetTotalMemory(false) / 1048576.0);
    }

    /// <summary>Multiplicador de intervalo: 1 = normal; maior = analisar com menos frequência.</summary>
    public double LoadMultiplier(double cpuPercent)
    {
        var s = Settings;
        double m = s.EcoMode ? 2.0 : 1.0;
        if (s.CpuLimitPercent > 0 && cpuPercent > s.CpuLimitPercent) m *= Math.Min(4.0, cpuPercent / s.CpuLimitPercent);
        return m;
    }

    public bool OverStorageLimit(long extraBytes = 0) =>
        db.SizeBytes() + extraBytes > (long)Settings.StorageLimitMb * 1024 * 1024;

    /// <summary>Apaga arquivos temporários do NEXUS com mais de um dia.</summary>
    public static int CleanTemp(string tempDir, TimeSpan maxAge)
    {
        if (!Directory.Exists(tempDir)) return 0;
        int n = 0;
        foreach (var f in Directory.EnumerateFiles(tempDir))
        {
            try
            {
                if (DateTime.UtcNow - File.GetLastWriteTimeUtc(f) > maxAge) { File.Delete(f); n++; }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return n;
    }
}
