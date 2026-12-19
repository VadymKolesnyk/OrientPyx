using System.Globalization;
using System.Xml.Linq;
using OrientPyx.BusinessLogic.Models;

namespace OrientPyx.BusinessLogic.Services;

/// <summary>
/// Reads an IOF data-standard 3.0 <c>&lt;EntryList&gt;</c> (entries exported from OEvent/OCAD/Eventor), <c>&lt;StartList&gt;</c>
/// or <c>&lt;ResultList&gt;</c> into the same <see cref="UofParticipantData"/> the participant import consumes.
/// Relay entries (<c>&lt;TeamEntry&gt;</c>) give one participant per <c>&lt;TeamEntryPerson&gt;</c> carrying the team
/// number (the team's <c>BibNumber</c> only — the schema has none in a <c>TeamEntry</c>, so a valid EntryList brings teams
/// without numbers, matched by name like a UOF team), the team name and the person's <c>&lt;Leg&gt;</c>; individual entries
/// (<c>&lt;PersonEntry&gt;</c>) give a plain participant. The class is the group.
/// Days: <c>PersonEntry/RaceNumber</c> and <c>TeamEntry/Race</c> (0..n) become <see cref="UofParticipant.DayNumbers"/>
/// (a team member inherits the team's); none = every day, the import's rule. The relay team/leg is applied on the relay
/// days only.
/// Person: <c>Id type="FSOU"</c> is the FSOU code (an untyped <c>Id</c> too, when it is the person's only one);
/// <c>BirthDate</c> is an xsd:date (its first 10 characters). Organisation: <c>type="NationalRegion"</c> is the region,
/// any other the club. Several <c>ControlCard</c>: the SportIdent one, else one without <c>punchingSystem</c>, else the
/// first; "0" is none.
/// Fees: the <c>PaidAmount</c> of the entry's <c>AssignedFee</c>s (summed, currency ignored, 0 = nothing) is the payment,
/// a <c>Fee type="Late"</c> sets «Підвищений внесок»; a team's own fee is the team's, only its «Late» reaches the members.
/// Additional-field values besides the record's plain ones (<see cref="UofXmlParser.RawValues"/>): every contact by type
/// («Contact:EmailAddress»…), the nationality's code («Nationality») and name («Nationality:Name»), the quantity of each
/// requested service («Service:&lt;name&gt;») and the assigned fee («Fee»).
/// A <c>&lt;StartList&gt;</c> (what the program's own export writes) and a <c>&lt;ResultList&gt;</c> (read the same way — the
/// runners, never their results) are read from their standard places: <c>Start/BibNumber</c>, <c>Start/ControlCard</c>,
/// <c>Start/StartTime</c> (the clock in its own offset), <c>TeamStart/BibNumber</c>, <c>Start/Leg</c> (else the leg of a
/// member bib «100.2» / «101-2» / «101/2»). Several <c>Start</c> elements (<c>raceNumber</c>) give the days, with a start
/// time, a chip and a payment per day; a value without a race number is every other day's.
/// The file's <c>&lt;Event&gt;</c> header is kept in <see cref="UofParticipantData.Event"/>.
/// </summary>
internal static class IofEntryListReader
{
    // The element names of a start list and of a result list — read alike.
    private sealed record Shape(string Class, string Person, string Race, string Team, string Member);

    private static readonly Shape StartShape = new("ClassStart", "PersonStart", "Start", "TeamStart", "TeamMemberStart");
    private static readonly Shape ResultShape = new("ClassResult", "PersonResult", "Result", "TeamResult", "TeamMemberResult");

    public static bool IsEntryList(XElement root) => root.Name.LocalName == "EntryList";

    public static bool IsStartList(XElement root) => root.Name.LocalName == "StartList";

    public static bool IsResultList(XElement root) => root.Name.LocalName == "ResultList";

