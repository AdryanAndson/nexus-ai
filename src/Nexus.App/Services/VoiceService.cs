using System.Globalization;
using System.Speech.Recognition;
using System.Speech.Synthesis;
using Nexus.Core.Text;

namespace Nexus.App.Services;

public sealed class VoiceSettings
{
    public string Voice { get; set; } = "";
    public int Rate { get; set; } = 0;        // -10 … 10
    public int Volume { get; set; } = 90;     // 0 … 100
    public bool SpeakReplies { get; set; }
    public bool UseWakeWord { get; set; } = true;
    public string WakeWord { get; set; } = "nexus";
}

/// <summary>
/// Voz offline com os recursos nativos do Windows (SAPI via System.Speech): síntese de voz
/// com seleção de voz, velocidade e volume; reconhecimento por ditado quando houver reconhecedor
/// instalado; ativação opcional por palavra-chave.
/// </summary>
public sealed class VoiceService : IDisposable
{
    readonly SpeechSynthesizer tts = new();
    SpeechRecognitionEngine? stt;
    VoiceSettings settings = new();

    public event Action<string>? Heard;
    public event Action<bool>? MicrophoneChanged;
    public bool Listening => stt != null;

    public VoiceService()
    {
        try { tts.SetOutputToDefaultAudioDevice(); } catch { }
    }

    public IReadOnlyList<string> Voices
    {
        get
        {
            try { return tts.GetInstalledVoices().Where(v => v.Enabled).Select(v => v.VoiceInfo.Name).ToList(); }
            catch { return Array.Empty<string>(); }
        }
    }

    public IReadOnlyList<string> Recognizers
    {
        get
        {
            try { return SpeechRecognitionEngine.InstalledRecognizers().Select(r => $"{r.Culture.Name} - {r.Description}").ToList(); }
            catch { return Array.Empty<string>(); }
        }
    }

    public void Configure(VoiceSettings s)
    {
        settings = s;
        if (!string.IsNullOrWhiteSpace(s.Voice)) { try { tts.SelectVoice(s.Voice); } catch (ArgumentException) { } }
        else
        {
            var pt = tts.GetInstalledVoices().FirstOrDefault(v => v.Enabled && v.VoiceInfo.Culture.Name.StartsWith("pt", StringComparison.OrdinalIgnoreCase));
            if (pt != null) tts.SelectVoice(pt.VoiceInfo.Name);
        }
        tts.Rate = Math.Clamp(s.Rate, -10, 10);
        tts.Volume = Math.Clamp(s.Volume, 0, 100);
    }

    public void Speak(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        try { tts.SpeakAsyncCancelAll(); tts.SpeakAsync(text); } catch { }
    }

    public void StopSpeaking() { try { tts.SpeakAsyncCancelAll(); } catch { } }

    /// <summary>Liga o microfone. Retorna null se deu certo, ou a explicação do problema.</summary>
    public string? StartListening()
    {
        if (stt != null) return null;
        var all = SpeechRecognitionEngine.InstalledRecognizers();
        var rec = all.FirstOrDefault(r => r.Culture.Name.Equals("pt-BR", StringComparison.OrdinalIgnoreCase))
                  ?? all.FirstOrDefault(r => r.Culture.TwoLetterISOLanguageName == "pt")
                  ?? all.FirstOrDefault();
        if (rec == null)
            return "Nenhum reconhecedor de fala offline está instalado no Windows. A síntese de voz continua funcionando.";
        try
        {
            stt = new SpeechRecognitionEngine(rec);
            stt.LoadGrammar(new DictationGrammar());
            stt.SetInputToDefaultAudioDevice();
            stt.SpeechRecognized += OnRecognized;
            stt.RecognizeAsync(RecognizeMode.Multiple);
            MicrophoneChanged?.Invoke(true);
            return rec.Culture.TwoLetterISOLanguageName == "pt" ? null
                 : $"Aviso: não há reconhecedor em português; usando {rec.Culture.Name}. O reconhecimento pode errar bastante.";
        }
        catch (Exception ex)
        {
            StopListening();
            return "Não foi possível usar o microfone: " + ex.Message;
        }
    }

    void OnRecognized(object? sender, SpeechRecognizedEventArgs e)
    {
        if (e.Result == null || e.Result.Confidence < 0.35) return;
        string text = e.Result.Text.Trim();
        if (settings.UseWakeWord && settings.WakeWord.Length > 0)
        {
            string folded = TextUtil.Fold(text);
            string wake = TextUtil.Fold(settings.WakeWord);
            if (!folded.StartsWith(wake, StringComparison.Ordinal)) return;
            text = text.Length > wake.Length ? text[wake.Length..].TrimStart(' ', ',', '.') : "";
            if (text.Length == 0) return;
        }
        Heard?.Invoke(text);
    }

    public void StopListening()
    {
        if (stt == null) return;
        try { stt.RecognizeAsyncCancel(); } catch { }
        try { stt.SpeechRecognized -= OnRecognized; stt.Dispose(); } catch { }
        stt = null;
        MicrophoneChanged?.Invoke(false);
    }

    public void Dispose()
    {
        StopListening();
        tts.Dispose();
    }
}
