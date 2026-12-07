using GlassOnTheStreet.Web.Infrastructure;
using GlassOnTheStreet.Web.Services;
using Microsoft.AspNetCore.Mvc;

namespace GlassOnTheStreet.Web.Controllers;

public class CrimeController(ICrimeStatsService crimeStats) : Controller
{
    [HttpGet("crime")]
    public Task<IActionResult> Index(CancellationToken cancellationToken) => RenderAsync(CityInfo.Minneapolis, cancellationToken);

    [HttpGet("st-paul/crime")]
    public Task<IActionResult> StPaul(CancellationToken cancellationToken) => RenderAsync(CityInfo.StPaul, cancellationToken);

    private async Task<IActionResult> RenderAsync(CityInfo city, CancellationToken cancellationToken)
    {
        // The charts render client-side from /api/crime, but the headline and
        // the offense table are server-rendered so a crawler (or a reader
        // without JavaScript) still gets the real numbers.
        var data = await crimeStats.GetCrimeAsync(new CrimeFilter(null, null, null, city.City), false, cancellationToken);
        ViewData["City"] = city;
        return View("Index", data);
    }
}