    public static UofParticipantData Read(XElement root)
    {
        var participants = new List<UofParticipant>();

        foreach (var team in Children(root, "TeamEntry"))
        {
            // The number is the team's BibNumber only; the entry Id is the registration system's, not a bib.
            var number = PositiveInt(Value(team, "BibNumber"));
            var teamName = Value(team, "Name");
            var group = Value(Child(team, "Class"), "Name");
            var days = Days(Children(team, "Race").Select(r => r.Value));
            var teamLate = Fees.Of(Children(team, "AssignedFee")).Late;

            foreach (var member in Children(team, "TeamEntryPerson"))
            {
                var person = Child(member, "Person");
                var name = FullName(person);
                if (name.Length == 0)
                    continue;
                var fees = Fees.Of(Children(member, "AssignedFee"));
                participants.Add(TeamMember(
                    person, name, Child(member, "Organisation") ?? Child(team, "Organisation"), group, Chip(member),
                    number, teamName, PositiveInt(Value(member, "Leg")), days,
                    Raw(person, member, fees, services: []), startTime: null) with
                {
                    Payment = fees.Paid,
                    PaysRaisedFee = fees.Late || teamLate
                });
            }
        }

        foreach (var entry in Children(root, "PersonEntry"))
        {
            var person = Child(entry, "Person");
            var name = FullName(person);
            if (name.Length == 0)
                continue;
            var (club, region) = Organisation(Child(entry, "Organisation"));
            var fees = Fees.Of(Children(entry, "AssignedFee"));
            participants.Add(new UofParticipant
            {
                FullName = name,
                BirthDate = BirthDate(person),
                FsouCode = FsouCode(person),
                Sex = SexOf(person),
                Club = club,
                Region = region,
                Group = Value(Child(entry, "Class"), "Name"),
                Chip = Chip(entry),
                Number = Value(entry, "BibNumber"),
                DayNumbers = Days(Children(entry, "RaceNumber").Select(r => r.Value)),
                Payment = fees.Paid,
                PaysRaisedFee = fees.Late,
                Raw = Raw(person, entry, fees, Children(entry, "ServiceRequest"))
            });
        }

        return new UofParticipantData { Participants = participants, SourceKind = root.Name.LocalName, Event = EventInfo(root) };
    }

    public static UofParticipantData ReadStartList(XElement root) => ReadStarts(root, StartShape);

    public static UofParticipantData ReadResultList(XElement root) => ReadStarts(root, ResultShape);

    private static UofParticipantData ReadStarts(XElement root, Shape shape)
    {
        var participants = new List<UofParticipant>();

        foreach (var classStart in Children(root, shape.Class))
        {
            var group = Value(Child(classStart, "Class"), "Name");

            foreach (var entry in Children(classStart, shape.Person))
            {
                var person = Child(entry, "Person");
                var name = FullName(person);
                if (name.Length == 0)
                    continue;
                var starts = Children(entry, shape.Race).ToList();
                var start = starts.FirstOrDefault();
                var (club, region) = Organisation(Child(entry, "Organisation"));
                var perDay = PerDay.Of(starts, teamLate: false);
                participants.Add(new UofParticipant
                {
                    FullName = name,
                    BirthDate = BirthDate(person),
                    FsouCode = FsouCode(person),
                    Sex = SexOf(person),
                    Club = club,
                    Region = region,
                    Group = group,
                    Number = Value(start, "BibNumber"),
                    DayNumbers = StartDays(starts),
                    Raw = Raw(person, entry, perDay.AllFees, starts.SelectMany(s => Children(s, "ServiceRequest")))
                }.With(perDay));
            }

            foreach (var team in Children(classStart, shape.Team))
            {
                var number = PositiveInt(Value(team, "BibNumber"));
                var teamName = Value(team, "Name");
                var teamLate = Fees.Of(Children(team, "AssignedFee")).Late;
                foreach (var member in Children(team, shape.Member))
                {
                    var person = Child(member, "Person");
                    var name = FullName(person);
                    if (name.Length == 0)
                        continue;
                    var starts = Children(member, shape.Race).ToList();
                    var start = starts.FirstOrDefault();
                    var leg = PositiveInt(Value(start, "Leg")) ?? MemberBibLeg(Value(start, "BibNumber"));
                    var perDay = PerDay.Of(starts, teamLate);
                    participants.Add(TeamMember(
                        person, name, Child(member, "Organisation") ?? Child(team, "Organisation"), group, perDay.DefaultChip,
                        number, teamName, leg, StartDays(starts),
                        Raw(person, member, perDay.AllFees, starts.SelectMany(s => Children(s, "ServiceRequest"))),
                        startTime: null).With(perDay));
                }
            }
        }

        return new UofParticipantData { Participants = participants, SourceKind = root.Name.LocalName, Event = EventInfo(root) };
    }

