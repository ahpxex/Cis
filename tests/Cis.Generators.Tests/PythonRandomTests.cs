namespace Cis.Generators.Tests;

/// <summary>
/// <see cref="PythonRandom"/> draws what CPython's <c>random.Random</c> draws from the same seed (the values are
/// CPython 3.14's), so test data first drawn in Python is drawn the same again.
/// </summary>
public class PythonRandomTests
{
    [Theory]
    [InlineData(20261208L, 0.5110326719817413, 0.6730981620511889, new[] { 9, 11, 6, 6, 2 }, new[] { 631, 458, 239, 615, 530 }, 2266860994u)]
    [InlineData(0L, 0.8444218515250481, 0.7579544029403025, new[] { 7, 1, 5, 9, 8 }, new[] { 414, 940, 802, 849, 310 }, 4156669319u)]
    [InlineData(8589934597L, 0.7416304072852293, 0.7193517101580886, new[] { 10, 9, 6, 5, 10 }, new[] { 750, 667, 895, 434, 781 }, 750561225u)]
    public void Draws_what_CPython_draws(long seed, double first, double second, int[] ints, int[] choices, uint bits)
    {
        var random = new PythonRandom(seed);
        Assert.Equal(first, random.NextDouble());
        Assert.Equal(second, random.NextDouble());
        Assert.Equal(ints, Enumerable.Range(0, 5).Select(_ => random.NextInt(1, 12)));
        var items = Enumerable.Range(0, 1000).ToArray();
        Assert.Equal(choices, Enumerable.Range(0, 5).Select(_ => random.Choice(items)));
        Assert.Equal(bits, random.GetRandBits(32));
    }
}
