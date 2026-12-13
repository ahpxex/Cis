using System.Runtime.InteropServices;
using static Cis.Books.Data.SqliteNative;

namespace Cis.Books.Data;

/// <summary>A failure SQLite reported: its result code, and its message.</summary>
public sealed class SqliteException(int code, string message) : Exception(message)
{
    /// <summary>The extended result code (SQLITE_CONSTRAINT_UNIQUE and so on).</summary>
    public int Code { get; } = code;

    /// <summary>The primary result code: the low byte of <see cref="Code"/>.</summary>
    public int PrimaryCode => Code & 0xFF;
}

/// <summary>A value bound to a statement's parameter: null, an integer, a real, text or a blob.</summary>
public readonly struct SqlValue
{
    private readonly long _integer;
    private readonly double _real;
    private readonly object? _reference;

    private SqlValue(int type, long integer, double real, object? reference)
    {
        Type = type;
        _integer = integer;
        _real = real;
        _reference = reference;
    }

    /// <summary>SQLite's fundamental type of the value (<c>SQLITE_INTEGER</c> and so on).</summary>
    internal int Type { get; }

    public static SqlValue Null => new(TypeNull, 0, 0, null);

    public static implicit operator SqlValue(long value) => new(TypeInteger, value, 0, null);

    public static implicit operator SqlValue(int value) => new(TypeInteger, value, 0, null);

    public static implicit operator SqlValue(bool value) => new(TypeInteger, value ? 1 : 0, 0, null);

    public static implicit operator SqlValue(double value) => new(TypeFloat, 0, value, null);

    public static implicit operator SqlValue(string? value) => value is null ? Null : new(TypeText, 0, 0, value);

    public static implicit operator SqlValue(byte[]? value) => value is null ? Null : new(TypeBlob, 0, 0, value);

    public static implicit operator SqlValue(long? value) => value is { } some ? some : Null;

    public static implicit operator SqlValue(int? value) => value is { } some ? some : Null;

    public static implicit operator SqlValue(double? value) => value is { } some ? some : Null;

    internal long Integer => _integer;

    internal double Real => _real;

    internal string Text => (string)_reference!;

    internal byte[] Blob => (byte[])_reference!;
}

/// <summary>
/// The row a query's reader is looking at: read its columns by index, in the order the query selects them. Valid
/// only while the reader runs; it reads straight from the statement.
/// </summary>
public readonly struct SqliteRow
{
    private readonly nint _statement;

    internal SqliteRow(nint statement) => _statement = statement;

    public bool IsNull(int column) => sqlite3_column_type(_statement, column) == TypeNull;

    public long GetInt64(int column) => sqlite3_column_int64(_statement, column);

    public int GetInt32(int column) => checked((int)sqlite3_column_int64(_statement, column));

    public bool GetBoolean(int column) => sqlite3_column_int64(_statement, column) != 0;

    public double GetDouble(int column) => sqlite3_column_double(_statement, column);

    public long? GetNullableInt64(int column) => IsNull(column) ? null : GetInt64(column);

    public double? GetNullableDouble(int column) => IsNull(column) ? null : GetDouble(column);

    /// <summary>The column as text; empty for null.</summary>
    public unsafe string GetString(int column)
    {
        var text = sqlite3_column_text16(_statement, column);
        // The length is asked for after the text: SQLite converts on the first call, and the length is of what it made.
        var bytes = sqlite3_column_bytes16(_statement, column);
        return text == 0 ? "" : new string((char*)text, 0, bytes / 2);
    }

    public string? GetNullableString(int column) => IsNull(column) ? null : GetString(column);

    /// <summary>The column as bytes; empty for null.</summary>
    public unsafe byte[] GetBlob(int column)
    {
        var data = sqlite3_column_blob(_statement, column);
        var bytes = sqlite3_column_bytes(_statement, column);
        return data == 0 || bytes == 0 ? [] : new ReadOnlySpan<byte>((void*)data, bytes).ToArray();
    }

    public byte[]? GetNullableBlob(int column) => IsNull(column) ? null : GetBlob(column);
}

