using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using GlassOnTheStreet.Tests.DataAccuracy;
using GlassOnTheStreet.Web.Data;
using GlassOnTheStreet.Web.Models;
using GlassOnTheStreet.Web.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;

namespace GlassOnTheStreet.Tests;

/// <summary>A few blocks spelled the way the city's address points spell them, at made-up but realistic positions.</summary>
internal static class StPaulTestBlocks
{
    public const string Json = """
        {"source":"test","retrievedOn":"2026-12-06","points":0,"blocks":[
          {"h":4,"s":"RANDOLPH AVE","n":30,"c":[-93.1300,44.9300],"e":[[-93.1310,44.9300],[-93.1290,44.9300]],"w":2},
          {"h":13,"s":"UNIVERSITY AVE W","n":20,"c":[-93.1600,44.9560],"e":[[-93.1610,44.9560],[-93.1590,44.9560]],"w":4},
          {"h":5,"s":"7TH ST E","n":12,"c":[-93.0900,44.9500],"e":[[-93.0905,44.9500],[-93.0895,44.9500]],"w":2},
          {"h":21,"s":"OLD HUDSON ROAD","n":8,"c":[-93.0500,44.9450],"e":[[-93.0510,44.9450],[-93.0490,44.9450]],"w":7},
          {"h":1,"s":"RUTH ST N","n":5,"c":[-93.0300,44.9600],"e":[[-93.0300,44.9595],[-93.0300,44.9605]],"w":7},
          {"h":3,"s":"RUTH ST N","n":5,"c":[-93.0300,44.9650],"e":[[-93.0300,44.9645],[-93.0300,44.9655]],"w":7},
          {"h":3,"s":"RUTH ST S","n":5,"c":[-93.0300,44.9400],"e":[[-93.0300,44.9395],[-93.0300,44.9405]],"w":7},
          {"h":11,"s":"LONDIN LANE","n":10,"c":[-93.0000,44.9200],"e":[[-93.0010,44.9200],[-92.9990,44.9200]],"w":7},
          {"h":11,"s":"LONDIN LN","n":30,"c":[-93.0040,44.9200],"e":[[-93.0050,44.9200],[-93.0030,44.9200]],"w":6},
          {"h":0,"s":"ARUNDEL ST","n":6,"c":[-93.1185,44.9580],"e":[[-93.1185,44.9563],[-93.1185,44.9597]],"w":1},
          {"h":5,"s":"UNIVERSITY AVE W","n":9,"c":[-93.1195,44.9560],"e":[[-93.1205,44.9560],[-93.1187,44.9560]],"w":1}
        ]}
        """;

    public static StPaulBlockIndex Index() => new(Json);
}

public class StPaulBlockIndexTests
{
    private readonly StPaulBlockIndex index = StPaulTestBlocks.Index();

    [Theory]
    [InlineData("4XX RANDOLPH AVE", 44.93, -93.13, 2)]       // current hundred-block format
    [InlineData("130X UNIVERSITY AV W", 44.956, -93.16, 4)]  // older ten-block format, abbreviated type
    [InlineData("50X 7 ST E", 44.95, -93.09, 2)]             // numbered street without its ordinal
    [InlineData("21XX OLDHUDSON RD", 44.945, -93.05, 7)]     // spaces dropped from a two-word name
    [InlineData("  4xx randolph   ave ", 44.93, -93.13, 2)]   // case and spacing
    public void Locate_MatchesEveryBlockSpellingTheFeedHasUsed(string label, double lat, double lng, int ward)
    {
        var place = index.Locate(label);

        Assert.NotNull(place);
        Assert.Equal("block", place!.Method);
        Assert.Equal((decimal)lat, place.Lat);
        Assert.Equal((decimal)lng, place.Lng);
        Assert.Equal((byte)ward, place.Ward);
    }

    [Fact]
    public void Locate_UsesTheOnlyDirectionOnABlockWhenTheFeedLeavesItOff()
    {
        var place = index.Locate("1XX RUTH ST");

        Assert.NotNull(place);
        Assert.Equal("block-any-direction", place!.Method);
        Assert.Equal(44.96m, place.Lat);
    }

