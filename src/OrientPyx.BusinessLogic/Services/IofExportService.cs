using System.Reflection;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;

namespace OrientPyx.BusinessLogic.Services;

/// <summary>
/// <see cref="IIofExportService"/>: the one recipe of an IOF XML file. The event name is the competition's, with
/// « — День N» for one day of several; the summary settings of a multi-day ResultList are the competition's, else the
/// app default (as «Підсумковий протокол» seeds them); the creator is «OrientPyx &lt;version&gt;».
/// </summary>
public sealed class IofExportService(
    ICompetitionEditorService editor,
    IAppSettingsService appSettings,
    ISessionService session,
    IIofExportBuilder builder,
    IIofXmlWriter writer,
    IActivityLog log) : IIofExportService
{
    // The window's version (the entry assembly — the app; every project carries the release version when published).
    private static readonly string Creator =
        $"OrientPyx {Assembly.GetEntryAssembly()?.GetName().Version?.ToString(3) ?? string.Empty}".Trim();

    public async Task<byte[]> BuildAsync(IofExportRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var saved = await editor.GetIofExportSettingsAsync(cancellationToken) ?? new IofExportSettings();
        var data = await editor.GetIofExportDataAsync(request.DayIds, request.Kind, cancellationToken);
        if (data.Summary is not null && data.SummarySettings is null)
            data = data with { SummarySettings = await appSettings.GetSummaryProtocolSettingsAsync(cancellationToken) };

        var options = new IofExportOptions(
            request.Groups,
            request.Organisation ?? saved.Organisation,
            request.IncludeBirthDates ?? saved.IncludeBirthDates,
            EventName(data, request.DayLabel),
            Creator,
            DateTimeOffset.Now,
            request.DayLabel,
            request.RelayLegsAsPersons ?? saved.RelayLegsAsPersons,
            request.LegLabel ?? "етап")
        {
            Extensions = request.Extensions ?? saved.Extensions,
            HiddenFields = request.HiddenFields ?? (saved.HiddenFields ?? []).ToHashSet(StringComparer.Ordinal),
            Text = request.Text
        };
        if (request.FeeLabel is { Length: > 0 } fee)
            options = options with { FeeLabel = fee };
        return request.Kind switch
        {
            IofListKind.ResultList => writer.Write(builder.BuildResultList(data, options)),
            IofListKind.EntryList => writer.Write(builder.BuildEntryList(data, options)),
            _ => writer.Write(builder.BuildStartList(data, options))
        };
    }

    public async Task<byte[]> BuildCourseDataAsync(Guid dayId, string dayLabel, CancellationToken cancellationToken = default)
    {
        var data = await editor.GetIofCourseExportDataAsync(dayId, cancellationToken);
        var name = data.EventName.Length > 0 ? data.EventName : session.CurrentEvent?.Name.Trim() ?? string.Empty;
        if (data.DayCount > 1)
            name = $"{name} — {dayLabel} {data.Race.DayNumber}";
        var document = builder.BuildCourseData(data with { EventName = name }, Creator, DateTimeOffset.Now);
        // A «mixed» pattern IOF cannot say exactly (a nested block, «any 2 of 3») is written as a run in random order.
        if (document.Simplified.Count > 0)
            log.Info($"IOF CourseData: written as a run in random order (the pattern has no exact IOF form): {string.Join(", ", document.Simplified)}");
        return writer.Write(document);
    }

    // The competition's name (its «Інформація», else the name it is listed under); one day of several adds the day.
    private string EventName(IofExportData data, string dayLabel)
    {
        var name = data.Event.CompetitionName.Length > 0
            ? data.Event.CompetitionName
            : session.CurrentEvent?.Name.Trim() ?? string.Empty;
        return data.Days.Count == 1 && data.Event.DayCount > 1
            ? $"{name} — {dayLabel} {data.Days[0].Race.DayNumber}"
            : name;
    }
}
