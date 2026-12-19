using OrientPyx.BusinessLogic.Models;

namespace OrientPyx.BusinessLogic.Interfaces;

/// <summary>
/// The IOF XML 3.0 file of the open competition, without a page: the computed data
/// (<c>ICompetitionEditorService.GetIofExportDataAsync</c>), the saved options, <see cref="IIofExportBuilder"/> and
/// <see cref="IIofXmlWriter"/> in one call. Used by «Експорт IOF XML», the assistant's <c>export</c> and the live
/// outputs. Not routed: it works over the already routed editor, so a station builds the file from the host's data.
/// </summary>
public interface IIofExportService
{
    /// <summary>The bytes of the file (UTF-8, no BOM); an empty list when the competition or the days are gone.</summary>
    Task<byte[]> BuildAsync(IofExportRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// The day's IOF 3.0 <c>CourseData</c> («Групи → Експорт дистанцій (IOF XML)»): its control points, courses and who runs
    /// which. <paramref name="dayLabel"/> is the localized «День» of the event name of one day of several.
    /// </summary>
    Task<byte[]> BuildCourseDataAsync(Guid dayId, string dayLabel, CancellationToken cancellationToken = default);
}
