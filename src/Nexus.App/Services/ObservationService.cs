using Nexus.Core;
using Nexus.Core.Platform;
using Nexus.Core.Vision;

namespace Nexus.App.Services;

public sealed record ObservationSnapshot(string App, string Title, string OcrText, IReadOnlyList<UiElementInfo> Elements,
                                         double Difference, ObservationResult? Result, DateTime At);

/// <summary>
/// Laço de observação em segundo plano. Só captura quando: o usuário iniciou a observação, não está pausada,
/// não há parada de emergência e a janela ativa é de um app autorizado (e não sensível).
/// Captura apenas a janela ativa; analisa (OCR + elementos) somente quando ela muda.
/// </summary>
public sealed class ObservationService : IDisposable
{
    readonly NexusEngine engine;
    readonly OcrService ocr;
    readonly AdaptiveScheduler scheduler = new();
    CancellationTokenSource? cts;
    FrameSignature? lastSignature;
    string lastKey = "", lastApp = "";

    public event Action<ObservationSnapshot>? Observed;
    public event Action<string>? AppChanged;
    public event Action<string>? Failed;
    public TimeSpan Interval => scheduler.Current;
    public DateTime LastCapture { get; private set; }

    public ObservationService(NexusEngine engine, OcrService ocr) { this.engine = engine; this.ocr = ocr; }

    public void Start()
    {
        if (cts != null) return;
        cts = new CancellationTokenSource();
        var token = cts.Token;
        Task.Run(() => LoopAsync(token));
    }

    async Task LoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TimeSpan wait;
            try
            {
                var cfg = engine.Resources.Settings;
                scheduler.Min = TimeSpan.FromSeconds(Math.Max(1, cfg.CaptureMinSeconds));
                scheduler.Max = TimeSpan.FromSeconds(Math.Max(cfg.CaptureMinSeconds, cfg.CaptureMaxSeconds));
                bool changed = false;
                if (engine.Guard.CaptureActive)
                {
                    var w = Win32.Foreground();
                    if (w != null && w.ProcessId != Environment.ProcessId && engine.Guard.CanObserve(w.App, w.Title))
                    {
                        if (!string.Equals(w.App, lastApp, StringComparison.OrdinalIgnoreCase))
                        {
                            lastApp = w.App;
                            AppChanged?.Invoke(w.App);
                        }
                        var frame = Win32.CaptureWindow(w.Handle);
                        var sig = frame == null ? null : FrameSignature.Of(frame);
                        double diff = sig == null || lastSignature == null ? 1.0 : sig.Difference(lastSignature);
                        string key = w.App + "|" + w.Title;
                        changed = key != lastKey || diff > 0.02;
                        if (changed)
                        {
                            lastKey = key;
                            lastSignature = sig;
                            string text = cfg.OcrEnabled && !cfg.EcoMode && frame != null && ocr.Available ? await ocr.RecognizeAsync(frame) : "";
                            var elements = cfg.ElementsEnabled ? UiaInspector.Elements(w.Handle) : new List<UiElementInfo>();
                            // O usuário pode ter pausado ou parado durante a análise: confere de novo antes de guardar.
                            if (engine.Guard.CaptureActive && !ct.IsCancellationRequested)
                            {
                                var result = engine.ProcessObservation(new Observation(w.App, w.Title, text, elements, sig));
                                LastCapture = DateTime.Now;
                                Observed?.Invoke(new ObservationSnapshot(w.App, w.Title, text, elements, diff, result, LastCapture));
                            }
                        }
                    }
                }
                else
                {
                    lastSignature = null;
                    lastKey = "";
                }
                var usage = engine.Resources.Measure();
                wait = scheduler.Next(changed, engine.Resources.LoadMultiplier(usage.CpuPercent));
            }
            catch (Exception ex)
            {
                Failed?.Invoke(ex.Message);
                wait = TimeSpan.FromSeconds(5);
            }
            try { await Task.Delay(engine.Guard.CaptureActive ? wait : TimeSpan.FromMilliseconds(500), ct); }
            catch (OperationCanceledException) { break; }
        }
    }

    public void Dispose()
    {
        cts?.Cancel();
        cts?.Dispose();
        cts = null;
    }
}
