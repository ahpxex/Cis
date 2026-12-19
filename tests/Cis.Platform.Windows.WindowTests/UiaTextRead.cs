using static Cis.Interop.Windows.UIAutomation;

namespace Cis.Platform.Windows.WindowTests;

/// <summary>
/// A text field's text as a client reads it through its text pattern, the way a screen reader moves through it: the
/// document, a range collapsed to its start and widened to a word, moved word by word, compared with others and moved
/// by one endpoint; each call that answers with an HRESULT checked, so a range handed back that the provider didn't
/// take for its own is seen rather than read as the text it happened to start with. The second word is left selected.
/// </summary>
internal sealed class UiaTextRead
{
    public string? Document;
    public List<string> Words = [];
    public double[] WordBounds = [];

    /// <summary>What went wrong, a line each; empty when every call answered as it should.</summary>
    public List<string> Problems = [];

    /// <summary>Reads <paramref name="text"/> (an <c>IUIAutomationTextPattern</c>) and selects its second word.</summary>
    public static unsafe UiaTextRead Of(void* text)
    {
        var read = new UiaTextRead();
        var document = UiaClient.ReadObject(text, 7);
        read.Document = UiaClient.Text(document);
        var whole = UiaClient.Clone(document);
        var word = UiaClient.Clone(document);
        try
        {
            read.Expect(UiaClient.MoveEndpointByRange(word, TextPatternRangeEndpoint_End, document, TextPatternRangeEndpoint_Start), "collapsing a range to the document's start by the document's endpoint");
            read.Expect(UiaClient.ExpandToEnclosingUnit(word, TextUnit_Word), "widening a range to a word");
            read.Words.Add(UiaClient.Text(word));
            for (var i = 0; i < 3 && UiaClient.Move(word, TextUnit_Word, 1) == 1; i++) read.Words.Add(UiaClient.Text(word));
            // Back to the second word.
            _ = UiaClient.Move(word, TextUnit_Word, -1);
            read.WordBounds = UiaClient.BoundingRectangles(word);

            // Compared: a clone spans what the range does, a word doesn't; the word starts after the document does and ends before.
            read.Expect(UiaClient.Compare(document, whole, out var same), "comparing the document with its clone");
            if (!same) read.Problems.Add("the document's clone compares as spanning other text");
            read.Expect(UiaClient.Compare(document, word, out var sameAsWord), "comparing the document with a word");
            if (sameAsWord) read.Problems.Add("a word compares as spanning the whole document");
            read.Expect(UiaClient.CompareEndpoints(word, TextPatternRangeEndpoint_Start, document, TextPatternRangeEndpoint_Start, out var fromStart), "comparing a word's start with the document's");
            if (fromStart <= 0) read.Problems.Add($"the second word's start compares as {fromStart} from the document's, not after it");
            read.Expect(UiaClient.CompareEndpoints(word, TextPatternRangeEndpoint_End, document, TextPatternRangeEndpoint_End, out var fromEnd), "comparing a word's end with the document's");
            if (fromEnd >= 0) read.Problems.Add($"the second word's end compares as {fromEnd} from the document's, not before it");

            // One endpoint moved: the word without the space after it.
            var bare = UiaClient.Clone(word);
            read.Expect(UiaClient.MoveEndpointByUnit(bare, TextPatternRangeEndpoint_End, TextUnit_Character, -1, out var moved), "moving a range's end back a character");
            var bareText = UiaClient.Text(bare);
            if (moved != -1 || bareText != "brave") read.Problems.Add($"moving the word's end back a character moved {moved} and left '{bareText}'");
            UiaClient.Release(bare);

            read.Expect(UiaClient.Select(word), "selecting a range");
        }
        finally
        {
            UiaClient.Release(word);
            UiaClient.Release(whole);
            UiaClient.Release(document);
        }
        return read;
    }

    private void Expect(int hr, string what)
    {
        if (hr != 0) Problems.Add($"{what}: 0x{hr:X8}");
    }
}
