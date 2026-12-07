using GlassOnTheStreet.Web.Infrastructure;
using GlassOnTheStreet.Web.Services;
using Microsoft.AspNetCore.Mvc;

namespace GlassOnTheStreet.Web.Controllers;

/// <summary>
/// One server-rendered page per neighborhood and ward. Each carries its own
/// real numbers in the HTML, so it can answer a search like "car break-ins
/// in Whittier" and be read by crawlers that don't run JavaScript. St. Paul's
/// live under /st-paul/: its 17 district councils at /st-paul/neighborhoods/{slug}
/// and its 7 wards at /st-paul/wards/{n}.
/// </summary>
public class AreasController(ITrendsService trendsService, ICrimeStatsService crimeStats) : Controller
{
    [HttpGet("neighborhoods")]
    public Task<IActionResult> Index(CancellationToken cancellationToken) => IndexAsync(CityInfo.Minneapolis, cancellationToken);

    [HttpGet("st-paul/neighborhoods")]
    public Task<IActionResult> StPaulIndex(CancellationToken cancellationToken) => IndexAsync(CityInfo.StPaul, cancellationToken);

    [HttpGet("neighborhoods/{slug}")]
    public Task<IActionResult> Neighborhood(string slug, CancellationToken cancellationToken) =>
        NeighborhoodAsync(CityInfo.Minneapolis, slug, cancellationToken);

    [HttpGet("st-paul/neighborhoods/{slug}")]
    public Task<IActionResult> StPaulNeighborhood(string slug, CancellationToken cancellationToken) =>
        NeighborhoodAsync(CityInfo.StPaul, slug, cancellationToken);

    [HttpGet("wards/{ward:int}")]
    public Task<IActionResult> Ward(int ward, CancellationToken cancellationToken) => WardAsync(CityInfo.Minneapolis, ward, cancellationToken);

    [HttpGet("st-paul/wards/{ward:int}")]
    public Task<IActionResult> StPaulWard(int ward, CancellationToken cancellationToken) => WardAsync(CityInfo.StPaul, ward, cancellationToken);

    private async Task<IActionResult> IndexAsync(CityInfo city, CancellationToken cancellationToken)
    {
        ViewData["City"] = city;
        return View("Index", await trendsService.GetAreaIndexAsync(city.City, cancellationToken));
    }

    private async Task<IActionResult> NeighborhoodAsync(CityInfo city, string slug, CancellationToken cancellationToken)
    {
        var page = await trendsService.GetNeighborhoodAsync(slug, city.City, cancellationToken);
        if (page is null)
        {
            return NotFound();
        }

        // One URL per neighborhood: send "/neighborhoods/Whittier" to the canonical slug.
        if (slug != page.Slug)
        {
            return RedirectPermanent(page.Url);
        }

        ViewData["City"] = city;
        ViewData["Crime"] = await crimeStats.GetNeighborhoodSummaryAsync(slug, city.City, cancellationToken);
        return View("Detail", page);
    }

    private async Task<IActionResult> WardAsync(CityInfo city, int ward, CancellationToken cancellationToken)
    {
        var page = await trendsService.GetWardAsync(ward, city.City, cancellationToken);
        if (page is null)
        {
            return NotFound();
        }

        ViewData["City"] = city;
        ViewData["Crime"] = await crimeStats.GetWardSummaryAsync(ward, city.City, cancellationToken);
        return View("Detail", page);
    }
}
