using OrientPyx.BusinessLogic.Models;

namespace OrientPyx.BusinessLogic.Interfaces;

/// <summary>
/// Publishes a competition's live results to the online (Supabase) service. Implemented in DataAccess
/// (HTTP / PostgREST lives there, not in BusinessLogic). One instance serves one running publish session:
/// it tracks which metadata it has already uploaded so meta is sent once and only the result rows are
/// re-sent each tick.
/// </summary>
public interface IResultPublisher
{
    /// <summary>
    /// Pushes one snapshot to the service for the given competition slug, using the app-level connection
    /// settings. On the first call for a slug it also uploads the competition + day metadata and the
    /// published day's group metadata; later calls upload only the result rows (unless
    /// <see cref="ResetMetadata"/> was called). Throws <see cref="PublishException"/> on a transport / server
    /// error — classified so the caller can surface a plain-language reason in the publish log. A failed call
    /// also forgets the metadata it had recorded, so the next successful call re-sends it.
    /// </summary>
    Task PublishAsync(
        OnlinePublishSettings publish,
        OnlineApiSettings api,
        OnlineResultsSnapshot snapshot,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Forgets which metadata has been uploaded, so the next <see cref="PublishAsync"/> re-sends the
    /// competition / day / group metadata. Call after the publish options change (title, slug, day…).
    /// </summary>
    void ResetMetadata();

    /// <summary>
    /// True once the service rejected the relay-teams table (§11.1, <c>relay_teams</c> — missing on a project set
    /// up for the older frontend). Teams are then no longer sent until <see cref="ResetMetadata"/>; personal
    /// results keep publishing normally.
    /// </summary>
    bool TeamsUnsupported { get; }

    /// <summary>
    /// True once the service rejected the <c>results.extra</c> column (extra result columns — plugin columns and
    /// additional fields; missing on a project set up before it). Result rows are then sent without it until
    /// <see cref="ResetMetadata"/>; everything else keeps publishing normally.
    /// </summary>
    bool ExtraUnsupported { get; }

    /// <summary>
    /// True once the service rejected the <c>results.score</c> column («Бали» of a scored format; missing on a project
    /// set up before it). Result rows are then sent without it until <see cref="ResetMetadata"/>; «Очки» and
    /// everything else keep publishing normally.
    /// </summary>
    bool ScoreUnsupported { get; }

    /// <summary>
    /// True once the service rejected the <c>team_standings</c> table (the overall team standings; missing on a project set
    /// up before it). Standings are then no longer sent — nor offered to the site in <c>display_config</c> — until
    /// <see cref="ResetMetadata"/>; everything else keeps publishing normally.
    /// </summary>
    bool StandingsUnsupported { get; }

    /// <summary>
    /// Deletes everything published for the competition <paramref name="slug"/> (result rows, groups and days)
    /// from the online service and forgets the uploaded metadata, so the next <see cref="PublishAsync"/> calls
    /// rebuild it from scratch. Throws <see cref="PublishException"/> on a transport / server error.
    /// </summary>
    Task ClearEventAsync(OnlineApiSettings api, string slug, CancellationToken cancellationToken = default);
}
