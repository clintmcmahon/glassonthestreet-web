namespace GlassOnTheStreet.Web.Services;

/// <summary>The St. Paul counterpart of <see cref="IMpdIncidentImportService"/>; same contract, St. Paul's feed and rows.</summary>
public interface IStPaulIncidentImportService
{
    /// <summary>Imports every St. Paul offense in the Central Time date range (inclusive) not already on file. Idempotent.</summary>
    Task<OfficialImportResult> ImportRangeAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken = default);

    /// <summary>Makes each month in the range match the feed: late-posted rows added, revised rows updated, withdrawn rows removed.</summary>
    Task<ReconcileResult> ReconcileMonthsAsync(DateOnly firstMonth, DateOnly lastMonth, CancellationToken cancellationToken = default);

    /// <summary>When the city last republished the feed (dataLastEditDate, UTC), or null if the layer doesn't say.</summary>
    Task<DateTime?> GetFeedLastEditedAsync(CancellationToken cancellationToken = default);

    bool IsRunning { get; }
}
