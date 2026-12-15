using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Nexus.Core;

/// <summary>Embeddings esparsos por hashing (palavras + trigramas). Sem modelo, baixo uso de RAM.</summary>
public static class Embed
{
    const int Dim = 2048;
    static readonly Regex Word = new(@"\w+", RegexOptions.Compiled);
    static readonly uint[] Table = MakeTable();

    static uint[] MakeTable()
    {
        var t = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            uint c = i;
            for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            t[i] = c;
        }
        return t;
    }

    static uint Crc32(string s)
    {
        uint c = 0xFFFFFFFFu;
        foreach (byte b in Encoding.UTF8.GetBytes(s)) c = Table[(c ^ b) & 0xFF] ^ (c >> 8);
        return c ^ 0xFFFFFFFFu;
    }

    public static string Normalize(string t)
    {
        var d = t.ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder();
        foreach (char ch in d)
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark) sb.Append(ch);
        return sb.ToString();
    }

    public static List<string> Words(string t) => Word.Matches(Normalize(t)).Select(m => m.Value).ToList();

    public static Dictionary<int, double> Vector(string text)
    {
        var v = new Dictionary<int, double>();
        void Add(string f)
        {
            uint h = Crc32(f);
            double sign = ((h >> 16) & 1) != 0 ? 1.0 : -1.0;
            int idx = (int)(h % Dim);
            v[idx] = v.GetValueOrDefault(idx) + sign;
        }
        foreach (var w in Words(text))
        {
            Add("w:" + w);
            string p = "^" + w + "$";
            for (int i = 0; i < Math.Max(1, p.Length - 2); i++) Add("c:" + p.Substring(i, Math.Min(3, p.Length - i)));
        }
        double norm = Math.Sqrt(v.Values.Sum(x => x * x));
        if (norm == 0) return new Dictionary<int, double>();
        return v.ToDictionary(kv => kv.Key, kv => kv.Value / norm);
    }

    public static double Cosine(Dictionary<int, double> a, Dictionary<int, double> b)
    {
        if (a.Count > b.Count) (a, b) = (b, a);
        double s = 0;
        foreach (var kv in a) if (b.TryGetValue(kv.Key, out var w)) s += kv.Value * w;
        return s;
    }
}
