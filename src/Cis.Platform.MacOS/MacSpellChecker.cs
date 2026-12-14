using System.Runtime.InteropServices;
using Cis.Interop.ObjC;
using Cis.Threading;

namespace Cis.Platform.MacOS;

/// <summary>
/// The system's spell checker (<see cref="ISpellChecker"/>): <c>NSSpellChecker.sharedSpellChecker</c>. A document is
/// a spell document tag (<c>+uniqueSpellDocumentTag</c>, closed with <c>closeSpellDocumentWithTag:</c>), which keeps
/// its ignored words; text is checked with <c>requestCheckingOfString:…completionHandler:</c>, off the UI thread, for
/// spelling only, in the orthography of the language asked for (<c>NSTextCheckingOrthographyKey</c>) or in those it
/// tells itself. Its languages are <c>userPreferredLanguages</c>; a language not among <c>availableLanguages</c> checks
/// nothing. Learning writes the user's own dictionary, which every app shares.
/// </summary>
internal sealed unsafe class MacSpellChecker(MacPlatform platform) : ISpellChecker
{
    // NSTextCheckingResult.h: NSTextCheckingTypeSpelling.
    private const ulong SpellingType = 1UL << 1;

    private static nint Shared
    {
        get
        {
            Frameworks.EnsureAppKitLoaded();
            return Msg.Send(ObjCRuntime.GetClass("NSSpellChecker"), Sel.Get("sharedSpellChecker"));
        }
    }

    /// <inheritdoc/>
    public IReadOnlyList<string> Languages => ReadLanguages(available: false);

    /// <summary>The user's languages (<c>userPreferredLanguages</c>), or all the system checks (<c>availableLanguages</c>); on any thread.</summary>
    internal static List<string> ReadLanguages(bool available)
    {
        using var pool = AutoreleasePool.Push();
        return Strings(Msg.Send(Shared, Sel.Get(available ? "availableLanguages" : "userPreferredLanguages")));
    }

    /// <summary>Whether the system checks <paramref name="language"/> (null: it tells the language itself).</summary>
    private static bool IsAvailable(string? language) => language is null || ReadLanguages(available: true).Contains(language);

    private static List<string> Strings(nint array)
    {
        var strings = new List<string>();
        if (array == 0) return strings;
        var count = Msg.Send(array, Sel.Get("count"));
        for (nint i = 0; i < count; i++) strings.Add(NSString.ToManaged(Msg.Send(array, Sel.Get("objectAtIndex:"), i)));
        return strings;
    }

    /// <inheritdoc/>
    public ISpellingDocument OpenDocument()
    {
        platform.Dispatcher.VerifyAccess();
        Frameworks.EnsureAppKitLoaded();
        return new Document(platform.Dispatcher, Msg.Send(ObjCRuntime.GetClass("NSSpellChecker"), Sel.Get("uniqueSpellDocumentTag")));
    }

    /// <inheritdoc/>
    public bool HasLearned(string word)
    {
        ArgumentException.ThrowIfNullOrEmpty(word);
        using var pool = AutoreleasePool.Push();
        return Msg.SendBool(Shared, Sel.Get("hasLearnedWord:"), NSString.Create(word));
    }

    /// <inheritdoc/>
    public void Learn(string word)
    {
        ArgumentException.ThrowIfNullOrEmpty(word);
        platform.Dispatcher.VerifyAccess();
        using var pool = AutoreleasePool.Push();
        Msg.SendVoid(Shared, Sel.Get("learnWord:"), NSString.Create(word));
    }

    /// <inheritdoc/>
    public void Unlearn(string word)
    {
        ArgumentException.ThrowIfNullOrEmpty(word);
        platform.Dispatcher.VerifyAccess();
        using var pool = AutoreleasePool.Push();
        Msg.SendVoid(Shared, Sel.Get("unlearnWord:"), NSString.Create(word));
    }

    private static void ValidateLanguage(string? language)
    {
        if (language is { Length: 0 }) throw new ArgumentException("A language is named, or null for the system to tell it.", nameof(language));
    }

    /// <summary>The ranges of the spelling results among <paramref name="results"/> (an <c>NSArray</c> of <c>NSTextCheckingResult</c>).</summary>
    internal static List<TextRange> MisspelledRanges(nint results, int length)
    {
        var ranges = new List<TextRange>();
        if (results == 0) return ranges;
        var count = Msg.Send(results, Sel.Get("count"));
        for (nint i = 0; i < count; i++)
        {
            var result = Msg.Send(results, Sel.Get("objectAtIndex:"), i);
            if (((ulong)Msg.Send(result, Sel.Get("resultType")) & SpellingType) == 0) continue;
            var range = Msg.SendRange(result, Sel.Get("range"));
            if (range.IsNotFound || range.Length == 0 || range.Location + range.Length > (nuint)length) continue;
            ranges.Add(new TextRange((int)range.Location, (int)(range.Location + range.Length)));
        }
        return ranges;
    }

