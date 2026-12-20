using OrientPyx.BusinessLogic.Enums;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;

namespace OrientPyx.BusinessLogic.Services;

/// <summary>Applies path defaults on top of the persisted app settings.</summary>
public sealed class AppSettingsService : IAppSettingsService
{
    private readonly IAppStore _appStore;

    public AppSettingsService(IAppStore appStore)
    {
        _appStore = appStore;
    }

    public async Task<AppPaths> GetPathsAsync(CancellationToken cancellationToken = default)
    {
        var defaults = _appStore.GetDefaultPaths();
        var stored = await _appStore.GetPathsAsync(cancellationToken);

        if (stored is null)
            return defaults;

        return new AppPaths
        {
            EventsPath = string.IsNullOrWhiteSpace(stored.EventsPath) ? defaults.EventsPath : stored.EventsPath
        };
    }

    public Task SavePathsAsync(AppPaths paths, CancellationToken cancellationToken = default)
        => _appStore.SavePathsAsync(paths, cancellationToken);

    public double MinFontScale => 0.8;
    public double MaxFontScale => 1.6;
    public double DefaultFontScale => 1.0;

    public async Task<double> GetFontScaleAsync(CancellationToken cancellationToken = default)
    {
        var stored = await _appStore.GetFontScaleAsync(cancellationToken);
        return Clamp(stored ?? DefaultFontScale);
    }

    public Task SaveFontScaleAsync(double fontScale, CancellationToken cancellationToken = default)
        => _appStore.SaveFontScaleAsync(Clamp(fontScale), cancellationToken);

    private double Clamp(double value) => Math.Clamp(value, MinFontScale, MaxFontScale);

    public IReadOnlyList<int> ReceiptWidths { get; } = [56, 80];
    public int DefaultReceiptWidth => 80;

    public async Task<PrintSettings> GetPrintSettingsAsync(CancellationToken cancellationToken = default)
    {
        var stored = await _appStore.GetPrintSettingsAsync(cancellationToken);
        if (stored is not { } s)
            return new PrintSettings(string.Empty, DefaultReceiptWidth);

        return new PrintSettings(s.PrinterName ?? string.Empty, ClampWidth(s.WidthMm));
    }

    public Task SavePrintSettingsAsync(PrintSettings settings, CancellationToken cancellationToken = default)
        => _appStore.SavePrintSettingsAsync(settings.PrinterName ?? string.Empty, ClampWidth(settings.WidthMm), cancellationToken);

    // Snaps any stored/incoming width to the nearest allowed roll width so a bad value can't leak through.
    private int ClampWidth(int width) => ReceiptWidths.Contains(width) ? width : DefaultReceiptWidth;

    public async Task<A4PrintSettings> GetA4PrintSettingsAsync(CancellationToken cancellationToken = default)
        => new(await _appStore.GetA4PrinterNameAsync(cancellationToken) ?? string.Empty);

    public Task SaveA4PrintSettingsAsync(A4PrintSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return _appStore.SaveA4PrinterNameAsync(settings.PrinterName ?? string.Empty, cancellationToken);
    }

    public async Task<StatementSettings> GetStatementSettingsAsync(CancellationToken cancellationToken = default)
    {
        var json = await _appStore.GetStatementJsonAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(json))
            return new StatementSettings();

