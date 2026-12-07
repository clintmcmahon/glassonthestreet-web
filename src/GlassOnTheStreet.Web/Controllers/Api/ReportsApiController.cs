using GlassOnTheStreet.Web.Data;
using GlassOnTheStreet.Web.Models;
using GlassOnTheStreet.Web.Models.Api;
using GlassOnTheStreet.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace GlassOnTheStreet.Web.Controllers.Api;

[ApiController]
[Route("api/reports")]
public class ReportsApiController(
    GlassOnTheStreetContext db,
    IBlockAnchorService blockAnchorService,
    IGeofenceService geofenceService,
    ICaptchaService captchaService,
    IGeocodingService geocodingService,
    IReportStatsService statsService,
    ICityLocator cityLocator,
    ILogger<ReportsApiController> logger) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> GetReports(
        [FromQuery] DateOnly? from, [FromQuery] DateOnly? to, [FromQuery] string? source, CancellationToken cancellationToken)
    {
        var query = db.Reports.Where(r => r.Status == ReportStatus.Active).AsQueryable();

        // ?source=resident returns only reports submitted by residents (the map draws MPD records from /api/map/blocks).
        if (string.Equals(source, "resident", StringComparison.OrdinalIgnoreCase))
        {
            query = query.Where(r => r.SourceType == SourceType.UserReport);
        }

        if (from is not null)
        {
            query = query.Where(r => r.ReportedDate >= from);
        }

        if (to is not null)
        {
            query = query.Where(r => r.ReportedDate <= to);
        }

        var reports = await query
            .OrderByDescending(r => r.ReportedDate)
            .Select(r => new
            {
                r.Id,
                r.DisplayLat,
                r.DisplayLng,
                r.IncidentType,
                r.TimeOfDay,
                r.ItemsStolen,
                r.PoliceReported,
                r.CrossStreets,
                r.ReportedDate,
                r.SourceType,
                r.Neighborhood,
                r.Offense
            })
            .ToListAsync(cancellationToken);

        var featureCollection = new
        {
            type = "FeatureCollection",
            features = reports.Select(r => new
            {
                type = "Feature",
                geometry = new
                {
                    type = "Point",
                    coordinates = new[] { r.DisplayLng, r.DisplayLat }
                },
                properties = new
                {
                    r.Id,
                    incidentType = r.IncidentType.ToString(),
                    timeOfDay = r.TimeOfDay?.ToString(),
                    itemsStolen = r.ItemsStolen,
                    policeReported = r.PoliceReported,
                    crossStreets = r.CrossStreets,
                    reportedDate = r.ReportedDate.ToString("yyyy-MM-dd"),
                    sourceType = r.SourceType.ToString(),
                    neighborhood = r.Neighborhood,
                    offense = r.Offense
                }
            })
        };

        return Ok(featureCollection);
    }

    [HttpGet("stats")]
    public async Task<IActionResult> GetStats(
        [FromQuery] DateOnly? from, [FromQuery] DateOnly? to, CancellationToken cancellationToken)
    {
        // count and priorCount are MPD car-related offenses only. Resident reports are reported
        // apart (residentReports) and are never part of count, since they can duplicate an MPD record.
        var stats = await statsService.GetStatsAsync(from, to, cancellationToken);
        var residentFrom = from ?? DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-29);
        var residentReports = await statsService.GetResidentReportCountAsync(residentFrom, to, cancellationToken);
        return Ok(new { count = stats.Count, priorCount = stats.PriorCount, percentChange = stats.PercentChange, residentReports });
    }

    [HttpGet("stats/breakdown")]
    public async Task<IActionResult> GetBreakdown(
        [FromQuery] DateOnly? from, [FromQuery] DateOnly? to, CancellationToken cancellationToken)
    {
        var breakdown = await statsService.GetBreakdownAsync(from, to, cancellationToken);
        return Ok(new
        {
            topNeighborhoods = breakdown.TopNeighborhoods.Select(n => new { name = n.Name, count = n.Count }),
            timeOfDay = breakdown.TimeOfDay.Select(t => new { bucket = t.Bucket, count = t.Count }),
            topWards = breakdown.TopWards.Select(w => new { ward = w.Ward, count = w.Count })
        });
    }

    [HttpGet("stats/reporting-gap")]
    public async Task<IActionResult> GetReportingGap(CancellationToken cancellationToken)
    {
        var gap = await statsService.GetPoliceReportingGapAsync(cancellationToken);
        return Ok(new { respondedCount = gap.RespondedCount, percentUnreported = gap.PercentUnreported });
    }

    [HttpGet("stats/trend")]
    public async Task<IActionResult> GetTrend([FromQuery] int months, CancellationToken cancellationToken)
    {
        var trend = await statsService.GetMonthlyTrendAsync(months <= 0 ? 6 : months, cancellationToken);
        return Ok(trend.Select(t => new { month = t.MonthLabel, count = t.Count }));
    }

    [HttpGet("stats/categories")]
    public async Task<IActionResult> GetCategories(
        [FromQuery] DateOnly? from, [FromQuery] DateOnly? to, CancellationToken cancellationToken)
    {
        var categories = await statsService.GetCategoryCountsAsync(from, to, cancellationToken);
        return Ok(categories.Select(c => new { category = c.Category, count = c.Count }));
    }

    [HttpPost]
    [RequestSizeLimit(100_000)]
    [EnableRateLimiting("report-submission")]
    public async Task<IActionResult> Submit([FromForm] ReportSubmission submission, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
        {
            return ValidationProblem(ModelState);
        }

        var invalid = ReportSubmissionRules.Validate(
            submission, DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, Infrastructure.CentralTime.Zone)));
        if (invalid is not null)
        {
            return BadRequest(new { error = invalid });
        }

        // Captcha check disabled until Turnstile keys are set in production. To re-enable, restore:
        //   if (!await captchaService.VerifyAsync(submission.CaptchaToken, HttpContext.Connection.RemoteIpAddress?.ToString(), cancellationToken))
        //       return BadRequest(new { error = "Captcha verification failed." });

        // The box is a cheap first screen; the city boundaries decide. A report has to be in one of the two cities,
        // since it's shown beside that city's police data.
        if (!geofenceService.IsWithinServiceArea(submission.Lat, submission.Lng) ||
            cityLocator.Locate(submission.Lat, submission.Lng) is not { } city)
        {
            return BadRequest(new { error = "Location must be in Minneapolis or St. Paul." });
        }

        // The submitted point is used only to find the block's anchor (the
        // midpoint the city's own records use) and is never stored.
        var anchor = await blockAnchorService.SnapAsync(submission.Lat, submission.Lng, city.City, cancellationToken);
        var (displayLat, displayLng) = (anchor.Lat, anchor.Lng);

        // Minneapolis: best-effort reverse geocoding of the already-anonymized point, purely to power the
        // neighborhood stat; it never blocks a submission. St. Paul: the district council the point is in, named as
        // the city's crime feed names it, so a report and the city's rows for the same district match.
        var neighborhood = city.City == City.StPaul
            ? city.District
            : await geocodingService.ReverseGeocodeNeighborhoodAsync(displayLat, displayLng, cancellationToken);

        var report = new Report
        {
            City = city.City,
            ReportedDate = submission.ReportedDate,
            DisplayLat = displayLat,
            DisplayLng = displayLng,
            IncidentType = submission.IncidentType,
            TimeOfDay = submission.TimeOfDay,
            ItemsStolen = submission.ItemsStolen,
            PoliceReported = submission.PoliceReported,
            CrossStreets = submission.CrossStreets,
            Neighborhood = neighborhood,
            // Every resident submission is held for admin approval before
            // it's publicly visible -- see ReportStatus.Pending.
            Status = ReportStatus.Pending
        };

        db.Reports.Add(report);
        await db.SaveChangesAsync(cancellationToken);

        logger.LogInformation("New {City} report {ReportId} submitted for {ReportedDate}, pending review (anchor: {AnchorMethod})", city.City, report.Id, report.ReportedDate, anchor.Method);

        return CreatedAtAction(nameof(GetReports), new { id = report.Id }, new
        {
            report.Id,
            showPoliceLink = submission.PoliceReported != true,
            city = Infrastructure.CityInfo.For(city.City).Slug
        });
    }
}
