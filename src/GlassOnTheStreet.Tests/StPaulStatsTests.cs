using System.Net;
using System.Text.Json;
using GlassOnTheStreet.Tests.DataAccuracy;
using GlassOnTheStreet.Web.Data;
using GlassOnTheStreet.Web.Models;
using GlassOnTheStreet.Web.Services;
using Microsoft.Extensions.DependencyInjection;

namespace GlassOnTheStreet.Tests;

public class StPaulCrimeGroupTests
{
    private static readonly HashSet<string> Classified =
        Enumerable.Range(0, 9000).Select(code => CrimeGroups.ClassifyStPaul(code).Key).ToHashSet();

    [Fact]
    public void EveryGroupStPaulsCodesProduce_IsOfferedWithItsOwnDefinition()
    {
        foreach (var key in Classified.Where(k => k != "other"))
        {
            var group = CrimeGroups.Find(key)!;
            Assert.True(CrimeGroups.AppliesTo(group, City.StPaul), key);
            Assert.NotEqual(group.Definition, CrimeGroups.DefinitionFor(group, City.StPaul));
        }
    }

    [Theory]
    [InlineData("intimidation")]
    [InlineData("fraud")]
    [InlineData("other")]
    [InlineData("shots-fired")]
    [InlineData("gunshot-victims")]
    [InlineData("domestic-agg-assault")]
    [InlineData("carjacking")]
    public void GroupsStPaulDoesNotPublish_AreNotOffered(string key)
    {
        Assert.False(CrimeGroups.AppliesTo(CrimeGroups.Find(key)!, City.StPaul));
        Assert.True(CrimeGroups.AppliesTo(CrimeGroups.Find(key)!, City.Minneapolis));
    }

    [Fact]
    public void MinneapolisDefinitions_AreUnchanged()
    {
        foreach (var group in CrimeGroups.All)
        {
            Assert.Equal(group.Definition, CrimeGroups.DefinitionFor(group, City.Minneapolis));
        }
    }
}

public class StPaulStatsSiteTests : IAsyncLifetime
{
    private readonly SiteFactory factory = new();

