using System.Security.Cryptography;
using System.Text;
using Nexus.Core.Data;
using Nexus.Core.Text;

namespace Nexus.Core.Vision;

/// <summary>Quadro capturado de uma janela, BGRA 32 bits, linhas de cima para baixo.</summary>
public sealed record Frame(byte[] Bgra, int Width, int Height);

/// <summary>Assinatura visual compacta: luminância média numa grade 32×24 (768 bytes).</summary>
public sealed class FrameSignature
{
    public const int W = 32, H = 24;
    public byte[] Cells { get; }
    FrameSignature(byte[] cells) { Cells = cells; }

    public static FrameSignature Of(Frame f)
    {
        var sum = new long[W * H];
        var cnt = new int[W * H];
        int step = Math.Max(1, Math.Min(f.Width, f.Height) / 200); // amostragem: rápido em telas grandes
        for (int y = 0; y < f.Height; y += step)
        {
            int cy = Math.Min(H - 1, y * H / Math.Max(1, f.Height));
            int row = y * f.Width * 4;
            for (int x = 0; x < f.Width; x += step)
            {
                int p = row + x * 4;
                if (p + 2 >= f.Bgra.Length) break;
                int lum = (f.Bgra[p] * 29 + f.Bgra[p + 1] * 150 + f.Bgra[p + 2] * 77) >> 8;
                int c = cy * W + Math.Min(W - 1, x * W / Math.Max(1, f.Width));
                sum[c] += lum; cnt[c]++;
            }
        }
        var cells = new byte[W * H];
        for (int i = 0; i < cells.Length; i++) cells[i] = (byte)(cnt[i] == 0 ? 0 : sum[i] / cnt[i]);
        return new FrameSignature(cells);
    }

    /// <summary>Diferença média (0 = idêntico, 1 = totalmente diferente).</summary>
    public double Difference(FrameSignature o)
    {
        long d = 0;
        for (int i = 0; i < Cells.Length; i++) d += Math.Abs(Cells[i] - o.Cells[i]);
        return d / (255.0 * Cells.Length);
    }

    /// <summary>Hash grosseiro (quantizado) para reconhecer telas já vistas.</summary>
    public string CoarseHash()
    {
        var q = Cells.Select(c => (byte)(c >> 5)).ToArray();
        return Convert.ToHexString(SHA256.HashData(q))[..16];
    }
}

/// <summary>Frequência de captura adaptativa: rápida quando a tela muda, lenta quando está parada.</summary>
public sealed class AdaptiveScheduler
{
    public TimeSpan Min { get; set; } = TimeSpan.FromSeconds(1);
    public TimeSpan Max { get; set; } = TimeSpan.FromSeconds(15);
    public TimeSpan Current { get; private set; } = TimeSpan.FromSeconds(2);

    public TimeSpan Next(bool changed, double loadMultiplier = 1.0)
    {
        var baseInterval = changed ? Min : TimeSpan.FromMilliseconds(Math.Min(Max.TotalMilliseconds, Current.TotalMilliseconds * 1.5));
        var scaled = TimeSpan.FromMilliseconds(baseInterval.TotalMilliseconds * Math.Max(1.0, loadMultiplier));
        Current = scaled > Max * 4 ? Max * 4 : scaled;
        return Current;
    }
}

public sealed record UiElementInfo(string ControlType, string Name, string AutomationId);

/// <summary>Uma observação já filtrada (app autorizado) vinda do Windows: título, texto do OCR e elementos de interface.</summary>
public sealed record Observation(string App, string Title, string OcrText, IReadOnlyList<UiElementInfo> Elements, FrameSignature? Signature);

public sealed record ScreenMatch(long ScreenId, int TimesSeen, bool IsNew, string Summary);

/// <summary>Memória de telas: reconhece interfaces já vistas e quantas vezes (atividades recorrentes).</summary>
public sealed class ScreenMemory
{
    readonly Database db;
    readonly IClock clock;
    public ScreenMemory(Database db, IClock clock) { this.db = db; this.clock = clock; }

    public static string Fingerprint(Observation o)
    {
        // Combina layout (elementos de interface) com a aparência; ignora texto variável.
        var layout = string.Join("|", o.Elements.Take(40).Select(e => e.ControlType + ":" + TextUtil.Fold(e.Name)));
        var h = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(o.App.ToLowerInvariant() + "#" + layout)))[..16];
        return layout.Length > 0 ? "L" + h : "V" + (o.Signature?.CoarseHash() ?? h);
    }

    public ScreenMatch Remember(Observation o)
    {
        string fp = Fingerprint(o), app = o.App.ToLowerInvariant();
        double now = clock.Now;
        var r = db.One("SELECT id, seen FROM screens WHERE app=?1 AND signature=?2", app, fp);
        if (r == null)
        {
            long id = db.Insert("INSERT INTO screens(app,signature,title,seen,first_seen,last_seen) VALUES(?1,?2,?3,1,?4,?4)",
                                app, fp, Security.Redactor.Redact(o.Title), now);
            return new ScreenMatch(id, 1, true, $"Tela nova em {o.App}.");
        }
        db.Exec("UPDATE screens SET seen=seen+1, last_seen=?1 WHERE id=?2", now, r.Long("id"));
        int seen = (int)r.Long("seen") + 1;
        return new ScreenMatch(r.Long("id"), seen, false, $"Tela conhecida de {o.App} (vista {seen} vezes).");
    }

    public List<(string App, string Title, long Seen)> MostSeen(int n = 10) =>
        db.Query("SELECT app, title, seen FROM screens ORDER BY seen DESC LIMIT ?1", n).Select(r => (r.Str("app"), r.Str("title"), r.Long("seen"))).ToList();

    public long Count => db.Scalar("SELECT COUNT(*) FROM screens");
}
