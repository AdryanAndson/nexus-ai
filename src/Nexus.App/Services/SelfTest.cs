using System.IO;
using System.Text;
using Nexus.Core;
using Nexus.Core.Memory;
using Nexus.Core.Platform;

namespace Nexus.App.Services;

/// <summary>
/// Autoteste do executável no Windows real: NexusAI.exe --autoteste relatorio.txt
/// Itens "FALHA" são obrigatórios (código de saída = número de falhas); "AVISO" são recursos opcionais do sistema.
/// </summary>
public static class SelfTest
{
    public static int Run(string reportPath)
    {
        var sb = new StringBuilder();
        int failures = 0;
        sb.AppendLine($"NEXUS AI 1.0.0 — autoteste em {Environment.OSVersion} ({Environment.MachineName}), {DateTime.Now:u}");

        void Check(string name, Func<string> f, bool required)
        {
            try { sb.AppendLine($"OK    {name}: {f()}"); }
            catch (Exception ex)
            {
                sb.AppendLine($"{(required ? "FALHA" : "AVISO")} {name}: {ex.GetType().Name}: {ex.Message}");
                if (required) failures++;
            }
        }

        string dir = Path.Combine(Path.GetTempPath(), "nexus_autoteste_" + Guid.NewGuid().ToString("N"));
        NexusEngine? e = null;
        Check("DPAPI + AES-256-GCM", () =>
        {
            var c = DpapiKeyStore.LoadOrCreateCipher(Path.Combine(dir, "chave.bin"));
            string t = c.Protect("ação com acentos");
            if (c.Unprotect(t) != "ação com acentos") throw new InvalidOperationException("ida e volta falhou");
            return "ok";
        }, true);
        Check("SQLite nativo do Windows + motor", () =>
        {
            e = new NexusEngine(new EngineOptions { DataDir = dir, Cipher = DpapiKeyStore.LoadOrCreateCipher(Path.Combine(dir, "chave.bin")), AvailableRam = Win32.AvailableRam });
            long id = e.Memory.Add(MemoryKind.LongTerm, "teste de memória do autoteste");
            if (e.Memory.Search("memoria do autoteste")[0].Id != id) throw new InvalidOperationException("busca falhou");
            return "ok";
        }, true);
        Check("Conversa", () => e!.Brain.RespondAsync("lembre que o autoteste funcionou").Result.Text, true);
        Check("Auditoria", () => e!.AuditOk(force: true) ? "cadeia íntegra" : throw new InvalidOperationException("cadeia quebrada"), true);
        Check("RAM em repouso < 300 MB", () =>
        {
            var s = e!.Stats();
            if (s.RamMb >= 300) throw new InvalidOperationException($"{s.RamMb:0} MB");
            return $"{s.RamMb:0} MB";
        }, true);
        Check("RAM livre do sistema", () => $"{Win32.AvailableRam() / 1048576} MB de {Win32.TotalRam() / 1048576} MB", true);
        Check("Janela em primeiro plano", () => Win32.Foreground() is { } w ? $"{w.App}" : "nenhuma (sessão sem área de trabalho)", false);
        Check("Captura de janela", () =>
        {
            var w = Win32.Foreground() ?? throw new InvalidOperationException("sem janela ativa");
            var f = Win32.CaptureWindow(w.Handle) ?? throw new InvalidOperationException("captura indisponível");
            return $"{f.Width}x{f.Height}";
        }, false);
        Check("UI Automation", () => $"{UiaInspector.Elements(Win32.GetForegroundWindow()).Count} elementos lidos", false);
        Check("OCR do Windows", () =>
        {
            var o = new OcrService();
            return o.Available ? o.Language : throw new InvalidOperationException(o.Language);
        }, false);
        Check("Vozes (síntese)", () =>
        {
            using var v = new VoiceService();
            return v.Voices.Count == 0 ? throw new InvalidOperationException("nenhuma voz instalada") : string.Join(", ", v.Voices);
        }, false);
        Check("Reconhecimento de fala", () =>
        {
            using var v = new VoiceService();
            return v.Recognizers.Count == 0 ? throw new InvalidOperationException("nenhum reconhecedor instalado") : string.Join(", ", v.Recognizers);
        }, false);

        try { e?.Dispose(); } catch { }
        try { Directory.Delete(dir, true); } catch { }
        sb.AppendLine(failures == 0 ? "RESULTADO: todos os itens obrigatórios passaram." : $"RESULTADO: {failures} item(ns) obrigatório(s) falharam.");
        File.WriteAllText(reportPath, sb.ToString(), new UTF8Encoding(true));
        return failures;
    }
}
