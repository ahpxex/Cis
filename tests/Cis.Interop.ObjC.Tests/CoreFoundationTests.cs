using static Cis.Interop.ObjC.CoreFoundation;

namespace Cis.Interop.ObjC.Tests;

/// <summary>The CoreFoundation value helpers: each reads only the type it is for, and owned objects are released.</summary>
public unsafe class CoreFoundationTests
{
    [Theory]
    [InlineData("")]
    [InlineData("Helvetica")]
    [InlineData("苹方-简 🎉")]
    public void Strings_round_trip(string text)
    {
        var str = CreateString(text);
        try
        {
            Assert.Equal(text, ToManagedString(str));
        }
        finally
        {
            CFRelease(str);
        }
    }

    [Fact]
    public void Values_of_another_type_read_as_nothing()
    {
        var str = CreateString("42");
        var keys = stackalloc nint[] { str };
        var values = stackalloc nint[] { str };
        var dictionary = CFDictionaryCreate(0, keys, values, 1, TypeDictionaryKeyCallBacks, TypeDictionaryValueCallBacks);
        try
        {
            Assert.Equal(1, CFDictionaryGetCount(dictionary));
            Assert.False(TryGetInt64(str, out _));
            Assert.False(TryGetDouble(str, out _));
            Assert.Null(ToManagedString(dictionary));
            Assert.Null(ToManagedString(0));
            Assert.Null(FilePath(str));
        }
        finally
        {
            CFRelease(dictionary);
            CFRelease(str);
        }
    }

    [Fact]
    public void A_font_URL_from_CoreText_reads_as_its_file_path()
    {
        var name = CreateString("Helvetica-Bold");
        var key = CoreText.NameAttribute;
        var attributes = CFDictionaryCreate(0, &key, &name, 1, TypeDictionaryKeyCallBacks, TypeDictionaryValueCallBacks);
        var descriptor = CoreText.CTFontDescriptorCreateWithAttributes(attributes);
        var mandatory = CFSetCreate(0, &key, 1, TypeSetCallBacks);
        var matches = CoreText.CTFontDescriptorCreateMatchingFontDescriptors(descriptor, mandatory);
        try
        {
            Assert.NotEqual(0, matches);
            var url = CoreText.CTFontDescriptorCopyAttribute(CFArrayGetValueAtIndex(matches, 0), CoreText.UrlAttribute);
            Assert.Equal("/System/Library/Fonts/Helvetica.ttc", FilePath(url));
            CFRelease(url);
        }
        finally
        {
            CFRelease(matches);
            CFRelease(mandatory);
            CFRelease(descriptor);
            CFRelease(attributes);
            CFRelease(name);
        }
    }
}
