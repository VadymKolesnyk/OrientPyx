using OrientPyx.BusinessLogic.Enums;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.BusinessLogic.Services.Results;

namespace OrientPyx.BusinessLogic.Services;

/// <summary>«Віднятий час на перегонах»: the legs of the day's groups whose time the results leave out.</summary>
public sealed partial class CompetitionEditorService
{
    public async Task<IReadOnlyList<NeutralLegsGroup>> GetNeutralLegsAsync(CancellationToken cancellationToken = default)
    {
        if (CurrentEvent is null || CurrentDay is null)
            return [];

        var folder = FolderPath;
        var dayId = CurrentDayId;
        var dayDefault = CurrentDayDefaultDiscipline;
        var settings = await _eventStore.GetGroupDaySettingsAsync(folder, dayId, cancellationToken);
        var groups = (await _eventStore.GetGroupsAsync(folder, cancellationToken)).ToDictionary(g => g.Id);
        var variants = await _eventStore.GetCourseVariantsAsync(folder, dayId, cancellationToken);
        var startFinishCodes = CourseCodes.StartFinishCodesOf(
            await _eventStore.GetControlPointsAsync(folder, dayId, cancellationToken));

        var result = new List<NeutralLegsGroup>(settings.Count);
        foreach (var s in settings.OrderBy(s => s.Order))
        {
            if (!groups.TryGetValue(s.GroupId, out var group))
                continue;
            var strategy = _strategies.For(s.DisciplineOverride ?? dayDefault);
            // A free-order format judges no course order, so it has no legs (JudgedCourse is null for it whatever the run).
            var hasLegs = strategy.JudgedCourse(new FinishContext()) is not null;
            // The named courses are the group's when it runs on them: scatter variants, relay leg courses outside
            // «одна дистанція групи»; otherwise its own course order.
            var named = strategy.UsesCourseVariants
                || (strategy.Competitors == CompetitorModel.TeamWithLegs && s.CourseAssignmentMode != RelayCourseMode.Group)
                    ? variants.Where(v => v.GroupId == s.GroupId && v.CourseOrder.Trim().Length > 0)
                        .OrderBy(v => v.Order)
                        .Select(v => (v.Code, v.CourseOrder))
                        .ToList()
                    : [];
            var legs = hasLegs ? NeutralLegList.GroupLegs(s.CourseOrder, named, startFinishCodes) : [];
            result.Add(new NeutralLegsGroup(s.GroupId, group.Name, hasLegs, legs, NeutralLegList.Parse(s.NeutralLegs)));
        }
        return result;
    }

    public async Task<int> SetNeutralLegsAsync(
        IReadOnlyDictionary<Guid, IReadOnlyList<NeutralLeg>> legsByGroup, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(legsByGroup);
        if (CurrentEvent is null || CurrentDay is null || legsByGroup.Count == 0)
            return 0;

        var dayId = CurrentDayId;
        await EnsureDayEditableAsync(dayId, cancellationToken);
        return await _eventStore.SetNeutralLegsAsync(
            FolderPath, dayId, legsByGroup.ToDictionary(p => p.Key, p => NeutralLegList.Format(p.Value)), cancellationToken);
    }
}
