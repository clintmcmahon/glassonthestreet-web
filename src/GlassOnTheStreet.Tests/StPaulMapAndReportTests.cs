using System.Net;
using System.Text.Json;
using GlassOnTheStreet.Tests.DataAccuracy;
using GlassOnTheStreet.Web.Data;
using GlassOnTheStreet.Web.Models;
using GlassOnTheStreet.Web.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GlassOnTheStreet.Tests;

public class CityLocatorTests
{
    private static readonly CityLocator Locator = new(new WardService());

    [Theory]
    [InlineData(44.9778, -93.2650)] // downtown Minneapolis
    [InlineData(44.9480, -93.2100)] // Longfellow, just west of the river
    [InlineData(45.0502, -93.2902)] // Minneapolis's north edge (an MPD record)
    public void Locate_PutsMinneapolisPointsInMinneapolisWithNoDistrict(double lat, double lng)
    {
        Assert.Equal(new CityMatch(City.Minneapolis, null), Locator.Locate((decimal)lat, (decimal)lng));
    }

    [Fact]
    public void Locate_FollowsTheBoundaryDownTheRiver()
    {
        // The cities meet mid-river at Lake Street; this point is on St. Paul's side of the line.
        Assert.Equal(new CityMatch(City.StPaul, "Union Park"), Locator.Locate(44.9483m, -93.2011m));
    }

    [Theory]
    [InlineData(44.9445, -93.0985, "Capitol River")] // Rice Park, downtown St. Paul
    [InlineData(44.9150, -93.1700, "Highland")]
    [InlineData(44.9800, -93.1500, "Como")]
    public void Locate_PutsStPaulPointsInTheirDistrictNamedAsTheFeedNamesIt(double lat, double lng, string district)
    {
        Assert.Equal(new CityMatch(City.StPaul, district), Locator.Locate((decimal)lat, (decimal)lng));
    }

    [Theory]
    [InlineData(45.0130, -93.1560)] // Roseville
    [InlineData(44.8770, -93.2830)] // Richfield
    [InlineData(44.9480, -93.3480)] // St. Louis Park
    [InlineData(45.0560, -92.8060)] // Stillwater
    public void Locate_RefusesPointsInNeitherCity(double lat, double lng)
    {
        Assert.Null(Locator.Locate((decimal)lat, (decimal)lng));
    }

    [Fact]
    public void Locate_GivesAPointJustOutsideTheLineToTheNearerCity()
    {
        // About 80 m north of Minneapolis's northernmost point, a tap on the border street itself.
        Assert.Equal(City.Minneapolis, Locator.Locate(45.0520m, -93.2900m)?.City);
    }
}

public class StPaulAddressLookupTests
{
    private readonly StPaulBlockIndex index = StPaulTestBlocks.Index();

    [Theory]
    [InlineData(452, "Randolph Avenue")]
    [InlineData(452, "RANDOLPH AVE")]
    public void LocateAddress_FindsTheBlockFromAGeocodersSpelling(int number, string street)
    {
        Assert.Equal(44.93m, index.LocateAddress(number, street)?.Lat);
    }

    [Theory]
    [InlineData("East 7th Street")]  // OpenStreetMap's word order
    [InlineData("7th Street East")]
    [InlineData("E 7th St")]
    public void LocateAddress_HandlesDirectionsWrittenEitherWay(string street)
    {
        var place = index.LocateAddress(512, street);

        Assert.NotNull(place);
        Assert.Equal(44.95m, place!.Lat);
        Assert.Equal(-93.09m, place.Lng);
    }

    [Fact]
    public void LocateAddress_ReturnsNullForABlockTheCityHasNoAddressesOn()
    {
        Assert.Null(index.LocateAddress(9912, "Randolph Avenue"));
    }

    [Fact]
    public void Nearest_OnAStreetPicksThatStreetsClosestBlock()
    {
        // Between Ruth St's 100 and 300 blocks, nearer the 300.
        var place = index.Nearest(44.9640m, -93.0302m, "Ruth Street", 250);

        Assert.NotNull(place);
        Assert.Equal(44.965m, place!.Lat);
    }

    [Fact]
    public void Nearest_RespectsItsDistanceLimit()
    {
        Assert.Null(index.Nearest(44.9900m, -93.3000m, null, 120));
        Assert.Null(index.Nearest(44.9300m, -93.1300m, "Nowhere Street", 250));
    }
}

