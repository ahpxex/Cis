using Cis.Books.Imaging;
using Cis.Threading;

namespace Cis.Books.Library;

/// <summary>
/// The books' covers, decoded and shrunk to the pixels the shelf shows them at, kept for as long as there is room
/// (see <see cref="ScaledBitmaps{TKey, TSource}"/> for how they are read, kept and let go).
/// </summary>
/// <remarks>
/// A cover is read from the library's database, which also has the reader's place to save, so only a few are read at
/// once. Covers are known by the book's file (its hash), not by its row: a row's id can be given to another book after
/// the first is deleted. Call it on the UI thread.
/// </remarks>
public sealed class Covers
{
    /// <summary>The most pixels a cover may have; a larger one is missing (it would take too long and too much to decode).</summary>
    public const int MaxCoverPixels = 40_000_000;

    private readonly ScaledBitmaps<string, Book> _covers;

    /// <param name="concurrency">How many covers are read and decoded at once.</param>
    /// <param name="maxWaiting">How many may wait their turn; past that, the ones asked for longest ago are dropped (and asked for again when seen).</param>
    /// <param name="budget">How many bytes of shrunk covers are kept.</param>
    public Covers(BookLibrary library, Dispatcher dispatcher, int concurrency = 2, int maxWaiting = 48, long budget = 64L << 20)
    {
        ArgumentNullException.ThrowIfNull(library);
        _covers = new ScaledBitmaps<string, Book>(library.Cover, dispatcher, MaxCoverPixels, concurrency, maxWaiting, budget);
    }

    /// <summary>How many covers are being read or decoded now.</summary>
    public int Running => _covers.Running;

    /// <summary>How many bytes the covers kept take.</summary>
    public long Bytes => _covers.Bytes;

    /// <summary>
    /// <paramref name="book"/>'s cover, shrunk to fit <paramref name="width"/> × <paramref name="height"/> pixels (keeping
    /// its proportions; a smaller one is kept at its size). Reactive: what reads it is updated when it is ready, and a
    /// cover not there yet is asked for.
    /// </summary>
    public Picture Get(Book book, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(book);
        return book.HasCover ? _covers.Get(book.FileHash, book, width, height) : Picture.Missing;
    }

    /// <summary>Lets go of <paramref name="book"/>'s covers (it was deleted): a read of one still under way is dropped.</summary>
    public void Forget(Book book)
    {
        ArgumentNullException.ThrowIfNull(book);
        _covers.Forget(book.FileHash);
    }

    /// <summary>Stops reading covers: those under way finish, and are dropped. For when the library closes.</summary>
    public void Close() => _covers.Close();
}
