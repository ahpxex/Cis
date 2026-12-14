namespace Cis.Platform.Headless.Tests;

public partial class HeadlessTests
{
    [Fact]
    public async Task The_spell_checker_marks_words_it_doesnt_know_in_posted_work_and_a_document_keeps_its_ignored_words()
    {
        var platform = new HeadlessPlatform(new HeadlessOptions { SpellingWords = ["the", "cat", "sat", "on", "mat", "don't"] });
        platform.Launch(new RecordingApplication { ViewCount = 0 });
        var checker = platform.SpellChecker!;
        Assert.Equal(["en"], checker.Languages);
        using var document = checker.OpenDocument();
        Assert.Equal(1, checker.OpenDocuments);

        const string Text = "The cta sat on teh mat, don't 42 Zorp";
        var check = document.CheckAsync(Text, null);
        Assert.False(check.IsCompleted);
        platform.RunPending();
        var misspelled = await check;
        Assert.Equal(["cta", "teh", "Zorp"], misspelled.Select(r => Text[r.Start..r.End]));
        Assert.Equal([(Text, (string?)null)], checker.Checks);

        // Suggestions by closeness, the likeliest first; none for a word too far from every known one.
        Assert.Equal(["cat"], document.Suggest(Text, misspelled[0], null));
        Assert.Empty(document.Suggest(Text, misspelled[2], "en"));
        Assert.Throws<ArgumentOutOfRangeException>(() => { _ = document.Suggest(Text, new TextRange(30, 50), null); });

        // Ignored in this document only; learned everywhere, and suggested.
        document.Ignore("cta");
        checker.Learn("Zorp");
        Assert.True(checker.HasLearned("zorp"));
        using var other = checker.OpenDocument();
        var again = document.CheckAsync(Text, "en");
        var elsewhere = other.CheckAsync(Text, "en");
        platform.RunPending();
        Assert.Equal(["teh"], (await again).Select(r => Text[r.Start..r.End]));
        Assert.Equal(["cta", "teh"], (await elsewhere).Select(r => Text[r.Start..r.End]));
        checker.Unlearn("Zorp");
        Assert.False(checker.HasLearned("Zorp"));

        // A language it doesn't check: nothing marked, nothing suggested.
        var german = document.CheckAsync(Text, "de");
        platform.RunPending();
        Assert.Empty(await german);
        Assert.Empty(document.Suggest(Text, misspelled[0], "de"));
        Assert.Throws<ArgumentException>(() => { _ = document.CheckAsync(Text, ""); });

        // Disposed before the answer: nothing.
        var late = other.CheckAsync(Text, null);
        other.Dispose();
        platform.RunPending();
        Assert.Empty(await late);
        Assert.Equal(1, checker.OpenDocuments);
    }

    [Fact]
    public void Without_words_there_is_no_spell_checker()
    {
        Assert.Null(((IPlatform)new HeadlessPlatform()).SpellChecker);
    }

    [Fact]
    public async Task Words_are_runs_of_letters_with_apostrophes_between_letters()
    {
        var platform = new HeadlessPlatform(new HeadlessOptions { SpellingWords = [] });
        platform.Launch(new RecordingApplication { ViewCount = 0 });
        using var document = platform.SpellChecker!.OpenDocument();
        const string Text = "it's 'quoted' rock\u2019n\u2019roll x2y naïve";
        var check = document.CheckAsync(Text, null);
        platform.RunPending();
        Assert.Equal(["it's", "quoted", "rock\u2019n\u2019roll", "x", "y", "naïve"], (await check).Select(r => Text[r.Start..r.End]));
    }
}
