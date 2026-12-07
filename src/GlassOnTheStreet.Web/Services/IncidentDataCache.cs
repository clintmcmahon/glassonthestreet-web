using GlassOnTheStreet.Web.Data;
using GlassOnTheStreet.Web.Infrastructure;
using GlassOnTheStreet.Web.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace GlassOnTheStreet.Web.Services;

/// <summary>One MPD offense row, trimmed to what the statistics need.</summary>
/// <param name="Group">Index into <see cref="CrimeGroups.All"/>.</param>
/// <param name="AddressIndex">Position in <see cref="IncidentDataset.AddressTable"/> (0 when unknown).</param>
public readonly record struct IncidentRow(
    int Id, DateOnly Date, byte Hour, byte Group, short Count, string? Neighborhood, byte Ward, float Lat, float Lng,
    int AddressIndex = 0);

public sealed record IncidentDataset(
    IncidentRow[] Rows,
    DateOnly Through,
    IReadOnlyDictionary<string, string> NeighborhoodBySlug,
    IReadOnlyList<string> NeighborhoodNames,
    IReadOnlyList<int> Wards,
    IReadOnlyList<string>? AddressTable = null,
    DateOnly? LatestRecord = null)
{
    /// <summary>MPD's block-range address for a row, e.g. "0048XX 13TH AVE S"; empty when unknown.</summary>
    public string AddressAt(int index) =>
        AddressTable is { } table && index > 0 && index < table.Count ? table[index] : "";
}

/// <summary>
/// One city's whole crime feed (about 400k small rows for Minneapolis) held in memory so every
/// filter, ranking and nearby lookup is computed without going back to SQL.
/// The feed syncs daily, so a half hour of staleness is invisible.
///
/// Each city is its own dataset with its own "through" date: the cities publish on their own
/// schedules, and their ward numbers and neighborhood names would collide in one. The
/// parameterless <see cref="GetAsync(CancellationToken)"/> is Minneapolis, which every statistics
/// page uses; only the map reads St. Paul so far.
/// </summary>
public class IncidentDataCache(GlassOnTheStreetContext db, IMemoryCache cache)
{
    public const int FirstYear = 2019;

    /// <summary>
    /// The last date the site reports: the newest record, never later than today. MPD posts records days
    /// after the fact, so the newest days can be incomplete; pages say which date the data runs through.
    /// </summary>
    public static DateOnly DataThrough(DateOnly latestRecord, DateOnly today) =>
        latestRecord > today ? today : latestRecord;

    /// <summary>Rows MPD couldn't place arrive as 0,0 (older imports stored that as is). They count in every total but have no point.</summary>
    public static bool IsUnplaced(decimal? lat, decimal? lng) => lat is null || lng is null || (lat == 0 && lng == 0);

    private static string CacheKey(City city) => city == City.Minneapolis ? "incident-dataset" : $"incident-dataset-{city}";
    private static readonly TimeSpan CacheDuration = TimeSpan.FromMinutes(30);

    // One load at a time: when the cache expires under load, every waiting request would otherwise
    // read the whole table (about 400k rows) at once. The rest wait, then take the fresh copy.
    private static readonly SemaphoreSlim LoadLock = new(1, 1);

    /// <summary>Minneapolis.</summary>
    public virtual Task<IncidentDataset> GetAsync(CancellationToken cancellationToken = default) =>
        LoadCachedAsync(City.Minneapolis, cancellationToken);

    /// <summary>One city's dataset. Minneapolis goes through <see cref="GetAsync(CancellationToken)"/>, so a test double that overrides it covers both.</summary>
    public virtual Task<IncidentDataset> GetAsync(City city, CancellationToken cancellationToken = default) =>
        city == City.Minneapolis ? GetAsync(cancellationToken) : LoadCachedAsync(city, cancellationToken);

    private async Task<IncidentDataset> LoadCachedAsync(City city, CancellationToken cancellationToken)
    {
        if (cache.TryGetValue(CacheKey(city), out IncidentDataset? cached) && cached is not null)
        {
            return cached;
        }

        await LoadLock.WaitAsync(cancellationToken);
        try
        {
            if (cache.TryGetValue(CacheKey(city), out cached) && cached is not null)
            {
                return cached;
            }

            return await LoadAsync(city, cancellationToken);
        }
        finally
        {
            LoadLock.Release();
        }
    }

    private async Task<IncidentDataset> LoadAsync(City city, CancellationToken cancellationToken)
    {
        var loaded = await db.MpdIncidents
            .Where(i => i.City == city && i.OccurredDate >= new DateOnly(FirstYear, 1, 1))
            .Select(i => new { i.Id, i.OccurredDate, i.OccurredHour, i.GroupKey, i.CrimeCount, i.Neighborhood, i.Ward, i.Lat, i.Lng, i.Address })
            .ToListAsync(cancellationToken);

        // About 11k distinct block addresses across ~400k rows: keep each once, point rows at it.
        var addressTable = new List<string> { "" };
        var addressIndex = new Dictionary<string, int>();

        var rows = new IncidentRow[loaded.Count];
        for (var i = 0; i < loaded.Count; i++)
        {
            var r = loaded[i];
            var address = 0;
            if (!string.IsNullOrEmpty(r.Address) && !addressIndex.TryGetValue(r.Address, out address))
            {
                address = addressTable.Count;
                addressTable.Add(r.Address);
                addressIndex[r.Address] = address;
            }

            rows[i] = new IncidentRow(
                r.Id, r.OccurredDate, r.OccurredHour, (byte)CrimeGroups.IndexOf(r.GroupKey), r.CrimeCount,
                r.Neighborhood is null ? null : string.Intern(r.Neighborhood), r.Ward ?? 0,
                IsUnplaced(r.Lat, r.Lng) ? float.NaN : (float)r.Lat!.Value, IsUnplaced(r.Lat, r.Lng) ? float.NaN : (float)r.Lng!.Value,
                address);
        }

        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, CentralTime.Zone));
        var latest = rows.Length == 0 ? today : rows.Max(r => r.Date);
        var through = DataThrough(latest, today);

        // A stray record dated after today stays out of every statistic (it stays in the database).
        rows = rows.Where(r => r.Date <= through).ToArray();

        var names = rows.Where(r => r.Neighborhood is not null).Select(r => r.Neighborhood!).Distinct()
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
        var bySlug = new Dictionary<string, string>();
        foreach (var name in names)
        {
            bySlug.TryAdd(AreaSlug.For(name), name);
        }

        var wards = rows.Where(r => r.Ward > 0).Select(r => (int)r.Ward).Distinct().OrderBy(w => w).ToList();

        var dataset = new IncidentDataset(rows, through, bySlug, names, wards, addressTable, latest);
        cache.Set(CacheKey(city), dataset, CacheDuration);
        return dataset;
    }
}