/// <summary>
/// A connection to a database file, through the system's own SQLite. Statements are prepared once per SQL text and
/// kept; parameters are bound by position (<c>?</c>, in order).
/// </summary>
/// <remarks>
/// Not thread-safe, and not tied to a thread either: the system library is built so a connection may move between
/// threads but must never be used by two at once (<c>SQLITE_THREADSAFE=2</c>). The app gives its connection to a
/// <see cref="Threading.ExclusiveWorker{T}"/>, which runs one piece of work at a time. The library may also be built to not reset a
/// finished statement on its own (macOS's is, <c>SQLITE_OMIT_AUTORESET</c>), so every statement is reset before it
/// is run again.
/// </remarks>
public sealed class SqliteConnection : IDisposable
{
    private readonly Dictionary<string, nint> _statements = new(StringComparer.Ordinal);
    private nint _db;
    private int _transactionDepth;

    private SqliteConnection(nint db) => _db = db;

    /// <summary>The version of the system's SQLite, such as "3.51.0".</summary>
    public static string LibraryVersion => Marshal.PtrToStringUTF8(sqlite3_libversion()) ?? "";

    /// <summary>
    /// Opens the database at <paramref name="path"/>, creating it if it doesn't exist; ":memory:" opens one in memory.
    /// The journal is a write-ahead log for a file, and foreign keys are enforced.
    /// </summary>
    public static SqliteConnection Open(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        // A library built single-threaded can't be used from the worker's threads at all.
        if (sqlite3_threadsafe() == 0) throw new NotSupportedException($"The system's SQLite {LibraryVersion} is built without thread support.");
        var result = sqlite3_open_v2(path, out var db, OpenReadWrite | OpenCreate | OpenNoMutex, 0);
        if (result != Ok)
        {
            var message = db != 0 ? Message(db) : Describe(result);
            if (db != 0) _ = sqlite3_close_v2(db);
            throw new SqliteException(result, $"Couldn't open the database '{path}': {message}");
        }
        _ = sqlite3_extended_result_codes(db, 1);
        _ = sqlite3_busy_timeout(db, 5000);
        var connection = new SqliteConnection(db);
        try
        {
            if (path != ":memory:") connection.Execute("PRAGMA journal_mode = WAL");
            connection.Execute("PRAGMA foreign_keys = ON");
        }
        catch
        {
            connection.Dispose();
            throw;
        }
        return connection;
    }

    /// <summary>The row id of the last row inserted through this connection.</summary>
    public long LastInsertRowId => sqlite3_last_insert_rowid(Db);

    /// <summary>Runs <paramref name="sql"/>, one statement, and returns how many rows it changed.</summary>
    public int Execute(string sql, params ReadOnlySpan<SqlValue> parameters)
    {
        var statement = Prepare(sql, parameters);
        try
        {
            while (Step(statement, sql)) { }
            return sqlite3_changes(Db);
        }
        finally
        {
            _ = sqlite3_reset(statement);
        }
    }

    /// <summary>Runs <paramref name="sql"/>, one query, and reads each row it gives with <paramref name="read"/>.</summary>
    public List<T> Query<T>(string sql, Func<SqliteRow, T> read, params ReadOnlySpan<SqlValue> parameters)
    {
        ArgumentNullException.ThrowIfNull(read);
        var statement = Prepare(sql, parameters);
        try
        {
            var rows = new List<T>();
            while (Step(statement, sql)) rows.Add(read(new SqliteRow(statement)));
            return rows;
        }
        finally
        {
            _ = sqlite3_reset(statement);
        }
    }

    /// <summary>The first row <paramref name="sql"/> gives, read with <paramref name="read"/>; default when it gives none.</summary>
    public T? QueryFirst<T>(string sql, Func<SqliteRow, T> read, params ReadOnlySpan<SqlValue> parameters)
    {
        ArgumentNullException.ThrowIfNull(read);
        var statement = Prepare(sql, parameters);
        try
        {
            return Step(statement, sql) ? read(new SqliteRow(statement)) : default;
        }
        finally
        {
            _ = sqlite3_reset(statement);
        }
    }

