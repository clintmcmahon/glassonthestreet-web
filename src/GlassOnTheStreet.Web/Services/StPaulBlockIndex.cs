using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace GlassOnTheStreet.Web.Services;

/// <param name="Method">"block", "block-any-direction" or "intersection": how the label was matched.</param>
public record StPaulPlace(decimal Lat, decimal Lng, byte? Ward, string Method);

public interface IStPaulBlockIndex
{
    /// <summary>Where a St. Paul feed block label sits, or null when it can't be placed with confidence.</summary>
    StPaulPlace? Locate(string? block);

    /// <summary>
    /// The block an address is on, from a geocoder's house number and street ("452", "Randolph Avenue" or
    /// "East 7th Street"): the same midpoint the city's own rows on that block get. Null when the block is unknown.
    /// </summary>
    StPaulPlace? LocateAddress(int houseNumber, string street);

    /// <summary>
    /// The nearest block midpoint to a point, on the named street when one is given, within <paramref name="maxMeters"/>.
    /// For a resident report whose address came back without a house number.
    /// </summary>
    StPaulPlace? Nearest(decimal lat, decimal lng, string? street, double maxMeters);

    /// <summary>The date the address points were read from the city (ISO date).</summary>
    string RetrievedOn { get; }
}

/// <summary>
/// Places St. Paul crime feed rows, which carry a block label but no coordinates, using the city's own address
/// points (Data/stpaul-blocks.json, built by tools/build_stpaul_blocks.py). A block label lands on the midpoint of
/// that block's addresses, the way MPD places its rows; an intersection lands between the nearest corner addresses
/// of its two streets. Anything that doesn't match cleanly stays unplaced rather than guessed.
///
/// The feed has used several spellings over the years, all handled here:
///   "4XX RANDOLPH AVE"        hundred-block (current)
///   "130X UNIVERSITY AV W"    ten-block, abbreviated type (older rows)
///   "50X 7 ST E"              numbered street without its ordinal
///   "21XX OLDHUDSON RD"       spaces dropped from multi-word names
///   "SNELLING AVE N AND UNIVERSITY", "GRAND AV  &amp; VICTORIA"   intersections
/// Measured against every feed row since 2019: about 88% match a block and another 9% an intersection.
/// </summary>
public partial class StPaulBlockIndex : IStPaulBlockIndex
{
    /// <summary>Two corner addresses further apart than this aren't the same intersection.</summary>
    private const double MaxIntersectionMeters = 200;

    // Meters per degree at St. Paul's latitude (44.95 N); plenty for comparing distances inside one city.
    private const double MetersPerDegreeLng = 78_800;
    private const double MetersPerDegreeLat = 110_540;

    private static readonly Dictionary<string, string> Abbreviations = new()
    {
        ["AV"] = "AVE", ["AVENUE"] = "AVE", ["STREET"] = "ST",
        ["ROAD"] = "RD", ["DRIVE"] = "DR", ["PLACE"] = "PL",
        ["LANE"] = "LN", ["LA"] = "LN", ["COURT"] = "CT",
        ["CIRCL"] = "CIR", ["CIRCLE"] = "CIR", ["CR"] = "CIR",
        ["PARKWAY"] = "PKWY", ["PA"] = "PKWY", ["BOULEVARD"] = "BLVD", ["BD"] = "BLVD",
        ["TERRACE"] = "TER", ["LANDING"] = "LNDG", ["HEIGHTS"] = "HTS",
        ["MOUNT"] = "MT", ["FW"] = "FWY", ["HW"] = "HWY"
    };

    private static readonly string[] StreetTypes = ["AVE", "ST", "RD", "BLVD", "PKWY", "DR", "PL", "LN", "CT", "CIR", "WAY", "TER", "LNDG"];

    private sealed class BlockEntry
    {
        public required int Hundred { get; init; }
        public required string Street { get; init; }
        public int Points { get; set; }
        public double Lng { get; set; }
        public double Lat { get; set; }
        public byte? Ward { get; set; }
        public int WardPoints { get; set; }
        public List<(double Lng, double Lat)> Ends { get; } = [];
    }

    private readonly Dictionary<(int Hundred, string Street), BlockEntry> blocks = new();
    private readonly Dictionary<(int Hundred, string Street), List<BlockEntry>> byBaseStreet = new();
    private readonly Dictionary<string, List<BlockEntry>> byStreet = new();
    private readonly ConcurrentDictionary<string, StPaulPlace?> intersections = new();

