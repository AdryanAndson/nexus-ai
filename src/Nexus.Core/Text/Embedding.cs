using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Nexus.Core.Text;

/// <summary>
/// Vetor esparso normalizado (índices ordenados). Leve o bastante para milhares de memórias
/// em computadores com pouca RAM; serializa em binário compacto.
/// </summary>
public sealed class SparseVector
{
    public readonly int[] Idx;
    public readonly float[] Val;
    public SparseVector(int[] idx, float[] val) { Idx = idx; Val = val; }
    public static readonly SparseVector Empty = new(Array.Empty<int>(), Array.Empty<float>());
    public int Count => Idx.Length;

    public double Dot(SparseVector o)
    {
        int i = 0, j = 0; double s = 0;
        while (i < Idx.Length && j < o.Idx.Length)
        {
            int a = Idx[i], b = o.Idx[j];
            if (a == b) { s += Val[i] * (double)o.Val[j]; i++; j++; }
            else if (a < b) i++;
            else j++;
        }
        return s;
    }

    public byte[] ToBytes()
    {
        var b = new byte[Idx.Length * 8];
        for (int k = 0; k < Idx.Length; k++)
        {
            BitConverter.TryWriteBytes(b.AsSpan(k * 8, 4), Idx[k]);
            BitConverter.TryWriteBytes(b.AsSpan(k * 8 + 4, 4), Val[k]);
        }
        return b;
    }

    public static SparseVector FromBytes(byte[] b)
    {
        int n = b.Length / 8;
        var idx = new int[n]; var val = new float[n];
        for (int k = 0; k < n; k++)
        {
            idx[k] = BitConverter.ToInt32(b, k * 8);
            val[k] = BitConverter.ToSingle(b, k * 8 + 4);
        }
        return new SparseVector(idx, val);
    }
}

public static class TextUtil
{
    static readonly Regex WordRx = new(@"[\p{L}\p{N}]+", RegexOptions.Compiled);

    /// <summary>Stopwords do português (não ajudam na busca por significado).</summary>
    static readonly HashSet<string> Stop = new(StringComparer.Ordinal)
    {
        "a","o","as","os","um","uma","uns","umas","de","do","da","dos","das","em","no","na","nos","nas","por","para",
        "pra","com","sem","e","ou","que","se","me","te","lhe","eu","voce","ele","ela","nos","eles","elas","meu","minha",
        "seu","sua","isso","isto","esse","essa","este","esta","ao","aos","como","mais","menos","muito","ja","tambem","sobre",
    };

    public static string Fold(string t)
    {
        var d = t.ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(d.Length);
        foreach (char ch in d)
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark) sb.Append(ch);
        return sb.ToString();
    }

    public static List<string> Words(string t) => WordRx.Matches(Fold(t ?? "")).Select(m => m.Value).ToList();

    public static List<string> ContentWords(string t) => Words(t).Where(w => !Stop.Contains(w)).ToList();
}

/// <summary>
/// Embeddings por "hashing trick": palavras + trigramas de caracteres (tolerante a erros de digitação
/// e variações como planilha/planilhas). Sem modelo neural: zero RAM extra e totalmente offline.
/// </summary>
public static class Embedding
{
    public const int Dim = 4096;

    static uint Fnv(string s)
    {
        uint h = 2166136261;
        foreach (char c in s) { h ^= c; h *= 16777619; }
        return h;
    }

    public static SparseVector Of(string text)
    {
        var acc = new Dictionary<int, double>();
        void Add(string f, double w)
        {
            uint h = Fnv(f);
            int idx = (int)(h % Dim);
            double sign = (h & 0x80000000) != 0 ? 1 : -1;
            acc[idx] = acc.GetValueOrDefault(idx) + sign * w;
        }
        var words = TextUtil.ContentWords(text);
        if (words.Count == 0) words = TextUtil.Words(text);
        foreach (var w in words)
        {
            Add("w:" + w, 1.0);
            string p = "^" + w + "$";
            if (p.Length <= 3) { Add("c:" + p, 0.5); continue; }
            for (int i = 0; i + 3 <= p.Length; i++) Add("c:" + p.Substring(i, 3), 0.5);
        }
        double norm = Math.Sqrt(acc.Values.Sum(v => v * v));
        if (norm == 0) return SparseVector.Empty;
        var keys = acc.Keys.Where(k => acc[k] != 0).OrderBy(k => k).ToArray();
        return new SparseVector(keys, keys.Select(k => (float)(acc[k] / norm)).ToArray());
    }

    public static double Similarity(string a, string b) => Of(a).Dot(Of(b));
}