        try
        {
            var settings = System.Text.Json.JsonSerializer.Deserialize<StatementSettings>(json);
            if (settings is null)
                return new StatementSettings();
            // A column list that lost its way (empty after a bad round-trip) falls back to the default set.
            if (settings.Columns.Count == 0)
                settings.Columns = StatementSettings.DefaultColumns();
            return settings;
        }
        catch (System.Text.Json.JsonException)
        {
            // Corrupt JSON — start from defaults rather than crashing the statement modal.
            return new StatementSettings();
        }
    }

    public Task SaveStatementSettingsAsync(StatementSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var json = System.Text.Json.JsonSerializer.Serialize(settings);
        return _appStore.SaveStatementJsonAsync(json, cancellationToken);
    }

    public async Task<SummaryProtocolSettings> GetSummaryProtocolSettingsAsync(CancellationToken cancellationToken = default)
    {
        var json = await _appStore.GetSummaryProtocolJsonAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(json))
            return new SummaryProtocolSettings();

        try
        {
            var settings = System.Text.Json.JsonSerializer.Deserialize<SummaryProtocolSettings>(json);
            if (settings is null)
                return new SummaryProtocolSettings();
            // A leading-column list that lost its way (empty after a bad round-trip) falls back to the defaults.
            if (settings.LeadingColumns.Count == 0)
                settings.LeadingColumns = SummaryProtocolSettings.DefaultLeadingColumns();
            // The day list and priority day belong to one competition — never carry them across.
            settings.Days = [];
            settings.PriorityDayId = null;
            settings.Groups = [];
            return settings;
        }
        catch (System.Text.Json.JsonException)
        {
            // Corrupt JSON — start from defaults rather than breaking the summary page.
            return new SummaryProtocolSettings();
        }
    }

    public Task SaveSummaryProtocolSettingsAsync(SummaryProtocolSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        // Store the layout only: the per-competition day selection and priority day are stripped so a future
        // competition seeds from a clean template.
        var shared = new SummaryProtocolSettings
        {
            Mode = settings.Mode,
            Orientation = settings.Orientation,
            TableBorders = settings.TableBorders,
            PageFooter = settings.PageFooter,
            LeadingColumns = settings.LeadingColumns,
            RequireAllDays = settings.RequireAllDays,
            NoPriorityDay = settings.NoPriorityDay,
            CompetitionName = settings.CompetitionName,
            Title = settings.Title,
            Subtitle = settings.Subtitle,
            Venue = settings.Venue,
            CompetitionType = settings.CompetitionType,
            DateText = settings.DateText
        };
        var json = System.Text.Json.JsonSerializer.Serialize(shared);
        return _appStore.SaveSummaryProtocolJsonAsync(json, cancellationToken);
    }

    public async Task<ResultProtocolSettings> GetResultProtocolSettingsAsync(CancellationToken cancellationToken = default)
    {
        var json = await _appStore.GetResultProtocolJsonAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(json))
            return new ResultProtocolSettings();

        try
        {
            var settings = System.Text.Json.JsonSerializer.Deserialize<ResultProtocolSettings>(json);
            if (settings is null)
                return new ResultProtocolSettings();
            // A column list that lost its way (empty after a bad round-trip) falls back to the default set.
            if (settings.Columns.Count == 0)
                settings.Columns = ResultProtocolSettings.DefaultColumns();
            return settings;
        }
        catch (System.Text.Json.JsonException)
        {
            // Corrupt JSON — start from defaults rather than crashing the protocol page.
            return new ResultProtocolSettings();
        }
    }

    public Task SaveResultProtocolSettingsAsync(ResultProtocolSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var json = System.Text.Json.JsonSerializer.Serialize(settings);
        return _appStore.SaveResultProtocolJsonAsync(json, cancellationToken);
    }

    public async Task<StartProtocolSettings> GetStartProtocolSettingsAsync(StartProtocolKind kind, CancellationToken cancellationToken = default)
    {
        var json = await _appStore.GetStartProtocolJsonAsync(kind, cancellationToken);
        if (string.IsNullOrWhiteSpace(json))
            return StartProtocolSettings.Default(kind);

        try
        {
            var settings = System.Text.Json.JsonSerializer.Deserialize<StartProtocolSettings>(json);
            if (settings is null)
                return StartProtocolSettings.Default(kind);
            // A column list that lost its way (empty after a bad round-trip) falls back to the kind default.
            if (settings.Columns.Count == 0)
                settings.Columns = StartProtocolSettings.Default(kind).Columns;
            return settings;
        }
        catch (System.Text.Json.JsonException)
        {
            // Corrupt JSON — start from the kind default rather than crashing the protocol page.
            return StartProtocolSettings.Default(kind);
        }
    }

    public Task SaveStartProtocolSettingsAsync(StartProtocolKind kind, StartProtocolSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var json = System.Text.Json.JsonSerializer.Serialize(settings);
        return _appStore.SaveStartProtocolJsonAsync(kind, json, cancellationToken);
    }

    public Task<OnlineApiSettings> GetOnlineApiSettingsAsync(CancellationToken cancellationToken = default) =>
        _appStore.GetOnlineApiSettingsAsync(cancellationToken);

    public Task SaveOnlineApiSettingsAsync(OnlineApiSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return _appStore.SaveOnlineApiSettingsAsync(settings, cancellationToken);
    }

    public async Task<ReadoutType> GetReadoutTypeAsync(CancellationToken cancellationToken = default) =>
        ReadoutTypes.FromStored(await _appStore.GetReadoutTypeAsync(cancellationToken));

    public Task SaveReadoutTypeAsync(ReadoutType readoutType, CancellationToken cancellationToken = default)
        => _appStore.SaveReadoutTypeAsync((int)readoutType, cancellationToken);

    public async Task<StationReadoutSettings> GetStationReadoutAsync(CancellationToken cancellationToken = default)
    {
        var (fromStation, port) = await _appStore.GetStationReadoutAsync(cancellationToken);
        return new StationReadoutSettings(fromStation, port);
    }

    public Task SaveStationReadoutAsync(StationReadoutSettings settings, CancellationToken cancellationToken = default)
        => _appStore.SaveStationReadoutAsync(settings.FromStation, settings.PortName.Trim(), cancellationToken);

    public async Task<AutoExportSettings> GetAutoExportSettingsAsync(CancellationToken cancellationToken = default)
    {
        var json = await _appStore.GetAutoExportJsonAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(json))
            return new AutoExportSettings();
        try
        {
            return (System.Text.Json.JsonSerializer.Deserialize<AutoExportSettings>(json) ?? new AutoExportSettings()).Normalized();
        }
        catch (System.Text.Json.JsonException)
        {
            // Corrupt JSON — the defaults rather than a broken page.
            return new AutoExportSettings();
        }
    }

    public Task SaveAutoExportSettingsAsync(AutoExportSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return _appStore.SaveAutoExportJsonAsync(System.Text.Json.JsonSerializer.Serialize(settings.Normalized()), cancellationToken);
    }

    public async Task<AutoBackupSettings> GetAutoBackupSettingsAsync(CancellationToken cancellationToken = default)
    {
        var json = await _appStore.GetAutoBackupJsonAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(json))
            return new AutoBackupSettings();
        try
        {
            return (System.Text.Json.JsonSerializer.Deserialize<AutoBackupSettings>(json) ?? new AutoBackupSettings()).Normalized();
        }
        catch (System.Text.Json.JsonException)
        {
            return new AutoBackupSettings();
        }
    }

    public Task SaveAutoBackupSettingsAsync(AutoBackupSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return _appStore.SaveAutoBackupJsonAsync(System.Text.Json.JsonSerializer.Serialize(settings.Normalized()), cancellationToken);
    }

    public async Task<MeosApiSettings> GetMeosApiSettingsAsync(CancellationToken cancellationToken = default)
    {
        var json = await _appStore.GetMeosApiJsonAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(json))
            return new MeosApiSettings();
        try
        {
            return (System.Text.Json.JsonSerializer.Deserialize<MeosApiSettings>(json) ?? new MeosApiSettings()).Normalized();
        }
        catch (System.Text.Json.JsonException)
        {
            // Corrupt JSON — the defaults (off) rather than a broken page.
            return new MeosApiSettings();
        }
    }

    public Task SaveMeosApiSettingsAsync(MeosApiSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return _appStore.SaveMeosApiJsonAsync(System.Text.Json.JsonSerializer.Serialize(settings.Normalized()), cancellationToken);
    }

    public async Task<Models.Mop.MopConnectionSettings> GetMopConnectionSettingsAsync(CancellationToken cancellationToken = default)
    {
        var json = await _appStore.GetMopJsonAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(json))
            return new Models.Mop.MopConnectionSettings();
        try
        {
            return (System.Text.Json.JsonSerializer.Deserialize<Models.Mop.MopConnectionSettings>(json) ?? new Models.Mop.MopConnectionSettings()).Normalized();
        }
        catch (System.Text.Json.JsonException)
        {
            // Corrupt JSON — the defaults rather than a broken tab.
            return new Models.Mop.MopConnectionSettings();
        }
    }

    public Task SaveMopConnectionSettingsAsync(Models.Mop.MopConnectionSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return _appStore.SaveMopJsonAsync(System.Text.Json.JsonSerializer.Serialize(settings.Normalized()), cancellationToken);
    }

    public async Task<string> GetLanguageAsync(CancellationToken cancellationToken = default)
        => await _appStore.GetLanguageAsync(cancellationToken) ?? string.Empty;

    public Task SaveLanguageAsync(string language, CancellationToken cancellationToken = default)
        => _appStore.SaveLanguageAsync(language, cancellationToken);
}
