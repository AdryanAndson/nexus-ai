namespace Nexus.Core.Data;

internal static class Schema
{
    public const int Version = 1;

    static readonly string[] Statements =
    {
        @"CREATE TABLE IF NOT EXISTS settings(key TEXT PRIMARY KEY, value TEXT NOT NULL)",
        @"CREATE TABLE IF NOT EXISTS counters(name TEXT PRIMARY KEY, value INTEGER NOT NULL DEFAULT 0)",
        @"CREATE TABLE IF NOT EXISTS memories(
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            kind INTEGER NOT NULL,
            content TEXT NOT NULL,
            tags TEXT NOT NULL DEFAULT '',
            importance REAL NOT NULL DEFAULT 0.5,
            source TEXT NOT NULL DEFAULT 'usuario',
            created REAL NOT NULL, updated REAL NOT NULL, expires REAL,
            access_count INTEGER NOT NULL DEFAULT 0, last_access REAL,
            vec BLOB NOT NULL)",
        @"CREATE INDEX IF NOT EXISTS ix_mem_kind ON memories(kind)",
        @"CREATE TABLE IF NOT EXISTS episodes(
            id INTEGER PRIMARY KEY AUTOINCREMENT, task TEXT NOT NULL, steps TEXT NOT NULL,
            sig TEXT NOT NULL, ok INTEGER NOT NULL DEFAULT 1, error TEXT, created REAL NOT NULL)",
        @"CREATE INDEX IF NOT EXISTS ix_ep_task ON episodes(task)",
        @"CREATE TABLE IF NOT EXISTS routines(
            name TEXT PRIMARY KEY, sig TEXT NOT NULL, steps TEXT NOT NULL,
            support INTEGER NOT NULL, approved INTEGER NOT NULL DEFAULT 0,
            runs INTEGER NOT NULL DEFAULT 0, failures INTEGER NOT NULL DEFAULT 0,
            consecutive_failures INTEGER NOT NULL DEFAULT 0, last_error TEXT,
            created REAL NOT NULL, updated REAL NOT NULL)",
        @"CREATE TABLE IF NOT EXISTS predictions(
            id INTEGER PRIMARY KEY AUTOINCREMENT, kind TEXT NOT NULL, context TEXT NOT NULL,
            predicted TEXT NOT NULL, confidence REAL NOT NULL, outcome INTEGER, feedback INTEGER, created REAL NOT NULL)",
        @"CREATE TABLE IF NOT EXISTS activity(
            id INTEGER PRIMARY KEY AUTOINCREMENT, ts REAL NOT NULL, app TEXT NOT NULL,
            day INTEGER NOT NULL, hour INTEGER NOT NULL, dow INTEGER NOT NULL)",
        @"CREATE INDEX IF NOT EXISTS ix_act_ts ON activity(ts)",
        @"CREATE TABLE IF NOT EXISTS screens(
            id INTEGER PRIMARY KEY AUTOINCREMENT, app TEXT NOT NULL, signature TEXT NOT NULL,
            title TEXT NOT NULL, seen INTEGER NOT NULL DEFAULT 1, first_seen REAL NOT NULL, last_seen REAL NOT NULL,
            UNIQUE(app, signature))",
        @"CREATE TABLE IF NOT EXISTS classifier(name TEXT PRIMARY KEY, data TEXT NOT NULL)",
        @"CREATE TABLE IF NOT EXISTS audit(
            id INTEGER PRIMARY KEY AUTOINCREMENT, ts REAL NOT NULL, actor TEXT NOT NULL,
            action TEXT NOT NULL, detail TEXT NOT NULL, prev_hash TEXT NOT NULL, hash TEXT NOT NULL)",
    };

    public static void Apply(Database db)
    {
        foreach (var s in Statements) db.Exec(s);
        db.Exec("INSERT OR IGNORE INTO settings(key,value) VALUES('schema_version', ?1)", Version.ToString());
    }
}