    // One member of a relay team. A team without a number but with a name is still a relay row: the import matches it by
    // name on the relay days (RelayOnImportedDays — the days the row is entered on, like a UOF relay event).
    private static UofParticipant TeamMember(
        XElement? person, string name, XElement? organisation, string group, string chip, int? number, string teamName,
        int? leg, IReadOnlyList<int> days, IReadOnlyDictionary<string, string> raw, TimeSpan? startTime)
    {
        var (club, region) = Organisation(organisation);
        var byName = number is null && teamName.Length > 0;
        return new UofParticipant
        {
            FullName = name,
            BirthDate = BirthDate(person),
            FsouCode = FsouCode(person),
            Sex = SexOf(person),
            Club = club,
            Region = region,
            Group = group,
            Chip = chip,
            Team = teamName,
            RelayTeamNumber = number,
            RelayTeamName = teamName,
            RelayGroup = byName ? group : string.Empty,
            RelayOnImportedDays = byName,
            RelayLeg = leg,
            StartTime = startTime,
            DayNumbers = days,
            Raw = raw
        };
    }

    // The per-day values of a runner's Start / Result elements: each one with @raceNumber is that day's (a multi-day file
    // has one a day), one without is every other day's (else the first element's). Fees: the payment per day when the
    // file pays per day, their total as the payment, a late fee on any — or on the team — as the runner's.
    private sealed record PerDay(
        string DefaultChip, IReadOnlyDictionary<int, string> ChipsByDay, TimeSpan? DefaultStart,
        IReadOnlyDictionary<int, TimeSpan> StartsByDay, string Paid, IReadOnlyDictionary<int, string> PaidByDay, bool Late,
        IReadOnlyList<int> LateDays, Fees AllFees)
    {
        public static PerDay Of(IReadOnlyList<XElement> starts, bool teamLate)
        {
            var chips = new Dictionary<int, string>();
            var times = new Dictionary<int, TimeSpan>();
            var payments = new Dictionary<int, string>();
            var lateDays = new List<int>();
            string? commonChip = null;
            TimeSpan? commonTime = null;
            var commonFees = new List<XElement>();
            foreach (var start in starts)
            {
                var day = PositiveInt(Attribute(start, "raceNumber"));
                var chip = Chip(start);
                var time = StartTime(start);
                var fees = Children(start, "AssignedFee").ToList();
                if (day is { } d)
                {
                    if (chip.Length > 0)
                        chips.TryAdd(d, chip);
                    if (time is { } t)
                        times.TryAdd(d, t);
                    var dayFees = Fees.Of(fees);
                    if (dayFees.Paid.Length > 0)
                        payments.TryAdd(d, dayFees.Paid);
                    if (dayFees.Late && !lateDays.Contains(d))
                        lateDays.Add(d);
                }
                else
                {
                    if (chip.Length > 0)
                        commonChip ??= chip;
                    commonTime ??= time;
                    commonFees.AddRange(fees);
                }
            }
            var all = Fees.Of(starts.SelectMany(s => Children(s, "AssignedFee")));
            var common = Fees.Of(commonFees);
            return new PerDay(
                commonChip ?? Chip(starts.FirstOrDefault()), chips,
                commonTime ?? StartTime(starts.FirstOrDefault()), times,
                payments.Count > 0 ? all.Paid : common.Paid, payments,
                common.Late || teamLate, lateDays, all);
        }
    }

    private static UofParticipant With(this UofParticipant participant, PerDay perDay) => participant with
    {
        Chip = perDay.DefaultChip,
        Chips = perDay.ChipsByDay,
        StartTime = perDay.DefaultStart,
        StartTimes = perDay.StartsByDay,
        Payment = perDay.Paid,
        Payments = perDay.PaidByDay,
        PaysRaisedFee = perDay.Late,
        RaisedFeeDays = perDay.LateDays
    };