    private static readonly DateOnly Recent = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-5);

    public async Task InitializeAsync()
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GlassOnTheStreetContext>();
        db.MpdIncidents.AddRange(
            new MpdIncident { ExternalKey = "26-1|23F|Theft From Motor Vehicle", CaseNumber = "26-1", OccurredDate = Recent, GroupKey = "theft-from-vehicle", Offense = "Theft From Motor Vehicle", IsCrime = true, Neighborhood = "Whittier", Ward = 10, Lat = 44.9560m, Lng = -93.2780m, Address = "0026XX NICOLLET AVE" },
            new MpdIncident { ExternalKey = "26-2|SHOTS|Shots Fired Calls", CaseNumber = "26-2", OccurredDate = Recent, GroupKey = "shots-fired", Offense = "Shots Fired Calls", IsCrime = false, Neighborhood = "Whittier", Ward = 10 },
            new MpdIncident { City = City.StPaul, ExternalKey = "STP|26100000|641", CaseNumber = "26100000", OccurredDate = Recent, GroupKey = "theft-from-vehicle", Offense = "THEFT-FROM AUTO,UNDER $500", IsCrime = true, Neighborhood = "West Seventh", Ward = 2, Lat = 44.9300m, Lng = -93.1300m, Address = "4XX RANDOLPH AVE" },
            new MpdIncident { City = City.StPaul, ExternalKey = "STP|26100001|710", CaseNumber = "26100001", OccurredDate = Recent, GroupKey = "vehicle-theft", Offense = "AUTO THEFT-AUTOMOBILE", IsCrime = true, Neighborhood = "West Seventh", Ward = 2, Lat = 44.9300m, Lng = -93.1300m, Address = "4XX RANDOLPH AVE" },
            new MpdIncident { City = City.StPaul, ExternalKey = "STP|26100002|1810", CaseNumber = "26100002", OccurredDate = Recent, GroupKey = "drugs", Offense = "NARCOTICS", IsCrime = true, Neighborhood = "Payne/Phalen", Ward = 6, Lat = 44.9800m, Lng = -93.0700m, Address = "11XX PAYNE AVE" });
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync() => await factory.DisposeAsync();

    private async Task<JsonElement> GetJsonAsync(string url)
    {
        var response = await factory.CreateClient().GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
    }

    private async Task<string> GetHtmlAsync(string url)
    {
        var response = await factory.CreateClient().GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync();
    }

    private static string[] Keys(JsonElement list) => list.EnumerateArray().Select(g => g.GetProperty("key").GetString()!).ToArray();

    [Fact]
    public async Task CrimeApi_StPaul_CountsOnlyStPaul_WithoutRatesLinksOrMetrics()
    {
        var json = await GetJsonAsync("/api/crime?city=st-paul");

        Assert.Equal("st-paul", json.GetProperty("city").GetString());
        Assert.Equal("St. Paul", json.GetProperty("scope").GetString());
        Assert.Equal(3, json.GetProperty("samePeriod").EnumerateArray().Last().GetInt32());
        Assert.Equal(0, json.GetProperty("population").GetInt32());
        Assert.Equal(JsonValueKind.Null, json.GetProperty("ratePerThousand").ValueKind);
        Assert.Empty(json.GetProperty("metrics").EnumerateArray());

        var groups = Keys(json.GetProperty("groups"));
        Assert.Contains("drugs", groups);
        Assert.DoesNotContain("intimidation", groups);
        Assert.DoesNotContain("fraud", groups);
        Assert.DoesNotContain("other", groups);
        var theft = json.GetProperty("groups").EnumerateArray().Single(g => g.GetProperty("key").GetString() == "theft-from-vehicle");
        Assert.StartsWith("St. Paul's", theft.GetProperty("definition").GetString());

        var districts = json.GetProperty("neighborhoods").EnumerateArray().ToList();
        Assert.Equal(["West Seventh", "Payne/Phalen"], districts.Select(d => d.GetProperty("name").GetString()));
        Assert.Equal(["/st-paul/neighborhoods/west-seventh", "/st-paul/neighborhoods/payne-phalen"], districts.Select(d => d.GetProperty("url").GetString()));
        Assert.All(districts, d => Assert.Equal(JsonValueKind.Null, d.GetProperty("ratePerThousand").ValueKind));
        var wards = json.GetProperty("wards").EnumerateArray().ToList();
        Assert.Equal(["Ward 2", "Ward 6"], wards.Select(w => w.GetProperty("name").GetString()));
        Assert.Equal(["/st-paul/wards/2", "/st-paul/wards/6"], wards.Select(w => w.GetProperty("url").GetString()));
        Assert.Equal(["Payne/Phalen", "West Seventh"], json.GetProperty("options").GetProperty("neighborhoods").EnumerateArray().Select(n => n.GetString()));
    }

    [Fact]
    public async Task CrimeApi_StPaul_FiltersByDistrictAndWard()
    {
        var district = await GetJsonAsync("/api/crime?city=st-paul&neighborhood=West%20Seventh");
        Assert.Equal(2, district.GetProperty("samePeriod").EnumerateArray().Last().GetInt32());
        Assert.Equal("West Seventh", district.GetProperty("scope").GetString());

        // Ward 6 is a St. Paul ward here, not Minneapolis's Ward 6, so it gets no Minneapolis population.
        var ward = await GetJsonAsync("/api/crime?city=st-paul&ward=6");
        Assert.Equal(1, ward.GetProperty("samePeriod").EnumerateArray().Last().GetInt32());
        Assert.Equal(0, ward.GetProperty("population").GetInt32());
    }

    [Fact]
    public async Task CrimeApi_Default_IsMinneapolisAsBefore()
    {
        var json = await GetJsonAsync("/api/crime");

        Assert.Equal("minneapolis", json.GetProperty("city").GetString());
        Assert.Equal("Minneapolis", json.GetProperty("scope").GetString());
        Assert.Equal(1, json.GetProperty("samePeriod").EnumerateArray().Last().GetInt32());
        Assert.Contains("intimidation", Keys(json.GetProperty("groups")));
        Assert.Contains("shots-fired", Keys(json.GetProperty("metrics")));
        var whittier = json.GetProperty("neighborhoods").EnumerateArray().Single();
        Assert.Equal("/neighborhoods/whittier", whittier.GetProperty("url").GetString());
    }

    [Fact]
    public async Task TrendsApi_IsPerCity()
    {
        var stPaul = await GetJsonAsync("/api/trends?city=st-paul");
        Assert.Equal("st-paul", stPaul.GetProperty("city").GetString());
        Assert.Equal(2, stPaul.GetProperty("samePeriod").EnumerateArray().Last().GetInt32()); // the narcotics case isn't car-related
        var district = stPaul.GetProperty("neighborhoods").EnumerateArray().Single();
        Assert.Equal("West Seventh", district.GetProperty("name").GetString());
        Assert.Equal("/st-paul/neighborhoods/west-seventh", district.GetProperty("url").GetString());

        var minneapolis = await GetJsonAsync("/api/trends");
        Assert.Equal(1, minneapolis.GetProperty("samePeriod").EnumerateArray().Last().GetInt32());
        Assert.Equal("/neighborhoods/whittier", minneapolis.GetProperty("neighborhoods").EnumerateArray().Single().GetProperty("url").GetString());
    }

    [Fact]
    public async Task StPaulCrimePage_ShowsStPaulsNumbersAndCopy()
    {
        var html = await GetHtmlAsync("/st-paul/crime");

        Assert.Contains("<title>All Crime in St. Paul: Statistics by Type | Glass on the Street</title>", html);
        Assert.Contains("St. Paul police have recorded", html);
        Assert.Contains("<strong>3</strong> incidents of every kind", html);
        Assert.Contains("data-city=\"st-paul\"", html);
        Assert.Contains("All of St. Paul", html);
        Assert.Contains("Districts", html);
        Assert.Contains("Saint Paul Police Department, via City of Saint Paul open data", html);
        Assert.Contains("href=\"/st-paul/crime\" aria-current=\"page\"", html);
        Assert.Contains("id=\"chart-map\"", html); // St. Paul's seven wards
        Assert.DoesNotContain("Not counted as crimes", html);
        Assert.DoesNotContain("value=\"intimidation\"", html);
        Assert.DoesNotContain("data-embed=\"year-bars\"", html);
    }

    [Fact]
    public async Task MinneapolisCrimePage_KeepsItsCopy()
    {
        var html = await GetHtmlAsync("/crime");

        Assert.Contains("<title>All Crime in Minneapolis: Statistics by Type | Glass on the Street</title>", html);
        Assert.Contains("MPD has recorded", html);
        Assert.Contains("<strong>1</strong> offenses of every kind", html);
        Assert.Contains("id=\"chart-map\"", html);
        Assert.Contains("Not counted as crimes", html);
        Assert.Contains("Minneapolis Police Department, via City of Minneapolis open data", html);
        Assert.Contains("href=\"/crime\" aria-current=\"page\"", html);
        // Razor always renders data-* attributes; empty is what trends.js reads as "Minneapolis, the defaults".
        Assert.Contains("data-city=\"\"", html);
    }

    [Fact]
    public async Task StPaulTrendsPage_ShowsStPaulsNumbersAndCopy()
    {
        var html = await GetHtmlAsync("/st-paul/trends");

        Assert.Contains("St. Paul car break-in and auto theft trends", html);
        Assert.Contains("<strong>2</strong> incidents in these categories", html);
        Assert.Contains("<a href=\"/st-paul/neighborhoods/west-seventh\">West Seventh</a>", html);
        Assert.Contains("Saint Paul Police Department, via City of Saint Paul open data", html);
        Assert.Contains("id=\"chart-map\"", html); // St. Paul's seven wards

        var minneapolis = await GetHtmlAsync("/trends");
        Assert.Contains("<strong>1</strong> reports in these categories", minneapolis);
        Assert.Contains("<a href=\"/neighborhoods/whittier\">Whittier</a>", minneapolis);
    }

    [Fact]
    public async Task SitemapAndMethodology_IncludeStPaul()
    {
        var sitemap = await GetHtmlAsync("/sitemap.xml");
        Assert.Contains("/st-paul/crime</loc>", sitemap);
        Assert.Contains("/st-paul/trends</loc>", sitemap);

        var methodology = await GetHtmlAsync("/methodology");
        Assert.Contains("id=\"st-paul\"", methodology);
        Assert.Contains("theft-from-auto codes (640s)", methodology);
    }
}

