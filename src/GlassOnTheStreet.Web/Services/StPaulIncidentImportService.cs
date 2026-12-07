using System.Text.Json;
using GlassOnTheStreet.Web.Data;
using GlassOnTheStreet.Web.Infrastructure;
using GlassOnTheStreet.Web.Models;
using Microsoft.EntityFrameworkCore;

namespace GlassOnTheStreet.Web.Services;

/// <summary>
/// Imports St. Paul Police Department's crime feed (City of Saint Paul "Crime_Incident_Report_-_Dataset") into
/// <see cref="MpdIncident"/> rows with <see cref="City.StPaul"/>. Same shape as <see cref="MpdIncidentImportService"/>:
/// an additive, deduplicated import saved page by page, and a monthly reconcile that compares the feed's own
/// statistics with the database and re-syncs any month that differs. Every query here is scoped to St. Paul, and the
/// MPD importer's are scoped to Minneapolis, so neither can mistake the other city's rows for withdrawn ones.
///
/// Police activity that isn't a reported offense (proactive visits, community events) is filtered out in the feed
/// query itself; see <see cref="CrimeGroups.StPaulOffenseFilter"/>.
/// </summary>
public class StPaulIncidentImportService(
    HttpClient httpClient,
    GlassOnTheStreetContext db,
    IStPaulBlockIndex blocks,
    ILogger<StPaulIncidentImportService> logger) : IStPaulIncidentImportService
{
    private const int PageSize = 1000;

    // About 25k rows a year once police activity is filtered out; a ceiling against a runaway loop.
    private const int MaxPages = 200;

    private const double MaxDeleteShare = 0.05;

    private const int MinDeleteAllowance = 25;

    private static readonly SemaphoreSlim ImportLock = new(1, 1);

    public bool IsRunning => ImportLock.CurrentCount == 0;

    private IQueryable<MpdIncident> StPaul => db.MpdIncidents.Where(i => i.City == City.StPaul);

    public async Task<OfficialImportResult> ImportRangeAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
    {
        await ImportLock.WaitAsync(cancellationToken);
        try
        {
            return await ImportCoreAsync(from, to, cancellationToken);
        }
        finally
        {
            ImportLock.Release();
        }
    }

    private async Task<OfficialImportResult> ImportCoreAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        var where = WhereForRange(from, to);

        // A one-day pad: the stored date is Central, the feed's cutoffs are UTC.
        var existing = await StPaul
            .Where(i => i.OccurredDate >= from.AddDays(-1) && i.OccurredDate <= to.AddDays(1))
            .Select(i => i.ExternalKey)
            .ToHashSetAsync(StringComparer.OrdinalIgnoreCase, cancellationToken);

        var fetched = 0;
        var imported = 0;
        var skippedDuplicate = 0;
        var skippedInvalid = 0;
        var unplaced = 0;
        var occurrences = new Dictionary<string, int>();

        for (var page = 0; page < MaxPages; page++)
        {
            var doc = await ArcGisPageFetcher.GetPageAsync(httpClient, RowsUrl(where, page), logger, cancellationToken)
                ?? throw new InvalidOperationException($"St. Paul crime feed returned no readable page at offset {page * PageSize}.");

            var pageCount = 0;
            var batch = new List<MpdIncident>();
            foreach (var feature in doc.GetProperty("features").EnumerateArray())
            {
                pageCount++;
                fetched++;

                if (!feature.TryGetProperty("attributes", out var attrs) || StPaulIncidentMapper.FromAttributes(attrs, blocks) is not { } incident)
                {
                    skippedInvalid++;
                    continue;
                }

                incident.ExternalKey = MpdIncidentImportService.UniqueKey(incident.ExternalKey, occurrences);
                if (!existing.Add(incident.ExternalKey))
                {
                    skippedDuplicate++;
                    continue;
                }

                if (incident.Lat is null)
                {
                    unplaced++;
                }

                batch.Add(incident);
            }

            if (batch.Count > 0)
            {
                // A row the city re-dated into this range can already be on file under its old date.
                var keys = batch.Select(i => i.ExternalKey).ToList();
                var onFile = (await StPaul.Where(i => keys.Contains(i.ExternalKey)).Select(i => i.ExternalKey).ToListAsync(cancellationToken))
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                skippedDuplicate += batch.RemoveAll(i => onFile.Contains(i.ExternalKey));
            }

            if (batch.Count > 0)
            {
                db.MpdIncidents.AddRange(batch);
                await db.SaveChangesAsync(cancellationToken);
                imported += batch.Count;
                db.ChangeTracker.Clear();
            }

            if (pageCount < PageSize)
            {
                break;
            }
        }

        logger.LogInformation(
            "St. Paul crime feed {From} to {To}: fetched {Fetched}, imported {Imported} ({Unplaced} without a block match), skipped {SkippedDuplicate} duplicate / {SkippedInvalid} invalid",
            from, to, fetched, imported, unplaced, skippedDuplicate, skippedInvalid);

        return new OfficialImportResult(fetched, imported, skippedDuplicate, skippedInvalid);
    }

    public async Task<DateTime?> GetFeedLastEditedAsync(CancellationToken cancellationToken = default)
    {
        using var response = await httpClient.GetAsync("?f=json", cancellationToken);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        return MpdIncidentImportService.FeedLastEdited(await JsonSerializer.DeserializeAsync<JsonElement>(stream, cancellationToken: cancellationToken));
    }

    public static string WhereForRange(DateOnly from, DateOnly to)
    {
        var startUtc = TimeZoneInfo.ConvertTimeToUtc(from.ToDateTime(TimeOnly.MinValue), CentralTime.Zone);
        var endUtc = TimeZoneInfo.ConvertTimeToUtc(to.AddDays(1).ToDateTime(TimeOnly.MinValue), CentralTime.Zone);
        return $"DATE >= TIMESTAMP '{startUtc:yyyy-MM-dd HH:mm:ss}' AND DATE < TIMESTAMP '{endUtc:yyyy-MM-dd HH:mm:ss}' " +
               $"AND CASE_NUMBER IS NOT NULL AND {CrimeGroups.StPaulOffenseFilter}";
    }

    private static string RowsUrl(string where, int page) =>
        "query" +
        $"?where={Uri.EscapeDataString(where)}" +
        $"&outFields={StPaulIncidentMapper.Fields}" +
        "&returnGeometry=false" +
        "&orderByFields=DATE%20ASC,ObjectId%20ASC" +
        $"&resultOffset={page * PageSize}" +
        $"&resultRecordCount={PageSize}" +
        "&f=json";

    // ---------------------------------------------------------------- reconcile

    public async Task<ReconcileResult> ReconcileMonthsAsync(DateOnly firstMonth, DateOnly lastMonth, CancellationToken cancellationToken = default)
    {
        await ImportLock.WaitAsync(cancellationToken);
        try
        {
            int checkedMonths = 0, changed = 0, inserted = 0, updated = 0, deleted = 0, skipped = 0;
            for (var month = new DateOnly(firstMonth.Year, firstMonth.Month, 1); month <= lastMonth; month = month.AddMonths(1))
            {
                var end = month.AddMonths(1).AddDays(-1);
                var source = await SourceFingerprintAsync(month, end, cancellationToken);
                var ours = await StoredFingerprintAsync(month, end, cancellationToken);
                checkedMonths++;
                if (source.Count == ours.Count && source.All(kv => ours.TryGetValue(kv.Key, out var n) && n == kv.Value))
                {
                    continue;
                }

                var result = await ReconcileRangeAsync(month, end, cancellationToken);
                changed++;
                inserted += result.Inserted;
                updated += result.Updated;
                deleted += result.Deleted;
                skipped += result.DeletesSkipped;
                logger.LogWarning(
                    "Reconciled St. Paul {Month:yyyy-MM}: feed had {SourceRows} rows, database had {OurRows}; added {Inserted}, updated {Updated}, removed {Deleted}, kept {Skipped}",
                    month, source.GetValueOrDefault("t:"), ours.GetValueOrDefault("t:"), result.Inserted, result.Updated, result.Deleted, result.DeletesSkipped);
            }

            return new ReconcileResult(checkedMonths, changed, inserted, updated, deleted, skipped);
        }
        finally
        {
            ImportLock.Release();
        }
    }

    /// <summary>
    /// A month's row count in total, by offense and by district, from the feed's own statistics. Every row counts
    /// once (St. Paul publishes one row per case), so rows are the whole story. Labels go through the same functions
    /// the mapper uses to store them, so equal data gives equal fingerprints.
    /// </summary>
    private async Task<Dictionary<string, int>> SourceFingerprintAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        var fingerprint = new Dictionary<string, int>();
        foreach (var (prefix, fields) in new[] { ("o", "CODE,INCIDENT_TYPE,INCIDENT"), ("n", "NEIGHBORHOOD_NAME") })
        {
            var url = "query" +
                      $"?where={Uri.EscapeDataString(WhereForRange(from, to))}" +
                      "&outStatistics=" + Uri.EscapeDataString("""[{"statisticType":"count","onStatisticField":"ObjectId","outStatisticFieldName":"n"}]""") +
                      $"&groupByFieldsForStatistics={fields}" +
                      "&f=json";
            var doc = await ArcGisPageFetcher.GetPageAsync(httpClient, url, logger, cancellationToken)
                ?? throw new InvalidOperationException($"St. Paul crime feed returned no statistics for {from:yyyy-MM}.");

            var total = 0;
            foreach (var feature in doc.GetProperty("features").EnumerateArray())
            {
                var attrs = feature.GetProperty("attributes");
                var rows = attrs.TryGetProperty("n", out var n) && n.ValueKind == JsonValueKind.Number ? n.GetInt32() : 0;
                var label = prefix == "o"
                    ? StPaulIncidentMapper.OffenseLabel(attrs, StPaulIncidentMapper.Long(attrs, "CODE") ?? 0)
                    : StPaulIncidentMapper.District(StPaulIncidentMapper.Text(attrs, "NEIGHBORHOOD_NAME")) ?? "";
                var key = $"{prefix}:{label}";
                fingerprint[key] = fingerprint.GetValueOrDefault(key) + rows;
                total += rows;
            }

            fingerprint["t:"] = total;
        }

        return fingerprint;
    }

    private async Task<Dictionary<string, int>> StoredFingerprintAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        var range = StPaul.AsNoTracking().Where(i => i.OccurredDate >= from && i.OccurredDate <= to);
        var fingerprint = new Dictionary<string, int> { ["t:"] = await range.CountAsync(cancellationToken) };

        foreach (var g in await range.GroupBy(i => i.Offense).Select(g => new { g.Key, Rows = g.Count() }).ToListAsync(cancellationToken))
        {
            fingerprint[$"o:{g.Key}"] = g.Rows;
        }

        foreach (var g in await range.GroupBy(i => i.Neighborhood).Select(g => new { g.Key, Rows = g.Count() }).ToListAsync(cancellationToken))
        {
            fingerprint[$"n:{g.Key ?? ""}"] = g.Rows;
        }

        return fingerprint;
    }

    /// <summary>Reads every feed row in the range and makes the stored St. Paul rows for it identical. Nothing changes if a page can't be read.</summary>
    private async Task<ReconcileResult> ReconcileRangeAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        var where = WhereForRange(from, to);
        var source = new Dictionary<string, MpdIncident>();
        var occurrences = new Dictionary<string, int>();

        for (var page = 0; page < MaxPages; page++)
        {
            var doc = await ArcGisPageFetcher.GetPageAsync(httpClient, RowsUrl(where, page), logger, cancellationToken)
                ?? throw new InvalidOperationException($"St. Paul crime feed returned no readable page at offset {page * PageSize}.");
            var pageCount = 0;
            foreach (var feature in doc.GetProperty("features").EnumerateArray())
            {
                pageCount++;
                if (feature.TryGetProperty("attributes", out var attrs) && StPaulIncidentMapper.FromAttributes(attrs, blocks) is { } incident)
                {
                    incident.ExternalKey = MpdIncidentImportService.UniqueKey(incident.ExternalKey, occurrences);
                    source[incident.ExternalKey] = incident;
                }
            }

            if (pageCount < PageSize)
            {
                break;
            }
        }

        var stored = await StPaul
            .Where(i => i.OccurredDate >= from.AddDays(-1) && i.OccurredDate <= to.AddDays(1))
            .ToDictionaryAsync(i => i.ExternalKey, cancellationToken);

        var unseen = source.Keys.Where(k => !stored.ContainsKey(k)).ToList();
        foreach (var chunk in unseen.Chunk(500))
        {
            foreach (var row in await StPaul.Where(i => chunk.Contains(i.ExternalKey)).ToListAsync(cancellationToken))
            {
                stored[row.ExternalKey] = row;
            }
        }

        var inserted = 0;
        var updated = 0;
        foreach (var (key, incoming) in source)
        {
            if (stored.TryGetValue(key, out var existing))
            {
                if (CopyChanges(incoming, existing))
                {
                    updated++;
                }
            }
            else
            {
                db.MpdIncidents.Add(incoming);
                inserted++;
            }
        }

        // A response that would remove a large share at once is more likely a bad read than a real cleanup.
        var gone = stored.Values.Where(i => i.OccurredDate >= from && i.OccurredDate <= to && !source.ContainsKey(i.ExternalKey)).ToList();
        var inRange = stored.Values.Count(i => i.OccurredDate >= from && i.OccurredDate <= to);
        var deleted = 0;
        var skipped = 0;
        if (gone.Count > Math.Max(MinDeleteAllowance, inRange * MaxDeleteShare))
        {
            skipped = gone.Count;
            logger.LogError("St. Paul reconcile of {From} to {To} would remove {Count} of {Total} rows; keeping them", from, to, gone.Count, inRange);
        }
        else
        {
            db.MpdIncidents.RemoveRange(gone);
            deleted = gone.Count;
        }

        await db.SaveChangesAsync(cancellationToken);
        db.ChangeTracker.Clear();
        return new ReconcileResult(1, 1, inserted, updated, deleted, skipped);
    }

    /// <summary>Copies the feed's current values onto a stored row; true if anything changed.</summary>
    private static bool CopyChanges(MpdIncident incoming, MpdIncident row)
    {
        var changed = false;
        void Set<T>(Func<MpdIncident, T> get, Action<MpdIncident, T> set)
        {
            if (!EqualityComparer<T>.Default.Equals(get(row), get(incoming)))
            {
                set(row, get(incoming));
                changed = true;
            }
        }

        Set(i => i.OccurredDate, (i, v) => i.OccurredDate = v);
        Set(i => i.OccurredHour, (i, v) => i.OccurredHour = v);
        Set(i => i.GroupKey, (i, v) => i.GroupKey = v);
        Set(i => i.IsCrime, (i, v) => i.IsCrime = v);
        Set(i => i.Offense, (i, v) => i.Offense = v);
        Set(i => i.OffenseCategory, (i, v) => i.OffenseCategory = v);
        Set(i => i.Neighborhood, (i, v) => i.Neighborhood = v);
        Set(i => i.Ward, (i, v) => i.Ward = v);
        Set(i => i.Lat, (i, v) => i.Lat = v);
        Set(i => i.Lng, (i, v) => i.Lng = v);
        Set(i => i.Address, (i, v) => i.Address = v);
        return changed;
    }
}
