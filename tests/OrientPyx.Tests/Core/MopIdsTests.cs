using OrientPyx.BusinessLogic.Services.Mop;

namespace OrientPyx.Tests.Core;

/// <summary>
/// The integer ids of MOP and the MeOS API (plan stage 0.3): the same on every run and machine, distinct within a
/// competition (a real FNV collision resolved by Guid order), and MeOS's course-control ids for repeated controls.
/// </summary>
public sealed class MopIdsTests
{
    [Fact]
    public void Of_IsTheFnvHashOfTheGuidBytes_StableAcrossRuns()
    {
        // FNV-1a over the 16 bytes of Guid.ToByteArray, cut to 31 bits — fixed here, so a change of the formula (and
        // every id a server already holds) fails the test.
        Assert.Equal(1944626133, MopIds.Of(Guid.Parse("01234567-89ab-cdef-0123-456789abcdef")));
        foreach (var id in Enumerable.Range(0, 2000).Select(Numbered))
            Assert.InRange(MopIds.Of(id), 1, int.MaxValue);
    }

    [Fact]
    public void Assign_ResolvesACollision_TheLargerGuidTakesTheNextId()
    {
        var (a, b) = (CollisionA, CollisionB);
        var shared = MopIds.Of(a);
        Assert.Equal(shared, MopIds.Of(b));
        var (smaller, larger) = a.CompareTo(b) < 0 ? (a, b) : (b, a);

        var ids = MopIds.Assign([larger, smaller]);
        Assert.Equal(shared, ids[smaller]);
        Assert.Equal(shared == int.MaxValue ? 1 : shared + 1, ids[larger]);
        // The order of the set does not matter, nor a repeated entity.
        Assert.Equal(ids, MopIds.Assign([smaller, larger, smaller]));
    }

    [Fact]
    public void Assign_GivesEveryEntityItsOwnId_AndUndisplacedOnesTheirHash()
    {
        var all = Enumerable.Range(1, 120_000).Select(Numbered).ToList();
        var ids = MopIds.Assign(all);
        Assert.Equal(all.Count, ids.Values.Distinct().Count());
        var hashes = all.GroupBy(MopIds.Of).ToDictionary(g => g.Key, g => g.Min());
        // The smallest Guid of every hash keeps it.
        Assert.All(hashes, h => Assert.Equal(h.Key, ids[h.Value]));
    }

    [Fact]
    public void Control_NumericCodeIsItsNumber_OtherCodesHashAboveEverySportIdentCode()
    {
        Assert.Equal(31, MopIds.Control("31"));
        Assert.Equal(31, MopIds.Control(" 031 "));
        Assert.Equal(80569, MopIds.Control("S1")); // fixed: the hash of «S1»
        Assert.Equal(MopIds.Control("s1"), MopIds.Control("S1"));
        foreach (var code in new[] { "0", "100000", "А1", "F", "-5" })
            Assert.InRange(MopIds.Control(code), MopIds.HashedControlFloor, MopIds.RepeatStep - 1);
    }

    [Fact]
    public void CourseControls_ARepeatedControlGetsMeOsCourseControlId()
    {
        Assert.Equal([31, 32, 100031, 33, 200031], MopIds.CourseControls(["31", "32", "31", "33", "31"]));
        var ids = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { ["A"] = 12345 };
        Assert.Equal([12345, 112345], MopIds.CourseControls(["A", "a"], ids));
    }

    [Fact]
    public void AssignControls_KeepsNumbers_AndSeparatesCodesThatMeet()
    {
        // Two non-numeric codes of one hash, found deterministically.
        var seen = new Dictionary<int, string>();
        string? first = null, second = null;
        for (var i = 0; first is null; i++)
        {
            var code = $"K{i}";
            if (seen.TryGetValue(MopIds.Control(code), out var other))
                (first, second) = (other, code);
            else
                seen[MopIds.Control(code)] = code;
        }

        var (one, two) = (first, second!);
        var ids = MopIds.AssignControls([two, "31", one, "031", "32"]);
        Assert.Equal(31, ids["31"]);
        Assert.Equal(32, ids["32"]);
        Assert.NotEqual(31, ids["031"]); // the same number under another code moves into the hashed range
        Assert.InRange(ids["031"], MopIds.HashedControlFloor, MopIds.RepeatStep - 1);
        var (low, high) = string.CompareOrdinal(one, two) < 0 ? (one, two) : (two, one);
        Assert.Equal(MopIds.Control(low), ids[low]); // the ordinal-first keeps its hash
        Assert.NotEqual(ids[low], ids[high]);
        Assert.Equal(5, ids.Values.Distinct().Count());
        Assert.Equal(ids, MopIds.AssignControls(["32", "031", one, "31", two]));
    }

    private static Guid Numbered(int i) => new(i, 0, 0, new byte[8]);

    // Two Guids with the same id (1176935447), found once by a birthday search over random Guids (52 926 draws). Kept
    // as constants: the numbered Guids above differ in four bytes only, and FNV-1a over them hardly ever meets — no
    // pair among the first 67 million, so searching them took ~50 s and a dictionary of several GB.
    private static readonly Guid CollisionA = Guid.Parse("81143064-e2da-7771-0612-a88be8ea4680");
    private static readonly Guid CollisionB = Guid.Parse("a002aee8-e613-830a-773b-225a9aee4b57");
}
