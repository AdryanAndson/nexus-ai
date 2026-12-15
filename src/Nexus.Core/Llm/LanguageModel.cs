using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Nexus.Core.Llm;

public sealed class LlmSettings
{
    /// <summary>Caminho do llama-server.exe (release oficial do llama.cpp). Vazio = usar servidor já em execução.</summary>
    public string ServerPath { get; set; } = "";
    /// <summary>Arquivo .gguf (modelo quantizado, ex.: Qwen2.5-1.5B-Instruct Q4_K_M ~1 GB).</summary>
    public string ModelPath { get; set; } = "";
    public int Port { get; set; } = 8089;
    public int Threads { get; set; } = 4;
    public int ContextSize { get; set; } = 2048;
    public int MaxTokens { get; set; } = 256;
    public double Temperature { get; set; } = 0.6;
    public int IdleUnloadMinutes { get; set; } = 5;
    public bool Enabled { get; set; }
}

public interface ILanguageModel
{
    bool IsLoaded { get; }
    string Description { get; }
    Task<string> ChatAsync(string system, string user, CancellationToken ct);
    void Unload();
}

/// <summary>Usado quando nenhum modelo foi configurado: o programa funciona sem modelo generativo.</summary>
public sealed class NoLanguageModel : ILanguageModel
{
    public static readonly NoLanguageModel Instance = new();
    public bool IsLoaded => false;
    public string Description => "nenhum (opcional; configure em Configurações)";
    public Task<string> ChatAsync(string system, string user, CancellationToken ct) =>
        throw new InvalidOperationException("nenhum modelo de linguagem configurado");
    public void Unload() { }
}

/// <summary>
/// Modelo local via llama.cpp: inicia o llama-server (somente em 127.0.0.1) sob demanda,
/// conversa pela API local e descarrega o processo após um período ocioso.
/// Antes de carregar, confere se há RAM livre suficiente para o arquivo do modelo.
/// </summary>
public sealed class LlamaServerModel : ILanguageModel, IDisposable
{
    readonly LlmSettings cfg;
    readonly Func<long?> availableRamBytes;
    readonly HttpClient http;
    readonly SemaphoreSlim gate = new(1, 1);
    Process? proc;
    DateTime lastUse = DateTime.MinValue;
    readonly Timer idleTimer;

    public LlamaServerModel(LlmSettings cfg, Func<long?> availableRamBytes, HttpMessageHandler? handler = null)
    {
        this.cfg = cfg;
        this.availableRamBytes = availableRamBytes;
        http = handler == null ? new HttpClient() : new HttpClient(handler);
        http.BaseAddress = new Uri($"http://127.0.0.1:{cfg.Port}/");
        http.Timeout = TimeSpan.FromMinutes(3);
        idleTimer = new Timer(_ => CheckIdle(), null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
    }

    bool ExternalServer => string.IsNullOrWhiteSpace(cfg.ServerPath);
    public bool IsLoaded => ExternalServer ? lastUse != DateTime.MinValue : proc is { HasExited: false };
    public int? ProcessId => proc is { HasExited: false } ? proc.Id : null;

    public string Description => IsLoaded
        ? $"{Path.GetFileName(cfg.ModelPath)} (llama.cpp{(ProcessId is int pid ? ", processo " + pid : ", servidor externo")})"
        : $"{(cfg.ModelPath.Length > 0 ? Path.GetFileName(cfg.ModelPath) : "modelo")} configurado, descarregado";

    /// <summary>Verifica se o modelo cabe na RAM livre (modelo + ~600 MB de margem).</summary>
    public (bool Fits, string Why) CheckResources()
    {
        if (ExternalServer) return (true, "servidor externo");
        if (!File.Exists(cfg.ServerPath)) return (false, "llama-server não encontrado: " + cfg.ServerPath);
        if (!File.Exists(cfg.ModelPath)) return (false, "modelo .gguf não encontrado: " + cfg.ModelPath);
        long need = new FileInfo(cfg.ModelPath).Length + 600L * 1024 * 1024;
        long? free = availableRamBytes();
        if (free is long f && f < need)
            return (false, $"RAM livre insuficiente: {f / 1048576} MB disponíveis, {need / 1048576} MB necessários. Use um modelo menor (ex.: 0,5–1,5B Q4).");
        return (true, "ok");
    }

    async Task EnsureStartedAsync(CancellationToken ct)
    {
        if (ExternalServer || proc is { HasExited: false }) return;
        var (fits, why) = CheckResources();
        if (!fits) throw new InvalidOperationException(why);
        var psi = new ProcessStartInfo(cfg.ServerPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var a in new[] { "-m", cfg.ModelPath, "--host", "127.0.0.1", "--port", cfg.Port.ToString(),
                                  "-t", cfg.Threads.ToString(), "-c", cfg.ContextSize.ToString(), "--no-webui" })
            psi.ArgumentList.Add(a);
        proc = Process.Start(psi) ?? throw new InvalidOperationException("não foi possível iniciar o llama-server");
        proc.OutputDataReceived += (_, _) => { };
        proc.ErrorDataReceived += (_, _) => { };
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();
        try { proc.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
        var deadline = DateTime.UtcNow.AddMinutes(2);
        while (DateTime.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            if (proc.HasExited) throw new InvalidOperationException("o llama-server encerrou ao carregar o modelo (código " + proc.ExitCode + ")");
            try
            {
                var r = await http.GetAsync("health", ct);
                if (r.IsSuccessStatusCode) return;
            }
            catch (HttpRequestException) { }
            await Task.Delay(500, ct);
        }
        Unload();
        throw new TimeoutException("o modelo demorou demais para carregar");
    }

    sealed record Msg([property: JsonPropertyName("role")] string Role, [property: JsonPropertyName("content")] string Content);

    public async Task<string> ChatAsync(string system, string user, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            await EnsureStartedAsync(ct);
            var body = new Dictionary<string, object>
            {
                ["messages"] = new[] { new Msg("system", system), new Msg("user", user) },
                ["max_tokens"] = cfg.MaxTokens,
                ["temperature"] = cfg.Temperature,
                ["stream"] = false,
            };
            using var resp = await http.PostAsJsonAsync("v1/chat/completions", body, ct);
            resp.EnsureSuccessStatusCode();
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            lastUse = DateTime.UtcNow;
            return doc.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString()?.Trim() ?? "";
        }
        finally { gate.Release(); }
    }

    void CheckIdle()
    {
        if (proc is { HasExited: false } && cfg.IdleUnloadMinutes > 0 && lastUse != DateTime.MinValue &&
            DateTime.UtcNow - lastUse > TimeSpan.FromMinutes(cfg.IdleUnloadMinutes))
            Unload();
    }

    public void Unload()
    {
        try { if (proc is { HasExited: false }) proc.Kill(entireProcessTree: true); } catch { }
        proc?.Dispose();
        proc = null;
        if (ExternalServer) lastUse = DateTime.MinValue;
    }

    public void Dispose() { idleTimer.Dispose(); Unload(); http.Dispose(); gate.Dispose(); }
}
