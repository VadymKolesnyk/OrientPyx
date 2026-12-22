using OrientPyx.Plugins.Sdk;
using PlichOPlich.Rules;

namespace PlichOPlich;

/// <summary>
/// A discipline of «Пліч-о-пліч»: judged and ranked like its built-in base (п. 5.1 — the place by the
/// shortest time); every placed result gets «Очки» for its place from the plugin's table (п. 5.4). The column
/// «Допуск» flags a finisher whose entry breaks пп. 1.4–1.9 (a warning only — the place is kept).
/// </summary>
public abstract class PlichDiscipline : Discipline
{
    public const string AdmissionKey = "admission";

    public override IEnumerable<string> RequiredFields => [Fields.Gender, Fields.Grade];

    public override bool AwardsPoints => true;

    /// <summary>What the table's points are multiplied by.</summary>
    protected virtual decimal Factor => 1m;

    /// <summary>The mixed relay: its groups are named without a protocol («5-6»).</summary>
    protected virtual bool IsRelay => false;

    public override decimal? Points(PointsContext ctx) =>
        ctx.Row.Place is { } place
            ? Factor * PlacePoints.For(place, ctx.Setting<TableValue>(PlacePoints.TableKey), ctx.Setting<decimal>(PlacePoints.StepKey))
            : null;

    public override IEnumerable<ResultColumnDef> Columns =>
    [
        Column.Text(AdmissionKey, "column.admission", r => r.Get<string>(AdmissionKey),
            problem: r => !string.IsNullOrEmpty(r.Get<string>(AdmissionKey))) with { Online = false },
    ];

    public override TimeSpan AdjustTime(AdjustContext ctx)
    {
        var participant = ctx.Participant;
        var entry = new Entry(participant.FullName, ctx.Group,
            IsRelay ? GroupNames.ClassifyRelay(ctx.Group) : GroupNames.Classify(ctx.Group),
            Fields.SexOf(participant.Field(Fields.Gender)), Fields.GradeOf(participant.Field(Fields.Grade)));
        var issues = Admission.Child(entry, IsRelay);
        if (issues.Count > 0)
            ctx.Row.Set(AdmissionKey, string.Join("; ", issues.Select(i => "п. " + i.Paragraph).Distinct()));
        return base.AdjustTime(ctx);
    }
}

/// <summary>«Пліч-о-пліч: заданий напрямок» — owns the points table shared by all the disciplines.</summary>
public sealed class SetCourseDiscipline : PlichDiscipline
{
    public override string Id => "plich.set";

    public override string Name => "name.set";

    public override BuiltinDiscipline BasedOn => BuiltinDiscipline.SetCourse;

    public override IEnumerable<SettingDef> Settings =>
    [
        Setting.Table(PlacePoints.TableKey, "setting.points", PlacePoints.Columns, PlacePoints.Default,
            scope: SettingScope.Competition),
        Setting.Decimal(PlacePoints.StepKey, "setting.step", PlacePoints.DefaultStep, min: 0m,
            scope: SettingScope.Competition),
        // Per stage (day): the teams the mandate commission took out of the team scoring — read by the reports.
        Setting.Table(OutOfScoring.Key, "setting.outOfScoring", OutOfScoring.Columns, TableValue.Empty,
            scope: SettingScope.Day),
    ];
}

/// <summary>«Пліч-о-пліч: за вибором» — on «За вибором по кількості КП»; uses the table of
/// <see cref="SetCourseDiscipline"/>.</summary>
public sealed class ChoiceDiscipline : PlichDiscipline
{
    public override string Id => "plich.choice";

    public override string Name => "name.choice";

    public override BuiltinDiscipline BasedOn => BuiltinDiscipline.ScoreByCount;

    public override string? SharesSettingsWith => "plich.set";
}

/// <summary>«Пліч-о-пліч: мікс-естафета» — the two-leg relay of a pupil and a girl pupil (пп. 2.5–2.7) on the built-in
/// relay: a team gets twice the table's points for its place (п. 5.6); uses the table of
/// <see cref="SetCourseDiscipline"/>.</summary>
public sealed class RelayDiscipline : PlichDiscipline
{
    public const string RelayId = "plich.relay";

    public override string Id => RelayId;

    public override string Name => "name.relay";

    public override BuiltinDiscipline BasedOn => BuiltinDiscipline.Relay;

    public override string? SharesSettingsWith => "plich.set";

    protected override decimal Factor => PlacePoints.RelayFactor;

    protected override bool IsRelay => true;
}