    [Fact]
    public void Locate_LeavesABlockUnplacedWhenTheMissingDirectionIsAmbiguous()
    {
        // 3XX exists on both RUTH ST N and RUTH ST S, a mile apart: guessing would be worse than no pin.
        Assert.Null(index.Locate("3XX RUTH ST"));
    }

    [Fact]
    public void Locate_MergesTwoCitySpellingsOfOneBlockWeightedBySize()
    {
        var place = index.Locate("11XX LONDIN LN");

        Assert.NotNull(place);
        Assert.Equal(-93.003m, place!.Lng); // (10 x -93.000 + 30 x -93.004) / 40
        Assert.Equal((byte)6, place.Ward); // the larger spelling's ward
    }

    [Theory]
    [InlineData("UNIVERSITY AVE W AND ARUNDEL")]
    [InlineData("UNIVERSITY AV W & ARUNDEL")]
    [InlineData("ARUNDEL ST  & UNIVERSITY")]
    public void Locate_PlacesIntersectionsBetweenTheNearestCornerAddresses(string label)
    {
        var place = index.Locate(label);

        Assert.NotNull(place);
        Assert.Equal("intersection", place!.Method);
        Assert.Equal(44.95615m, place.Lat);   // between ARUNDEL's south end (44.9563) and UNIVERSITY's (44.9560)
        Assert.Equal(-93.1186m, place.Lng);   // between -93.1185 and -93.1187
        Assert.Equal((byte)1, place.Ward);
    }

    [Theory]
    [InlineData("RANDOLPH AVE AND OLDHUDSON")] // both streets exist, but kilometers apart
    [InlineData("RANDOLPH AVE AND NOWHERE")]
    [InlineData("99XX RANDOLPH AVE")]
    [InlineData("4XX NOWHERE ST")]
    [InlineData("RANDOLPH AVE")]
    [InlineData("")]
    [InlineData(null)]
    public void Locate_ReturnsNullRatherThanGuessing(string? label)
    {
        Assert.Null(index.Locate(label));
    }

    [Theory]
    [InlineData("7 ST E", "7THSTE")]
    [InlineData("1 AVE", "1STAVE")]
    [InlineData("12 ST", "12THST")]
    [InlineData("22 AVE", "22NDAVE")]
    [InlineData("MOUNT AIRY ST", "MTAIRYST")]
    [InlineData("MTAIRY ST", "MTAIRYST")]
    [InlineData("LEXINGTON PA N", "LEXINGTONPKWYN")]
    [InlineData("LEXINGTON PKWY N", "LEXINGTONPKWYN")]
    [InlineData("ST. PAUL AVE", "STPAULAVE")]
    public void StreetKey_NormalizesCitySpellingsToOneKey(string street, string expected)
    {
        Assert.Equal(expected, StPaulBlockIndex.StreetKey(street));
    }

    /// <summary>The shipped address-point file places real labels from the live feed inside the city.</summary>
    [Theory]
    [InlineData("3XX RANDOLPH AVE")]
    [InlineData("130X UNIVERSITY AV W")]
    [InlineData("8XX 7TH ST E")]
    [InlineData("21XX OLDHUDSON RD")]
    [InlineData("UNIVERSITY AVE W AND ARUNDEL")]
    [InlineData("GRAND AV & VICTORIA")]
    public void TheShippedAddressPointsPlaceRealFeedLabelsInsideStPaul(string label)
    {
        var place = new StPaulBlockIndex().Locate(label);

        Assert.NotNull(place);
        Assert.InRange(place!.Lat, 44.88m, 45.00m);
        Assert.InRange(place.Lng, -93.21m, -93.00m);
        Assert.InRange(place.Ward ?? 0, 1, 7);
    }
}