public class StPaulAddressFormattingTests
{
    [Theory]
    [InlineData("0048XX 13TH AVE S", "4800 block of 13th Ave S")] // MPD, unchanged
    [InlineData("4XX RANDOLPH AVE", "400 block of Randolph Ave")]
    [InlineData("XX WYOMING ST W", "0 block of Wyoming St W")]
    [InlineData("130X UNIVERSITY AV W", "1300 block of University Av W")]
    [InlineData("SNELLING AVE N AND UNIVERSITY", "Snelling Ave N & University")]
    [InlineData("GRAND AV & VICTORIA", "Grand Av & Victoria")]
    [InlineData("CEDAR ST AND 10", "Cedar St & 10th St")] // St. Paul cuts downtown cross streets short
    [InlineData("SIBLEY ST AND 2", "Sibley St & 2nd St")]
    [InlineData("5 ST W & 7", "5th St W & 7th St")]
    [InlineData("50X 7 ST E", "500 block of 7th St E")]
    [InlineData("4TH ST N / 11TH AVE N", "4th St N & 11th Ave N")] // MPD, unchanged
    [InlineData("0012XX 3RD ST NE", "1200 block of 3rd St NE")]
    public void Pretty_ReadsBothCitiesBlockLabels(string label, string expected)
    {
        Assert.Equal(expected, MpdAddress.Pretty(label));
    }
}

/// <summary>A geocoder that answers from a table, so the site tests never call Nominatim.</summary>
internal sealed class FakeGeocoder(ReverseAddress? address, string? neighborhood = null) : IGeocodingService
{
    public Task<GeocodeResult?> GeocodeAsync(string query, CancellationToken cancellationToken = default) => Task.FromResult<GeocodeResult?>(null);

    public Task<string?> ReverseGeocodeNeighborhoodAsync(decimal lat, decimal lng, CancellationToken cancellationToken = default) => Task.FromResult(neighborhood);

    public Task<ReverseAddress?> ReverseGeocodeAddressAsync(decimal lat, decimal lng, CancellationToken cancellationToken = default) => Task.FromResult(address);
}

public class StPaulSiteTests : IAsyncLifetime
{
    private readonly SiteFactory factory = new();

