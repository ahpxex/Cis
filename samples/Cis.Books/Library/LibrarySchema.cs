using Cis.Books.Data;

namespace Cis.Books.Library;

/// <summary>
/// The library's tables, and the steps that bring an older database up to date. The database's
/// <c>user_version</c> is how many steps it has had.
/// </summary>
/// <remarks>
/// Steps are only ever added, never changed: a database that had step 1 keeps what step 1 made, and later steps
/// change it from there. A database newer than this build (from a later version of the app) is refused rather than
/// read wrongly.
/// </remarks>
public static class LibrarySchema
{
    private static readonly string[] s_steps =
    [
        """
        CREATE TABLE books (
            id INTEGER PRIMARY KEY,
            title TEXT NOT NULL,
            language TEXT,
            identifier TEXT,
            description TEXT,
            publisher TEXT,
            published TEXT,
            file_name TEXT NOT NULL,
            file_hash TEXT NOT NULL UNIQUE,
            file_size INTEGER NOT NULL,
            source TEXT,
            source_id TEXT,
            added_at INTEGER NOT NULL,
            opened_at INTEGER,
            position_part INTEGER,
            position_offset INTEGER,
            progress REAL NOT NULL DEFAULT 0
        );
        CREATE UNIQUE INDEX books_source ON books (source, source_id) WHERE source IS NOT NULL;
        CREATE TABLE authors (
            id INTEGER PRIMARY KEY,
            name TEXT NOT NULL UNIQUE
        );
        CREATE TABLE book_authors (
            book_id INTEGER NOT NULL REFERENCES books ON DELETE CASCADE,
            position INTEGER NOT NULL,
            author_id INTEGER NOT NULL REFERENCES authors,
            PRIMARY KEY (book_id, position)
        ) WITHOUT ROWID;
        CREATE INDEX book_authors_author ON book_authors (author_id);
        CREATE TABLE covers (
            book_id INTEGER PRIMARY KEY REFERENCES books ON DELETE CASCADE,
            media_type TEXT NOT NULL,
            data BLOB NOT NULL
        );
        CREATE TABLE bookmarks (
            id INTEGER PRIMARY KEY,
            book_id INTEGER NOT NULL REFERENCES books ON DELETE CASCADE,
            part INTEGER NOT NULL,
            part_offset INTEGER NOT NULL,
            excerpt TEXT NOT NULL,
            created_at INTEGER NOT NULL
        );
        CREATE INDEX bookmarks_book ON bookmarks (book_id, part, part_offset);
        CREATE TABLE highlights (
            id INTEGER PRIMARY KEY,
            book_id INTEGER NOT NULL REFERENCES books ON DELETE CASCADE,
            start_part INTEGER NOT NULL,
            start_offset INTEGER NOT NULL,
            end_part INTEGER NOT NULL,
            end_offset INTEGER NOT NULL,
            color TEXT NOT NULL,
            note TEXT,
            excerpt TEXT NOT NULL,
            created_at INTEGER NOT NULL
        );
        CREATE INDEX highlights_book ON highlights (book_id, start_part, start_offset);
        """,
        // The reader's choices (the text's size, the page's look), each a name and its value as text.
        """
        CREATE TABLE preferences (
            name TEXT PRIMARY KEY,
            value TEXT NOT NULL
        ) WITHOUT ROWID;
        """,
        // The text of each part of the books searched, as the reader lays it out, for search in a book: a row a part,
        // its rowid the book's id times BookLibrary.MaxParts plus the part. Trigrams find any run of three characters
        // or more, in any script, whatever the case or accents.
        //
        // The one step changed after it shipped: it asked for 'trigram remove_diacritics 1', an option SQLite has only
        // from 3.45, and Windows 11's winsqlite3 is 3.43, so a new library could not be made there. The table is
        // dropped by the next step whatever its tokenizer, so no database ends up different: one that had this step
        // keeps the table until the next step drops it, and a new one makes it plainly and drops it the same way.
        """
        CREATE VIRTUAL TABLE book_text USING fts5 (text, tokenize = 'trigram');
        CREATE TABLE indexed_books (
            book_id INTEGER PRIMARY KEY REFERENCES books ON DELETE CASCADE
        );
        """,
        // Search compares text folded its own way (Reading.TextFolding), so that the index can't miss a part the
        // search would find something in: the index holds each part's text folded, beside the text itself for the
        // places found in it. The text kept before is let go, to be kept again the next time its book is searched.
        """
        DROP TABLE book_text;
        DELETE FROM indexed_books;
        CREATE VIRTUAL TABLE book_text USING fts5 (folded, text UNINDEXED, tokenize = 'trigram');
        """,
    ];

    /// <summary>How many steps this build knows: the version a database has once brought up to date.</summary>
    public static int Version => s_steps.Length;

    /// <summary>Brings the database on <paramref name="connection"/> up to date, each step in its own transaction.</summary>
    public static void Migrate(SqliteConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var version = connection.QueryFirst("PRAGMA user_version", row => row.GetInt32(0));
        if (version > Version)
        {
            throw new InvalidOperationException($"The library was made by a newer version of the app (schema {version}; this one knows {Version}).");
        }
        for (var step = version; step < Version; step++)
        {
            connection.InTransaction(() =>
            {
                foreach (var statement in Statements(s_steps[step])) connection.Execute(statement);
                // PRAGMA takes no parameters; the number is ours.
                connection.Execute($"PRAGMA user_version = {step + 1}");
            });
        }
    }

    /// <summary>The statements of a step, one by one (they are prepared, and cached, one at a time).</summary>
    private static string[] Statements(string step) =>
        step.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
