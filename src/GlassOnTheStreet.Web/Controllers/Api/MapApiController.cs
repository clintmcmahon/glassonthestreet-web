using GlassOnTheStreet.Web.Infrastructure;
using GlassOnTheStreet.Web.Services;
using Microsoft.AspNetCore.Mvc;

namespace GlassOnTheStreet.Web.Controllers.Api;

/// <summary>
/// Data behind the map: one feature per block, and the numbers for the panels below it. <c>city</c> picks the city
/// ("minneapolis", the default, or "st-paul"); the blocks endpoint also takes "all", which draws both. Each city's
/// presets count back from its own latest published date, so "last 30 days" is 30 days of data in each.
/// </summary>
[ApiController]
[Route("api/map")]
public class MapApiController(MapDataService mapData, IncidentDataCache dataCache) : ControllerBase
{
    private async Task<MapFilter> FilterAsync(CityInfo city, string? group, string? range, DateOnly? from, DateOnly? to, CancellationToken ct)
    {
        var dataset = await dataCache.GetAsync(city.City, ct);
        var (start, end) = MapDataService.ResolveRange(range, from, to, dataset.Through);
        return new MapFilter(MapDataService.NormalizeGroup(group), start, end, city.City);
    }

    [HttpGet("blocks")]
    [ResponseCache(Duration = 120, Location = ResponseCacheLocation.Client)]
    public async Task<IActionResult> Blocks(
        [FromQuery] string? group, [FromQuery] string? range, [FromQuery] DateOnly? from, [FromQuery] DateOnly? to,
        [FromQuery] string? city, CancellationToken cancellationToken)
    {
        var cities = string.Equals(city, "all", StringComparison.OrdinalIgnoreCase) ? CityInfo.All : [CityInfo.Parse(city)];
        var results = new List<(CityInfo City, MapBlocksResult Result)>();
        foreach (var c in cities)
        {
            results.Add((c, await mapData.GetBlocksAsync(await FilterAsync(c, group, range, from, to, cancellationToken), cancellationToken)));
        }

        // The top-level from/to/through describe the first city asked for (Minneapolis for "all"), as before St. Paul;
        // "cities" has each one's own.
        var first = results[0].Result;
        return Ok(new
        {
            type = "FeatureCollection",
            meta = new
            {
                from = first.From.ToString("yyyy-MM-dd"),
                to = first.To.ToString("yyyy-MM-dd"),
                through = first.Through.ToString("yyyy-MM-dd"),
                group = first.GroupLabel,
                total = results.Sum(r => r.Result.Total),
                blocks = results.Sum(r => r.Result.Blocks.Count),
                unlocated = results.Sum(r => r.Result.Unlocated),
                max = results.SelectMany(r => r.Result.Blocks).Select(b => b.Count).DefaultIfEmpty(0).Max(),
                groupLabels = first.GroupLabels,
                cities = results.ToDictionary(r => r.City.Slug, r => new
                {
                    name = r.City.Name,
                    unit = r.City.Unit,
                    unitSingular = r.City.UnitSingular,
                    source = r.City.FeedName,
                    from = r.Result.From.ToString("yyyy-MM-dd"),
                    to = r.Result.To.ToString("yyyy-MM-dd"),
                    through = r.Result.Through.ToString("yyyy-MM-dd"),
                    total = r.Result.Total,
                    blocks = r.Result.Blocks.Count,
                    unlocated = r.Result.Unlocated
                })
            },
            features = results.SelectMany(r => r.Result.Blocks.Select(b => new
            {
                type = "Feature",
                geometry = new { type = "Point", coordinates = new[] { b.Lng, b.Lat } },
                properties = new { a = b.Address, n = b.Count, h = b.Neighborhood, w = b.Ward, t = b.Top, c = r.City.Slug }
            }))
        });
    }

    [HttpGet("summary")]
    [ResponseCache(Duration = 120, Location = ResponseCacheLocation.Client)]
    public async Task<IActionResult> Summary(
        [FromQuery] string? group, [FromQuery] string? range, [FromQuery] DateOnly? from, [FromQuery] DateOnly? to,
        [FromQuery] string? city, CancellationToken cancellationToken)
    {
        var cityInfo = CityInfo.Parse(city);
        var s = await mapData.GetSummaryAsync(await FilterAsync(cityInfo, group, range, from, to, cancellationToken), cancellationToken);

        object Counts(IEnumerable<MapCount> list) => list.Select(c => new { name = c.Name, count = c.Count, url = c.Url });

        return Ok(new
        {
            city = cityInfo.Slug,
            from = s.From.ToString("yyyy-MM-dd"),
            to = s.To.ToString("yyyy-MM-dd"),
            through = s.Through.ToString("yyyy-MM-dd"),
            group = s.GroupLabel,
            total = s.Total,
            priorTotal = s.PriorTotal,
            changeVsPrior = s.ChangeVsPrior,
            lastYearTotal = s.LastYearTotal,
            changeVsLastYear = s.ChangeVsLastYear,
            neighborhoods = Counts(s.Neighborhoods),
            wards = Counts(s.Wards),
            timeOfDay = Counts(s.TimeOfDay),
            types = Counts(s.Types),
            wardCounts = Counts(s.WardCounts ?? [])
        });
    }
}