public class StPaulClassificationTests
{
    [Theory]
    [InlineData(110, "homicide")]
    [InlineData(210, "sex-offenses")]
    [InlineData(314, "robbery")]
    [InlineData(400, "agg-assault")]
    [InlineData(450, "agg-assault")]   // domestic strangulation: the case's own offense in St. Paul, so it counts
    [InlineData(510, "burglary")]
    [InlineData(600, "other-larceny")]
    [InlineData(614, "other-larceny")] // mail/package theft
    [InlineData(631, "shoplifting")]
    [InlineData(640, "theft-from-vehicle")]
    [InlineData(643, "theft-from-vehicle")]
    [InlineData(651, "parts-theft")]
    [InlineData(661, "other-larceny")] // bicycle
    [InlineData(700, "vehicle-theft")]
    [InlineData(720, "vehicle-theft")] // attempted
    [InlineData(861, "simple-assault")]
    [InlineData(921, "arson")]
    [InlineData(1400, "vandalism")]
    [InlineData(1416, "vandalism")]    // graffiti
    [InlineData(1830, "drugs")]
    [InlineData(2619, "weapons")]
    [InlineData(1234, "other")]
    public void ClassifyStPaul_MapsLegacyUcrCodesToTheSiteGroups(int code, string expected)
    {
        var group = CrimeGroups.ClassifyStPaul(code);

        Assert.Equal(expected, group.Key);
        Assert.True(group.IsCrime);
    }
}

public class StPaulIncidentMapperTests
{
    private static JsonElement Attrs(string json) => JsonDocument.Parse(json).RootElement;

    [Fact]
    public void FromAttributes_ConvertsTimeToCentralAndPlacesTheBlock()
    {
        // 2026-11-20 04:28 UTC is 2026-11-19 22:28 CST.
        var incident = StPaulIncidentMapper.FromAttributes(Attrs("""
            {"CASE_NUMBER":26210044,"DATE":1795148880000,"TIME":null,"CODE":641,"INCIDENT_TYPE":"THEFT-FROM AUTO,UNDER $500",
             "INCIDENT":"Theft","NEIGHBORHOOD_NAME":"9 - West Seventh","BLOCK":"4XX  RANDOLPH AVE","Count_":null}
            """), StPaulTestBlocks.Index());

        Assert.NotNull(incident);
        Assert.Equal(City.StPaul, incident!.City);
        Assert.Equal("STP|26210044|641", incident.ExternalKey);
        Assert.Equal("26210044", incident.CaseNumber);
        Assert.Equal(new DateOnly(2026, 11, 19), incident.OccurredDate);
        Assert.Equal(22, incident.OccurredHour);
        Assert.Equal("theft-from-vehicle", incident.GroupKey);
        Assert.True(incident.IsCrime);
        Assert.Equal(1, incident.CrimeCount);
        Assert.Equal("THEFT-FROM AUTO,UNDER $500", incident.Offense);
        Assert.Equal("Theft", incident.OffenseCategory);
        Assert.Equal("West Seventh", incident.Neighborhood);
        Assert.Equal("4XX RANDOLPH AVE", incident.Address);
        Assert.Equal(44.93m, incident.Lat);
        Assert.Equal((byte)2, incident.Ward);
    }

    [Fact]
    public void FromAttributes_KeepsAnUnmatchedBlockWithoutALocation()
    {
        var incident = StPaulIncidentMapper.FromAttributes(Attrs("""
            {"CASE_NUMBER":1,"DATE":1795580880000,"CODE":700,"INCIDENT_TYPE":"AUTO THEFT","INCIDENT":"Auto Theft",
             "NEIGHBORHOOD_NAME":"1 - Conway/Battlecreek/Highwood","BLOCK":"4XX NOWHERE ST"}
            """), StPaulTestBlocks.Index());

        Assert.NotNull(incident);
        Assert.Null(incident!.Lat);
        Assert.Null(incident.Lng);
        Assert.Null(incident.Ward);
        Assert.Equal("4XX NOWHERE ST", incident.Address);
        Assert.Equal("Conway/Battlecreek/Highwood", incident.Neighborhood);
    }

