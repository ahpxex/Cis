namespace Cis.Interop.Linux.Tests;

/// <summary>Signatures, object paths and names, as the specification's grammar allows them.</summary>
public sealed class NameTests
{
    [Theory]
    [InlineData("", true)]
    [InlineData("y", true)]
    [InlineData("ybnqiuxtdsoghv", true)]
    [InlineData("a{sv}", true)]
    [InlineData("a{s(ii)}aa{ya{sv}}", true)]
    [InlineData("(i(ii)v)", true)]
    [InlineData("a", false)]
    [InlineData("()", false)]
    [InlineData("(i", false)]
    [InlineData("i)", false)]
    [InlineData("{sv}", false)]
    [InlineData("a{vs}", false)]
    [InlineData("a{(i)s}", false)]
    [InlineData("a{s}", false)]
    [InlineData("a{sss}", false)]
    [InlineData("m", false)]
    [InlineData("r", false)]
    [InlineData("e", false)]
    [InlineData("\u00e9", false)]
    public void Signatures_follow_the_grammar(string signature, bool valid) => Assert.Equal(valid, DBusSignature.IsValid(signature));

    [Fact]
    public void Signatures_are_at_most_255_characters()
    {
        Assert.True(DBusSignature.IsValid(new string('y', 255)));
        Assert.False(DBusSignature.IsValid(new string('y', 256)));
        Assert.Throws<ArgumentException>(() => DBusSignature.Validate(new string('y', 256), "signature"));
    }

    [Theory]
    [InlineData("y", true)]
    [InlineData("a{sv}", true)]
    [InlineData("(ii)", true)]
    [InlineData("", false)]
    [InlineData("ii", false)]
    [InlineData("a{sv}i", false)]
    public void A_variant_holds_one_complete_type(string signature, bool oneType) =>
        Assert.Equal(oneType, DBusSignature.IsSingleCompleteType(signature));

    [Fact]
    public void Complete_types_are_found_in_a_signature()
    {
        const string Signature = "ia{sv}(i(ii))aay";
        Assert.Equal(1, DBusSignature.CompleteTypeEnd(Signature, 0));
        Assert.Equal(6, DBusSignature.CompleteTypeEnd(Signature, 1));
        Assert.Equal(13, DBusSignature.CompleteTypeEnd(Signature, 6));
        Assert.Equal(16, DBusSignature.CompleteTypeEnd(Signature, 13));
        Assert.Equal(4, DBusSignature.CountCompleteTypes("ia{sv}(i(ii))aay"u8));
    }

    [Theory]
    [InlineData("/", true)]
    [InlineData("/a", true)]
    [InlineData("/org/freedesktop/DBus", true)]
    [InlineData("/a_1/B9", true)]
    [InlineData("", false)]
    [InlineData("a", false)]
    [InlineData("/a/", false)]
    [InlineData("//a", false)]
    [InlineData("/a-b", false)]
    [InlineData("/a.b", false)]
    public void Object_paths_are_slash_separated_elements(string path, bool valid) => Assert.Equal(valid, DBusNames.IsObjectPath(path));

    [Theory]
    [InlineData("org.freedesktop.DBus", true)]
    [InlineData("a.b", true)]
    [InlineData("_a._1", true)]
    [InlineData("a", false)]
    [InlineData("a.", false)]
    [InlineData(".a", false)]
    [InlineData("a..b", false)]
    [InlineData("a.1b", false)]
    [InlineData("a-b.c", false)]
    [InlineData(":1.2", false)]
    public void Interface_names_are_dotted_elements_not_starting_with_digits(string name, bool valid)
    {
        Assert.Equal(valid, DBusNames.IsInterfaceName(name));
        Assert.Equal(valid, DBusNames.IsErrorName(name));
    }

    [Theory]
    [InlineData("org.freedesktop.portal.Desktop", true)]
    [InlineData("org.example-app.Service", true)]
    [InlineData(":1.42", true)]
    [InlineData(":1.4-2", true)]
    [InlineData(":a.1b", true)]
    [InlineData("a.1b", false)]
    [InlineData("a", false)]
    [InlineData(":1", false)]
    [InlineData(":", false)]
    [InlineData("", false)]
    [InlineData("a..b", false)]
    public void Bus_names_are_unique_or_well_known(string name, bool valid) => Assert.Equal(valid, DBusNames.IsBusName(name));

    [Theory]
    [InlineData("Hello", true)]
    [InlineData("_x1", true)]
    [InlineData("1x", false)]
    [InlineData("a.b", false)]
    [InlineData("a-b", false)]
    [InlineData("", false)]
    public void Member_names_are_single_elements(string name, bool valid) => Assert.Equal(valid, DBusNames.IsMemberName(name));

    [Fact]
    public void Names_are_at_most_255_characters()
    {
        var longest = "a." + new string('b', 253);
        Assert.True(DBusNames.IsInterfaceName(longest));
        Assert.False(DBusNames.IsInterfaceName(longest + "b"));
        Assert.True(DBusNames.IsMemberName(new string('m', 255)));
        Assert.False(DBusNames.IsMemberName(new string('m', 256)));
    }
}
