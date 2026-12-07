namespace GlassOnTheStreet.Web.Services;

public class GeofenceService : IGeofenceService
{
    // Generous bounding box covering Minneapolis, St. Paul and their immediate
    // inner-ring suburbs. Intentionally coarse (a box, not a precise city
    // boundary): it screens imports and is the cheap first check on a
    // submission, while CityLocator decides which city, if either, a resident
    // report is in. Minneapolis's north edge reaches about 45.0513 (MPD records
    // sit at 45.0502 on Aldrich Ave N), so the box extends past 45.05; St. Paul's
    // east edge is about -93.004, so it extends to -92.98.
    private const decimal MinLat = 44.85m;
    private const decimal MaxLat = 45.07m;
    private const decimal MinLng = -93.40m;
    private const decimal MaxLng = -92.98m;

    public bool IsWithinServiceArea(decimal lat, decimal lng)
    {
        return lat >= MinLat && lat <= MaxLat && lng >= MinLng && lng <= MaxLng;
    }
}