    // The AssignedFee elements of an entry: the paid amount (their PaidAmount summed; blank when none or 0), the fee
    // (their Fee/Amount summed, a Fee/Percentage — Eventor's late surcharge — added on top; blank when none) and whether
    // any is a late fee (Fee@type="Late"). The currency is ignored.
    private sealed record Fees(string Paid, string Amount, bool Late)
    {
        public static Fees Of(IEnumerable<XElement> assigned)
        {
            decimal paid = 0m, amount = 0m, percent = 0m;
            bool hasAmount = false, late = false;
            foreach (var fee in assigned)
            {
                paid += ParseDecimal(Value(fee, "PaidAmount")) ?? 0m;
                var inner = Child(fee, "Fee");
                late |= string.Equals(inner is null ? null : Attribute(inner, "type"), "Late", StringComparison.OrdinalIgnoreCase);
                if (ParseDecimal(Value(inner, "Amount")) is { } a)
                {
                    amount += a;
                    hasAmount = true;
                }
                percent += ParseDecimal(Value(inner, "Percentage")) ?? 0m;
            }
            amount += amount * percent / 100m;
            return new Fees(
                paid > 0m ? PaymentValue.Format(paid) : string.Empty,
                hasAmount ? PaymentValue.Format(amount) : string.Empty,
                late);
        }
    }

    // The record's values for the additional fields: its plain ones (UofXmlParser.RawValues) plus the IOF ones the class
    // summary lists — contacts by type, the nationality's code and name, the requested services, the assigned fee.
    private static IReadOnlyDictionary<string, string> Raw(
        XElement? person, XElement? entry, Fees fees, IEnumerable<XElement> services)
    {
        var values = new Dictionary<string, string>(UofXmlParser.RawValues(person, entry), StringComparer.OrdinalIgnoreCase);
        foreach (var contacts in Children(person, "Contact").GroupBy(c => Attribute(c, "type") ?? string.Empty, StringComparer.OrdinalIgnoreCase))
        {
            var text = string.Join(", ", contacts.Select(c => c.Value.Trim()).Where(v => v.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase));
            if (contacts.Key.Length > 0 && text.Length > 0)
                values[ContactPrefix + contacts.Key] = text;
        }
        if (Child(person, "Nationality") is { } nationality)
        {
            if (Attribute(nationality, "code") is { Length: > 0 } code)
                values["Nationality"] = code;
            if (nationality.Value.Trim() is { Length: > 0 } country)
                values["Nationality:Name"] = country;
        }
        var quantities = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        foreach (var request in services)
        {
            var service = Value(Child(request, "Service"), "Name");
            if (service.Length == 0)
                continue;
            quantities[service] = quantities.GetValueOrDefault(service) + (ParseDecimal(Value(request, "RequestedQuantity")) ?? 1m);
        }
        foreach (var (service, quantity) in quantities)
            values[ServicePrefix + service] = PaymentValue.Format(quantity);
        if (fees.Amount.Length > 0)
            values["Fee"] = fees.Amount;
        return values;
    }

    /// <summary>The prefix of a contact's value among the record's values: «Contact:EmailAddress».</summary>
    internal const string ContactPrefix = "Contact:";

    /// <summary>The prefix of a requested service's quantity among the record's values: «Service:Прокат чипа».</summary>
    internal const string ServicePrefix = "Service:";

    // The file's <Event>: its name, start / end date and races.
    private static IofEventInfo? EventInfo(XElement root)
    {
        if (Child(root, "Event") is not { } ev)
            return null;
        var races = Children(ev, "Race")
            .Select(r => (Number: PositiveInt(Value(r, "RaceNumber")), Name: Value(r, "Name"), Date: DateOf(Child(r, "StartTime"))))
            .Where(r => r.Number is not null)
            .Select(r => new IofRaceInfo(r.Number!.Value, r.Name, r.Date))
            .ToList();
        return new IofEventInfo(Value(ev, "Name"), DateOf(Child(ev, "StartTime")), DateOf(Child(ev, "EndTime")), races);
    }

