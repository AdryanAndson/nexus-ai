using System.IO;
using System.Windows;
using Nexus.Core;

namespace Nexus.App;

public partial class App : Application
{
    public static NexusEngine Engine { get; private set; } = null!;
    public static string DataDir { get; private set; } = "";

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        string exeDir = AppContext.BaseDirectory;
        DataDir = File.Exists(Path.Combine(exeDir, "portable.flag"))
            ? Path.Combine(exeDir, "data")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NexusAI");
        Engine = new NexusEngine(DataDir);
        // Sem inicialização automática, sem telemetria, sem rede: nada é enviado para fora desta máquina.
    }

    protected override void OnExit(ExitEventArgs e) { Engine?.Dispose(); base.OnExit(e); }
}
