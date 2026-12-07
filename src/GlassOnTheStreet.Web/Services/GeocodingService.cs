using System.Globalization;
using System.Text.Json;

namespace GlassOnTheStreet.Web.Services;

public class GeocodingService(HttpClient httpClient) : IGeocodingService
{
    // Nominatim's usage policy requires a descriptive User-Agent identifying
    // the application -- set on the named HttpClient in Program.cs.
    // Minneapolis and St. Paul, matching GeofenceService's box.
    private const string ViewBox = "-93.40,45.07,-92.98,44.85";

    public async Task<GeocodeResult?> GeocodeAsync(string query, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return null;
        }

        var url = "search" +
                   $"?q={Uri.EscapeDataString(query)}" +
                   "&format=jsonv2" +
                   "&limit=1" +
                   $"&viewbox={ViewBox}" +
                   "&bounded=1";

        using var response = await httpClient.GetAsync(url, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        var results = await JsonSerializer.DeserializeAsync<JsonElement[]>(stream, cancellationToken: cancellationToken);

        if (results is null || results.Length == 0)
        {
            return null;
        }

        var first = results[0];
        var lat = decimal.Parse(first.GetProperty("lat").GetString()!, CultureInfo.InvariantCulture);
        var lng = decimal.Parse(first.GetProperty("lon").GetString()!, CultureInfo.InvariantCulture);
        var displayName = first.GetProperty("display_name").GetString() ?? query;

        return new GeocodeResult(lat, lng, displayName);
    }

    public async Task<string?> ReverseGeocodeNeighborhoodAsync(decimal lat, decimal lng, CancellationToken cancellationToken = default)
    {
        // Called with the already block-snapped point, never the precise
        // one -- there's no reason to send a more precise coordinate to a
        // third party than we're willing to store ourselves.
        var url = "reverse" +
                   $"?lat={lat.ToString(CultureInfo.InvariantCulture)}" +
                   $"&lon={lng.ToString(CultureInfo.InvariantCulture)}" +
                   "&format=jsonv2" +
                   "&addressdetails=1" +
                   "&zoom=16";

        try
        {
            using var response = await httpClient.GetAsync(url, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            var result = await JsonSerializer.DeserializeAsync<JsonElement>(stream, cancellationToken: cancellationToken);

            if (!result.TryGetProperty("address", out var address))
            {
                return null;
            }

            foreach (var key in new[] { "neighbourhood", "suburb", "quarter", "city_district" })
            {
                if (address.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String)
                {
                    return value.GetString();
                }
            }

            return null;
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested is false)
        {
            // Best-effort -- a failed lookup should never block a submission.
            return null;
        }
    }

    public async Task<ReverseAddress?> ReverseGeocodeAddressAsync(decimal lat, decimal lng, CancellationToken cancellationToken = default)
    {
        var url = "reverse" +
                   $"?lat={lat.ToString(CultureInfo.InvariantCulture)}" +
                   $"&lon={lng.ToString(CultureInfo.InvariantCulture)}" +
                   "&format=jsonv2" +
                   "&addressdetails=1" +
                   "&zoom=18";

        try
        {
            using var response = await httpClient.GetAsync(url, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            var result = await JsonSerializer.DeserializeAsync<JsonElement>(stream, cancellationToken: cancellationToken);

            if (!result.TryGetProperty("address", out var address))
            {
                return null;
            }

            string? Read(string key) =>
                address.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

            return new ReverseAddress(Read("road"), Read("house_number"));
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested is false)
        {
            return null;
        }
    }
}
