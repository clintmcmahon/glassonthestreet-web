using System.Text.Json;
using GlassOnTheStreet.Web.Models;

namespace GlassOnTheStreet.Web.Services;

/// <param name="District">St. Paul's district council, named as the city's crime feed names it; null in Minneapolis.</param>
public record CityMatch(City City, string? District);

public interface ICityLocator
{
    /// <summary>Which city a point is in, or null when it is in neither.</summary>
    CityMatch? Locate(decimal lat, decimal lng);
}

/// <summary>
/// Decides which city a resident report belongs to. Minneapolis is the union of its 13 council wards (the
/// boundaries <see cref="IWardService"/> already ships), St. Paul the union of its 17 district councils
/// (Data/stpaul-districts.json, built by tools/build_stpaul_districts.py). A point just outside both, within
/// <see cref="EdgeToleranceMeters"/> of one, belongs to the nearer: a tap on a border street, or on the river
/// between the cities, shouldn't be rejected. Anything further out is in neither city, and the report is refused.
/// </summary>
public class CityLocator : ICityLocator
{
    public const double EdgeToleranceMeters = 150;

    private const double MetersPerDegreeLng = 78_800;
    private const double MetersPerDegreeLat = 110_540;

    private sealed record Area(City City, string? District, List<(double X, double Y)[][]> Polygons);

    private readonly List<Area> areas = [];

    public CityLocator(IWardService wards)
        : this(wards, File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Data", "stpaul-districts.json")))
    {
    }

    public CityLocator(IWardService wards, string stPaulDistrictsJson)
    {
        foreach (var ward in wards.All)
        {
            areas.Add(new Area(City.Minneapolis, null, Polygons(ward.Geometry)));
        }

        using var doc = JsonDocument.Parse(stPaulDistrictsJson);
        foreach (var d in doc.RootElement.GetProperty("districts").EnumerateArray())
        {
            areas.Add(new Area(City.StPaul, d.GetProperty("name").GetString(), Polygons(d.GetProperty("geometry"))));
        }
    }

    public CityMatch? Locate(decimal lat, decimal lng)
    {
        var (x, y) = ((double)lng, (double)lat);
        foreach (var area in areas)
        {
            if (area.Polygons.Any(p => Inside(x, y, p)))
            {
                return new CityMatch(area.City, area.District);
            }
        }

        var nearest = areas
            .Select(a => (Area: a, Meters: a.Polygons.Min(p => p.Min(ring => DistanceToRing(x, y, ring)))))
            .MinBy(a => a.Meters);
        return nearest.Area is not null && nearest.Meters <= EdgeToleranceMeters ? new CityMatch(nearest.Area.City, nearest.Area.District) : null;
    }

    private static List<(double X, double Y)[][]> Polygons(JsonElement geometry)
    {
        static (double, double)[][] Rings(JsonElement polygon) =>
            polygon.EnumerateArray().Select(ring => ring.EnumerateArray().Select(p => (p[0].GetDouble(), p[1].GetDouble())).ToArray()).ToArray();

        var coordinates = geometry.GetProperty("coordinates");
        return geometry.GetProperty("type").GetString() == "MultiPolygon"
            ? coordinates.EnumerateArray().Select(Rings).ToList()
            : [Rings(coordinates)];
    }

    /// <summary>Inside the outer ring and outside every hole (even-odd ray cast).</summary>
    private static bool Inside(double x, double y, (double X, double Y)[][] polygon) =>
        InRing(x, y, polygon[0]) && !polygon.Skip(1).Any(hole => InRing(x, y, hole));

    private static bool InRing(double x, double y, (double X, double Y)[] ring)
    {
        var inside = false;
        for (int i = 0, j = ring.Length - 1; i < ring.Length; j = i++)
        {
            if ((ring[i].Y > y) != (ring[j].Y > y) &&
                x < (ring[j].X - ring[i].X) * (y - ring[i].Y) / (ring[j].Y - ring[i].Y) + ring[i].X)
            {
                inside = !inside;
            }
        }

        return inside;
    }

    private static double DistanceToRing(double x, double y, (double X, double Y)[] ring)
    {
        var best = double.MaxValue;
        for (int i = 0, j = ring.Length - 1; i < ring.Length; j = i++)
        {
            best = Math.Min(best, DistanceToSegment(x, y, ring[j], ring[i]));
        }

        return best;
    }

    /// <summary>Meters from a point to a segment, on a flat projection that is accurate enough within one metro.</summary>
    private static double DistanceToSegment(double x, double y, (double X, double Y) a, (double X, double Y) b)
    {
        var (px, py) = ((x - a.X) * MetersPerDegreeLng, (y - a.Y) * MetersPerDegreeLat);
        var (dx, dy) = ((b.X - a.X) * MetersPerDegreeLng, (b.Y - a.Y) * MetersPerDegreeLat);
        var lengthSquared = dx * dx + dy * dy;
        var t = lengthSquared == 0 ? 0 : Math.Clamp((px * dx + py * dy) / lengthSquared, 0, 1);
        return Math.Sqrt(Math.Pow(px - t * dx, 2) + Math.Pow(py - t * dy, 2));
    }
}
