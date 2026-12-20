using System.Globalization;

namespace Cis.Testing;

/// <summary>
/// Cultures for tests that draw dates and times. A system's own culture data isn't the same everywhere: on macOS .NET
/// reads it from the system's ICU and gives en-US's shortest day names as "Su", "Mo"… and its time as "h:mm tt" with a
/// narrow no-break space, where Windows' ICU gives "S", "M"… and a plain space. A snapshot drawn from one system's
/// data would fail on the other, so <see cref="In"/> runs a test in a copy of the culture whose date and time names
/// and patterns are written here, from CLDR, the same on every system.
/// </summary>
/// <remarks>
/// Nor is the culture a test starts in the same everywhere: a Linux process started with LANG=C or C.UTF-8 (as CI's
/// runner is) has the invariant culture, which writes a percent as "100 %" and dates in patterns of its own. A test
/// whose expectations are written as en-US writes numbers or dates runs in en-US with <see cref="In"/>.
/// </remarks>
public static class TestCultures
{
    /// <summary>
    /// Runs <paramref name="test"/> with <paramref name="culture"/> as the current culture, restoring the one before
    /// after it. en-US has its date and time format written out (<see cref="EnglishUnitedStates"/>); other cultures
    /// are the system's, for tests that check what any system's data agrees on rather than draw it.
    /// </summary>
    public static void In(string culture, Action test)
    {
        ArgumentNullException.ThrowIfNull(test);
        var before = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = culture == "en-US" ? EnglishUnitedStates : CultureInfo.GetCultureInfo(culture);
        try
        {
            test();
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    /// <summary>en-US with the date and time format CLDR gives it (and macOS reads), read-only.</summary>
    public static CultureInfo EnglishUnitedStates { get; } = MakeEnglishUnitedStates();

    private static CultureInfo MakeEnglishUnitedStates()
    {
        var culture = (CultureInfo)CultureInfo.GetCultureInfo("en-US").Clone();
        var format = culture.DateTimeFormat;
        format.Calendar = new GregorianCalendar();
        format.FirstDayOfWeek = DayOfWeek.Sunday;
        format.CalendarWeekRule = CalendarWeekRule.FirstDay;
        format.DayNames = ["Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday"];
        format.AbbreviatedDayNames = ["Sun", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat"];
        format.ShortestDayNames = ["Su", "Mo", "Tu", "We", "Th", "Fr", "Sa"];
        string[] months = ["January", "February", "March", "April", "May", "June", "July", "August", "September", "October", "November", "December", ""];
        string[] abbreviated = ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec", ""];
        format.MonthNames = months;
        format.MonthGenitiveNames = months;
        format.AbbreviatedMonthNames = abbreviated;
        format.AbbreviatedMonthGenitiveNames = abbreviated;
        format.AMDesignator = "AM";
        format.PMDesignator = "PM";
        format.DateSeparator = "/";
        format.TimeSeparator = ":";
        format.ShortDatePattern = "M/d/yyyy";
        format.LongDatePattern = "dddd, MMMM d, yyyy";
        format.YearMonthPattern = "MMMM yyyy";
        format.MonthDayPattern = "MMMM d";
        format.ShortTimePattern = "h:mm tt";
        format.LongTimePattern = "h:mm:ss tt";
        format.FullDateTimePattern = "dddd, MMMM d, yyyy h:mm:ss tt";
        return CultureInfo.ReadOnly(culture);
    }
}
