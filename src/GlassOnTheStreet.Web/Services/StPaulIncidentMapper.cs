using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using GlassOnTheStreet.Web.Infrastructure;
using GlassOnTheStreet.Web.Models;

namespace GlassOnTheStreet.Web.Services;

/// <summary>
/// Turns one row of St. Paul's Crime_Incident_Report_-_Dataset (its attributes object) into an
/// <see cref="MpdIncident"/> with <see cref="City.StPaul"/>. The feed differs from MPD's in ways that matter here:
/// one row per case rather than per offense (so every row counts once; Count_ is always empty), legacy UCR codes
/// instead of NIBRS, its 17 district councils as neighborhoods, and no coordinates or ward, which come from the
/// block label via <see cref="IStPaulBlockIndex"/>.
/// </summary>
public static partial class StPaulIncidentMapper
{
    public const string KeyPrefix = "STP|";

    /// <summary>The feed fields the mapper reads, for the importer's outFields.</summary>
    public const string Fields = "CASE_NUMBER,DATE,CODE,INCIDENT_TYPE,INCIDENT,NEIGHBORHOOD_NAME,BLOCK";

    /// <summary>Null when the row has no case number, code or date.</summary>
    public static MpdIncident? FromAttributes(JsonElement attrs, IStPaulBlockIndex blocks)
    {
        var caseNumber = Long(attrs, "CASE_NUMBER");
        var code = Long(attrs, "CODE");
        var occurredMs = Long(attrs, "DATE");
        if (caseNumber is null || code is not { } c || c is < 0 or > int.MaxValue || occurredMs is null)
        {
            return null;
        }

        // DATE is a true UTC instant (the layer says so, and community events cluster at 7am to 7pm Central only
        // when read that way). TIME is always empty; DATE carries the time.
        var local = TimeZoneInfo.ConvertTimeFromUtc(DateTimeOffset.FromUnixTimeMilliseconds(occurredMs.Value).UtcDateTime, CentralTime.Zone);
        var group = CrimeGroups.ClassifyStPaul((int)c);
        var caseText = caseNumber.Value.ToString(CultureInfo.InvariantCulture);
        var block = Block(attrs);
        var place = blocks.Locate(block);

        return new MpdIncident
        {
            City = City.StPaul,
            ExternalKey = $"{KeyPrefix}{caseText}|{c.ToString(CultureInfo.InvariantCulture)}",
            CaseNumber = Truncate(caseText, 20),
            OccurredDate = DateOnly.FromDateTime(local),
            OccurredHour = (byte)local.Hour,
            GroupKey = group.Key,
            Offense = OffenseLabel(attrs, c),
            OffenseCategory = Text(attrs, "INCIDENT") is { } category ? Truncate(category, 80) : null,
            IsCrime = group.IsCrime,
            CrimeCount = 1,
            Neighborhood = District(Text(attrs, "NEIGHBORHOOD_NAME")),
            Ward = place?.Ward,
            Lat = place?.Lat,
            Lng = place?.Lng,
            Address = block is null ? null : Truncate(block, 100)
        };
    }

    /// <summary>The stored offense: the city's detailed INCIDENT_TYPE ("THEFT-FROM AUTO,UNDER $500"), else its category.</summary>
    public static string OffenseLabel(JsonElement attrs, long code) =>
        Truncate(Text(attrs, "INCIDENT_TYPE") ?? Text(attrs, "INCIDENT") ?? $"Code {code.ToString(CultureInfo.InvariantCulture)}", 100);

    /// <summary>"8 - Summit/University" becomes "Summit/University": the number is the city's, not part of the name.</summary>
    public static string? District(string? name) =>
        name is null ? null : DistrictNumber().Replace(name, "") is { Length: > 0 } stripped ? Truncate(stripped, 120) : null;

    /// <summary>The block label with runs of spaces collapsed ("GRAND AV  &amp; VICTORIA").</summary>
    public static string? Block(JsonElement attrs) =>
        Text(attrs, "BLOCK") is { } block ? string.Join(' ', block.Split(' ', StringSplitOptions.RemoveEmptyEntries)) : null;

    public static string? Text(JsonElement attrs, string name)
    {
        if (!attrs.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var text = value.GetString()?.Trim();
        return string.IsNullOrEmpty(text) ? null : text;
    }

    public static long? Long(JsonElement attrs, string name) =>
        attrs.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var l) ? l : null;

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];

    [GeneratedRegex(@"^\s*\d+\s*-\s*")]
    private static partial Regex DistrictNumber();
}
