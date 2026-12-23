using OrientPyx.BusinessLogic.Entities;
using OrientPyx.BusinessLogic.Models;

namespace OrientPyx.BusinessLogic.Services;

/// <summary>Builds <see cref="ImportPreviewChecks"/> from the file's rows, the athletes they match and the roster. Pure.</summary>
internal static class ImportPreviewChecker
{
    public static ImportPreviewChecks Check(
        IReadOnlyList<UofParticipant> rows,
        IReadOnlyDictionary<int, Participant> matched,
        IReadOnlyCollection<int> matchedByName,
        IReadOnlyList<Participant> participants,
        IReadOnlyList<ParticipantDay> links,
        IReadOnlyDictionary<Guid, int> dayNumbers,
        IReadOnlyList<string> groups)
    {
        IReadOnlyList<int> DaysOf(UofParticipant row) =>
            row.DayNumbers.Count > 0 ? row.DayNumbers.Distinct().ToList() : dayNumbers.Values.Order().ToList();

        // Who a row is: the athlete it updates, a new one by their code, else the row — a repeated row is its first one.
        var who = new string[rows.Count];
        var repeated = new List<string>();
        var seenRows = new Dictionary<(string Name, int? Year, string Group), List<int>>();
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            who[i] = matched.TryGetValue(i, out var p) ? p.Id.ToString()
                : row.FsouCode.Trim() is { Length: > 0 } code ? "code " + TextKey.Of(code)
                : "row " + i;
            var name = ParticipantNameKey.Of(row.FullName);
            if (name.Length == 0)
                continue;
            var key = (name, row.BirthDate?.Year, GroupNameMatch.Key(row.Group));
            if (!seenRows.TryGetValue(key, out var same))
                seenRows[key] = same = [];
            var first = same.FirstOrDefault(j => DaysOf(rows[j]).Intersect(DaysOf(row)).Any(), -1);
            same.Add(i);
            if (first < 0)
                continue;
            who[i] = who[first];
            repeated.Add(row.Group.Trim().Length == 0 ? row.FullName.Trim() : $"{row.FullName.Trim()} ({row.Group.Trim()})");
        }

        var byId = participants.ToDictionary(p => p.Id);
        var rowsOf = matched.GroupBy(m => m.Value.Id).ToDictionary(g => g.Key, g => g.Select(m => m.Key).ToList());

        // Every chip and number as they stand after the import; only one the file itself brings is reported.
        var chips = new Holders();
        var numbers = new Holders();
        for (var i = 0; i < rows.Count; i++)
        {
            var name = rows[i].FullName.Trim();
            foreach (var day in DaysOf(rows[i]))
                chips.Add(Value(ChipText.Clean(rows[i].ChipOn(day))), day, who[i], name, fromFile: true);
            numbers.Add(Value(rows[i].Number.Trim()), null, who[i], name, fromFile: true);
        }
        foreach (var link in links)
        {
            if (!byId.TryGetValue(link.ParticipantId, out var p) || !dayNumbers.TryGetValue(link.EventDayId, out var day))
                continue;
            var replaced = rowsOf.TryGetValue(p.Id, out var own)
                && own.Any(i => DaysOf(rows[i]).Contains(day) && Value(ChipText.Clean(rows[i].ChipOn(day))).Length > 0);
            if (!replaced)
                chips.Add(Value(ChipText.Clean(link.Chip)), day, p.Id.ToString(), p.FullName.Trim(), fromFile: false);
        }
        foreach (var p in participants)
            if (!(rowsOf.TryGetValue(p.Id, out var own) && own.Any(i => Value(rows[i].Number.Trim()).Length > 0)))
                numbers.Add(Value(p.Number.Trim()), null, p.Id.ToString(), p.FullName.Trim(), fromFile: false);

        var newGroups = rows
            .SelectMany((row, i) => DaysOf(row).Select(row.GroupOn).Append(DaysOf(row).Count == 0 ? row.Group : string.Empty)
                .Select(g => g.Trim())
                .Where(g => g.Length > 0)
                .DistinctBy(GroupNameMatch.Key)
                .Select(g => (Name: g, Row: i)))
            .Where(x => GroupNameMatch.Find(groups, x.Name, g => g) is null)
            .GroupBy(x => GroupNameMatch.Key(x.Name))
            .Select(g => new ImportNewGroup(g.First().Name, g.Count(), GroupNameMatch.Suggest(g.First().Name, groups)))
            .ToList();

        return new ImportPreviewChecks
        {
            NewGroups = newGroups,
            ExistingGroups = groups,
            RepeatedRows = repeated.Distinct().ToList(),
            RepeatedChips = chips.Repeats(),
            RepeatedNumbers = numbers.Repeats(),
            MatchedByName = matchedByName.Order().Select(i => rows[i].FullName.Trim()).ToList(),
        };
    }

    // «0» in a file means none, as the import reads it.
    private static string Value(string text) => text == "0" ? string.Empty : text;

    private sealed class Holders
    {
        private readonly Dictionary<(string Value, int? Day), Entry> _entries = [];

        private sealed class Entry
        {
            public string Shown = string.Empty;
            public bool FromFile;
            public readonly Dictionary<string, string> Names = [];
        }

        public void Add(string value, int? day, string who, string name, bool fromFile)
        {
            if (value.Length == 0)
                return;
            var key = (TextKey.Of(value), day);
            if (!_entries.TryGetValue(key, out var entry))
                _entries[key] = entry = new Entry { Shown = value };
            entry.Names.TryAdd(who, name);
            entry.FromFile |= fromFile;
        }

        // The same people sharing a chip on every day is one line, without the day.
        public IReadOnlyList<ImportRepeat> Repeats() => _entries
            .Where(e => e.Value.FromFile && e.Value.Names.Count > 1)
            .Select(e => new ImportRepeat(e.Value.Shown, e.Key.Day, e.Value.Names.Values.ToList()))
            .GroupBy(r => (r.Value, string.Join('|', r.Names)))
            .Select(g => g.Count() == 1 ? g.First() : g.First() with { DayNumber = null })
            .ToList();
    }
}
