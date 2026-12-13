using Cis.Books.Data;
using Cis.Threading;

namespace Cis.Books.Tests;

/// <summary>The app's access to the system's SQLite.</summary>
public class SqliteTests
{
    private static SqliteConnection Table()
    {
        var connection = SqliteConnection.Open(":memory:");
        connection.Execute("CREATE TABLE items (id INTEGER PRIMARY KEY, name TEXT UNIQUE, weight REAL, data BLOB, note TEXT)");
        return connection;
    }

    [Fact]
    public void Values_of_every_kind_go_in_and_come_back_out_as_they_were()
    {
        using var db = Table();
        var name = "Ünïcode 書 \U0001F4DA with a \0 inside";
        byte[] data = [0, 1, 2, 255];
        Assert.Equal(1, db.Execute("INSERT INTO items (name, weight, data, note) VALUES (?, ?, ?, ?)", name, 2.5, data, (string?)null));
        var id = db.LastInsertRowId;

        var row = db.QueryFirst("SELECT id, name, weight, data, note FROM items WHERE id = ?",
            row => (row.GetInt64(0), row.GetString(1), row.GetDouble(2), row.GetBlob(3), row.IsNull(4), row.GetNullableString(4)), id);
        Assert.Equal((id, name, 2.5, true, (string?)null), (row.Item1, row.Item2, row.Item3, row.Item5, row.Item6));
        Assert.Equal(data, row.Item4);
        // An empty blob and empty text are values, not nulls.
        db.Execute("INSERT INTO items (name, data) VALUES (?, ?)", "", Array.Empty<byte>());
        Assert.Equal(("", false), db.QueryFirst("SELECT name, name IS NULL FROM items WHERE name = ''", row => (row.GetString(0), row.GetBoolean(1))));
        Assert.Equal(default, db.QueryFirst("SELECT id FROM items WHERE name = ?", row => row.GetInt64(0), "nobody"));
    }