public class StPaulAreaPageTests : IAsyncLifetime
{
    private readonly SiteFactory factory = new();

    private static readonly DateOnly Recent = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-5);

    public async Task InitializeAsync()
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GlassOnTheStreetContext>();
        db.MpdIncidents.AddRange(
            new MpdIncident { ExternalKey = "26-1|23F|Theft From Motor Vehicle", CaseNumber = "26-1", OccurredDate = Recent, GroupKey = "theft-from-vehicle", Offense = "Theft From Motor Vehicle", IsCrime = true, Neighborhood = "Whittier", Ward = 10 },
            // Minneapolis's Ward 2, to prove /st-paul/wards/2 never counts it.
            new MpdIncident { ExternalKey = "26-3|23F|Theft From Motor Vehicle", CaseNumber = "26-3", OccurredDate = Recent, GroupKey = "theft-from-vehicle", Offense = "Theft From Motor Vehicle", IsCrime = true, Neighborhood = "Prospect Park", Ward = 2 },
            new MpdIncident { City = City.StPaul, ExternalKey = "STP|26100000|641", CaseNumber = "26100000", OccurredDate = Recent, GroupKey = "theft-from-vehicle", Offense = "THEFT-FROM AUTO,UNDER $500", IsCrime = true, Neighborhood = "Thomas/Dale(Frogtown)", Ward = 1 },
            new MpdIncident { City = City.StPaul, ExternalKey = "STP|26100001|710", CaseNumber = "26100001", OccurredDate = Recent, GroupKey = "vehicle-theft", Offense = "AUTO THEFT-AUTOMOBILE", IsCrime = true, Neighborhood = "Thomas/Dale(Frogtown)", Ward = 1 },
            new MpdIncident { City = City.StPaul, ExternalKey = "STP|26100002|1810", CaseNumber = "26100002", OccurredDate = Recent, GroupKey = "drugs", Offense = "NARCOTICS", IsCrime = true, Neighborhood = "Thomas/Dale(Frogtown)", Ward = 1 },
            new MpdIncident { City = City.StPaul, ExternalKey = "STP|26100003|641", CaseNumber = "26100003", OccurredDate = Recent, GroupKey = "theft-from-vehicle", Offense = "THEFT-FROM AUTO", IsCrime = true, Neighborhood = "West Seventh", Ward = 2 });
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync() => await factory.DisposeAsync();

    private async Task<(HttpStatusCode Status, string Html)> GetAsync(string url)
    {
        var response = await factory.CreateClient(new() { AllowAutoRedirect = false }).GetAsync(url);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task DistrictPage_ShowsTheDistrictsOwnNumbers()
    {
        var (status, html) = await GetAsync("/st-paul/neighborhoods/thomas-dale-frogtown");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("<title>Car Break-Ins in Thomas/Dale(Frogtown), St. Paul | Glass on the Street</title>", html);
        Assert.Contains("District &middot; St. Paul", html);
        Assert.Contains("<strong>2</strong> theft from auto, auto theft, auto parts theft and criminal damage incidents in the Thomas/Dale(Frogtown) district", html);
        Assert.Contains("#1 of 2</strong> St. Paul districts", html);
        Assert.Contains("St. Paul police recorded <strong>3</strong> incidents of every kind", html);
        Assert.Contains("href=\"/st-paul/wards/1\"", html);
        Assert.Contains("href=\"/st-paul/crime?neighborhood=Thomas%2FDale%28Frogtown%29\"", html);
        Assert.Contains("href=\"/st-paul/map\"", html);
        Assert.Contains("Saint Paul Police Department, via City of Saint Paul open data", html);
        Assert.DoesNotContain("/compare?", html);
        Assert.DoesNotContain("/embed/year-bars", html);
        Assert.DoesNotContain("Per 1,000 residents", html);
        Assert.DoesNotContain("/og/neighborhood/", html);
        Assert.DoesNotContain("council-card", html); // district pages have no council member
    }

    [Fact]
    public async Task WardPage_CountsStPaulsWardOnly_WithStPaulsCouncilMember()
    {
        var (status, html) = await GetAsync("/st-paul/wards/2");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("Car break-ins in Ward 2, St. Paul", html);
        Assert.Contains("<strong>1</strong> theft from auto", html);
        Assert.Contains("Districts in Ward 2", html);
        Assert.Contains("href=\"/st-paul/neighborhoods/west-seventh\"", html);
        Assert.Contains("Council President Rebecca Noecker", html);
        Assert.Contains("represents Ward 2 on the Saint Paul City Council", html);
        Assert.Contains("href=\"tel:+16512668620\"", html);
        Assert.Contains("City of Saint Paul, checked Dec 7, 2026", html);
        Assert.DoesNotContain("Minneapolis City Council", html);

        var (minneapolisStatus, minneapolis) = await GetAsync("/wards/2");
        Assert.Equal(HttpStatusCode.OK, minneapolisStatus);
        Assert.Contains("Car break-ins in Ward 2, Minneapolis", minneapolis);
        Assert.Contains("Neighborhoods in Ward 2", minneapolis);
        Assert.Contains("on the Minneapolis City Council", minneapolis);
        Assert.DoesNotContain("Saint Paul City Council", minneapolis);
    }

    [Fact]
    public async Task UnknownDistrictsAndWards_AreNotFound_AndSlugsAreCanonical()
    {
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync("/st-paul/neighborhoods/whittier")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync("/st-paul/wards/9")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync("/neighborhoods/west-seventh")).Status);

        var response = await factory.CreateClient(new() { AllowAutoRedirect = false }).GetAsync("/st-paul/neighborhoods/West-Seventh");
        Assert.Equal(HttpStatusCode.MovedPermanently, response.StatusCode);
        Assert.Equal("/st-paul/neighborhoods/west-seventh", response.Headers.Location?.ToString());
    }

    [Fact]
    public async Task IndexPage_ListsDistrictsAndWards_AndTheSitemapIncludesThem()
    {
        var (status, html) = await GetAsync("/st-paul/neighborhoods");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("Car break-ins by St. Paul district and ward", html);
        Assert.Contains("<a href=\"/st-paul/neighborhoods/thomas-dale-frogtown\">Thomas/Dale(Frogtown)</a>", html);
        Assert.Contains("<a href=\"/st-paul/wards/1\">Ward 1</a>", html);
        Assert.Contains("href=\"/st-paul/neighborhoods\" aria-current=\"page\"", html);
        Assert.DoesNotContain("Whittier", html);

        var (_, sitemap) = await GetAsync("/sitemap.xml");
        Assert.Contains("/st-paul/neighborhoods</loc>", sitemap);
    }
}