    public StPaulBlockIndex()
        : this(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Data", "stpaul-blocks.json")))
    {
    }

    public StPaulBlockIndex(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        RetrievedOn = root.GetProperty("retrievedOn").GetString() ?? "";

        foreach (var b in root.GetProperty("blocks").EnumerateArray())
        {
            var key = (b.GetProperty("h").GetInt32(), StreetKey(b.GetProperty("s").GetString() ?? ""));
            if (key.Item2.Length == 0)
            {
                continue;
            }

            var n = b.GetProperty("n").GetInt32();
            var c = b.GetProperty("c");
            byte? ward = b.TryGetProperty("w", out var w) && w.ValueKind == JsonValueKind.Number ? (byte)w.GetInt32() : null;

            // Two city spellings can normalize to one key ("LONDIN LANE", "LONDIN LN"): merge them, weighted by size.
            if (!blocks.TryGetValue(key, out var entry))
            {
                entry = new BlockEntry { Hundred = key.Item1, Street = key.Item2 };
                blocks[key] = entry;
                Add(byStreet, key.Item2, entry);
                Add(byBaseStreet, (key.Item1, WithoutDirection(key.Item2)), entry);
            }

            var total = entry.Points + n;
            entry.Lng = (entry.Lng * entry.Points + c[0].GetDouble() * n) / total;
            entry.Lat = (entry.Lat * entry.Points + c[1].GetDouble() * n) / total;
            entry.Points = total;
            if (ward is not null && n > entry.WardPoints)
            {
                entry.Ward = ward;
                entry.WardPoints = n;
            }

            foreach (var end in b.GetProperty("e").EnumerateArray())
            {
                entry.Ends.Add((end[0].GetDouble(), end[1].GetDouble()));
            }
        }
    }

    public string RetrievedOn { get; }

    public int BlockCount => blocks.Count;

    public StPaulPlace? Locate(string? block)
    {
        if (string.IsNullOrWhiteSpace(block))
        {
            return null;
        }

        var label = block.Trim().ToUpperInvariant();
        if (IntersectionSplit().Split(label) is [var first, var second])
        {
            return intersections.GetOrAdd(label, _ => LocateIntersection(first, second));
        }

        if (BlockLabel().Match(label) is not { Success: true } m)
        {
            return null;
        }

        // "4XX" is 400-499, "130X" is 1300-1309: either way the hundred-block is the lower bound / 100.
        var digits = m.Groups[1].Value;
        var xs = m.Groups[2].Value.Length;
        if (digits.Length + xs > 7)
        {
            return null;
        }

        var low = (digits.Length == 0 ? 0 : long.Parse(digits, System.Globalization.CultureInfo.InvariantCulture)) * (long)Math.Pow(10, xs);
        var key = ((int)(low / 100), StreetKey(m.Groups[3].Value));

        if (blocks.TryGetValue(key, out var entry))
        {
            return Place(entry.Lng, entry.Lat, entry.Ward, "block");
        }

        // "RUTH ST" when the city has only "RUTH ST N" or only "RUTH ST S" on that block: use it if it's the only one.
        if (byBaseStreet.TryGetValue((key.Item1, WithoutDirection(key.Item2)), out var candidates) && candidates.Count == 1)
        {
            var only = candidates[0];
            return Place(only.Lng, only.Lat, only.Ward, "block-any-direction");
        }

        return null;
    }

    public StPaulPlace? LocateAddress(int houseNumber, string street)
    {
        if (houseNumber < 0)
        {
            return null;
        }

        foreach (var key in GeocoderStreetKeys(street))
        {
            if (blocks.TryGetValue((houseNumber / 100, key), out var entry))
            {
                return Place(entry.Lng, entry.Lat, entry.Ward, "block");
            }
        }

        foreach (var key in GeocoderStreetKeys(street))
        {
            if (byBaseStreet.TryGetValue((houseNumber / 100, WithoutDirection(key)), out var candidates) && candidates.Count == 1)
            {
                return Place(candidates[0].Lng, candidates[0].Lat, candidates[0].Ward, "block-any-direction");
            }
        }

        return null;
    }

    public StPaulPlace? Nearest(decimal lat, decimal lng, string? street, double maxMeters)
    {
        var point = ((double)lng, (double)lat);
        IEnumerable<BlockEntry> candidates = blocks.Values;
        if (!string.IsNullOrWhiteSpace(street))
        {
            // Every direction of the street ("RUTH ST N" and "RUTH ST S"): the point itself says which side it's on.
            var baseStreet = GeocoderStreetKeys(street).Select(WithoutDirection)
                .FirstOrDefault(b => byStreet.Keys.Any(k => WithoutDirection(k) == b));
            if (baseStreet is null)
            {
                return null;
            }

            candidates = byStreet.Where(kv => WithoutDirection(kv.Key) == baseStreet).SelectMany(kv => kv.Value);
        }

        var best = candidates.Select(b => (Block: b, Meters: Meters(point, (b.Lng, b.Lat)))).MinBy(b => b.Meters);
        return best.Block is not null && best.Meters <= maxMeters ? Place(best.Block.Lng, best.Block.Lat, best.Block.Ward, "nearest-block") : null;
    }

    /// <summary>
    /// A geocoder's street name as index keys to try, best first. OpenStreetMap writes "East 7th Street" and
    /// "Randolph Avenue" where the city writes "7TH ST E": spelled-out directions are abbreviated and a leading
    /// direction is also tried at the end. Only for geocoder input: the city's own names include "NORTH PARK DR"
    /// and "EAST SHORE DR", which moving the word would break.
    /// </summary>
    private static IEnumerable<string> GeocoderStreetKeys(string street)
    {
        var tokens = street.ToUpperInvariant().Replace('.', ' ').Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        var seen = new HashSet<string>();
        var plain = StreetKey(string.Join(' ', tokens));
        if (seen.Add(plain))
        {
            yield return plain;
        }

        var abbreviated = tokens.Select((t, i) => i == 0 || i == tokens.Count - 1 ? Directions.GetValueOrDefault(t, t) : t).ToList();
        if (abbreviated.Count > 1 && abbreviated[0] is "N" or "S" or "E" or "W")
        {
            abbreviated = [.. abbreviated.Skip(1), abbreviated[0]];
        }

        var moved = StreetKey(string.Join(' ', abbreviated));
        if (seen.Add(moved))
        {
            yield return moved;
        }
    }

    private static readonly Dictionary<string, string> Directions = new()
    {
        ["NORTH"] = "N", ["SOUTH"] = "S", ["EAST"] = "E", ["WEST"] = "W", ["N"] = "N", ["S"] = "S", ["E"] = "E", ["W"] = "W"
    };

    private StPaulPlace? LocateIntersection(string first, string second)
    {
        var a = StreetsMatching(first);
        var b = StreetsMatching(second);
        double best = double.MaxValue;
        (double Lng, double Lat) pa = default, pb = default;
        byte? ward = null;

        foreach (var sa in a)
        {
            foreach (var sb in b)
            {
                if (sa == sb)
                {
                    continue;
                }

                foreach (var ba in byStreet[sa])
                {
                    foreach (var bb in byStreet[sb])
                    {
                        foreach (var ea in ba.Ends)
                        {
                            foreach (var eb in bb.Ends)
                            {
                                var d = Meters(ea, eb);
                                if (d < best)
                                {
                                    (best, pa, pb, ward) = (d, ea, eb, ba.Ward ?? bb.Ward);
                                }
                            }
                        }
                    }
                }
            }
        }

        return best <= MaxIntersectionMeters ? Place((pa.Lng + pb.Lng) / 2, (pa.Lat + pb.Lat) / 2, ward, "intersection") : null;
    }

    /// <summary>The exact street if the city has it; otherwise every street it starts ("UNIVERSITY" for "UNIVERSITYAVEW").</summary>
    private List<string> StreetsMatching(string part)
    {
        var key = StreetKey(part);
        if (key.Length == 0)
        {
            return [];
        }

        if (byStreet.ContainsKey(key))
        {
            return [key];
        }

        return key.Length < 3 ? [] : byStreet.Keys.Where(s => s.StartsWith(key, StringComparison.Ordinal)).ToList();
    }

    /// <summary>
    /// A street reduced to a comparable key: upper case, types abbreviated one way, numbered streets with their
    /// ordinal, then every space and punctuation mark removed (the feed writes "OLDHUDSON" for "OLD HUDSON").
    /// </summary>
    public static string StreetKey(string street)
    {
        var sb = new StringBuilder();
        foreach (var raw in street.ToUpperInvariant().Replace('.', ' ').Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var token = Abbreviations.GetValueOrDefault(raw, raw);
            sb.Append(Ordinal(token));
        }

        return NonAlphanumeric().Replace(sb.ToString(), "");
    }

    private static string Ordinal(string token)
    {
        if (token.Length == 0 || token.Length > 4 || !token.All(char.IsAsciiDigit))
        {
            return token;
        }

        var n = int.Parse(token, System.Globalization.CultureInfo.InvariantCulture);
        var suffix = n % 100 is >= 11 and <= 13 ? "TH" : (n % 10) switch { 1 => "ST", 2 => "ND", 3 => "RD", _ => "TH" };
        return token + suffix;
    }

    /// <summary>"RUTHSTN" becomes "RUTHST"; a key that doesn't end in a street type and a direction is returned as is.</summary>
    private static string WithoutDirection(string key)
    {
        if (key.Length > 1 && key[^1] is 'N' or 'S' or 'E' or 'W')
        {
            var body = key[..^1];
            if (StreetTypes.Any(t => body.EndsWith(t, StringComparison.Ordinal) && body.Length > t.Length))
            {
                return body;
            }
        }

        return key;
    }

    private static double Meters((double Lng, double Lat) a, (double Lng, double Lat) b) =>
        Math.Sqrt(Math.Pow((a.Lng - b.Lng) * MetersPerDegreeLng, 2) + Math.Pow((a.Lat - b.Lat) * MetersPerDegreeLat, 2));

    private static StPaulPlace Place(double lng, double lat, byte? ward, string method) =>
        new(Math.Round((decimal)lat, 6), Math.Round((decimal)lng, 6), ward, method);

    private static void Add<TKey>(Dictionary<TKey, List<BlockEntry>> index, TKey key, BlockEntry entry) where TKey : notnull
    {
        if (!index.TryGetValue(key, out var list))
        {
            index[key] = list = [];
        }

        list.Add(entry);
    }

    [GeneratedRegex(@"^(\d*)(X+)\s+(.+)$")]
    private static partial Regex BlockLabel();

    [GeneratedRegex(@"\s+AND\s+|\s*&\s*")]
    private static partial Regex IntersectionSplit();

    [GeneratedRegex("[^A-Z0-9]")]
    private static partial Regex NonAlphanumeric();
}
