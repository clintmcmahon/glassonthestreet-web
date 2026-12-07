using System.Text.Json;

namespace GlassOnTheStreet.Web.Services;

/// <param name="Title">"Councilmember", "Council President" or "Council Vice President", as the city's pages give it.</param>
/// <param name="Geometry">The ward's boundary as GeoJSON (Polygon or MultiPolygon, WGS84).</param>
public record StPaulWard(
    int Ward, string Name, string Title, string Phone, string PageUrl,
    double LabelLng, double LabelLat, JsonElement Geometry)
{
    public string StatsUrl => TrendsService.WardUrl(Models.City.StPaul, Ward);
}

public interface IStPaulWards
{
    IReadOnlyList<StPaulWard> All { get; }

    StPaulWard? Find(int ward);

    /// <summary>The date the council members were last checked against stpaul.gov (ISO date).</summary>
    string RetrievedOn { get; }

    string Source { get; }
}

/// <summary>
/// St. Paul's seven council wards: boundaries from Data/stpaul-wards.json (built by tools/build_stpaul_wards.py from
/// the city's 2022 ward layer) joined with council members from Data/stpaul-council.json. The member file is kept by
/// hand, unlike Minneapolis's (tools/build_wards.py): the city's ward layer carries names too, but they lag its pages.
/// </summary>
public class StPaulWards : IStPaulWards
{
    private readonly Dictionary<int, StPaulWard> byWard = new();

    public StPaulWards()
        : this(
            File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Data", "stpaul-council.json")),
            File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Data", "stpaul-wards.json")))
    {
    }

    public StPaulWards(string councilJson, string boundariesJson)
    {
        using var council = JsonDocument.Parse(councilJson);
        using var boundaries = JsonDocument.Parse(boundariesJson);
        RetrievedOn = council.RootElement.GetProperty("retrievedOn").GetString()!;
        Source = $"{boundaries.RootElement.GetProperty("source").GetString()}; members from {council.RootElement.GetProperty("source").GetString()}";

        var shapes = boundaries.RootElement.GetProperty("wards").EnumerateArray()
            .ToDictionary(w => w.GetProperty("ward").GetInt32());
        foreach (var m in council.RootElement.GetProperty("wards").EnumerateArray())
        {
            var number = m.GetProperty("ward").GetInt32();
            if (!shapes.TryGetValue(number, out var shape))
            {
                throw new InvalidOperationException($"St. Paul Ward {number} has a council member but no boundary.");
            }

            var label = shape.GetProperty("label");
            byWard[number] = new StPaulWard(
                number,
                m.GetProperty("name").GetString()!,
                m.GetProperty("title").GetString()!,
                m.GetProperty("phone").GetString()!,
                m.GetProperty("pageUrl").GetString()!,
                label[0].GetDouble(), label[1].GetDouble(),
                shape.GetProperty("geometry").Clone());
        }

        All = byWard.Values.OrderBy(w => w.Ward).ToList();
    }

    public IReadOnlyList<StPaulWard> All { get; }

    public string RetrievedOn { get; }

    public string Source { get; }

    public StPaulWard? Find(int ward) => byWard.GetValueOrDefault(ward);
}
