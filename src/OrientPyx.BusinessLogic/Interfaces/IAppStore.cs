using OrientPyx.BusinessLogic.Entities;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.BusinessLogic.Models.Mcp;
using OrientPyx.BusinessLogic.Models.Network;

namespace OrientPyx.BusinessLogic.Interfaces;

/// <summary>
/// Abstraction over the shared application database (settings + last-session pointer).
/// Implemented in DataAccess.
/// </summary>
public interface IAppStore
{
    /// <summary>Default events path resolved by the infrastructure (./events).</summary>
    AppPaths GetDefaultPaths();

    /// <summary>Returns configured paths, or null if never set (caller applies defaults).</summary>
    Task<AppPaths?> GetPathsAsync(CancellationToken cancellationToken = default);

    Task SavePathsAsync(AppPaths paths, CancellationToken cancellationToken = default);

    /// <summary>Returns the stored UI font scale, or null if never set (caller applies default 1.0).</summary>
    Task<double?> GetFontScaleAsync(CancellationToken cancellationToken = default);

    Task SaveFontScaleAsync(double fontScale, CancellationToken cancellationToken = default);

    /// <summary>Returns the stored split-printout printer name + roll width, or null if never set.</summary>
    Task<(string PrinterName, int WidthMm)?> GetPrintSettingsAsync(CancellationToken cancellationToken = default);

    Task SavePrintSettingsAsync(string printerName, int widthMm, CancellationToken cancellationToken = default);

    /// <summary>Returns the stored A4 print target (the participant-statement printer name), or null/blank when
    /// never set.</summary>
    Task<string?> GetA4PrinterNameAsync(CancellationToken cancellationToken = default);

    Task SaveA4PrinterNameAsync(string printerName, CancellationToken cancellationToken = default);

    /// <summary>Returns the stored results-protocol settings JSON, or null/blank when never saved.</summary>
    Task<string?> GetResultProtocolJsonAsync(CancellationToken cancellationToken = default);

    Task SaveResultProtocolJsonAsync(string json, CancellationToken cancellationToken = default);

    /// <summary>Returns the app-level default participant-statement («відомість») settings JSON, or null/blank
    /// when never saved.</summary>
    Task<string?> GetStatementJsonAsync(CancellationToken cancellationToken = default);

    Task SaveStatementJsonAsync(string json, CancellationToken cancellationToken = default);

    /// <summary>Returns the app-level default summary-protocol («підсумковий залік») settings JSON, or
    /// null/blank when never saved.</summary>
    Task<string?> GetSummaryProtocolJsonAsync(CancellationToken cancellationToken = default);

    Task SaveSummaryProtocolJsonAsync(string json, CancellationToken cancellationToken = default);

    /// <summary>Returns the app-level default start-protocol settings JSON for the given kind, or null/blank
    /// when never saved.</summary>
    Task<string?> GetStartProtocolJsonAsync(StartProtocolKind kind, CancellationToken cancellationToken = default);

    Task SaveStartProtocolJsonAsync(StartProtocolKind kind, string json, CancellationToken cancellationToken = default);

    /// <summary>Returns the rank-award conditions, or null when never set (the caller applies
    /// <see cref="RankConditions.Default"/>).</summary>
    Task<RankConditions?> GetRankConditionsAsync(CancellationToken cancellationToken = default);

    Task SaveRankConditionsAsync(RankConditions conditions, CancellationToken cancellationToken = default);

    /// <summary>Returns the app-level online live-results connection settings (Supabase URL, service-role
    /// key, public frontend base URL, publish interval), applying defaults when never saved.</summary>
    Task<OnlineApiSettings> GetOnlineApiSettingsAsync(CancellationToken cancellationToken = default);

    Task SaveOnlineApiSettingsAsync(OnlineApiSettings settings, CancellationToken cancellationToken = default);

    /// <summary>Returns the stored readout format (0 = SPORTident, 1 = Sport Time), or null when never set
    /// (caller applies the default, SPORTident).</summary>
    /// <summary>The app-default CSV/Excel column mappings (JSON keyed by header-set hash); null/blank when none.</summary>
    Task<string?> GetImportMappingsJsonAsync(CancellationToken cancellationToken = default);

