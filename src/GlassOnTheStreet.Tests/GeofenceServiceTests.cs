using GlassOnTheStreet.Web.Services;
using Xunit;

namespace GlassOnTheStreet.Tests;

public class GeofenceServiceTests
{
    private readonly GeofenceService _service = new();

    [Theory]
    [InlineData(44.9778, -93.2650)] // downtown Minneapolis
    [InlineData(44.9483, -93.2011)] // the river at Lake Street
    [InlineData(45.0, -93.3)]
    [InlineData(45.0502, -93.2902)] // Aldrich Ave N at 52nd, MPD's own record at the city's north edge
    [InlineData(45.0512, -93.2900)] // the northernmost point of the city
    [InlineData(44.9537, -93.0900)] // downtown St. Paul
    [InlineData(44.9600, -93.0100)] // St. Paul's east side, near the city's eastern edge
    public void IsWithinServiceArea_AcceptsMinneapolisMetroCoordinates(double lat, double lng)
    {
        Assert.True(_service.IsWithinServiceArea((decimal)lat, (decimal)lng));
    }

    [Theory]
    [InlineData(41.8781, -87.6298)] // Chicago
    [InlineData(45.0560, -92.8060)] // Stillwater, well east of St. Paul
    [InlineData(0, 0)]
    [InlineData(45.08, -93.2900)] // Brooklyn Center, north of the city
    public void IsWithinServiceArea_RejectsCoordinatesOutsideTheMetro(double lat, double lng)
    {
        Assert.False(_service.IsWithinServiceArea((decimal)lat, (decimal)lng));
    }
}
