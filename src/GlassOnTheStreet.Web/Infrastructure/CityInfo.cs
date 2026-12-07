using GlassOnTheStreet.Web.Models;

namespace GlassOnTheStreet.Web.Infrastructure;

/// <param name="Slug">The query and URL value: "minneapolis" or "st-paul".</param>
/// <param name="PathPrefix">Where this city's pages live: "" for Minneapolis (its URLs predate St. Paul), "/st-paul" for St. Paul.</param>
/// <param name="Police">The department, as a reader would name it.</param>
/// <param name="Unit">What one row of the city's feed counts: MPD lists each offense, St. Paul one row per case.</param>
/// <param name="Center">Map center, [lng, lat].</param>
public record CityInfo(
    City City, string Name, string Slug, string PathPrefix, string Police, string Unit, string UnitSingular,
    string FeedName, string PoliceReportUrl, double[] Center)
{
    public string MapPath => PathPrefix + "/map";

    public static readonly CityInfo Minneapolis = new(
        City.Minneapolis, "Minneapolis", "minneapolis", "", "MPD", "offenses", "offense", "MPD open data",
        "https://www.minneapolismn.gov/report-an-issue/theft-lost-property-or-damaged-property/",
        [-93.265, 44.978]);

    public static readonly CityInfo StPaul = new(
        City.StPaul, "St. Paul", "st-paul", "/st-paul", "St. Paul police", "incidents", "incident", "St. Paul open data",
        "https://www.stpaul.gov/departments/police/file-police-report",
        [-93.105, 44.950]);

    public static readonly IReadOnlyList<CityInfo> All = [Minneapolis, StPaul];

    public static CityInfo For(City city) => city == City.StPaul ? StPaul : Minneapolis;

    /// <summary>"st-paul" (or "stpaul", "saint-paul") is St. Paul; anything else, including nothing, is Minneapolis.</summary>
    public static CityInfo Parse(string? value) =>
        value?.Trim().ToLowerInvariant() is "st-paul" or "stpaul" or "saint-paul" or "st paul" ? StPaul : Minneapolis;
}
