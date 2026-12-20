using System.Globalization;
using OrientPyx.BusinessLogic.Entities;

namespace OrientPyx.BusinessLogic.Models;

/// <summary>
/// A relay team's number as shown and sorted everywhere. A team may have no number yet (<see langword="null"/>): an
/// imported team without numbers (UOF) gets them later, by hand, so they match the course-setting program — until then
/// its number cells and leg numbers «100.2» are blank and it sorts after the numbered teams.
/// </summary>
public static class TeamNumbers
{
    /// <summary>«100», or blank for a team without a number.</summary>
    public static string Text(int? number) => number?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;

    /// <summary>The leg number «100.2», or blank for a team without a number.</summary>
    public static string Bib(int? number, int leg) => number is { } n ? RelayBib.Format(n, leg) : string.Empty;

    /// <summary>Ascending sort key: numbered teams by number, then the teams without one.</summary>
    public static int SortKey(int? number) => number ?? int.MaxValue;

    /// <summary>The team's name, else its number «100» — what a «Команда» cell or column shows; blank for neither.</summary>
    public static string Name(int? number, string name) =>
        name.Trim() is { Length: > 0 } trimmed ? trimmed : Text(number);

    /// <summary>The <see cref="Name"/> of the runner's team of the day (relay or rogaine); blank off a team.</summary>
    public static string NameOf(ParticipantDay link, IReadOnlyDictionary<Guid, Team> teams) =>
        link.TeamId is { } id && teams.TryGetValue(id, out var team) ? Name(team.Number, team.Name) : string.Empty;

    /// <summary>The runner's team of the day, when it is one of <paramref name="teams"/>.</summary>
    public static Guid? IdOf(ParticipantDay link, IReadOnlyDictionary<Guid, Team> teams) =>
        link.TeamId is { } id && teams.ContainsKey(id) ? id : null;

    /// <summary>«100», else «Азимут» in quotes — how a message names a team that may have no number.</summary>
    public static string Label(int? number, string name) =>
        number is { } n ? n.ToString(CultureInfo.InvariantCulture)
        : name.Trim().Length > 0 ? "«" + name.Trim() + "»"
        : "—";
}