    [Theory]
    [InlineData("""{"DATE":1795580880000,"CODE":700}""")]
    [InlineData("""{"CASE_NUMBER":1,"CODE":700}""")]
    [InlineData("""{"CASE_NUMBER":1,"DATE":1795580880000}""")]
    public void FromAttributes_RejectsRowsMissingCaseDateOrCode(string json)
    {
        Assert.Null(StPaulIncidentMapper.FromAttributes(Attrs(json), StPaulTestBlocks.Index()));
    }

    [Theory]
    [InlineData("8 - Summit/University", "Summit/University")]
    [InlineData("17 - Capitol River", "Capitol River")]
    [InlineData("4 - Dayton's Bluff", "Dayton's Bluff")]
    [InlineData("Highland", "Highland")]
    [InlineData("12 - ", null)]
    [InlineData(null, null)]
    public void District_DropsTheCityNumber(string? raw, string? expected)
    {
        Assert.Equal(expected, StPaulIncidentMapper.District(raw));
    }
}

/// <summary>A stand-in for St. Paul's Crime_Incident_Report_-_Dataset query endpoint.</summary>
internal sealed class StPaulFeedHandler(List<Dictionary<string, object?>> rows) : HttpMessageHandler
{
    public List<Dictionary<string, object?>> Rows { get; } = rows;

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var query = Uri.UnescapeDataString(request.RequestUri!.Query);
        var window = Regex.Matches(query, @"TIMESTAMP '([^']+)'");
        var from = DateTime.SpecifyKind(DateTime.Parse(window[0].Groups[1].Value), DateTimeKind.Utc);
        var to = DateTime.SpecifyKind(DateTime.Parse(window[1].Groups[1].Value), DateTimeKind.Utc);
        var excludeActivity = query.Contains(CrimeGroups.StPaulOffenseFilter);

        var inWindow = Rows
            .Where(r => DateTimeOffset.FromUnixTimeMilliseconds((long)r["DATE"]!).UtcDateTime is var at && at >= from && at < to)
            .Where(r => !excludeActivity || (int)r["CODE"]! is < 9000 and not 3100)
            .OrderBy(r => (long)r["DATE"]!)
            .ToList();

        object result;
        if (query.Contains("outStatistics"))
        {
            var fields = Regex.Match(query, @"groupByFieldsForStatistics=([^&]+)").Groups[1].Value.Split(',');
            result = new
            {
                features = inWindow
                    .GroupBy(r => string.Join("\u0001", fields.Select(f => r.GetValueOrDefault(f)?.ToString())))
                    .Select(g =>
                    {
                        var attrs = fields.ToDictionary(f => f, f => g.First().GetValueOrDefault(f));
                        attrs["n"] = g.Count();
                        return new { attributes = attrs };
                    })
            };
        }
        else
        {
            var offset = int.Parse(Regex.Match(query, @"resultOffset=(\d+)").Groups[1].Value);
            var size = int.Parse(Regex.Match(query, @"resultRecordCount=(\d+)").Groups[1].Value);
            result = new { features = inWindow.Skip(offset).Take(size).Select(r => new { attributes = r }) };
        }

        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(result), Encoding.UTF8, "application/json")
        });
    }

    public static Dictionary<string, object?> Row(long caseNumber, DateTime utc, int code, string type, string category, string district, string block) => new()
    {
        ["CASE_NUMBER"] = caseNumber,
        ["DATE"] = new DateTimeOffset(utc, TimeSpan.Zero).ToUnixTimeMilliseconds(),
        ["CODE"] = code,
        ["INCIDENT_TYPE"] = type,
        ["INCIDENT"] = category,
        ["NEIGHBORHOOD_NAME"] = district,
        ["BLOCK"] = block
    };
}

public class StPaulImportTests
{
    private static GlassOnTheStreetContext NewDb() =>
        new(new DbContextOptionsBuilder<GlassOnTheStreetContext>().UseInMemoryDatabase($"stpaul-{Guid.NewGuid():N}").Options);

    private static StPaulIncidentImportService Importer(GlassOnTheStreetContext db, StPaulFeedHandler handler) =>
        new(new HttpClient(handler) { BaseAddress = new Uri("https://stpaul.test/") }, db, StPaulTestBlocks.Index(), NullLogger<StPaulIncidentImportService>.Instance);