public class StPaulWardsTests
{
    private static StPaulWards Shipped() => new(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Data", "stpaul-council.json")),
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Data", "stpaul-wards.json")));

    [Fact]
    public void TheShippedFiles_GiveEachWardAMember_ACityPhone_AndABoundary()
    {
        var wards = Shipped();

        Assert.Equal([1, 2, 3, 4, 5, 6, 7], wards.All.Select(m => m.Ward));
        Assert.All(wards.All, w =>
        {
            Assert.Matches(@"^651-266-86\d0$", w.Phone);
            Assert.StartsWith("https://www.stpaul.gov/department/city-council/ward-", w.PageUrl);
            Assert.Contains(w.Title, new[] { "Councilmember", "Council President", "Council Vice President" });
            Assert.Equal($"/st-paul/wards/{w.Ward}", w.StatsUrl);
            Assert.Contains(w.Geometry.GetProperty("type").GetString(), new[] { "Polygon", "MultiPolygon" });
        });
        Assert.Single(wards.All, m => m.Title == "Council President");
        Assert.Single(wards.All, m => m.Title == "Council Vice President");
        Assert.Null(wards.Find(8));
        Assert.True(DateOnly.TryParse(wards.RetrievedOn, out _));
    }

    [Theory]
    [InlineData(44.9445, -93.0935, 2)] // downtown St. Paul, the Capitol River district
    [InlineData(44.9630, -93.1670, 4)] // Hamline-Midway
    [InlineData(44.9760, -93.0250, 6)] // the Greater East Side
    public void KnownPlaces_FallInsideTheirWard(double lat, double lng, int ward)
    {
        var shape = Shipped().Find(ward)!.Geometry;
        var polygons = shape.GetProperty("type").GetString() == "Polygon"
            ? [shape.GetProperty("coordinates")]
            : shape.GetProperty("coordinates").EnumerateArray().ToList();
        Assert.Contains(polygons, p => Inside(lng, lat, p[0]));
    }

    [Fact]
    public void AMemberWithoutABoundary_FailsLoudly()
    {
        const string council = """{ "source": "s", "retrievedOn": "2026-12-07", "wards": [ { "ward": 9, "name": "N", "title": "Councilmember", "phone": "651-266-8690", "pageUrl": "https://www.stpaul.gov/x" } ] }""";
        const string boundaries = """{ "source": "s", "retrievedOn": "2026-12-07", "wards": [] }""";
        Assert.Throws<InvalidOperationException>(() => new StPaulWards(council, boundaries));
    }

    private static bool Inside(double x, double y, JsonElement ring)
    {
        var pts = ring.EnumerateArray().Select(p => (X: p[0].GetDouble(), Y: p[1].GetDouble())).ToArray();
        var inside = false;
        for (int i = 0, j = pts.Length - 1; i < pts.Length; j = i++)
        {
            if ((pts[i].Y > y) != (pts[j].Y > y) && x < (pts[j].X - pts[i].X) * (y - pts[i].Y) / (pts[j].Y - pts[i].Y) + pts[i].X)
            {
                inside = !inside;
            }
        }

        return inside;
    }
}

public class WardsApiTests : IAsyncLifetime
{
    private readonly SiteFactory factory = new();

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await factory.DisposeAsync();

