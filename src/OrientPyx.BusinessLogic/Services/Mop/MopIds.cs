using System.Globalization;
using System.Text;

namespace OrientPyx.BusinessLogic.Services.Mop;

/// <summary>
/// The integer ids MOP 2.0 and the MeOS API give a runner, a team, a class, a club and a control. Our entities have
/// Guids, so an id is computed from the Guid: no table, the same on every machine (host and stations) and every run.
/// <list type="bullet">
/// <item>An entity: FNV-1a over the Guid's 16 bytes, cut to 31 bits, 0 → 1 (<see cref="Of"/>). A set of one kind in one
/// competition goes through <see cref="Assign"/>: where two meet, the smaller Guid keeps the id and the larger takes +1
/// until free.</item>
/// <item>A control: a numeric code is its own id (31 → 31); another code hashes into
/// [<see cref="HashedControlFloor"/>, <see cref="RepeatStep"/>) — above every SPORTident code (<see cref="Control"/>,
/// <see cref="AssignControls"/>). The k-th repeated use of a control in one course is id + 100000·k, MeOS's
/// <c>courseControlId</c> (<see cref="CourseControls"/>).</item>
/// </list>
/// </summary>
public static class MopIds
{
    /// <summary>What MeOS adds to a control's id per repeated use in one course (<c>oControl::getCourseControlIdFromIdIndex</c>).</summary>
    public const int RepeatStep = 100000;

    /// <summary>The lowest id of a control with a non-numeric code.</summary>
    public const int HashedControlFloor = 10000;

    private const uint FnvOffset = 2166136261;
    private const uint FnvPrime = 16777619;

    /// <summary>The id of one entity, 1 … <see cref="int.MaxValue"/>. Two entities may meet — use <see cref="Assign"/>
    /// for a set.</summary>
    public static int Of(Guid id)
    {
        Span<byte> bytes = stackalloc byte[16];
        id.TryWriteBytes(bytes); // the same byte order on every platform
        var hash = (int)(Fnv(bytes) & 0x7FFFFFFF);
        return hash == 0 ? 1 : hash;
    }

    /// <summary>
    /// The ids of one kind of entity of a competition, all different: each its <see cref="Of"/>; on a collision the
    /// smaller Guid keeps the id and the larger takes the next free one. The same set gives the same ids everywhere,
    /// whatever its order.
    /// </summary>
    public static IReadOnlyDictionary<Guid, int> Assign(IEnumerable<Guid> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var ordered = ids.Distinct().Order().ToList();
        var result = new Dictionary<Guid, int>(ordered.Count);
        var taken = new HashSet<int>();
        var displaced = new List<Guid>();
        // Every entity claims its own id first, so a displaced one never takes the id another entity hashes to.
        foreach (var id in ordered)
        {
            var own = Of(id);
            if (taken.Add(own))
                result[id] = own;
            else
                displaced.Add(id);
        }
        foreach (var id in displaced)
        {
            var next = Of(id);
            do
                next = next == int.MaxValue ? 1 : next + 1;
            while (!taken.Add(next));
            result[id] = next;
        }
        return result;
    }

    /// <summary>The id of a control code: 1 … 99999 written as a number → that number; anything else → a hash in
    /// [<see cref="HashedControlFloor"/>, <see cref="RepeatStep"/>). Two codes may meet — use <see cref="AssignControls"/>.</summary>
    public static int Control(string code)
    {
        ArgumentNullException.ThrowIfNull(code);
        var key = code.Trim();
        return Numeric(key) ?? Hashed(key);
    }

    /// <summary>
    /// The ids of a competition's control codes (trimmed, case-insensitive), all different: numeric codes keep their
    /// number («31» before «031» of the same number), then the other codes in ordinal order take their hash; a code that
    /// meets one taken moves on by one within the hashed range. The same codes give the same ids everywhere.
    /// </summary>
    public static IReadOnlyDictionary<string, int> AssignControls(IEnumerable<string> codes)
    {
        ArgumentNullException.ThrowIfNull(codes);
        var keys = codes.Select(c => c.Trim()).Where(c => c.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(c => Numeric(c) is null)
            .ThenBy(c => Numeric(c) is { } n && c == n.ToString(CultureInfo.InvariantCulture) ? 0 : 1)
            .ThenBy(c => c.ToUpperInvariant(), StringComparer.Ordinal).ToList();
        var result = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var taken = new HashSet<int>();
        var displaced = new List<string>();
        foreach (var key in keys)
        {
            var own = Numeric(key) ?? Hashed(key);
            if (taken.Add(own))
                result[key] = own;
            else
                displaced.Add(key); // «031» after «31», or two codes of one hash
        }
        foreach (var key in displaced)
        {
            var next = Hashed(key);
            while (!taken.Add(next))
                next = next + 1 >= RepeatStep ? HashedControlFloor : next + 1;
            result[key] = next;
        }
        return result;
    }

    /// <summary>
    /// A course's controls in order as MeOS course-control ids: the control's id (from <paramref name="ids"/>, else
    /// <see cref="Control"/>), plus <see cref="RepeatStep"/>·k for its k-th repeat in the course («31 32 31» → 31, 32,
    /// 100031).
    /// </summary>
    public static IReadOnlyList<int> CourseControls(IEnumerable<string> codes, IReadOnlyDictionary<string, int>? ids = null)
    {
        ArgumentNullException.ThrowIfNull(codes);
        var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var result = new List<int>();
        foreach (var raw in codes)
        {
            var code = raw.Trim();
            var id = ids is not null && ids.TryGetValue(code, out var known) ? known : Control(code);
            var repeat = seen.GetValueOrDefault(code);
            seen[code] = repeat + 1;
            result.Add(id + RepeatStep * repeat);
        }
        return result;
    }

    private static int? Numeric(string code) =>
        int.TryParse(code, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n is > 0 and < RepeatStep ? n : null;

    private static int Hashed(string code) =>
        HashedControlFloor + (int)(Fnv(Encoding.UTF8.GetBytes(code.ToUpperInvariant())) % (RepeatStep - HashedControlFloor));

    private static uint Fnv(ReadOnlySpan<byte> bytes)
    {
        var hash = FnvOffset;
        foreach (var b in bytes)
        {
            hash ^= b;
            hash *= FnvPrime;
        }
        return hash;
    }
}
