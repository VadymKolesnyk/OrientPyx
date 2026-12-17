using OrientPyx.BusinessLogic.Models;

namespace OrientPyx.BusinessLogic.Services;

public sealed partial class TeamStandingsBuilder
{
    // One scoring team while the standing is added up.
    private sealed class TeamTally(TeamKey key, int dayCount)
    {
        public TeamKey Key { get; } = key;

        public decimal[] DayTotals { get; } = new decimal[dayCount];

        public Dictionary<Guid, MemberTally> Members { get; } = [];

        public List<TeamStandingTeamResult> TeamResults { get; } = [];

        // The counted places per column day: individual and team results apart.
        private readonly List<int>[] _individualPlaces = Enumerable.Range(0, dayCount).Select(_ => new List<int>()).ToArray();
        private readonly List<int>[] _teamPlaces = Enumerable.Range(0, dayCount).Select(_ => new List<int>()).ToArray();

        public decimal Total => DayTotals.Sum();

        public int LongestPlace => _individualPlaces.Concat(_teamPlaces).SelectMany(p => p).DefaultIfEmpty(0).Max();

        public MemberTally Member(Guid participantId)
        {
            if (!Members.TryGetValue(participantId, out var member))
                Members[participantId] = member = new MemberTally(participantId, DayTotals.Length);
            return member;
        }

        public void CountIndividualPlace(int day, int? place)
        {
            if (place is > 0)
                _individualPlaces[day].Add(place.Value);
        }

        public void CountTeamPlace(int day, int? place)
        {
            if (place is > 0)
                _teamPlaces[day].Add(place.Value);
        }

        // How many 1st, 2nd, … places the tie-break compares, in its order (more is better at each position).
        public int[] TieVector(TeamTieBreak tieBreak, int tieDay, int longest)
        {
            int Count(IEnumerable<List<int>> places, int place) => places.Sum(p => p.Count(x => x == place));
            var vector = new List<int>();
            for (var place = 1; place <= longest; place++)
            {
                switch (tieBreak)
                {
                    case TeamTieBreak.PlacesSequenceOnDay:
                        vector.Add(tieDay >= 0 ? _individualPlaces[tieDay].Count(x => x == place) : 0);
                        break;
                    case TeamTieBreak.TeamResultsThenIndividual:
                        vector.Add(Count(_teamPlaces, place));
                        vector.Add(Count(_individualPlaces, place));
                        break;
                    default:
                        vector.Add(Count(_individualPlaces, place));
                        break;
                }
            }
            return vector.ToArray();
        }
    }

    private sealed class MemberTally(Guid participantId, int dayCount)
    {
        public TeamStandingCell?[] Days { get; } = new TeamStandingCell?[dayCount];

        public TeamStandingMember ToMember(IReadOnlyDictionary<Guid, TeamStandingsPerson> people) =>
            people.TryGetValue(participantId, out var person)
                ? new TeamStandingMember(participantId, person.FullName, person.BirthYear, Days.ToList())
                : new TeamStandingMember(participantId, string.Empty, null, Days.ToList());
    }
}
