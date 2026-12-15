using System.Runtime.InteropServices.WindowsRuntime;
using Nexus.Core.Vision;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace Nexus.App.Services;

/// <summary>
/// OCR local do próprio Windows (Windows.Media.Ocr): offline, sem custo extra de RAM.
/// Usa português se o pacote de idioma estiver instalado; senão, o idioma do perfil do usuário.
/// </summary>
public sealed class OcrService
{
    readonly OcrEngine? engine;
    readonly SemaphoreSlim gate = new(1, 1);

    public string Language { get; }
    public bool Available => engine != null;

    public OcrService()
    {
        try
        {
            engine = OcrEngine.TryCreateFromLanguage(new Windows.Globalization.Language("pt-BR"))
                     ?? OcrEngine.TryCreateFromUserProfileLanguages();
        }
        catch (Exception) { engine = null; }
        Language = engine?.RecognizerLanguage?.LanguageTag ?? "indisponível (instale um idioma com OCR nas Configurações do Windows)";
    }

    static Frame Fit(Frame f, int max)
    {
        if (f.Width <= max && f.Height <= max) return f;
        double k = Math.Min((double)max / f.Width, (double)max / f.Height);
        int w = Math.Max(1, (int)(f.Width * k)), h = Math.Max(1, (int)(f.Height * k));
        var dst = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
        {
            int sy = (int)(y / k);
            for (int x = 0; x < w; x++)
            {
                int sx = (int)(x / k);
                Buffer.BlockCopy(f.Bgra, (sy * f.Width + sx) * 4, dst, (y * w + x) * 4, 4);
            }
        }
        return new Frame(dst, w, h);
    }

    public async Task<string> RecognizeAsync(Frame frame)
    {
        if (engine == null) return "";
        await gate.WaitAsync();
        try
        {
            var f = Fit(frame, (int)OcrEngine.MaxImageDimension);
            using var bmp = SoftwareBitmap.CreateCopyFromBuffer(f.Bgra.AsBuffer(), BitmapPixelFormat.Bgra8, f.Width, f.Height, BitmapAlphaMode.Premultiplied);
            var result = await engine.RecognizeAsync(bmp);
            return string.Join("\n", result.Lines.Select(l => l.Text));
        }
        finally { gate.Release(); }
    }
}