    [Fact]
    public void A_statement_runs_again_after_it_finished_with_new_parameters()
    {
        using var db = Table();
        // The system's library may not reset a finished statement on its own: each run must start afresh.
        for (var i = 0; i < 5; i++) db.Execute("INSERT INTO items (name) VALUES (?)", $"item {i}");
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal([$"item {i}"], db.Query("SELECT name FROM items WHERE name = ?", row => row.GetString(0), $"item {i}"));
        }
        // A query left after its first row starts over too.
        Assert.Equal("item 0", db.QueryFirst("SELECT name FROM items ORDER BY id", row => row.GetString(0)));
        Assert.Equal(5, db.Query("SELECT name FROM items ORDER BY id", row => row.GetString(0)).Count);
    }

    [Fact]
    public void Failures_say_what_went_wrong_and_where()
    {
        using var db = Table();
        db.Execute("INSERT INTO items (name) VALUES (?)", "once");
        var duplicate = Assert.Throws<SqliteException>(() => db.Execute("INSERT INTO items (name) VALUES (?)", "once"));
        Assert.Equal(2067, duplicate.Code); // SQLITE_CONSTRAINT_UNIQUE
        Assert.Equal(19, duplicate.PrimaryCode);
        Assert.Contains("UNIQUE", duplicate.Message, StringComparison.Ordinal);

        var syntax = Assert.Throws<SqliteException>(() => db.Execute("SELEKT 1"));
        Assert.Contains("SELEKT 1", syntax.Message, StringComparison.Ordinal);
        Assert.Throws<ArgumentException>(() => db.Execute("INSERT INTO items (name) VALUES (?)"));
        // The connection is fine after a failure.
        Assert.Equal(1, db.QueryFirst("SELECT count(*) FROM items", row => row.GetInt32(0)));
    }

    [Fact]
    public void A_transaction_commits_when_its_work_returns_and_rolls_back_when_it_throws_and_inner_ones_join_it()
    {
        using var db = Table();
        db.InTransaction(() =>
        {
            db.Execute("INSERT INTO items (name) VALUES ('a')");
            db.InTransaction(() => db.Execute("INSERT INTO items (name) VALUES ('b')"));
        });
        Assert.Throws<InvalidOperationException>(() => db.InTransaction(() =>
        {
            db.Execute("INSERT INTO items (name) VALUES ('c')");
            db.InTransaction(() => db.Execute("INSERT INTO items (name) VALUES ('d')"));
            throw new InvalidOperationException("changed my mind");
        }));
        // A failing statement inside rolls back what came before it.
        Assert.Throws<SqliteException>(() => db.InTransaction(() =>
        {
            db.Execute("INSERT INTO items (name) VALUES ('e')");
            db.Execute("INSERT INTO items (name) VALUES ('a')");
        }));
        Assert.Equal(["a", "b"], db.Query("SELECT name FROM items ORDER BY name", row => row.GetString(0)));
    }

    [Fact]
    public void A_file_database_keeps_what_was_written_and_a_closed_connection_refuses_work()
    {
        var folder = Directory.CreateTempSubdirectory("cis-books-sqlite-");
        try
        {
            var path = Path.Combine(folder.FullName, "test.sqlite");
            using (var db = SqliteConnection.Open(path))
            {
                Assert.Equal("wal", db.QueryFirst("PRAGMA journal_mode", row => row.GetString(0)));
                Assert.Equal(1, db.QueryFirst("PRAGMA foreign_keys", row => row.GetInt32(0)));
                db.Execute("CREATE TABLE t (x)");
                db.Execute("INSERT INTO t VALUES (?)", 42);
            }
            var again = SqliteConnection.Open(path);
            Assert.Equal(42, again.QueryFirst("SELECT x FROM t", row => row.GetInt32(0)));
            again.Dispose();
            Assert.Throws<ObjectDisposedException>(() => again.Execute("SELECT 1"));
            Assert.Throws<SqliteException>(() => SqliteConnection.Open(Path.Combine(folder.FullName, "missing", "x.sqlite")));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task The_worker_runs_work_one_piece_at_a_time_in_order_and_survives_a_failure()
    {
        var worker = new ExclusiveWorker<SqliteConnection>(Table());
        var running = 0;
        var overlapped = false;
        var tasks = Enumerable.Range(0, 50).Select(i => worker.Run(db =>
        {
            if (Interlocked.Increment(ref running) > 1) overlapped = true;
            db.Execute("INSERT INTO items (name) VALUES (?)", $"{i:00}");
            Thread.SpinWait(1000);
            Interlocked.Decrement(ref running);
        })).ToList();
        var failing = worker.Run(db => db.Execute("INSERT INTO items (name) VALUES ('00')"));
        var after = worker.Run(db => db.Query("SELECT name FROM items ORDER BY id", row => row.GetString(0)));

        await Task.WhenAll(tasks);
        await Assert.ThrowsAsync<SqliteException>(() => failing);
        Assert.False(overlapped);
        Assert.Equal(Enumerable.Range(0, 50).Select(i => $"{i:00}"), await after);

        await worker.DisposeAsync();
        Assert.Throws<ObjectDisposedException>(() => { _ = worker.Run(db => db.Execute("SELECT 1")); });
    }

    [Fact]
    public void The_system_library_has_what_the_app_relies_on()
    {
        using var db = SqliteConnection.Open(":memory:");
        // Full-text search, for the library and a book's text.
        db.Execute("CREATE VIRTUAL TABLE search USING fts5 (text)");
        db.Execute("INSERT INTO search VALUES (?)", "Call me Ishmael.");
        Assert.Equal(1, db.QueryFirst("SELECT count(*) FROM search WHERE search MATCH 'ishmael'", row => row.GetInt32(0)));
        Assert.Matches(@"^3\.\d+", SqliteConnection.LibraryVersion);
    }
}
