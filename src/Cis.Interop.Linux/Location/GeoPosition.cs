namespace Cis.Interop.Linux;

/// <summary>
/// A place as GeoClue and the portal's Location tell it: degrees north and east, the radius in meters it is accurate
/// to, meters above the sea (null where unknown), and when it was found out (null where not said).
/// </summary>
internal readonly record struct GeoPosition(double Latitude, double Longitude, double Accuracy, double? Altitude, DateTimeOffset? Time)
{
    /// <summary>
    /// Reads the properties both tell a place with (GeoClue's Location object's, which the portal passes on): an
    /// altitude of the least double is an unknown one, the time seconds and microseconds since 1970. Null without a
    /// latitude and longitude.
    /// </summary>
    public static GeoPosition? Read(DBusValue properties)
    {
        if (Number("Latitude") is not { } latitude || Number("Longitude") is not { } longitude) return null;
        var altitude = Number("Altitude") is { } meters && meters > double.MinValue ? meters : (double?)null;
        return new GeoPosition(latitude, longitude, Number("Accuracy") ?? double.MaxValue, altitude, Time());

        double? Number(string name) =>
            properties.TryGetValue(name, out var value) && value.WithoutVariants() is { Type: DBusType.Double } number && double.IsFinite(number.AsDouble())
                ? number.AsDouble()
                : null;

        DateTimeOffset? Time()
        {
            if (!properties.TryGetValue("Timestamp", out var value) || value.WithoutVariants() is not { Type: DBusType.Struct, Count: 2 } time) return null;
            if (time[0].Type != DBusType.UInt64 || time[1].Type != DBusType.UInt64) return null;
            var (seconds, microseconds) = (time[0].AsUInt64(), time[1].AsUInt64());
            // Zero is a time not said; one past what a date holds is a mistake.
            if (seconds is 0 or > 253_402_300_799 || microseconds >= 1_000_000) return null;
            return DateTimeOffset.FromUnixTimeSeconds((long)seconds).AddMicroseconds(microseconds);
        }
    }
}