    /// <summary>
    /// Runs <paramref name="work"/> in a transaction: committed when it returns, rolled back when it throws. One
    /// started inside another joins it (only the outermost commits), so operations can each make sure of one.
    /// </summary>
    public T InTransaction<T>(Func<T> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        if (_transactionDepth > 0)
        {
            _transactionDepth++;
            try
            {
                return work();
            }
            finally
            {
                _transactionDepth--;
            }
        }
        Execute("BEGIN IMMEDIATE");
        _transactionDepth = 1;
        try
        {
            var result = work();
            Execute("COMMIT");
            return result;
        }
        catch
        {
            // A failed COMMIT may have rolled back already; rolling back again would fail and hide the first error.
            if (sqlite3_get_autocommit(Db) == 0) Execute("ROLLBACK");
            throw;
        }
        finally
        {
            _transactionDepth = 0;
        }
    }

    public void InTransaction(Action work)
    {
        ArgumentNullException.ThrowIfNull(work);
        InTransaction(() =>
        {
            work();
            return true;
        });
    }

    private unsafe nint Prepare(string sql, ReadOnlySpan<SqlValue> parameters)
    {
        ArgumentNullException.ThrowIfNull(sql);
        if (!_statements.TryGetValue(sql, out var statement))
        {
            int result;
            fixed (char* text = sql)
            {
                result = sqlite3_prepare16_v2(Db, text, sql.Length * 2, out statement, out _);
            }
            if (result != Ok) throw Failure(result, sql);
            if (statement == 0) throw new ArgumentException("The SQL holds no statement.", nameof(sql));
            _statements.Add(sql, statement);
        }
        var expected = sqlite3_bind_parameter_count(statement);
        if (expected != parameters.Length)
        {
            throw new ArgumentException($"The statement takes {expected} parameters, not {parameters.Length}: {sql}", nameof(parameters));
        }
        _ = sqlite3_reset(statement);
        _ = sqlite3_clear_bindings(statement);
        for (var i = 0; i < parameters.Length; i++)
        {
            var value = parameters[i];
            var index = i + 1;
            int bound;
            switch (value.Type)
            {
                case TypeInteger:
                    bound = sqlite3_bind_int64(statement, index, value.Integer);
                    break;
                case TypeFloat:
                    bound = sqlite3_bind_double(statement, index, value.Real);
                    break;
                case TypeText:
                    fixed (char* text = value.Text)
                    {
                        bound = sqlite3_bind_text16(statement, index, text, value.Text.Length * 2, Transient);
                    }
                    break;
                case TypeBlob:
                    fixed (byte* data = value.Blob)
                    {
                        bound = sqlite3_bind_blob(statement, index, data, value.Blob.Length, Transient);
                    }
                    break;
                default:
                    bound = sqlite3_bind_null(statement, index);
                    break;
            }
            if (bound != Ok) throw Failure(bound, sql);
        }
        return statement;
    }

    /// <summary>Steps <paramref name="statement"/>: true when it gives a row, false when it is done.</summary>
    private bool Step(nint statement, string sql)
    {
        var result = sqlite3_step(statement);
        return result switch
        {
            Row => true,
            Done => false,
            _ => throw Failure(result, sql),
        };
    }

    private SqliteException Failure(int result, string sql) => new(result, $"{Message(Db)} ({Describe(result)}) in: {sql}");

    private static string Message(nint db) => Marshal.PtrToStringUni(sqlite3_errmsg16(db)) ?? "";

    private static string Describe(int result) => Marshal.PtrToStringUTF8(sqlite3_errstr(result)) ?? $"error {result}";

    private nint Db => _db != 0 ? _db : throw new ObjectDisposedException(nameof(SqliteConnection));

    public void Dispose()
    {
        if (_db == 0) return;
        foreach (var statement in _statements.Values) _ = sqlite3_finalize(statement);
        _statements.Clear();
        _ = sqlite3_close_v2(_db);
        _db = 0;
    }
}