    // A DateAndOptionalTime's date (its first 10 characters — an xsd:date may carry an offset).
    private static DateOnly? DateOf(XElement? dateAndTime)
    {
        var text = Value(dateAndTime, "Date");
        return text.Length >= 10
               && DateOnly.TryParseExact(text[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? d
            : null;
    }

    // The leg of a member bib «100.2» / «101-2» / «101/2» (the same rule as IofXmlParser.SplitMemberBib).
    private static int? MemberBibLeg(string bib)
    {
        var parts = bib.Split(['-', '.', '/'], StringSplitOptions.TrimEntries);
        return parts.Length == 2 && PositiveInt(parts[0]) is not null ? PositiveInt(parts[1]) : null;
    }

    // The days of the Start elements' raceNumber attributes (a Start without one says nothing).
    private static IReadOnlyList<int> StartDays(IEnumerable<XElement> starts) =>
        Days(starts.Select(s => Attribute(s, "raceNumber") ?? string.Empty));

    // The clock of the dateTime in its own offset (the export writes «day + clock @ the day's offset»).
    private static TimeSpan? StartTime(XElement? start) =>
        DateTimeOffset.TryParse(Value(start, "StartTime"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var t)
            ? t.TimeOfDay
            : null;

    private static IReadOnlyList<int> Days(IEnumerable<string> values) =>
        values.Select(PositiveInt).OfType<int>().Distinct().Order().ToList();

    private static int? PositiveInt(string? text) =>
        int.TryParse(text?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n > 0 ? n : null;

    // An xsd:decimal / xsd:double («150», «150.50», «1»); null when blank or not a number.
    private static decimal? ParseDecimal(string? text) =>
        decimal.TryParse(text?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null;

    private static string? Attribute(XElement element, string localName) =>
        element.Attributes().FirstOrDefault(a => a.Name.LocalName == localName)?.Value.Trim();

    // «NationalRegion» is the region, any other type the club.
    private static (string Club, string Region) Organisation(XElement? organisation)
    {
        var name = Value(organisation, "Name");
        return organisation is not null && string.Equals(Attribute(organisation, "type"), "NationalRegion", StringComparison.OrdinalIgnoreCase)
            ? (string.Empty, name)
            : (name, string.Empty);
    }

    // Person@sex: «M» / «F» (IOF 3.0 PersonSex); anything else — none.
    private static Enums.Sex? SexOf(XElement? person) =>
        (person is null ? null : Attribute(person, "sex")) switch
        {
            "M" or "m" => Enums.Sex.Male,
            "F" or "f" => Enums.Sex.Female,
            _ => null
        };

    // Person/Id type="FSOU"; an untyped Id counts only when it is the person's only Id.
    private static string FsouCode(XElement? person)
    {
        var ids = Children(person, "Id").ToList();
        var fsou = ids.FirstOrDefault(i => string.Equals(Attribute(i, "type"), "FSOU", StringComparison.OrdinalIgnoreCase));
        if (fsou is null && ids.Count == 1 && string.IsNullOrEmpty(Attribute(ids[0], "type")))
            fsou = ids[0];
        return fsou?.Value.Trim() ?? string.Empty;
    }

    // «Прізвище Ім'я», the roster's convention.
    private static string FullName(XElement? person)
    {
        var name = Child(person, "Name");
        return string.Join(' ', new[] { Value(name, "Family"), Value(name, "Given") }.Where(s => s.Length > 0));
    }

    // xsd:date may carry an offset («2005-03-14+05:00»): only its first 10 characters are the date.
    private static DateTimeOffset? BirthDate(XElement? person)
    {
        var text = Value(person, "BirthDate");
        return text.Length >= 10
               && DateOnly.TryParseExact(text[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? new DateTimeOffset(d.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero)
            : null;
    }

    // Several cards (ControlCard/@punchingSystem): the SportIdent one, else one without a system, else the first;
    // "0" is none.
    private static string Chip(XElement? entry)
    {
        var cards = Children(entry, "ControlCard").ToList();
        var card = cards.FirstOrDefault(c => Attribute(c, "punchingSystem")?.ToUpperInvariant() is "SI" or "SPORTIDENT")
                   ?? cards.FirstOrDefault(c => string.IsNullOrEmpty(Attribute(c, "punchingSystem")))
                   ?? cards.FirstOrDefault();
        var chip = card?.Value.Trim() ?? string.Empty;
        return chip is "0" ? string.Empty : chip;
    }

    private static IEnumerable<XElement> Children(XElement? parent, string localName) =>
        parent?.Elements().Where(e => e.Name.LocalName == localName) ?? [];

    private static XElement? Child(XElement? parent, string localName) => Children(parent, localName).FirstOrDefault();

    private static string Value(XElement? parent, string localName) => (Child(parent, localName)?.Value ?? string.Empty).Trim();
}
