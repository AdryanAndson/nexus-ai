using System.Text;
using Nexus.Core.Security;

namespace Nexus.Core.Automation;

public sealed record FileMove(string From, string To);

/// <summary>
/// Automação de arquivos SOMENTE dentro das pastas permitidas: organizar por tipo, criar documentos
/// e ordenar planilhas CSV. Nunca apaga arquivos; nunca sobrescreve (gera nome novo).
/// </summary>
public sealed class FileExecutor : IExecutor
{
    readonly Guard guard;
    public FileExecutor(Guard guard) { this.guard = guard; }

    public static readonly Dictionary<string, string[]> Categories = new()
    {
        ["Documentos"] = new[] { ".doc", ".docx", ".odt", ".txt", ".rtf", ".md" },
        ["Planilhas"] = new[] { ".xls", ".xlsx", ".ods", ".csv" },
        ["PDFs"] = new[] { ".pdf" },
        ["Apresentacoes"] = new[] { ".ppt", ".pptx", ".odp" },
        ["Imagens"] = new[] { ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp", ".heic", ".svg" },
        ["Audio"] = new[] { ".mp3", ".wav", ".ogg", ".flac", ".m4a", ".opus" },
        ["Videos"] = new[] { ".mp4", ".mkv", ".avi", ".mov", ".wmv", ".webm" },
        ["Compactados"] = new[] { ".zip", ".rar", ".7z", ".tar", ".gz" },
        ["Instaladores"] = new[] { ".exe", ".msi" },
    };

    public bool Supports(string action) => Step.IsFileAction(action);

    void Require(string path)
    {
        if (!guard.IsPathAllowed(path)) throw new UnauthorizedAccessException("fora das pastas permitidas: " + path);
    }

    static string Unique(string path)
    {
        if (!File.Exists(path)) return path;
        string dir = Path.GetDirectoryName(path)!, name = Path.GetFileNameWithoutExtension(path), ext = Path.GetExtension(path);
        for (int i = 2; ; i++)
        {
            string p = Path.Combine(dir, $"{name} ({i}){ext}");
            if (!File.Exists(p)) return p;
        }
    }

    public List<FileMove> PlanOrganize(string folder)
    {
        folder = Path.GetFullPath(folder);
        Require(folder);
        var moves = new List<FileMove>();
        foreach (var f in Directory.EnumerateFiles(folder))
        {
            string ext = Path.GetExtension(f).ToLowerInvariant();
            string cat = Categories.FirstOrDefault(c => c.Value.Contains(ext)).Key ?? "Outros";
            if (Path.GetFileName(f).StartsWith('.')) continue;
            moves.Add(new FileMove(f, Path.Combine(folder, cat, Path.GetFileName(f))));
        }
        return moves;
    }

    public int Organize(string folder, CancellationToken ct = default)
    {
        int n = 0;
        foreach (var m in PlanOrganize(folder))
        {
            ct.ThrowIfCancellationRequested();
            Require(m.To);
            Directory.CreateDirectory(Path.GetDirectoryName(m.To)!);
            File.Move(m.From, Unique(m.To));
            n++;
        }
        return n;
    }

    public string CreateDocument(string path, string content)
    {
        path = Path.GetFullPath(path);
        Require(path);
        string ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext is not (".txt" or ".md" or ".csv")) path = Path.ChangeExtension(path, ".txt");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        path = Unique(path);
        File.WriteAllText(path, content ?? "", new UTF8Encoding(true));
        return path;
    }

    /// <summary>Ordena um CSV (separador ; ou ,) por uma coluna; grava uma cópia "_ordenado".</summary>
    public string SortCsv(string path, string column, bool descending = false)
    {
        path = Path.GetFullPath(path);
        Require(path);
        var lines = File.ReadAllLines(path);
        if (lines.Length < 2) throw new InvalidDataException("CSV sem dados");
        char sep = lines[0].Count(c => c == ';') >= lines[0].Count(c => c == ',') ? ';' : ',';
        var header = lines[0].Split(sep);
        int col = Array.FindIndex(header, h => string.Equals(h.Trim().Trim('"'), column.Trim(), StringComparison.OrdinalIgnoreCase));
        if (col < 0 && int.TryParse(column, out int n) && n >= 1 && n <= header.Length) col = n - 1;
        if (col < 0) throw new ArgumentException($"coluna \"{column}\" não encontrada");
        var culture = System.Globalization.CultureInfo.GetCultureInfo("pt-BR");
        object Key(string line)
        {
            var cells = line.Split(sep);
            string v = col < cells.Length ? cells[col].Trim().Trim('"') : "";
            if (decimal.TryParse(v, System.Globalization.NumberStyles.Number, culture, out var d)) return (0, d, "");
            if (decimal.TryParse(v, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out d)) return (0, d, "");
            return (1, 0m, v.ToLowerInvariant());
        }
        var body = lines.Skip(1).Where(l => l.Length > 0).ToList();
        var sorted = (descending ? body.OrderByDescending(Key, Comparer<object>.Create(CompareKeys))
                                 : body.OrderBy(Key, Comparer<object>.Create(CompareKeys))).ToList();
        string outPath = Unique(Path.Combine(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path) + "_ordenado" + Path.GetExtension(path)));
        File.WriteAllLines(outPath, new[] { lines[0] }.Concat(sorted), new UTF8Encoding(true));
        return outPath;
    }

    static int CompareKeys(object? a, object? b)
    {
        var x = ((int, decimal, string))a!; var y = ((int, decimal, string))b!;
        int c = x.Item1.CompareTo(y.Item1);
        if (c != 0) return c;
        c = x.Item2.CompareTo(y.Item2);
        return c != 0 ? c : string.Compare(x.Item3, y.Item3, StringComparison.Ordinal);
    }

    public void Execute(Step s, CancellationToken ct)
    {
        switch (s.Action)
        {
            case "organize_folder": Organize(s.Target, ct); break;
            case "create_document": CreateDocument(s.Target, s.Value); break;
            case "sort_csv":
                {
                    var parts = s.Value.Split('|');
                    SortCsv(s.Target, parts[0], parts.Length > 1 && parts[1] == "desc");
                    break;
                }
            default: throw new NotSupportedException(s.Action);
        }
    }
}