    Task SaveImportMappingsJsonAsync(string json, CancellationToken cancellationToken = default);

    Task<int?> GetReadoutTypeAsync(CancellationToken cancellationToken = default);

    Task SaveReadoutTypeAsync(int readoutType, CancellationToken cancellationToken = default);

    /// <summary>Whether read-out comes from a USB station, and its port; (false, "") when never set.</summary>
    Task<(bool FromStation, string PortName)> GetStationReadoutAsync(CancellationToken cancellationToken = default);

    Task SaveStationReadoutAsync(bool fromStation, string portName, CancellationToken cancellationToken = default);

    /// <summary>Returns the stored UI language culture name (e.g. "uk-UA"), or null/blank when never set
    /// (caller applies the default).</summary>
    Task<string?> GetLanguageAsync(CancellationToken cancellationToken = default);

    Task SaveLanguageAsync(string language, CancellationToken cancellationToken = default);

    /// <summary>Returns the last opened competition identifier + day number (plus the role it was open in and the host,
    /// for a station session); identifier null when none.</summary>
    Task<LastSession> GetLastSessionAsync(CancellationToken cancellationToken = default);

    Task SaveLastSessionAsync(string? identifier, int? dayNumber, CancellationToken cancellationToken = default)
        => SaveLastSessionAsync(new LastSession(identifier, dayNumber), cancellationToken);

    Task SaveLastSessionAsync(LastSession session, CancellationToken cancellationToken = default);

    // ── Network mode («Спільна робота»)

    /// <summary>The host/station settings of this machine (defaults when never saved).</summary>
    Task<NetworkSettings> GetNetworkSettingsAsync(CancellationToken cancellationToken = default);

    Task SaveNetworkSettingsAsync(NetworkSettings settings, CancellationToken cancellationToken = default);

    // ── Assistant (local MCP server)

    /// <summary>The MCP server settings of this machine (defaults — off, read only, nothing generated — when never saved).</summary>
    Task<McpSettings> GetMcpSettingsAsync(CancellationToken cancellationToken = default);

    Task SaveMcpSettingsAsync(McpSettings settings, CancellationToken cancellationToken = default);

    // ── «Онлайн-результати → Автоекспорт» (this computer's folder, files, interval and command)

    /// <summary>The auto-export settings JSON of this computer; null/blank when never saved.</summary>
    Task<string?> GetAutoExportJsonAsync(CancellationToken cancellationToken = default);

    Task SaveAutoExportJsonAsync(string json, CancellationToken cancellationToken = default);

    // ── «Файл → Резервні копії» (this computer's backup folder, switch, interval and retention)

    /// <summary>The automatic-backup settings JSON of this computer; null/blank when never saved.</summary>
    Task<string?> GetAutoBackupJsonAsync(CancellationToken cancellationToken = default);

    Task SaveAutoBackupJsonAsync(string json, CancellationToken cancellationToken = default);

    // ── «API для табло» (this computer's MeOS-style API: on/off, port, LAN, password)

    /// <summary>The API settings JSON of this computer; null/blank when never saved.</summary>
    Task<string?> GetMeosApiJsonAsync(CancellationToken cancellationToken = default);

    Task SaveMeosApiJsonAsync(string json, CancellationToken cancellationToken = default);

    // ── «Онлайн-результати → MOP» (this computer's server, options and interval)

    /// <summary>The MOP connection settings JSON of this computer; null/blank when never saved.</summary>
    Task<string?> GetMopJsonAsync(CancellationToken cancellationToken = default);

    Task SaveMopJsonAsync(string json, CancellationToken cancellationToken = default);

    /// <summary>The tokens of the stations paired with this host.</summary>
    Task<IReadOnlyList<StationToken>> GetStationTokensAsync(CancellationToken cancellationToken = default);

