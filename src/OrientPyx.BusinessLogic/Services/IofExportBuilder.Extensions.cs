using System.Globalization;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.BusinessLogic.Services.Iof;

namespace OrientPyx.BusinessLogic.Services;

// What IOF 3.0 has no element for (IofExtensions): only with IofExportOptions.Extensions, only non-blank values.
public sealed partial class IofExportBuilder
{
    private static IofDocumentHeader Header(IofExportOptions options) =>
        new(options.Creator, IofClock.Truncate(options.CreateTime)) { HasExtensions = options.Extensions };

    private static IReadOnlyList<IofExtension> PersonExtensions(
        string club, string region, IofRunnerData? runner, IofExportOptions options)
    {
        if (!options.Extensions)
            return [];
        var list = new List<IofExtension>();
        // The affiliation the only Organisation has no room for.
        if (Shown(IofExtensions.Region) && Blank(club) is { } c && Blank(region) is { } r)
            list.Add(Organisation(c, r, options)!.Type == IofOrganisationType.Club
                ? new IofExtension(IofExtensions.Region, r)
                : new IofExtension(IofExtensions.Club, c));
        if (runner?.Details is not { } d)
            return list;
        Add(IofExtensions.SportsSchool, d.SportsSchool);
        Add(IofExtensions.Rank, d.Rank);
        Add(IofExtensions.Coach, d.Coach);
        Add(IofExtensions.Representative, d.Representative);
        Add(IofExtensions.SportsSociety, d.SportsSociety);
        Add(IofExtensions.FsouMember, d.FsouMember ? "true" : null);
        Add(IofExtensions.ScoringTeamNumber, d.ScoringTeamNumber?.ToString(CultureInfo.InvariantCulture));
        foreach (var field in d.Fields.Where(f => Shown(IofExtensions.FieldChoice(f.Key))))
            list.Add(new IofExtension(IofExtensions.Field, field.Value)
            {
                Attributes =
                [
                    new(IofExtensions.KeyAttribute, field.Key),
                    new(IofExtensions.LabelAttribute, field.Label),
                    new(IofExtensions.KindAttribute, field.Kind.ToString())
                ]
            });
        return list;

        bool Shown(string choice) => options.HiddenFields?.Contains(choice) != true;

        void Add(string name, string? value)
        {
            if (Shown(name) && Blank(value) is { } text)
                list.Add(new IofExtension(name, text));
        }
    }

    // «actual» is the time before the discipline's adjustment; it is written when the counted one differs.
    private static IReadOnlyList<IofExtension> ResultExtensions(
        IofDayExport day, ParticipantDayResult r, TimeSpan? actual, TimeSpan? adjusted, IofExportOptions options)
    {
        if (!options.Extensions)
            return [];
        var list = new List<IofExtension>();
        Add(IofExtensions.AwardedRank, r.AwardedRank);
        if (actual is { } a && adjusted is { } counted && IofClock.Seconds(a) != IofClock.Seconds(counted))
            Add(IofExtensions.RawTime, Seconds(a));
        if (r.Neutral.Any)
            Add(IofExtensions.NeutralTime, Seconds(r.Neutral.Total));
        foreach (var place in Shown(IofExtensions.RankingPlace) ? r.ExtraPlaces : [])
            list.Add(new IofExtension(IofExtensions.RankingPlace, place.Place.ToString(CultureInfo.InvariantCulture))
            {
                Attributes = [new(IofExtensions.NameAttribute, place.Name.Trim())]
            });
        foreach (var column in day.Results?.ExtraColumns.Where(c => c.Plugin is not null && Shown(IofExtensions.ColumnChoice(c.Key))) ?? [])
        {
            if (Blank(column.Format(r, null)) is not { } value)
                continue;
            var attributes = new List<KeyValuePair<string, string>> { new(IofExtensions.KeyAttribute, column.Key) };
            if (Blank(options.Text?.Invoke(column.LabelKey)) is { } label)
                attributes.Add(new(IofExtensions.LabelAttribute, label));
            list.Add(new IofExtension(IofExtensions.Field, value) { Attributes = attributes });
        }
        return list;

        bool Shown(string choice) => options.HiddenFields?.Contains(choice) != true;

        void Add(string name, string? value)
        {
            if (Shown(name) && Blank(value) is { } text)
                list.Add(new IofExtension(name, text));
        }
    }

    private static string Seconds(TimeSpan time) => IofClock.Seconds(time).ToString(CultureInfo.InvariantCulture);
}
