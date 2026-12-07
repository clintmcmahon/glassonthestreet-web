using GlassOnTheStreet.Web.Data;
using GlassOnTheStreet.Web.Models;
using GlassOnTheStreet.Web.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace GlassOnTheStreet.Tests.Live;

/// <summary>
/// The St. Paul importer against the city's real feed, into a throwaway database: the service has to accept our
/// queries (the fake in StPaulTests can't check its SQL dialect), the rows have to be placed, and a reconcile right
/// after the import has to find the month already in step with the feed's own statistics.
/// </summary>
[Trait("Category", "Live")]
public class LiveStPaulFeedTests
{
    [Fact]
    public async Task ALastMonthImportIsCompletePlacedAndInStepWithTheFeed()
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var month = new DateOnly(today.Year, today.Month, 1).AddMonths(-1);
        var end = month.AddMonths(1).AddDays(-1);

        await using var db = new GlassOnTheStreetContext(new DbContextOptionsBuilder<GlassOnTheStreetContext>().UseInMemoryDatabase($"live-stpaul-{Guid.NewGuid():N}").Options);
        var http = new HttpClient
        {
            BaseAddress = new Uri("https://services1.arcgis.com/9meaaHE3uiba0zr8/arcgis/rest/services/Crime_Incident_Report_-_Dataset/FeatureServer/0/"),
            Timeout = TimeSpan.FromMinutes(3)
        };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("GlassOnTheStreet/1.0 (Twin Cities crime data)");
        var importer = new StPaulIncidentImportService(http, db, new StPaulBlockIndex(), NullLogger<StPaulIncidentImportService>.Instance);

        var result = await importer.ImportRangeAsync(month, end);

        Assert.True(result.Imported > 500, $"Only {result.Imported} St. Paul rows for {month:yyyy-MM}");
        Assert.Equal(0, result.SkippedInvalid);
        var rows = await db.MpdIncidents.AsNoTracking().ToListAsync();
        Assert.All(rows, r => Assert.Equal(City.StPaul, r.City));
        Assert.All(rows, r => Assert.InRange(r.OccurredDate, month.AddDays(-1), end.AddDays(1)));
        var placed = rows.Count(r => r.Lat is not null) / (double)rows.Count;
        Assert.True(placed >= 0.93, $"Only {placed:P1} of St. Paul rows were placed on a block");
        Assert.True(rows.Count(r => r.Ward is not null) / (double)rows.Count >= 0.93);
        Assert.DoesNotContain(rows, r => r.Offense.Contains("PROACTIVE", StringComparison.OrdinalIgnoreCase));

        var reconcile = await importer.ReconcileMonthsAsync(month, month);
        Assert.Equal(0, reconcile.MonthsChanged);
        Assert.NotNull(await importer.GetFeedLastEditedAsync());
    }
}
