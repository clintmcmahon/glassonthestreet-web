using GlassOnTheStreet.Web.Infrastructure;
using GlassOnTheStreet.Web.Models;
using GlassOnTheStreet.Web.Services;
using Microsoft.AspNetCore.Mvc;

namespace GlassOnTheStreet.Web.Controllers.Api;

/// <summary>
/// Council wards: official boundaries joined with each ward's council member. <c>city</c> is "minneapolis" (the
/// default, its 13 wards), "st-paul" (its 7) or "all". Ward numbers repeat across the two cities, so each feature
/// carries its city's slug and a <c>key</c> ("st-paul-1") that is unique across both.
/// </summary>
[ApiController]
[Route("api/wards")]
public class WardsApiController(IWardService wards, IStPaulWards stPaulWards) : ControllerBase
{
    [HttpGet]
    // Client caching keys on the full URL, so each city's response is cached apart. (VaryByQueryKeys would need the
    // response-caching middleware, which the site doesn't run.)
    [ResponseCache(Duration = 86400, Location = ResponseCacheLocation.Client)]
    public IActionResult Get([FromQuery] string? city)
    {
        var all = string.Equals(city, "all", StringComparison.OrdinalIgnoreCase);
        var cities = all ? CityInfo.All : [CityInfo.Parse(city)];

        var features = new List<object>();
        if (cities.Any(c => c.City == City.Minneapolis))
        {
            features.AddRange(wards.All.Select(w => Feature(w.Geometry, new
            {
                ward = w.Ward, city = CityInfo.Minneapolis.Slug, key = $"{CityInfo.Minneapolis.Slug}-{w.Ward}",
                name = w.Name, title = w.Title, phone = w.Phone,
                pageUrl = w.PageUrl, contactUrl = (string?)w.ContactUrl, statsUrl = w.StatsUrl,
                labelLng = w.LabelLng, labelLat = w.LabelLat
            })));
        }

        if (cities.Any(c => c.City == City.StPaul))
        {
            // St. Paul's ward pages carry their own contact section, so there is no separate contact form.
            features.AddRange(stPaulWards.All.Select(w => Feature(w.Geometry, new
            {
                ward = w.Ward, city = CityInfo.StPaul.Slug, key = $"{CityInfo.StPaul.Slug}-{w.Ward}",
                name = w.Name, title = w.Title, phone = w.Phone,
                pageUrl = w.PageUrl, contactUrl = (string?)null, statsUrl = w.StatsUrl,
                labelLng = w.LabelLng, labelLat = w.LabelLat
            })));
        }

        return Ok(new
        {
            type = "FeatureCollection",
            meta = new
            {
                // The top level describes the first city asked for, as before St. Paul; "cities" has each one's.
                source = cities[0].City == City.StPaul ? stPaulWards.Source : wards.Source,
                retrievedOn = cities[0].City == City.StPaul ? stPaulWards.RetrievedOn : wards.RetrievedOn,
                cities = cities.ToDictionary(c => c.Slug, c => c.City == City.StPaul
                    ? new { name = c.Name, council = "Saint Paul City Council", source = stPaulWards.Source, retrievedOn = stPaulWards.RetrievedOn }
                    : new { name = c.Name, council = "Minneapolis City Council", source = wards.Source, retrievedOn = wards.RetrievedOn })
            },
            features
        });
    }

    private static object Feature(System.Text.Json.JsonElement geometry, object properties) =>
        new { type = "Feature", geometry, properties };
}
