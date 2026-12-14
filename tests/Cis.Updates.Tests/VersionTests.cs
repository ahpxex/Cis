namespace Cis.Updates.Tests;

public sealed class VersionTests
{
    [Theory]
    [InlineData("0.0.0")]
    [InlineData("1.2.3")]
    [InlineData("10.20.30")]
    [InlineData("1.0.0-alpha")]
    [InlineData("1.0.0-alpha.1")]
    [InlineData("1.0.0-0.3.7")]
    [InlineData("1.0.0-x.7.z.92")]
    [InlineData("1.0.0-x-y-z.--")]
    [InlineData("1.0.0+20130313144700")]
    [InlineData("1.0.0-beta+exp.sha.5114f85")]
    [InlineData("1.0.0+21AF26D3----117B344092BD")]
    [InlineData("0.1.0-preview.1")]
    [InlineData("2147483647.0.0")]
    public void Versions_semantic_versioning_allows_are_read(string text)
    {
        var version = UpdateVersion.Parse(text);
        Assert.Equal(text, version.Text);
    }

    [Theory]
    [InlineData("")]
    [InlineData("1")]
    [InlineData("1.2")]
    [InlineData("1.2.3.4")]
    [InlineData("v1.2.3")]
    [InlineData("01.2.3")]
    [InlineData("1.02.3")]
    [InlineData("1.2.03")]
    [InlineData("1.2.3-")]
    [InlineData("1.2.3-01")]
    [InlineData("1.2.3-alpha..1")]
    [InlineData("1.2.3-alpha_beta")]
    [InlineData("1.2.3+")]
    [InlineData("1.2.3+a..b")]
    [InlineData(" 1.2.3")]
    [InlineData("1.2.3 ")]
    [InlineData("-1.2.3")]
    [InlineData("1.-2.3")]
    [InlineData("2147483648.0.0")]
    [InlineData("1.2.3-é")]
    [InlineData("１.2.3")]
    public void Anything_else_is_not_a_version(string text)
    {
        Assert.False(UpdateVersion.TryParse(text, out _));
        Assert.Throws<FormatException>(() => UpdateVersion.Parse(text));
    }

    [Fact]
    public void A_very_long_text_is_not_read()
    {
        Assert.False(UpdateVersion.TryParse("1.2.3-" + new string('a', UpdateVersion.MaxLength), out _));
    }

    [Fact]
    public void Versions_are_ordered_as_semantic_versioning_says()
    {
        // The order of SemVer 2.0.0's own example, then more.
        string[] ordered =
        [
            "0.9.9", "1.0.0-0", "1.0.0-1", "1.0.0-2", "1.0.0-10", "1.0.0-alpha", "1.0.0-alpha.1", "1.0.0-alpha.beta", "1.0.0-beta",
            "1.0.0-beta.2", "1.0.0-beta.11", "1.0.0-rc.1", "1.0.0", "1.0.1", "1.1.0", "1.10.0", "2.0.0-a", "2.0.0", "10.0.0",
        ];
        var versions = ordered.Select(UpdateVersion.Parse).ToArray();
        for (var i = 0; i < versions.Length; i++)
        {
            for (var j = 0; j < versions.Length; j++)
            {
                Assert.Equal(Math.Sign(i.CompareTo(j)), Math.Sign(versions[i].CompareTo(versions[j])));
            }
        }
        Assert.True(versions[0] < versions[1]);
        Assert.True(versions[^1] > versions[^2]);
        Assert.True(versions[3] >= versions[3] && versions[3] <= versions[3]);
    }

    [Fact]
    public void Build_metadata_does_not_count()
    {
        var a = UpdateVersion.Parse("1.2.3+build.1");
        var b = UpdateVersion.Parse("1.2.3+build.2");
        Assert.Equal(a, b);
        Assert.True(a == b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
        Assert.Equal("build.1", a.Build);
        Assert.True(UpdateVersion.Parse("1.2.3-rc.1+x") < UpdateVersion.Parse("1.2.3"));
    }

    [Fact]
    public void A_long_numeric_prerelease_identifier_is_compared_as_a_number()
    {
        Assert.True(UpdateVersion.Parse("1.0.0-99999999999999999999") > UpdateVersion.Parse("1.0.0-9999999999999999999"));
        Assert.True(UpdateVersion.Parse("1.0.0-99999999999999999999") < UpdateVersion.Parse("1.0.0-a"));
    }

    [Fact]
    public void The_parts_are_read()
    {
        var version = UpdateVersion.Parse("3.14.15-beta.2+abc");
        Assert.Equal(3, version.Major);
        Assert.Equal(14, version.Minor);
        Assert.Equal(15, version.Patch);
        Assert.Equal(["beta", "2"], version.Prerelease);
        Assert.True(version.IsPrerelease);
        Assert.False(UpdateVersion.Parse("3.14.15").IsPrerelease);
    }
}
