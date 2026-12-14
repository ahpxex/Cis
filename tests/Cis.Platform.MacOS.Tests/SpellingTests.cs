using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS.Tests;

/// <summary>
/// The system's spell checker, read without changing anything: checking text itself runs on the main thread, in the
/// window tests; nothing is ever learned, which would write the user's own dictionary.
/// </summary>
public sealed unsafe class SpellingTests
{
    [Fact]
    public void The_languages_checked_are_the_users_and_each_is_one_the_system_has()
    {
        var languages = MacSpellChecker.ReadLanguages(available: false);
        var available = MacSpellChecker.ReadLanguages(available: true);
        Assert.NotEmpty(available);
        Assert.All(languages, language => Assert.Contains(language, available));
    }

    [Fact]
    public void Only_the_spelling_results_of_a_check_are_taken_and_none_outside_the_text()
    {
        using var pool = AutoreleasePool.Push();
        var resultClass = ObjCRuntime.GetClass("NSTextCheckingResult");
        var spelling = (delegate* unmanaged<nint, nint, NSRange, nint>)Msg.Handle;
        var grammar = (delegate* unmanaged<nint, nint, NSRange, nint, nint>)Msg.Handle;
        var results = new[]
        {
            spelling(resultClass, Sel.Get("spellCheckingResultWithRange:"), new NSRange(4, 3)),
            grammar(resultClass, Sel.Get("grammarCheckingResultWithRange:details:"), new NSRange(0, 8), Msg.Send(ObjCRuntime.GetClass("NSArray"), Sel.Get("array"))),
            spelling(resultClass, Sel.Get("spellCheckingResultWithRange:"), new NSRange(10, 5)),
            spelling(resultClass, Sel.Get("spellCheckingResultWithRange:"), new NSRange(18, 4)),
        };
        nint array;
        fixed (nint* items = results) array = Msg.Send(ObjCRuntime.GetClass("NSArray"), Sel.Get("arrayWithObjects:count:"), (nint)items, results.Length);
        Assert.Equal([new TextRange(4, 7), new TextRange(10, 15)], MacSpellChecker.MisspelledRanges(array, 20));
        Assert.Empty(MacSpellChecker.MisspelledRanges(0, 20));
    }
}