    private sealed class Document(Dispatcher dispatcher, nint tag) : ISpellingDocument
    {
        private bool _disposed;

        public Task<IReadOnlyList<TextRange>> CheckAsync(string text, string? language)
        {
            ArgumentNullException.ThrowIfNull(text);
            ValidateLanguage(language);
            dispatcher.VerifyAccess();
            if (_disposed || text.Length == 0 || !IsAvailable(language)) return Task.FromResult<IReadOnlyList<TextRange>>([]);
            using var pool = AutoreleasePool.Push();
            var request = new Request(this, text.Length, new TaskCompletionSource<IReadOnlyList<TextRange>>());
            var block = EscapingBlock.Create((nint)(delegate* unmanaged<nint, nint, nint, nint, nint, void>)&Checked, request);
            try
            {
                var send = (delegate* unmanaged<nint, nint, nint, NSRange, ulong, nint, nint, nint, nint>)Msg.Handle;
                _ = send(Shared, Sel.Get("requestCheckingOfString:range:types:options:inSpellDocumentWithTag:completionHandler:"),
                    NSString.Create(text), new NSRange(0, (nuint)text.Length), SpellingType, Options(language), tag, block);
            }
            finally
            {
                EscapingBlock.Release(block);
            }
            return request.Source.Task;
        }

        // The orthography of the language asked for, autoreleased; none (the system tells the languages) for null, or a
        // language the system has no orthography for.
        private static nint Options(string? language)
        {
            if (language is null) return 0;
            var orthography = Msg.Send(ObjCRuntime.GetClass("NSOrthography"), Sel.Get("defaultOrthographyForLanguage:"), NSString.Create(language));
            // A dictionary raises an exception for a nil object: without an orthography the system tells the language.
            if (orthography == 0) return 0;
            var key = Frameworks.ReadPointerConstant(Frameworks.AppKitHandle, "NSTextCheckingOrthographyKey");
            return Msg.Send(ObjCRuntime.GetClass("NSDictionary"), Sel.Get("dictionaryWithObject:forKey:"), orthography, key);
        }

        // On a thread of the system's: the ranges are read here, and the task completes on the UI thread, with nothing
        // if the document was disposed meanwhile.
        [UnmanagedCallersOnly]
        private static void Checked(nint block, nint sequence, nint results, nint orthography, nint wordCount)
        {
            try
            {
                var request = (Request)EscapingBlock.GetTarget(block);
                var ranges = MisspelledRanges(results, request.Length);
                request.Document.Complete(request, ranges);
            }
            catch (Exception e)
            {
                MacPlatform.ReportFailure(e);
            }
        }

        private void Complete(Request request, List<TextRange> ranges) =>
            dispatcher.Post(() => request.Source.TrySetResult(_disposed ? [] : ranges));

        public IReadOnlyList<string> Suggest(string text, TextRange word, string? language)
        {
            ArgumentNullException.ThrowIfNull(text);
            ValidateLanguage(language);
            if (word.End > text.Length || word.IsEmpty) throw new ArgumentOutOfRangeException(nameof(word), $"{word} is no word of the text of {text.Length}.");
            dispatcher.VerifyAccess();
            if (_disposed || !IsAvailable(language)) return [];
            using var pool = AutoreleasePool.Push();
            var send = (delegate* unmanaged<nint, nint, NSRange, nint, nint, nint, nint>)Msg.Handle;
            var guesses = send(Shared, Sel.Get("guessesForWordRange:inString:language:inSpellDocumentWithTag:"),
                new NSRange((nuint)word.Start, (nuint)word.Length), NSString.Create(text), language is null ? 0 : NSString.Create(language), tag);
            return Strings(guesses);
        }

        public void Ignore(string word)
        {
            ArgumentException.ThrowIfNullOrEmpty(word);
            dispatcher.VerifyAccess();
            if (_disposed) return;
            using var pool = AutoreleasePool.Push();
            Msg.SendVoid(Shared, Sel.Get("ignoreWord:inSpellDocumentWithTag:"), NSString.Create(word), tag);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Msg.SendVoid(Shared, Sel.Get("closeSpellDocumentWithTag:"), tag);
        }
    }

    private sealed record Request(Document Document, int Length, TaskCompletionSource<IReadOnlyList<TextRange>> Source);
}
