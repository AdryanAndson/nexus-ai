using System.IO;
using System.Windows;
using Nexus.App.Services;
using Nexus.Core;
using Nexus.Core.Data;
using Nexus.Core.Platform;

namespace Nexus.App;

public partial class App : Application
{
    public static NexusEngine Engine { get; private set; } = null!;
    public static string DataDir { get; private set; } = "";
    public static bool Portable { get; private set; }
    public static OcrService Ocr { get; private set; } = null!;
    public static VoiceService Voice { get; private set; } = null!;
    public static ObservationService Observer { get; private set; } = null!;
    public static string? EncryptionWarning { get; private set; }

    Mutex? singleInstance;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        int selfTest = Array.IndexOf(e.Args, "--autoteste");
        if (selfTest >= 0)
        {
            string report = selfTest + 1 < e.Args.Length ? e.Args[selfTest + 1] : "autoteste.txt";
            Shutdown(SelfTest.Run(report));
            return;
        }
        singleInstance = new Mutex(true, "NexusAI_InstanciaUnica", out bool created);
        if (!created)
        {
            MessageBox.Show("O NEXUS AI já está aberto.", "NEXUS AI");
            Shutdown();
            return;
        }

        string exeDir = AppContext.BaseDirectory;
        Portable = File.Exists(Path.Combine(exeDir, "portable.flag"));
        DataDir = Portable
            ? Path.Combine(exeDir, "dados")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NexusAI");
        Directory.CreateDirectory(DataDir);

        DispatcherUnhandledException += (_, ex) =>
        {
            Log(ex.Exception);
            MessageBox.Show("Ocorreu um erro e ele foi registrado em logs\\erros.log:\n\n" + ex.Exception.Message, "NEXUS AI",
                            MessageBoxButton.OK, MessageBoxImage.Warning);
            ex.Handled = true;
        };
        TaskScheduler.UnobservedTaskException += (_, ex) => { Log(ex.Exception); ex.SetObserved(); };

        ICipher cipher;
        try { cipher = DpapiKeyStore.LoadOrCreateCipher(Path.Combine(DataDir, "chave.bin")); }
        catch (Exception ex)
        {
            Log(ex);
            cipher = NoCipher.Instance;
            EncryptionWarning = "Não foi possível abrir a chave de criptografia (outro usuário do Windows?). Os dados novos ficarão sem criptografia.";
        }

        Engine = new NexusEngine(new EngineOptions
        {
            DataDir = DataDir,
            Cipher = cipher,
            UiExecutor = new UiaExecutor(() => Engine.Guard.Stopped),
            AvailableRam = Win32.AvailableRam,
        });
        Engine.Audit.Log("sistema", "inicio", $"versão 1.0.0; portátil={Portable}; criptografia={cipher.Enabled}");

        Ocr = new OcrService();
        Voice = new VoiceService();
        Observer = new ObservationService(Engine, Ocr);
        Observer.Start();

        var w = new MainWindow();
        if (e.Args.Contains("--minimizado")) w.WindowState = WindowState.Minimized;
        MainWindow = w;
        w.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { Observer?.Dispose(); } catch { }
        try { Voice?.Dispose(); } catch { }
        try { Engine?.Audit.Log("sistema", "encerramento"); Engine?.Dispose(); } catch { }
        try { singleInstance?.ReleaseMutex(); } catch { }
        base.OnExit(e);
    }

    public static void Log(Exception ex)
    {
        try
        {
            var dir = Path.Combine(string.IsNullOrEmpty(DataDir) ? Path.GetTempPath() : DataDir, "logs");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "erros.log"), $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {ex}\n\n");
        }
        catch { }
    }
}
