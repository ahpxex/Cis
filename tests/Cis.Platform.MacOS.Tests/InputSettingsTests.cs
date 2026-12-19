using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS.Tests;

/// <summary>
/// The user's settings of how input behaves as macOS keeps them (<see cref="MacInputSettings"/>): AppKit's own values
/// where the user's defaults don't say, the user's where they do, read from the process's defaults. The user's own
/// defaults aren't touched: the values are given in the process's argument domain, as <c>-NSInitialToolTipDelay 0</c>
/// on the command line gives one, and that domain is put back as it was.
/// </summary>
public sealed class InputSettingsTests
{
    public InputSettingsTests() => Frameworks.EnsureAppKitLoaded();

    private static readonly CaretBlink s_appKitBlink = new(TimeSpan.FromMilliseconds(650), TimeSpan.FromMilliseconds(350));

    [Fact]
    public void Unset_defaults_are_appkits_own_and_the_rest_cis_own()
    {
        var settings = MacInputSettings.Convert(0, 0, null, 0.5, 1 / 12.0, prefersNonBlinking: false);
        Assert.Equal(s_appKitBlink, settings.CaretBlink);
        Assert.Equal(TimeSpan.FromMilliseconds(1500), settings.ToolTipDelay);
        Assert.Equal(TimeSpan.FromMilliseconds(500), settings.RepeatDelay);
        Assert.Equal(TimeSpan.FromSeconds(1 / 12.0), settings.RepeatInterval);
        // AppKit has no setting of these.
        Assert.Equal(InputSettings.Default.DragThreshold, settings.DragThreshold);
        Assert.Equal(InputSettings.Default.SubmenuDelay, settings.SubmenuDelay);
        Assert.False(settings.UnderlinesAccessKeys);
    }

    [Fact]
    public void Set_defaults_are_milliseconds_each_period_apart_and_a_tooltip_delay_of_zero_is_taken()
    {
        var settings = MacInputSettings.Convert(200, 0, 0, 0.25, 0.03, prefersNonBlinking: false);
        Assert.Equal(new CaretBlink(TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(350)), settings.CaretBlink);
        Assert.Equal(TimeSpan.Zero, settings.ToolTipDelay);
        Assert.Equal(new CaretBlink(TimeSpan.FromMilliseconds(650), TimeSpan.FromMilliseconds(900)),
            MacInputSettings.Convert(-5, 900, 300, 0.25, 0.03, prefersNonBlinking: false).CaretBlink);
        Assert.Null(MacInputSettings.Convert(200, 300, null, 0.25, 0.03, prefersNonBlinking: true).CaretBlink);
        // NSEvent's repeat that can't be: Cis's own.
        Assert.Equal(InputSettings.Default.RepeatInterval, MacInputSettings.Convert(0, 0, null, 0.25, 0, prefersNonBlinking: false).RepeatInterval);
    }

    [Fact]
    public void Read_takes_the_defaults_and_the_keyboards_repeat()
    {
        using var pool = AutoreleasePool.Push();
        var defaults = Msg.Send(ObjCRuntime.GetClass("NSUserDefaults"), Sel.Get("standardUserDefaults"));
        var domain = NSString.Create("NSArgumentDomain");
        var original = Msg.Send(defaults, Sel.Get("volatileDomainForName:"), domain);
        var given = Msg.Send(ObjCRuntime.GetClass("NSMutableDictionary"), Sel.Get("dictionaryWithDictionary:"), original);
        Msg.SendVoid(given, Sel.Get("setObject:forKey:"), NSString.Create("120"), NSString.Create("NSTextInsertionPointBlinkPeriodOn"));
        Msg.SendVoid(given, Sel.Get("setObject:forKey:"), NSString.Create("480"), NSString.Create("NSTextInsertionPointBlinkPeriodOff"));
        Msg.SendVoid(given, Sel.Get("setObject:forKey:"), NSString.Create("250"), NSString.Create("NSInitialToolTipDelay"));
        Msg.SendVoid(defaults, Sel.Get("removeVolatileDomainForName:"), domain);
        Msg.SendVoid(defaults, Sel.Get("setVolatileDomain:forName:"), given, domain);
        InputSettings settings;
        try
        {
            settings = MacInputSettings.Read();
        }
        finally
        {
            Msg.SendVoid(defaults, Sel.Get("removeVolatileDomainForName:"), domain);
            Msg.SendVoid(defaults, Sel.Get("setVolatileDomain:forName:"), original, domain);
        }
        var events = ObjCRuntime.GetClass("NSEvent");
        Assert.Equal(TimeSpan.FromSeconds(Msg.SendDouble(events, Sel.Get("keyRepeatDelay"))), settings.RepeatDelay);
        Assert.Equal(TimeSpan.FromSeconds(Msg.SendDouble(events, Sel.Get("keyRepeatInterval"))), settings.RepeatInterval);
        Assert.Equal(TimeSpan.FromMilliseconds(250), settings.ToolTipDelay);
        // Unless the user prefers a caret that doesn't blink (macOS 15 and later).
        if (settings.CaretBlink is { } blink) Assert.Equal(new CaretBlink(TimeSpan.FromMilliseconds(120), TimeSpan.FromMilliseconds(480)), blink);
    }
}
