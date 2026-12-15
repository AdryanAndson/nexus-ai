using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using static Nexus.Core.Data.SqliteNative;

namespace Nexus.Core.Data;

/// <summary>Uma linha de resultado. Valores: long, double, string, byte[] ou null.</summary>
public sealed class Row : Dictionary<string, object?>
{
    public string Str(string k) => this[k] switch { null => "", string s => s, var v => Convert.ToString(v, CultureInfo.InvariantCulture) ?? "" };
    public long Long(string k) => this[k] is null ? 0 : Convert.ToInt64(this[k], CultureInfo.InvariantCulture);
    public double Dbl(string k) => this[k] is null ? 0 : Convert.ToDouble(this[k], CultureInfo.InvariantCulture);
    public double? DblOrNull(string k) => this[k] is null ? null : Convert.ToDouble(this[k], CultureInfo.InvariantCulture);
    public byte[] Blob(string k) => this[k] as byte[] ?? Array.Empty<byte>();
    public bool Bool(string k) => Long(k) != 0;
}

public sealed class SqliteException : Exception
{
    public int Code { get; }
    public SqliteException(int code, string msg) : base($"SQLite {code}: {msg}") { Code = code; }
}

/// <summary>
/// Conexão SQLite única protegida por lock (a interface e os serviços em segundo plano compartilham).
/// Parâmetros posicionais: ?1, ?2, ...
/// </summary>
public sealed class Database : IDisposable
{
    IntPtr db;
    readonly object sync = new();
    public string FilePath { get; }

    public Database(string path)
    {
        EnsureResolver();
        FilePath = path;
        int rc = sqlite3_open_v2(Utf8Z(path), out db, OPEN_READWRITE | OPEN_CREATE | OPEN_FULLMUTEX, IntPtr.Zero);
        if (rc != OK) throw new SqliteException(rc, "não foi possível abrir " + path);
        sqlite3_busy_timeout(db, 5000);
        Exec("PRAGMA journal_mode=WAL");
        Exec("PRAGMA synchronous=NORMAL");
        Exec("PRAGMA foreign_keys=ON");
        Schema.Apply(this);
    }

    string Err() => Marshal.PtrToStringUni(sqlite3_errmsg16(db)) ?? "erro desconhecido";

    IntPtr Prepare(string sql, object?[] args)
    {
        int rc = sqlite3_prepare16_v2(db, sql, -1, out var st, IntPtr.Zero);
        if (rc != OK) throw new SqliteException(rc, Err() + " | " + sql);
        for (int i = 0; i < args.Length; i++)
        {
            int idx = i + 1;
            rc = args[i] switch
            {
                null => sqlite3_bind_null(st, idx),
                string s => sqlite3_bind_text16(st, idx, s, -1, TRANSIENT),
                byte[] b => sqlite3_bind_blob(st, idx, b, b.Length, TRANSIENT),
                bool b => sqlite3_bind_int64(st, idx, b ? 1 : 0),
                int n => sqlite3_bind_int64(st, idx, n),
                long n => sqlite3_bind_int64(st, idx, n),
                double d => sqlite3_bind_double(st, idx, d),
                float f => sqlite3_bind_double(st, idx, f),
                Enum e => sqlite3_bind_int64(st, idx, Convert.ToInt64(e, CultureInfo.InvariantCulture)),
                var o => sqlite3_bind_text16(st, idx, Convert.ToString(o, CultureInfo.InvariantCulture) ?? "", -1, TRANSIENT),
            };
            if (rc != OK) { sqlite3_finalize(st); throw new SqliteException(rc, Err()); }
        }
        return st;
    }

    static object? Read(IntPtr st, int i)
    {
        switch (sqlite3_column_type(st, i))
        {
            case INTEGER: return sqlite3_column_int64(st, i);
            case FLOAT: return sqlite3_column_double(st, i);
            case TEXT:
                {
                    var p = sqlite3_column_text16(st, i);
                    int n = sqlite3_column_bytes16(st, i);
                    return p == IntPtr.Zero ? "" : Marshal.PtrToStringUni(p, n / 2);
                }
            case BLOB:
                {
                    var p = sqlite3_column_blob(st, i);
                    int n = sqlite3_column_bytes(st, i);
                    var b = new byte[n];
                    if (n > 0) Marshal.Copy(p, b, 0, n);
                    return b;
                }
            default: return null;
        }
    }

