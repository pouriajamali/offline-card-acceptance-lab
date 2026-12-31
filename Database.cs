// Author: Pouria Jamali
using System.Runtime.InteropServices;

// Minimal SQLite binding. SQL below only takes internal integer values and constants.
// Each connection owns one local file and is used by one writer at a time.
sealed class Database : IDisposable
{
    const string Lib = "offline_sql";
    readonly IntPtr handle;
    static Database()
    {
        var library = NativeLibrary.Load(OperatingSystem.IsWindows()
            ? Path.Combine(Environment.SystemDirectory, "winsqlite3.dll")
            : OperatingSystem.IsMacOS() ? "libsqlite3.dylib" : "libsqlite3.so.0");
        NativeLibrary.SetDllImportResolver(typeof(Database).Assembly, (name, _, _) =>
            name == Lib ? library : IntPtr.Zero);
    }

    public Database(string path, bool existingOnly = false)
    {
        try
        {
            const int readWrite = 2, create = 4;
            Check(sqlite3_open_v2(path, out handle, existingOnly ? readWrite : readWrite | create, 0));
            Exec("PRAGMA busy_timeout=5000; PRAGMA synchronous=FULL; PRAGMA foreign_keys=ON;");
        }
        catch
        {
            if (handle != IntPtr.Zero) sqlite3_close(handle);
            throw;
        }
    }
    void Check(int status)
    {
        if (status != 0) throw new InvalidOperationException(Marshal.PtrToStringUTF8(sqlite3_errmsg(handle)));
    }
    public void Exec(string sql) => Check(sqlite3_exec(handle, sql, 0, 0, 0));
    public long Value(string sql)
    {
        Check(sqlite3_prepare_v2(handle, sql, -1, out var stmt, 0));
        try
        {
            if (sqlite3_step(stmt) != 100) throw new InvalidOperationException("Expected one row");
            return sqlite3_column_int64(stmt, 0);
        }
        finally { sqlite3_finalize(stmt); }
    }
    public T Atomic<T>(Func<T> body)
    {
        Exec("BEGIN IMMEDIATE");
        try { var result = body(); Exec("COMMIT"); return result; }
        catch { Exec("ROLLBACK"); throw; }
    }
    public void Dispose() => Check(sqlite3_close(handle));
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] static extern int sqlite3_open_v2([MarshalAs(UnmanagedType.LPUTF8Str)] string file, out IntPtr db, int flags, IntPtr vfs);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] static extern int sqlite3_exec(IntPtr db, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql, IntPtr callback, IntPtr ctx, IntPtr err);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] static extern int sqlite3_prepare_v2(IntPtr db, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql, int len, out IntPtr stmt, IntPtr tail);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] static extern int sqlite3_step(IntPtr stmt);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] static extern long sqlite3_column_int64(IntPtr stmt, int i);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] static extern int sqlite3_finalize(IntPtr stmt);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] static extern IntPtr sqlite3_errmsg(IntPtr db);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] static extern int sqlite3_close(IntPtr db);
}
