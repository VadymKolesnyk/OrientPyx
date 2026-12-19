namespace OrientPyx.BusinessLogic.Models.Mop;

/// <summary>
/// A MOP 2.0 document (Melin Online Protocol, MeOS <c>infoserver.cpp</c>): the values-only tree <c>Services/Mop/MopXml</c> writes
/// as <c>&lt;MOPComplete&gt;</c> / <c>&lt;MOPDiff&gt;</c>. Ids are the integer ids of <c>MopIds</c>; every time is in tenths of a second.
/// Elements of a kind are in id order, as MeOS writes them.
/// </summary>
public sealed record MopDocument(
    MopCompetition Competition,
    IReadOnlyList<MopControl> Controls,
    IReadOnlyList<MopClass> Classes,
    IReadOnlyList<MopOrganisation> Organisations,
    IReadOnlyList<MopTeam> Teams,
    IReadOnlyList<MopCompetitor> Competitors);

/// <summary><c>&lt;competition date organizer homepage zerotime&gt;name&lt;/competition&gt;</c> — the date «yyyy-MM-dd», the zero time
/// «HH:mm:ss».</summary>
public sealed record MopCompetition(string Name, string Date, string Organizer, string Homepage, string ZeroTime);

/// <summary><c>&lt;ctrl id offline="true"&gt;name&lt;/ctrl&gt;</c> — always «offline»: there are no radio controls, the splits come
/// with the read-out.</summary>
public sealed record MopControl(int Id, string Name);

/// <summary><c>&lt;cls id ord radio len&gt;name&lt;/cls&gt;</c>: <see cref="Radio"/> = the control ids of each leg (one leg outside a
/// relay), written «a,b;c,d»; <see cref="Length"/> in metres, 0 = not written.</summary>
public sealed record MopClass(int Id, int Order, IReadOnlyList<IReadOnlyList<int>> Radio, int Length, string Name);

/// <summary><c>&lt;org id&gt;name&lt;/org&gt;</c> — a club or a region (one affiliation per runner).</summary>
public sealed record MopOrganisation(int Id, string Name);

/// <summary>
/// <c>&lt;base org cls stat [prel] st rt [bib]&gt;name&lt;/base&gt;</c> of a competitor or a team: <see cref="Start"/> = tenths since
/// midnight (-1 = none), <see cref="RunningTime"/> = tenths (0 = none), <see cref="Status"/> a <see cref="MopStatus"/>.
/// </summary>
public sealed record MopBase(
    int Organisation, int Class, MopStatus Status, bool Preliminary, int Start, int RunningTime, string Bib, string Name);

/// <summary>One split of <c>&lt;radio&gt;</c>: the control id and the running time to it, in tenths.</summary>
public sealed record MopRadioTime(int Control, int Time);

/// <summary><c>&lt;cmp id card&gt;&lt;base/&gt;&lt;radio/&gt;&lt;input it tstat/&gt;&lt;/cmp&gt;</c> — <see cref="InputTime"/> / <see cref="InputStatus"/>
/// are the total before this race (previous days, or the team before this relay leg) combined with the runner's own
/// status as MeOS does.</summary>
public sealed record MopCompetitor(
    int Id, int Card, MopBase Base, IReadOnlyList<MopRadioTime> Radio, int InputTime, MopStatus InputStatus);

/// <summary><c>&lt;tm id&gt;&lt;base/&gt;&lt;r&gt;a;b;c&lt;/r&gt;&lt;/tm&gt;</c> — <see cref="Legs"/> = the competitor id per leg, 0 for a leg
/// nobody runs.</summary>
public sealed record MopTeam(int Id, MopBase Base, IReadOnlyList<int> Legs);

/// <summary>The MOP / MeOS status codes (<c>RunnerStatus</c>).</summary>
public enum MopStatus
{
    /// <summary>Not started yet, running or not read.</summary>
    Unknown = 0,
    OK = 1,
    MissingPunch = 3,
    DidNotFinish = 4,
    Disqualified = 5,
    OverTime = 6,
    /// <summary>«Поза конкурсом»: has a result, takes no place.</summary>
    OutOfCompetition = 15,
    DidNotStart = 20
}
