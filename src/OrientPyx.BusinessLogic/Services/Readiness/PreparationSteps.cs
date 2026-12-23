using OrientPyx.BusinessLogic.Models;

namespace OrientPyx.BusinessLogic.Services.Readiness;

/// <summary>
/// «Підготовка дня» on the dashboard: control points → groups → participants → chips → starts, each ticked once its data is
/// there and «Перевірка готовності дня» has nothing against it that the step itself fixes.
/// </summary>
public static class PreparationSteps
{
    public static IReadOnlyList<PreparationStep> Build(
        DayReadiness readiness, int controlPoints, int groups, int participants, int participantsInGroups)
    {
        ArgumentNullException.ThrowIfNull(readiness);
        var left = readiness.Issues.Select(StepOf).OfType<PreparationStepKind>()
            .GroupBy(s => s)
            .ToDictionary(g => g.Key, g => g.Count());
        PreparationStep Step(PreparationStepKind kind, bool hasData)
        {
            var problems = left.GetValueOrDefault(kind);
            return new PreparationStep(kind, hasData && problems == 0, hasData ? problems : 0);
        }
        return
        [
            Step(PreparationStepKind.ControlPoints, controlPoints > 0),
            Step(PreparationStepKind.Groups, groups > 0),
            Step(PreparationStepKind.Participants, participants > 0),
            Step(PreparationStepKind.Chips, participants > 0),
            Step(PreparationStepKind.Starts, participantsInGroups > 0)
        ];
    }

    // The step that fixes a problem; null for one that holds no step back (an age, a composition, a reminder…).
    private static PreparationStepKind? StepOf(ReadinessIssue issue) => issue.Kind switch
    {
        ReadinessKind.ControlPointsWithoutPoints => PreparationStepKind.ControlPoints,
        ReadinessKind.NoChip or ReadinessKind.DuplicateChip or ReadinessKind.ChipTooSmall => PreparationStepKind.Chips,
        ReadinessKind.NoStartTime or ReadinessKind.GroupWithoutStarts or ReadinessKind.DayWithoutStarts
            or ReadinessKind.RelayNoMassStart => PreparationStepKind.Starts,
        ReadinessKind.DuplicateNumber or ReadinessKind.RunnerWithoutTeam => PreparationStepKind.Participants,
        _ when issue.Severity != ReadinessSeverity.Error && issue.Kind != ReadinessKind.GroupWithoutTimeLimit => null,
        _ => issue.Target switch
        {
            ReadinessTarget.Group or ReadinessTarget.Day => PreparationStepKind.Groups,
            ReadinessTarget.Participant or ReadinessTarget.RelayTeam => PreparationStepKind.Participants,
            _ => null
        }
    };
}