    private static readonly DateOnly Recent = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-5);

    public async Task InitializeAsync()
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GlassOnTheStreetContext>();
        db.MpdIncidents.AddRange(
            new MpdIncident { ExternalKey = "26-1|23F|Theft From Motor Vehicle", CaseNumber = "26-1", OccurredDate = Recent, GroupKey = "theft-from-vehicle", Offense = "Theft From Motor Vehicle", IsCrime = true, Neighborhood = "Whittier", Ward = 10, Lat = 44.9560m, Lng = -93.2780m, Address = "0026XX NICOLLET AVE" },
            new MpdIncident { City = City.StPaul, ExternalKey = "STP|26100000|641", CaseNumber = "26100000", OccurredDate = Recent, GroupKey = "theft-from-vehicle", Offense = "THEFT-FROM AUTO,UNDER $500", IsCrime = true, Neighborhood = "West Seventh", Ward = 2, Lat = 44.9300m, Lng = -93.1300m, Address = "4XX RANDOLPH AVE" },
            new MpdIncident { City = City.StPaul, ExternalKey = "STP|26100001|710", CaseNumber = "26100001", OccurredDate = Recent, GroupKey = "vehicle-theft", Offense = "AUTO THEFT-AUTOMOBILE", IsCrime = true, Neighborhood = "West Seventh", Ward = 2, Lat = 44.9300m, Lng = -93.1300m, Address = "4XX RANDOLPH AVE" });
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync() => await factory.DisposeAsync();

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
    }

    [Fact]
    public async Task TheBlocksApiDrawsBothCitiesOnlyWhenAskedForAll()
    {
        var client = factory.NewClient();

        var both = await JsonAsync(await client.GetAsync("/api/map/blocks?group=car&range=30&city=all"));
        var cities = both.GetProperty("features").EnumerateArray().Select(f => f.GetProperty("properties").GetProperty("c").GetString()).ToList();
        Assert.Equal(new string?[] { "minneapolis", "st-paul" }, cities.Order().ToArray());
        Assert.Equal(3, both.GetProperty("meta").GetProperty("total").GetInt32());
        Assert.Equal(2, both.GetProperty("meta").GetProperty("cities").GetProperty("st-paul").GetProperty("total").GetInt32());
        Assert.Equal("incidents", both.GetProperty("meta").GetProperty("cities").GetProperty("st-paul").GetProperty("unit").GetString());
        var stPaulBlock = both.GetProperty("features").EnumerateArray().Single(f => f.GetProperty("properties").GetProperty("c").GetString() == "st-paul");
        Assert.Equal("400 block of Randolph Ave", stPaulBlock.GetProperty("properties").GetProperty("a").GetString());

        // Without a city, the response is what it was before St. Paul: Minneapolis alone.
        var minneapolis = await JsonAsync(await client.GetAsync("/api/map/blocks?group=car&range=30"));
        Assert.Single(minneapolis.GetProperty("features").EnumerateArray());
        Assert.Equal(1, minneapolis.GetProperty("meta").GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task TheStPaulSummaryLinksItsDistrictsAndWardsToTheirStPaulPages()
    {
        var summary = await JsonAsync(await factory.NewClient().GetAsync("/api/map/summary?group=car&range=30&city=st-paul"));

        Assert.Equal(2, summary.GetProperty("total").GetInt32());
        var district = summary.GetProperty("neighborhoods").EnumerateArray().Single();
        Assert.Equal("West Seventh", district.GetProperty("name").GetString());
        Assert.Equal("/st-paul/neighborhoods/west-seventh", district.GetProperty("url").GetString());
        Assert.Equal("/st-paul/wards/2", summary.GetProperty("wards").EnumerateArray().Single().GetProperty("url").GetString());
    }

    [Fact]
    public async Task BothMapPagesRenderWithTheirOwnCitysNumbers()
    {
        var client = factory.NewClient();

        var stPaul = await client.GetStringAsync("/st-paul/map");
        Assert.Contains("<title>St. Paul Crime Map by Block", stPaul);
        Assert.Contains("car-related incidents, last 30 days", stPaul);
        Assert.Contains("\"city\":\"st-paul\"", stPaul);

        var minneapolis = await client.GetStringAsync("/map");
        Assert.Contains("<title>Minneapolis Crime Map by Block", minneapolis);
        Assert.Contains("car-related offenses, last 30 days", minneapolis);
    }

    private HttpClient ClientWithGeocoder(ReverseAddress? address, string? neighborhood = null) =>
        factory.WithWebHostBuilder(b => b.ConfigureServices(s => s.AddSingleton<IGeocodingService>(new FakeGeocoder(address, neighborhood))))
            .CreateClient(new() { BaseAddress = new Uri("https://localhost") });

    private static FormUrlEncodedContent Submission(decimal lat, decimal lng) => new(new Dictionary<string, string>
    {
        ["ReportedDate"] = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-1).ToString("yyyy-MM-dd"),
        ["Lat"] = lat.ToString(System.Globalization.CultureInfo.InvariantCulture),
        ["Lng"] = lng.ToString(System.Globalization.CultureInfo.InvariantCulture),
        ["IncidentType"] = "WindowSmashed"
    });

    [Fact]
    public async Task AStPaulReportIsStoredAsStPaulOnItsBlockMidpointWithItsDistrict()
    {
        // A point on Randolph's 300 block, from the shipped address points.
        var blocks = new StPaulBlockIndex();
        var block = blocks.Locate("3XX RANDOLPH AVE")!;
        var client = ClientWithGeocoder(new ReverseAddress("Randolph Avenue", "350"));

        var response = await client.PostAsync("/api/reports", Submission(block.Lat + 0.0002m, block.Lng + 0.0002m));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal("st-paul", JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("city").GetString());
        using var scope = factory.Services.CreateScope();
        var report = await scope.ServiceProvider.GetRequiredService<GlassOnTheStreetContext>().Reports.AsNoTracking().SingleAsync();
        Assert.Equal(City.StPaul, report.City);
        Assert.Equal(ReportStatus.Pending, report.Status);
        Assert.Equal(block.Lat, report.DisplayLat); // the same point the city's rows on that block get
        Assert.Equal(block.Lng, report.DisplayLng);
        Assert.Equal(new CityLocator(new WardService()).Locate(block.Lat, block.Lng)!.District, report.Neighborhood);
        Assert.NotNull(report.Neighborhood);
    }

    [Fact]
    public async Task AReportInNeitherCityIsRefused()
    {
        var client = ClientWithGeocoder(new ReverseAddress("Lexington Avenue North", "2500"));

        var response = await client.PostAsync("/api/reports", Submission(45.0130m, -93.1560m)); // Roseville

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("Minneapolis or St. Paul", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task AMinneapolisReportStillUsesTheGeocodersNeighborhood()
    {
        var client = ClientWithGeocoder(null, "Whittier");

        var response = await client.PostAsync("/api/reports", Submission(44.9560m, -93.2780m));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var scope = factory.Services.CreateScope();
        var report = await scope.ServiceProvider.GetRequiredService<GlassOnTheStreetContext>().Reports.AsNoTracking().SingleAsync();
        Assert.Equal(City.Minneapolis, report.City);
        Assert.Equal("Whittier", report.Neighborhood);
    }

    [Theory]
    [InlineData("st-paul", "https://www.stpaul.gov/departments/police/file-police-report", "File a report with St. Paul police")]
    [InlineData("minneapolis", "https://www.minneapolismn.gov/report-an-issue/theft-lost-property-or-damaged-property/", "File a report with MPD")]
    public async Task TheConfirmationPointsToTheRightPoliceDepartment(string city, string url, string text)
    {
        var html = await factory.NewClient().GetStringAsync($"/report/confirmation?showPoliceLink=true&city={city}");

        Assert.Contains(url, html);
        Assert.Contains(text, html);
    }
}
