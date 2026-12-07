using GlassOnTheStreet.Web.Infrastructure;
using GlassOnTheStreet.Web.Models;
using GlassOnTheStreet.Web.Services;
using Microsoft.AspNetCore.Mvc;

namespace GlassOnTheStreet.Web.Controllers;

/// <param name="City">The city whose numbers and copy the page shows. The map itself draws both cities.</param>
public record MapPageViewModel(MapSummary Summary, PoliceReportingGap ReportingGap, DateTime? MpdLastSyncedAt, CityInfo? City = null)
{
    public CityInfo CityOrDefault => City ?? CityInfo.Minneapolis;
}

public class MapController(
    MapDataService mapData, IncidentDataCache dataCache, IReportStatsService statsService, ISyncStatusService syncStatusService) : Controller
{
    [HttpGet("map")]
    public Task<IActionResult> Index(CancellationToken cancellationToken) => RenderAsync(CityInfo.Minneapolis, cancellationToken);

    [HttpGet("st-paul/map")]
    public Task<IActionResult> StPaul(CancellationToken cancellationToken) => RenderAsync(CityInfo.StPaul, cancellationToken);

    private async Task<IActionResult> RenderAsync(CityInfo city, CancellationToken cancellationToken)
    {
        // Server-rendered for the same reason as the homepage: a crawler or agent fetching this
        // page without running JavaScript should still see the real numbers, not empty placeholders.
        // The default view (car-related offenses, last 30 days) matches the page's default
        // JavaScript state, so there's no visible flash when it re-fetches.
        var dataset = await dataCache.GetAsync(city.City, cancellationToken);
        var (from, to) = MapDataService.ResolveRange("30", null, null, dataset.Through);
        var summary = await mapData.GetSummaryAsync(new MapFilter(MapDataService.CarGroup, from, to, city.City), cancellationToken);
        var reportingGap = await statsService.GetPoliceReportingGapAsync(cancellationToken);
        var lastSyncedAt = city.City == City.StPaul
            ? (await syncStatusService.GetStatusAsync(cancellationToken))?.StPaulLastSyncedAt
            : await syncStatusService.GetLastSyncedAtAsync(cancellationToken);
        return View("Index", new MapPageViewModel(summary, reportingGap, lastSyncedAt, city));
    }
}
