using GlassOnTheStreet.Web.Models;

namespace GlassOnTheStreet.Web.Services;

/// <param name="Method">
/// How the anchor was found: Minneapolis "mpd-block", "osm-midpoint"; St. Paul "stp-block", "stp-nearest-on-street",
/// "stp-nearest"; either city "coarse-grid".
/// </param>
public record BlockAnchor(decimal Lat, decimal Lng, string Method);

public interface IBlockAnchorService
{
    /// <summary>
    /// Snaps a point to the same anchor MPD uses for its own records: the
    /// midpoint of the block. The point given here is never stored; only
    /// the returned anchor is.
    /// </summary>
    Task<BlockAnchor> SnapAsync(decimal lat, decimal lng, CancellationToken cancellationToken = default);

    /// <summary>
    /// The same for a point in <paramref name="city"/>. St. Paul publishes no coordinates of its own, so its anchor is
    /// the block midpoint from the city's address points, the same one St. Paul's imported rows get.
    /// </summary>
    Task<BlockAnchor> SnapAsync(decimal lat, decimal lng, City city, CancellationToken cancellationToken = default);
}