    /// <summary>Sixty theft-from-auto rows in September 2026, plus one of each kind of police activity that must not be imported.</summary>
    private static List<Dictionary<string, object?>> SeptemberFeed()
    {
        var rows = new List<Dictionary<string, object?>>();
        for (var i = 0; i < 60; i++)
        {
            rows.Add(StPaulFeedHandler.Row(26_100_000 + i, new DateTime(2026, 9, 1 + i % 28, 15, 0, 0, DateTimeKind.Utc), 641,
                "THEFT-FROM AUTO,UNDER $500", "Theft", i % 2 == 0 ? "9 - West Seventh" : "13 - Union Park", i % 3 == 0 ? "130X UNIVERSITY AV W" : "4XX RANDOLPH AVE"));
        }

        rows.Add(StPaulFeedHandler.Row(26_199_001, new DateTime(2026, 9, 10, 15, 0, 0, DateTimeKind.Utc), 9954, "POLICE VISIT-PROACTIVE POLICE VISIT", "Proactive Police Visit", "9 - West Seventh", "4XX RANDOLPH AVE"));
        rows.Add(StPaulFeedHandler.Row(26_199_002, new DateTime(2026, 9, 11, 15, 0, 0, DateTimeKind.Utc), 9959, "COMMUNITY ORIENTED/OUTREACH EVENT", "Community Event", "9 - West Seventh", "4XX RANDOLPH AVE"));
        rows.Add(StPaulFeedHandler.Row(26_199_003, new DateTime(2026, 9, 12, 15, 0, 0, DateTimeKind.Utc), 3100, "DEATH-INVESTIGATION OF A DEATH", "Homicide", "9 - West Seventh", "4XX RANDOLPH AVE"));
        return rows;
    }

    [Fact]
    public async Task Import_StoresEveryOffenseAsStPaulAndSkipsPoliceActivity()
    {
        await using var db = NewDb();
        var importer = Importer(db, new StPaulFeedHandler(SeptemberFeed()));

        var result = await importer.ImportRangeAsync(new DateOnly(2026, 9, 1), new DateOnly(2026, 9, 30));

        Assert.Equal(60, result.Imported);
        var rows = await db.MpdIncidents.AsNoTracking().ToListAsync();
        Assert.Equal(60, rows.Count);
        Assert.All(rows, r => Assert.Equal(City.StPaul, r.City));
        Assert.All(rows, r => Assert.Equal("theft-from-vehicle", r.GroupKey));
        Assert.All(rows, r => Assert.NotNull(r.Lat));
        Assert.DoesNotContain(rows, r => r.CaseNumber.StartsWith("26199"));
    }

    [Fact]
    public async Task Import_IsIdempotent()
    {
        await using var db = NewDb();
        var importer = Importer(db, new StPaulFeedHandler(SeptemberFeed()));

        await importer.ImportRangeAsync(new DateOnly(2026, 9, 1), new DateOnly(2026, 9, 30));
        var again = await importer.ImportRangeAsync(new DateOnly(2026, 9, 1), new DateOnly(2026, 9, 30));

        Assert.Equal(0, again.Imported);
        Assert.Equal(60, again.SkippedDuplicate);
        Assert.Equal(60, await db.MpdIncidents.CountAsync());
    }

