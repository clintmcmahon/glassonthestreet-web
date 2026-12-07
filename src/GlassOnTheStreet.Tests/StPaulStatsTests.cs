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
        Assert.All(districts, d =>
        {
            Assert.Equal(JsonValueKind.Null, d.GetProperty("url").ValueKind);
            Assert.Equal(JsonValueKind.Null, d.GetProperty("ratePerThousand").ValueKind);
        });
        Assert.Equal(["Ward 2", "Ward 6"], json.GetProperty("wards").EnumerateArray().Select(w => w.GetProperty("name").GetString()));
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
        Assert.Equal(JsonValueKind.Null, district.GetProperty("url").ValueKind);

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
        Assert.DoesNotContain("id=\"chart-map\"", html);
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
        Assert.Contains("<td>West Seventh</td>", html);
        Assert.Contains("Saint Paul Police Department, via City of Saint Paul open data", html);
        Assert.DoesNotContain("id=\"chart-map\"", html);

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
