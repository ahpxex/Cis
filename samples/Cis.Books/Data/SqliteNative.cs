using System.Reflection;
using System.Runtime.InteropServices;

namespace Cis.Books.Data;

/// <summary>
/// The calls of the system's own SQLite this app makes: the library every desktop system ships (libsqlite3 on macOS
/// and Linux, winsqlite3 on Windows), so the app carries no native library of its own.
/// </summary>
/// <remarks>
/// Text goes in and out as UTF-16, the string's own encoding, so nothing is transcoded on the way. Result codes are
/// returned as they are; <see cref="SqliteConnection"/> turns failures into <see cref="SqliteException"/>.
/// </remarks>
internal static partial class SqliteNative
{
    private const string Library = "sqlite3";

    public const int Ok = 0;
    public const int Row = 100;
    public const int Done = 101;

    public const int OpenReadWrite = 0x2;
    public const int OpenCreate = 0x4;
    public const int OpenNoMutex = 0x8000;

    public const int TypeInteger = 1;
    public const int TypeFloat = 2;
    public const int TypeText = 3;
    public const int TypeBlob = 4;
    public const int TypeNull = 5;

    /// <summary>Tells SQLite to copy bound text and blobs before the call returns, so the caller's buffer can go.</summary>
    public static readonly nint Transient = -1;

    static SqliteNative() => NativeLibrary.SetDllImportResolver(typeof(SqliteNative).Assembly, Resolve);

    /// <summary>Finds the system's library (on Windows in the system's folder alone, not beside the app) under the name each system gives it.</summary>
    private static nint Resolve(string name, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (name != Library) return 0;
        string[] candidates = OperatingSystem.IsWindows() ? ["winsqlite3"]
            : OperatingSystem.IsMacOS() ? ["libsqlite3.dylib", "/usr/lib/libsqlite3.dylib"]
            : ["libsqlite3.so.0", "libsqlite3.so"];
        foreach (var candidate in candidates)
        {
            if (NativeLibrary.TryLoad(candidate, assembly, OperatingSystem.IsWindows() ? DllImportSearchPath.System32 : searchPath, out var handle)) return handle;
        }
        return 0;
    }

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int sqlite3_open_v2(string filename, out nint db, int flags, nint vfs);

    [LibraryImport(Library)]
    public static partial int sqlite3_close_v2(nint db);

    [LibraryImport(Library)]
    public static partial int sqlite3_extended_result_codes(nint db, int onoff);

    [LibraryImport(Library)]
    public static partial nint sqlite3_errmsg16(nint db);

    [LibraryImport(Library)]
    public static partial nint sqlite3_errstr(int code);

    [LibraryImport(Library)]
    public static partial int sqlite3_busy_timeout(nint db, int milliseconds);

    [LibraryImport(Library)]
    public static unsafe partial int sqlite3_prepare16_v2(nint db, char* sql, int bytes, out nint statement, out nint tail);

    [LibraryImport(Library)]
    public static partial int sqlite3_finalize(nint statement);

    [LibraryImport(Library)]
    public static partial int sqlite3_reset(nint statement);

    [LibraryImport(Library)]
    public static partial int sqlite3_clear_bindings(nint statement);

    [LibraryImport(Library)]
    public static partial int sqlite3_step(nint statement);

    [LibraryImport(Library)]
    public static partial int sqlite3_bind_parameter_count(nint statement);

    [LibraryImport(Library)]
    public static partial int sqlite3_bind_null(nint statement, int index);

    [LibraryImport(Library)]
    public static partial int sqlite3_bind_int64(nint statement, int index, long value);

    [LibraryImport(Library)]
    public static partial int sqlite3_bind_double(nint statement, int index, double value);

    [LibraryImport(Library)]
    public static unsafe partial int sqlite3_bind_text16(nint statement, int index, char* text, int bytes, nint destructor);

    [LibraryImport(Library)]
    public static unsafe partial int sqlite3_bind_blob(nint statement, int index, byte* data, int bytes, nint destructor);

    [LibraryImport(Library)]
    public static partial int sqlite3_column_type(nint statement, int column);

    [LibraryImport(Library)]
    public static partial long sqlite3_column_int64(nint statement, int column);

    [LibraryImport(Library)]
    public static partial double sqlite3_column_double(nint statement, int column);

    [LibraryImport(Library)]
    public static partial nint sqlite3_column_text16(nint statement, int column);

    [LibraryImport(Library)]
    public static partial int sqlite3_column_bytes16(nint statement, int column);

    [LibraryImport(Library)]
    public static partial nint sqlite3_column_blob(nint statement, int column);

    [LibraryImport(Library)]
    public static partial int sqlite3_column_bytes(nint statement, int column);

    [LibraryImport(Library)]
    public static partial int sqlite3_changes(nint db);

    [LibraryImport(Library)]
    public static partial long sqlite3_last_insert_rowid(nint db);

    [LibraryImport(Library)]
    public static partial nint sqlite3_libversion();

    [LibraryImport(Library)]
    public static partial int sqlite3_threadsafe();

    /// <summary>Nonzero when no transaction is open.</summary>
    [LibraryImport(Library)]
    public static partial int sqlite3_get_autocommit(nint db);
}