    private async Task<List<JsonElement>> FeaturesAsync(string url)
    {
        var response = await factory.CreateClient().GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        return json.GetProperty("features").EnumerateArray().Select(f => f.GetProperty("properties")).ToList();
    }

    [Fact]
    public async Task Default_IsMinneapolisAsBefore()
    {
        var features = await FeaturesAsync("/api/wards");

        Assert.Equal(13, features.Count);
        Assert.All(features, f => Assert.Equal("minneapolis", f.GetProperty("city").GetString()));
        Assert.Equal("/wards/1", features[0].GetProperty("statsUrl").GetString());
        Assert.NotEqual(JsonValueKind.Null, features[0].GetProperty("contactUrl").ValueKind);
    }

    [Fact]
    public async Task StPaul_HasItsSevenWardsAndMembers()
    {
        var features = await FeaturesAsync("/api/wards?city=st-paul");

        Assert.Equal(7, features.Count);
        var ward4 = features.Single(f => f.GetProperty("ward").GetInt32() == 4);
        Assert.Equal("Molly Coleman", ward4.GetProperty("name").GetString());
        Assert.Equal("st-paul-4", ward4.GetProperty("key").GetString());
        Assert.Equal("/st-paul/wards/4", ward4.GetProperty("statsUrl").GetString());
        Assert.Equal(JsonValueKind.Null, ward4.GetProperty("contactUrl").ValueKind);
    }

    [Fact]
    public async Task All_HasBothCities_WithKeysUniqueAcrossThem()
    {
        var features = await FeaturesAsync("/api/wards?city=all");

        Assert.Equal(20, features.Count);
        Assert.Equal(20, features.Select(f => f.GetProperty("key").GetString()).Distinct().Count());
        Assert.Equal(2, features.Count(f => f.GetProperty("ward").GetInt32() == 1));
    }
}