    /// <summary>Adds (or, for a known token, updates) a station token.</summary>
    Task SaveStationTokenAsync(StationToken token, CancellationToken cancellationToken = default);

    Task DeleteStationTokenAsync(string token, CancellationToken cancellationToken = default);

    Task DeleteAllStationTokensAsync(CancellationToken cancellationToken = default);

    // ── Sports ranks (application-level, shared across competitions)

    /// <summary>Seeds the given ranks only when the ranks table is empty (first run). A no-op otherwise.</summary>
    Task SeedRanksIfEmptyAsync(IReadOnlyList<SportRank> ranks, CancellationToken cancellationToken = default);

    /// <summary>Loads all ranks, ordered by their display order then name.</summary>
    Task<IReadOnlyList<SportRank>> GetRanksAsync(CancellationToken cancellationToken = default);

    /// <summary>Appends a new, blank rank after the last one and returns it.</summary>
    Task<SportRank> AddRankAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Saves an edited rank (name, points). A change to a name already used by another rank is ignored
    /// (the previous name is kept), keeping names unique.
    /// </summary>
    Task UpdateRankAsync(SportRank rank, CancellationToken cancellationToken = default);

    /// <summary>Removes a rank. Participants keep their stored rank text; it just stops matching a known rank.</summary>
    Task DeleteRankAsync(Guid rankId, CancellationToken cancellationToken = default);

    /// <summary>Appends <paramref name="rank"/> as-is (its name, points) after the last rank. Used when importing
    /// a competition archive; the caller guarantees the name is not taken.</summary>
    Task AppendRankAsync(SportRank rank, CancellationToken cancellationToken = default);

    // ── Points rules (application-level, shared across competitions)

    /// <summary>Seeds the given points rules only when the rules table is empty (first run). A no-op otherwise.</summary>
    Task SeedPointsRulesIfEmptyAsync(IReadOnlyList<PointsRule> rules, CancellationToken cancellationToken = default);

    /// <summary>Loads all points rules, ordered by their display order then name.</summary>
    Task<IReadOnlyList<PointsRule>> GetPointsRulesAsync(CancellationToken cancellationToken = default);

    /// <summary>Appends a new, blank points rule of the given kind after the last one and returns it.</summary>
    Task<PointsRule> AddPointsRuleAsync(PointsRuleKind kind, CancellationToken cancellationToken = default);

    /// <summary>
    /// Saves an edited points rule (name, table/formula). A change to a name already used by another rule
    /// is ignored (the previous name is kept), keeping names unique.
    /// </summary>
    Task UpdatePointsRuleAsync(PointsRule rule, CancellationToken cancellationToken = default);

    Task DeletePointsRuleAsync(Guid ruleId, CancellationToken cancellationToken = default);

    /// <summary>Appends <paramref name="rule"/> as-is (keeping its id, name, table/formula) after the last rule.
    /// Used when importing a competition archive; the caller guarantees the id and name are not taken.</summary>
    Task AppendPointsRuleAsync(PointsRule rule, CancellationToken cancellationToken = default);

    // ── Rank qualification table (application-level, shared across competitions)

    /// <summary>Seeds the given qualification rows only when the table is empty (first run). A no-op otherwise.</summary>
    Task SeedRankQualificationIfEmptyAsync(IReadOnlyList<RankQualificationRow> rows, CancellationToken cancellationToken = default);

    /// <summary>Loads all qualification rows, ordered by display order then rank (high to low).</summary>
    Task<IReadOnlyList<RankQualificationRow>> GetRankQualificationAsync(CancellationToken cancellationToken = default);

    /// <summary>Appends a new, blank qualification row after the last one and returns it.</summary>
    Task<RankQualificationRow> AddRankQualificationRowAsync(CancellationToken cancellationToken = default);

    /// <summary>Saves an edited qualification row (rank threshold + cells).</summary>
    Task UpdateRankQualificationRowAsync(RankQualificationRow row, CancellationToken cancellationToken = default);

    Task DeleteRankQualificationRowAsync(Guid rowId, CancellationToken cancellationToken = default);
}
