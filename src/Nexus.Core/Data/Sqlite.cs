using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace Nexus.Core.Data;

/// <summary>
/// Acesso direto à biblioteca nativa do SQLite, sem pacotes de terceiros.
/// Windows 10/11 já trazem winsqlite3.dll em System32; no Linux usa libsqlite3.so.0.
/// </summary>
internal static class SqliteNative
{
    public const string Lib = "nexus_sqlite3";
    public const int OK = 0, ROW = 100, DONE = 101;
    public const int INTEGER = 1, FLOAT = 2, TEXT = 3, BLOB = 4, NULL = 5;
    public const int OPEN_READWRITE = 0x2, OPEN_CREATE = 0x4, OPEN_FULLMUTEX = 0x10000;
    public static readonly IntPtr TRANSIENT = new(-1);

    static readonly object initLock = new();
    static bool initialized;

    public static void EnsureResolver()
    {
        lock (initLock)
        {
            if (initialized) return;
            NativeLibrary.SetDllImportResolver(typeof(SqliteNative).Assembly, Resolve);
            initialized = true;
        }
    }

    static IntPtr Resolve(string name, Assembly asm, DllImportSearchPath? path)
    {
        if (name != Lib) return IntPtr.Zero;
        string[] candidates = OperatingSystem.IsWindows()
            ? new[] { "winsqlite3", "sqlite3", "e_sqlite3" }
            : OperatingSystem.IsMacOS()
                ? new[] { "libsqlite3.dylib", "libsqlite3" }
                : new[] { "libsqlite3.so.0", "libsqlite3.so", "sqlite3" };
        foreach (var c in candidates)
            if (NativeLibrary.TryLoad(c, asm, path, out var h)) return h;
        throw new DllNotFoundException("Biblioteca SQLite nativa não encontrada: " + string.Join(", ", candidates));
    }

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] public static extern int sqlite3_open_v2(byte[] filename, out IntPtr db, int flags, IntPtr vfs);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] public static extern int sqlite3_close_v2(IntPtr db);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] public static extern int sqlite3_busy_timeout(IntPtr db, int ms);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
    public static extern int sqlite3_prepare16_v2(IntPtr db, [MarshalAs(UnmanagedType.LPWStr)] string sql, int nByte, out IntPtr stmt, IntPtr tail);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] public static extern int sqlite3_bind_int64(IntPtr st, int i, long v);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] public static extern int sqlite3_bind_double(IntPtr st, int i, double v);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] public static extern int sqlite3_bind_null(IntPtr st, int i);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
    public static extern int sqlite3_bind_text16(IntPtr st, int i, [MarshalAs(UnmanagedType.LPWStr)] string v, int nBytes, IntPtr destructor);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] public static extern int sqlite3_bind_blob(IntPtr st, int i, byte[] v, int n, IntPtr destructor);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] public static extern int sqlite3_step(IntPtr st);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] public static extern int sqlite3_finalize(IntPtr st);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] public static extern int sqlite3_column_count(IntPtr st);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] public static extern IntPtr sqlite3_column_name16(IntPtr st, int i);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] public static extern int sqlite3_column_type(IntPtr st, int i);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] public static extern long sqlite3_column_int64(IntPtr st, int i);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] public static extern double sqlite3_column_double(IntPtr st, int i);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] public static extern IntPtr sqlite3_column_text16(IntPtr st, int i);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] public static extern int sqlite3_column_bytes16(IntPtr st, int i);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] public static extern IntPtr sqlite3_column_blob(IntPtr st, int i);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] public static extern int sqlite3_column_bytes(IntPtr st, int i);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] public static extern IntPtr sqlite3_errmsg16(IntPtr db);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] public static extern long sqlite3_last_insert_rowid(IntPtr db);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] public static extern int sqlite3_changes(IntPtr db);

    public static byte[] Utf8Z(string s)
    {
        var b = Encoding.UTF8.GetBytes(s);
        Array.Resize(ref b, b.Length + 1);
        return b;
    }
}