    /// <summary>Executa e devolve o número de linhas alteradas.</summary>
    public int Exec(string sql, params object?[] args)
    {
        lock (sync)
        {
            var st = Prepare(sql, args);
            try
            {
                int rc;
                while ((rc = sqlite3_step(st)) == ROW) { }
                if (rc != DONE) throw new SqliteException(rc, Err() + " | " + sql);
                return sqlite3_changes(db);
            }
            finally { sqlite3_finalize(st); }
        }
    }

    public long Insert(string sql, params object?[] args)
    {
        lock (sync)
        {
            Exec(sql, args);
            return sqlite3_last_insert_rowid(db);
        }
    }

    public List<Row> Query(string sql, params object?[] args)
    {
        lock (sync)
        {
            var st = Prepare(sql, args);
            try
            {
                var list = new List<Row>();
                int cols = sqlite3_column_count(st);
                var names = new string[cols];
                for (int i = 0; i < cols; i++) names[i] = Marshal.PtrToStringUni(sqlite3_column_name16(st, i)) ?? ("c" + i);
                int rc;
                while ((rc = sqlite3_step(st)) == ROW)
                {
                    var r = new Row();
                    for (int i = 0; i < cols; i++) r[names[i]] = Read(st, i);
                    list.Add(r);
                }
                if (rc != DONE) throw new SqliteException(rc, Err() + " | " + sql);
                return list;
            }
            finally { sqlite3_finalize(st); }
        }
    }

    public Row? One(string sql, params object?[] args) => Query(sql, args).FirstOrDefault();

    public long Scalar(string sql, params object?[] args)
    {
        var r = One(sql, args);
        if (r == null || r.Count == 0) return 0;
        var v = r.Values.First();
        return v == null ? 0 : Convert.ToInt64(v, CultureInfo.InvariantCulture);
    }

    /// <summary>Executa várias operações numa transação (lock reentrante).</summary>
    public void Transaction(Action body)
    {
        lock (sync)
        {
            Exec("BEGIN IMMEDIATE");
            try { body(); Exec("COMMIT"); }
            catch { try { Exec("ROLLBACK"); } catch { } throw; }
        }
    }

    // ---- configurações (JSON) e contadores
    static readonly JsonSerializerOptions Json = new() { IncludeFields = false };

    public T GetSetting<T>(string key, T fallback)
    {
        var r = One("SELECT value FROM settings WHERE key=?1", key);
        if (r == null) return fallback;
        try { return JsonSerializer.Deserialize<T>(r.Str("value"), Json) ?? fallback; }
        catch (JsonException) { return fallback; }
    }

    public void SetSetting<T>(string key, T value) =>
        Exec("INSERT INTO settings(key,value) VALUES(?1,?2) ON CONFLICT(key) DO UPDATE SET value=excluded.value",
             key, JsonSerializer.Serialize(value, Json));

    public void Bump(string name, long n = 1) =>
        Exec("INSERT INTO counters(name,value) VALUES(?1,?2) ON CONFLICT(name) DO UPDATE SET value=value+?2", name, n);

    public long Counter(string name) => Scalar("SELECT value FROM counters WHERE name=?1", name);

    public long SizeBytes()
    {
        long total = 0;
        foreach (var f in new[] { FilePath, FilePath + "-wal", FilePath + "-shm" })
            if (File.Exists(f)) total += new FileInfo(f).Length;
        return total;
    }

    public void Vacuum()
    {
        lock (sync)
        {
            Exec("PRAGMA wal_checkpoint(TRUNCATE)");
            Exec("VACUUM");
        }
    }

    public void Dispose()
    {
        lock (sync)
        {
            if (db != IntPtr.Zero) { sqlite3_close_v2(db); db = IntPtr.Zero; }
        }
    }
}
