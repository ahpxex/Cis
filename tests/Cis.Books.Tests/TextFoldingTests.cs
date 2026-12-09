using Cis.Books.Reading;

namespace Cis.Books.Tests;

/// <summary>Text folded as a search in a book compares it, and a match in folded text found again in the original.</summary>
public sealed class TextFoldingTests
{
    [Theory]
    [InlineData("Café", "cafe")]
    [InlineData("café", "cafe")]
    [InlineData("ＣＡＦＥ", "cafe")]
    [InlineData("caf­e", "cafe")]
    [InlineData("ca​fe﻿", "cafe")]
    [InlineData("ﬁne", "fine")]
    [InlineData("ΆΘΗΝΑ", "αθηνα")]
    [InlineData("Ёлка", "елка")]
    [InlineData("カタカナ", "かたかな")]
    [InlineData("ｶﾀｶﾅ", "かたかな")]
    [InlineData("西游记", "西游记")]
    // Marks in other scripts are part of the letter.
    [InlineData("किताब", "किताब")]
    [InlineData("𝐀b", "ab")]
    public void Text_is_folded_as_a_reader_would_take_it(string text, string folded) => Assert.Equal(folded, TextFolding.Fold(text));

    [Fact]
    public void A_lone_surrogate_is_a_replacement_character_of_its_own() => Assert.Equal("a\uFFFDb", TextFolding.Fold("A\uD800B"));

    [Theory]
    // The accent after the match is in it.
    [InlineData("le café noir", "cafe", 3, 8)]
    // So is a soft hyphen inside it.
    [InlineData("a caf­e b", "cafe", 2, 7)]
    // A ligature the match ends inside is whole.
    [InlineData("the ﬁne day", "the f", 0, 5)]
    [InlineData("ＣＡＦＥ!", "cafe", 0, 4)]
    [InlineData("x 𝐀𝐁 y", "ab", 2, 6)]
    public void A_match_in_folded_text_is_found_again_in_the_original(string text, string query, int start, int end)
    {
        var folded = TextFolding.Fold(text, out var map);
        Assert.Equal(folded.Length, map.Length);
        var index = folded.IndexOf(query, StringComparison.Ordinal);
        Assert.True(index >= 0, folded);
        Assert.Equal((start, end), TextFolding.Original(text, map, index, index + query.Length));
    }

    [Fact]
    public void Characters_are_counted_as_code_points()
    {
        Assert.Equal(3, TextFolding.CodePoints("abc"));
        Assert.Equal(2, TextFolding.CodePoints("𝐀𝐁"));
    }
}
