namespace LandSearch.Core;

/// <summary>Metres: X to the east, Y to the north.</summary>
public readonly record struct Vec(double X, double Y)
{
    public double Length => Math.Sqrt(X * X + Y * Y);
}

/// <summary>Latitude and longitude in degrees.</summary>
public readonly record struct GeoPoint(double Latitude, double Longitude)
{
    private const double EarthRadius = 6371000;
    private const double Rad = Math.PI / 180;

    /// <summary>Metres from a reference point.</summary>
    public Vec From(GeoPoint reference) => new(
        (Longitude - reference.Longitude) * Rad * Math.Cos(reference.Latitude * Rad) * EarthRadius,
        (Latitude - reference.Latitude) * Rad * EarthRadius);

    /// <summary>The point that lies these metres away.</summary>
    public GeoPoint Move(double east, double north) => new(
        Latitude + north / Rad / EarthRadius,
        Longitude + east / Rad / EarthRadius / Math.Cos(Latitude * Rad));

    public double DistanceTo(GeoPoint other) => other.From(this).Length;
}