    [Fact]
    public async Task Reconcile_AddsLatePostedRowsAppliesRevisionsAndRemovesWithdrawnOnes()
    {
        await using var db = NewDb();
        var handler = new StPaulFeedHandler(SeptemberFeed());
        var importer = Importer(db, handler);
        await importer.ImportRangeAsync(new DateOnly(2026, 9, 1), new DateOnly(2026, 9, 30));

        handler.Rows.Add(StPaulFeedHandler.Row(26_150_000, new DateTime(2026, 9, 20, 15, 0, 0, DateTimeKind.Utc), 710, "AUTO THEFT-AUTOMOBILE", "Auto Theft", "13 - Union Park", "4XX RANDOLPH AVE"));
        handler.Rows.RemoveAll(r => (long)r["CASE_NUMBER"]! == 26_100_001);
        var revised = handler.Rows.First(r => (long)r["CASE_NUMBER"]! == 26_100_002);
        revised["INCIDENT_TYPE"] = "THEFT-FROM AUTO,OVER $1000";

        var result = await importer.ReconcileMonthsAsync(new DateOnly(2026, 9, 1), new DateOnly(2026, 9, 1));

        Assert.Equal(1, result.MonthsChanged);
        Assert.Equal(1, result.Inserted);
        Assert.Equal(1, result.Deleted);
        Assert.Equal(1, result.Updated);
        var rows = await db.MpdIncidents.AsNoTracking().ToDictionaryAsync(r => r.CaseNumber);
        Assert.Equal(60, rows.Count);
        Assert.Equal("vehicle-theft", rows["26150000"].GroupKey);
        Assert.False(rows.ContainsKey("26100001"));
        Assert.Equal("THEFT-FROM AUTO,OVER $1000", rows["26100002"].Offense);

        // In step with the feed now, so the next pass reads nothing in full.
        Assert.Equal(0, (await importer.ReconcileMonthsAsync(new DateOnly(2026, 9, 1), new DateOnly(2026, 9, 1))).MonthsChanged);
    }

    /// <summary>
    /// Both cities share one table. Each reconcile compares its feed with the database; if either counted the other
    /// city's rows, it would see them as withdrawn from its own feed and delete them.
    /// </summary>
    [Fact]
    public async Task NeitherCitysReconcileTouchesTheOtherCitysRows()
    {
        await using var db = NewDb();
        var mpdFeed = SyntheticFeed.Generate(800);
        var mpd = new MpdIncidentImportService(new HttpClient(new SyntheticFeed.FeedHandler(mpdFeed)) { BaseAddress = new Uri("https://feed.test/") }, db, NullLogger<MpdIncidentImportService>.Instance);
        await mpd.ImportRangeAsync(new DateOnly(2026, 1, 1), new DateOnly(2026, 9, 30));
        var stPaul = Importer(db, new StPaulFeedHandler(SeptemberFeed()));
        await stPaul.ImportRangeAsync(new DateOnly(2026, 9, 1), new DateOnly(2026, 9, 30));

        var minneapolisBefore = await db.MpdIncidents.CountAsync(i => i.City == City.Minneapolis);
        Assert.True(minneapolisBefore > 0);

        await mpd.ReconcileMonthsAsync(new DateOnly(2026, 1, 1), new DateOnly(2026, 9, 1));
        Assert.Equal(60, await db.MpdIncidents.CountAsync(i => i.City == City.StPaul));

        var stPaulResult = await stPaul.ReconcileMonthsAsync(new DateOnly(2026, 1, 1), new DateOnly(2026, 9, 1));
        Assert.Equal(0, stPaulResult.MonthsChanged);
        Assert.Equal(minneapolisBefore, await db.MpdIncidents.CountAsync(i => i.City == City.Minneapolis));
    }

    [Fact]
    public async Task ThePublicStatisticsStayMinneapolisOnly()
    {
        await using var db = NewDb();
        var date = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-20);
        db.MpdIncidents.AddRange(
            new MpdIncident { ExternalKey = "26-1|23F|Theft From Motor Vehicle", CaseNumber = "26-1", OccurredDate = date, GroupKey = "theft-from-vehicle", Offense = "Theft From Motor Vehicle", IsCrime = true, Neighborhood = "Whittier", Ward = 10 },
            new MpdIncident { City = City.StPaul, ExternalKey = "STP|26100000|641", CaseNumber = "26100000", OccurredDate = date, GroupKey = "theft-from-vehicle", Offense = "THEFT-FROM AUTO,UNDER $500", IsCrime = true, Neighborhood = "West Seventh", Ward = 2 });
        await db.SaveChangesAsync();

        var dataset = await new IncidentDataCache(db, new MemoryCache(new MemoryCacheOptions())).GetAsync();

        Assert.Single(dataset.Rows);
        Assert.Equal(["Whittier"], dataset.NeighborhoodNames);
    }
}
