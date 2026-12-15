using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Nexus.Core;

public static class Rows
{
    public static string Str(this Dictionary<string, object?> r, string k) => Convert.ToString(r[k], CultureInfo.InvariantCulture) ?? "";
    public static long Lng(this Dictionary<string, object?> r, string k) => Convert.ToInt64(r[k], CultureInfo.InvariantCulture);
    public static double Dbl(this Dictionary<string, object?> r, string k) => Convert.ToDouble(r[k], CultureInfo.InvariantCulture);
    public static double? DblN(this Dictionary<string, object?> r, string k) => r[k] == null ? null : Convert.ToDouble(r[k], CultureInfo.InvariantCulture);
}

/// <summary>SQLite com lock (UI e automações compartilham a conexão). Parâmetros nomeados $0, $1...</summary>
public sealed class Database : IDisposable
{
    const string Schema = @"
CREATE TABLE IF NOT EXISTS memories(
  id INTEGER PRIMARY KEY AUTOINCREMENT, kind TEXT NOT NULL, content TEXT NOT NULL,
  tags TEXT NOT NULL DEFAULT '[]', importance REAL NOT NULL DEFAULT 0.5,
  created REAL NOT NULL, updated REAL NOT NULL, expires REAL, vec TEXT NOT NULL);
CREATE INDEX IF NOT EXISTS idx_mem_kind ON memories(kind);
CREATE TABLE IF NOT EXISTS episodes(
  id INTEGER PRIMARY KEY AUTOINCREMENT, task TEXT NOT NULL, steps TEXT NOT NULL,
  sig TEXT NOT NULL, ok INTEGER NOT NULL DEFAULT 1, created REAL NOT NULL);
CREATE INDEX IF NOT EXISTS idx_ep_task ON episodes(task);
CREATE TABLE IF NOT EXISTS routines(
  id INTEGER PRIMARY KEY AUTOINCREMENT, name TEXT UNIQUE NOT NULL, sig TEXT NOT NULL,
  steps TEXT NOT NULL, support INTEGER NOT NULL, confidence REAL NOT NULL,
  approved INTEGER NOT NULL DEFAULT 0, created REAL NOT NULL);
CREATE TABLE IF NOT EXISTS predictions(
  id INTEGER PRIMARY KEY AUTOINCREMENT, context TEXT NOT NULL, predicted TEXT NOT NULL,
  confidence REAL NOT NULL, outcome INTEGER, feedback INTEGER, created REAL NOT NULL);
CREATE TABLE IF NOT EXISTS classifier_state(name TEXT PRIMARY KEY, data TEXT NOT NULL);
CREATE TABLE IF NOT EXISTS counters(name TEXT PRIMARY KEY, value INTEGER NOT NULL DEFAULT 0);
CREATE TABLE IF NOT EXISTS settings(key TEXT PRIMARY KEY, value TEXT NOT NULL);
CREATE TABLE IF NOT EXISTS audit(
  id INTEGER PRIMARY KEY AUTOINCREMENT, ts REAL NOT NULL, actor TEXT NOT NULL,
  action TEXT NOT NULL, detail TEXT NOT NULL, prev_hash TEXT NOT NULL, hash TEXT NOT NULL);
";
    readonly SqliteConnection conn;
    readonly object sync = new();
    public string FilePath { get; }

    public Database(string path)
    {
        FilePath = path;
        conn = new SqliteConnection("Data Source=" + path);
        conn.Open();
        Exec(Schema);
    }

    static void Bind(SqliteCommand c, object?[] args)
    {
        for (int i = 0; i < args.Length; i++) c.Parameters.AddWithValue("$" + i, args[i] ?? DBNull.Value);
    }

    public int Exec(string sql, params object?[] args)
    {
        lock (sync)
        {
            using var c = conn.CreateCommand();
            c.CommandText = sql;
            Bind(c, args);
            return c.ExecuteNonQuery();
        }
    }

    public long Insert(string sql, params object?[] args)
    {
        lock (sync)
        {
            Exec(sql, args);
            using var c = conn.CreateCommand();
            c.CommandText = "SELECT last_insert_rowid()";
            return Convert.ToInt64(c.ExecuteScalar(), CultureInfo.InvariantCulture);
        }
    }

    public List<Dictionary<string, object?>> Query(string sql, params object?[] args)
    {
        lock (sync)
        {
            using var c = conn.CreateCommand();
            c.CommandText = sql;
            Bind(c, args);
            using var r = c.ExecuteReader();
            var list = new List<Dictionary<string, object?>>();
            while (r.Read())
            {
                var d = new Dictionary<string, object?>();
                for (int i = 0; i < r.FieldCount; i++) d[r.GetName(i)] = r.IsDBNull(i) ? null : r.GetValue(i);
                list.Add(d);
            }
            return list;
        }
    }

    public long ScalarLong(string sql, params object?[] args)
    {
        var rows = Query(sql, args);
        if (rows.Count == 0) return 0;
        var v = rows[0].Values.First();
        return v == null ? 0 : Convert.ToInt64(v, CultureInfo.InvariantCulture);
    }

    public T GetSetting<T>(string key, T def)
    {
        var rows = Query("SELECT value FROM settings WHERE key=$0", key);
        if (rows.Count == 0) return def;
        return JsonSerializer.Deserialize<T>(rows[0].Str("value")) ?? def;
    }

    public void SetSetting<T>(string key, T value) =>
        Exec("INSERT INTO settings(key,value) VALUES($0,$1) ON CONFLICT(key) DO UPDATE SET value=excluded.value",
             key, JsonSerializer.Serialize(value));

    public void Bump(string name, int n = 1) =>
        Exec("INSERT INTO counters(name,value) VALUES($0,$1) ON CONFLICT(name) DO UPDATE SET value=value+$1", name, n);

    public long Counter(string name) => ScalarLong("SELECT value FROM counters WHERE name=$0", name);

    public void Dispose() { lock (sync) conn.Dispose(); }
}
