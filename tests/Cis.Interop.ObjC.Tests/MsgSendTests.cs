namespace Cis.Interop.ObjC.Tests;

/// <summary>
/// Round-trips values through Foundation and AppKit with each family of <see cref="Msg"/> prototypes. A prototype
/// that does not match the callee's ABI corrupts arguments or results rather than throwing, so every test checks
/// the value that comes back.
/// </summary>
public unsafe class MsgSendTests
{
    private static nint Class(string name) => ObjCRuntime.GetClass(name);

    [Fact]
    public void Double_argument_and_result()
    {
        using var pool = AutoreleasePool.Push();
        var number = Msg.Send(Class("NSNumber"), Sel.Get("numberWithDouble:"), 1234.5678);
        Assert.Equal(1234.5678, Msg.SendDouble(number, Sel.Get("doubleValue")));
    }

    [Fact]
    public void Float_result()
    {
        using var pool = AutoreleasePool.Push();
        var number = Msg.Send(Class("NSNumber"), Sel.Get("numberWithDouble:"), 0.25);
        Assert.Equal(0.25f, Msg.SendFloat(number, Sel.Get("floatValue")));
    }

    [Fact]
    public void Bool_argument_and_result()
    {
        using var pool = AutoreleasePool.Push();
        var yes = Msg.Send(Class("NSNumber"), Sel.Get("numberWithBool:"), true);
        var no = Msg.Send(Class("NSNumber"), Sel.Get("numberWithBool:"), false);
        Assert.True(Msg.SendBool(yes, Sel.Get("boolValue")));
        Assert.False(Msg.SendBool(no, Sel.Get("boolValue")));
    }

    [Fact]
    public void Integer_arguments_and_result()
    {
        using var pool = AutoreleasePool.Push();
        // A value that needs all 64 bits of the pointer-sized argument.
        var big = -9_000_000_000L;
        var number = Msg.Send(Class("NSNumber"), Sel.Get("numberWithLongLong:"), (nint)big);
        Assert.Equal((nint)big, Msg.Send(number, Sel.Get("longLongValue")));
        Assert.True(Msg.SendBool(number, Sel.Get("isEqualToNumber:"), number));
    }

    [Fact]
    public void Rect_argument_and_struct_return()
    {
        using var pool = AutoreleasePool.Push();
        var rect = new CGRect(1.5, -2.25, 300, 400.75);
        var value = Msg.Send(Class("NSValue"), Sel.Get("valueWithRect:"), rect);
        var back = Msg.SendRect(value, Sel.Get("rectValue"));
        Assert.Equal((rect.X, rect.Y, rect.Width, rect.Height), (back.X, back.Y, back.Width, back.Height));
    }

    [Fact]
    public void Point_argument_and_result()
    {
        using var pool = AutoreleasePool.Push();
        var value = Msg.Send(Class("NSValue"), Sel.Get("valueWithPoint:"), new CGPoint(-7.5, 1e6));
        var back = Msg.SendPoint(value, Sel.Get("pointValue"));
        Assert.Equal((-7.5, 1e6), (back.X, back.Y));
    }

    [Fact]
    public void Size_argument_and_result()
    {
        Frameworks.EnsureAppKitLoaded();
        using var pool = AutoreleasePool.Push();
        var image = Msg.Send(Msg.Send(Class("NSImage"), Sel.Get("alloc")), Sel.Get("init"));
        try
        {
            Msg.SendVoid(image, Sel.Get("setSize:"), new CGSize(640, 480.5));
            var size = Msg.SendSize(image, Sel.Get("size"));
            Assert.Equal((640.0, 480.5), (size.Width, size.Height));
        }
        finally
        {
            ObjCRuntime.objc_release(image);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("hello")]
    [InlineData("中文与 emoji 🎉 mixed")]
    public void Strings_round_trip(string text)
    {
        using var pool = AutoreleasePool.Push();
        var ns = NSString.Create(text);
        Assert.Equal(text.Length, (int)Msg.Send(ns, Sel.Get("length")));
        Assert.Equal(text, NSString.ToManaged(ns));
    }

    [Fact]
    public void Pointer_and_count_arguments_build_an_array()
    {
        using var pool = AutoreleasePool.Push();
        var items = stackalloc nint[3];
        for (var i = 0; i < 3; i++) items[i] = Msg.Send(Class("NSNumber"), Sel.Get("numberWithDouble:"), i * 10.0);
        var array = Msg.Send(Class("NSArray"), Sel.Get("arrayWithObjects:count:"), items, 3);
        Assert.Equal(3, (int)Msg.Send(array, Sel.Get("count")));
        Assert.Equal(20.0, Msg.SendDouble(Msg.Send(array, Sel.Get("objectAtIndex:"), (nint)2), Sel.Get("doubleValue")));
    }

    [Fact]
    public void Selectors_are_cached_and_constants_resolve()
    {
        Assert.Equal(Sel.Get("description"), Sel.Get("description"));
        using var pool = AutoreleasePool.Push();
        Assert.Equal("kCFRunLoopCommonModes", NSString.ToManaged(CoreFoundation.CommonModes));
        Assert.Equal("kCFRunLoopDefaultMode", NSString.ToManaged(CoreFoundation.DefaultMode));
    }

    [Fact]
    public void Unknown_classes_are_reported()
    {
        Assert.Throws<InvalidOperationException>(() => ObjCRuntime.GetClass("CisNoSuchClass"));
    }
}
