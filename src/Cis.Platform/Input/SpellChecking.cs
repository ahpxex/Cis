namespace Cis.Platform;

/// <summary>
/// The system's spell checker (<see cref="IPlatform.SpellChecker"/>): which words of a text it doesn't know, what they
/// may be meant as, and the user's own dictionary, which it shares with the system's other apps. Text is checked a
/// document at a time (<see cref="OpenDocument"/>), whose ignored words are its own. Used on the UI thread.
/// </summary>
/// <remarks>
/// On macOS it is <c>NSSpellChecker</c>; on Windows the Spell Checking API (<c>ISpellChecker</c>); on Linux a
/// dictionary library such as Enchant. A password's text is never given to it.
/// </remarks>
public interface ISpellChecker
{
    /// <summary>
    /// The languages it checks, in the user's order of preference, as the system names them ("en", "en_GB", "de"):
    /// one of these, or null for the system to tell the language of the text itself, is what the other members take.
    /// </summary>
    IReadOnlyList<string> Languages { get; }

    /// <summary>Opens a document: the text of one place (a text box), whose ignored words are its own until it is disposed.</summary>
    ISpellingDocument OpenDocument();

    /// <summary>Whether the user taught it <paramref name="word"/>.</summary>
    bool HasLearned(string word);

    /// <summary>
    /// Adds <paramref name="word"/> to the user's own dictionary, which every app checking spelling shares: it is
    /// never marked again, here or anywhere.
    /// </summary>
    void Learn(string word);

    /// <summary>Takes <paramref name="word"/> out of the user's own dictionary again.</summary>
    void Unlearn(string word);
}

/// <summary>The text of one place being checked, whose ignored words are its own (<see cref="ISpellChecker.OpenDocument"/>).</summary>
public interface ISpellingDocument : IDisposable
{
    /// <summary>
    /// The words of <paramref name="text"/> it doesn't know, as ranges of UTF-16 code units in order, in
    /// <paramref name="language"/> (one of <see cref="ISpellChecker.Languages"/>), or in the languages the system tells
    /// in the text where null. A word in a script the language isn't written in (Chinese, checked in English) is none of
    /// its words, and isn't marked. Checked off the UI thread; the task completes on it. Nothing once disposed.
    /// </summary>
    Task<IReadOnlyList<TextRange>> CheckAsync(string text, string? language);

    /// <summary>What the word at <paramref name="word"/> in <paramref name="text"/> may be meant as, the likeliest first; empty when nothing.</summary>
    IReadOnlyList<string> Suggest(string text, TextRange word, string? language);

    /// <summary>Stops marking <paramref name="word"/> in this document, until it is disposed.</summary>
    void Ignore(string word);
}

/// <summary>
/// Text to look up (<see cref="IPlatformView.TryLookUp"/>) and where the view shows it: the start of its baseline, in
/// the view's logical units, and its font's size and PostScript name (null for the system's), so that the system can
/// draw it again over the view, highlighted.
/// </summary>
public readonly record struct LookUpText(string Text, Point BaselineOrigin, float FontSize, string? FontName = null);
