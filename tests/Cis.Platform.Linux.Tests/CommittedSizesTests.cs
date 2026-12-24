namespace Cis.Platform.Linux.Tests;

/// <summary>Which sizes a compositor offers a window takes, and which only answer its commits (<see cref="CommittedSizes"/>).</summary>
public class CommittedSizesTests
{
    private static readonly Size s_first = new(480, 400);
    private static readonly Size s_second = new(360, 240);

    [Fact]
    public void An_answer_to_a_size_the_window_has_left_is_not_taken()
    {
        var sizes = new CommittedSizes();
        Assert.True(sizes.Takes(s_first, placeChanges: false));
        sizes.Add(s_first, isOwn: false);
        Assert.True(sizes.Takes(s_second, placeChanges: false));
        sizes.Add(s_second, isOwn: false);
        // Both answered: the window stays at the second, which is the last word too.
        Assert.False(sizes.Takes(s_first, placeChanges: false));
        Assert.Null(sizes.Settle());
        Assert.False(sizes.Takes(s_second, placeChanges: false));
        Assert.Equal(s_second, sizes.Settle());
        Assert.True(sizes.Takes(s_first, placeChanges: false));
    }

    [Fact]
    public void A_size_offered_again_before_the_answers_is_taken_after_them()
    {
        var sizes = new CommittedSizes();
        sizes.Add(s_first, isOwn: false);
        sizes.Add(s_second, isOwn: false);
        Assert.False(sizes.Takes(s_first, placeChanges: false));
        Assert.Null(sizes.Settle());
        Assert.Equal(s_first, sizes.Settle());
    }

    [Fact]
    public void A_size_of_the_windows_own_outlasts_the_answers_to_the_ones_before()
    {
        var sizes = new CommittedSizes();
        sizes.Add(s_first, isOwn: false);
        sizes.Add(s_second, isOwn: true);
        Assert.False(sizes.Takes(s_first, placeChanges: false));
        Assert.Null(sizes.Settle());
        Assert.Null(sizes.Settle());

        // Left before the window sized itself, an offer isn't the last word.
        sizes.Add(s_first, isOwn: false);
        Assert.False(sizes.Takes(s_first, placeChanges: false));
        sizes.Add(s_second, isOwn: true);
        Assert.Null(sizes.Settle());
        Assert.Null(sizes.Settle());
    }

    [Fact]
    public void Another_size_is_taken_and_so_is_any_with_another_place()
    {
        var sizes = new CommittedSizes();
        sizes.Add(s_first, isOwn: true);
        Assert.True(sizes.Takes(s_second, placeChanges: false));
        Assert.True(sizes.Takes(s_first, placeChanges: true));
    }
}
