using GlassOnTheStreet.Web.Infrastructure;
using GlassOnTheStreet.Web.Services;
using Microsoft.AspNetCore.Mvc;

namespace GlassOnTheStreet.Web.Controllers;

public class TrendsController(ITrendsService trendsService) : Controller
{
    [HttpGet("trends")]
    public Task<IActionResult> Index(CancellationToken cancellationToken) => RenderAsync(CityInfo.Minneapolis, cancellationToken);

    [HttpGet("st-paul/trends")]
    public Task<IActionResult> StPaul(CancellationToken cancellationToken) => RenderAsync(CityInfo.StPaul, cancellationToken);

    private async Task<IActionResult> RenderAsync(CityInfo city, CancellationToken cancellationToken)
    {
        // The charts render client-side from /api/trends, but the headline
        // and the same-period table are server-rendered so a crawler (or a
        // reader without JavaScript) still gets the real numbers.
        var data = await trendsService.GetTrendsAsync(new TrendFilter(null, null, null, city.City), cancellationToken);
        ViewData["City"] = city;
        return View("Index", data);
    }
}
