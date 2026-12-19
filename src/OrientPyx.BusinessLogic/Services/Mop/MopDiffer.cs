using OrientPyx.BusinessLogic.Models.Mop;

namespace OrientPyx.BusinessLogic.Services.Mop;

/// <summary>
/// What a MOP server has, and what to send it next (MeOS <c>InfoCompetition::getDiffXML</c>). It keeps the XML of every
/// element the server accepted, by (kind, id); <see cref="Prepare"/> compares a new document with it: the first time,
/// after <see cref="Reset"/> («Надіслати все заново», a <c>BADCMP</c>) and when a class or a control is gone, the whole
/// document (<c>&lt;MOPComplete&gt;</c>); otherwise only the new and changed elements plus a delete marker for each gone
/// competitor, team and organisation (<c>&lt;MOPDiff&gt;</c>). A competitor whose splits are all gone (a read-out taken
/// off) also sends everything: MOP has no way to clear a <c>&lt;radio&gt;</c> — a receiver keeps the old one when the
/// element comes without it (MeOS's own server does), and MeOS never sends an empty one. A package counts as sent only after
/// <see cref="Commit"/> — call it when the server answered OK to every part; until then the next package carries the same
/// changes again. Not thread-safe: one differ per output.
/// </summary>
public sealed class MopDiffer
{
    /// <summary>MeOS sends at most this many top-level elements per POST.</summary>
    public const int ChunkSize = 64;

    private Dictionary<MopKey, string> _accepted = [];
    private bool _complete = true;

    /// <summary>The next package sends the whole document again.</summary>
    public void Reset() => _complete = true;

    /// <summary>The package that brings the server from what it accepted to <paramref name="document"/>; empty when
    /// nothing changed.</summary>
    public MopPackage Prepare(MopDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var elements = MopXml.Elements(document);
        var state = elements.ToDictionary(e => e.Key, e => e.Xml);

        // MeOS has no delete for a class or a control: their loss sends everything again; so does a <radio> to clear.
        var complete = _complete
            || _accepted.Keys.Any(k => k.Kind is MopKind.Class or MopKind.Control && !state.ContainsKey(k))
            || _accepted.Any(a => a.Key.Kind == MopKind.Competitor && HasRadio(a.Value)
                                  && state.TryGetValue(a.Key, out var now) && !HasRadio(now));
        if (complete)
            return new MopPackage(true, elements.Select(e => e.Xml).ToList(), state);

        var changes = new List<string>();
        foreach (var key in _accepted.Keys
                     .Where(k => !state.ContainsKey(k))
                     .OrderBy(k => k.Kind is MopKind.Organisation ? 0 : k.Kind is MopKind.Team ? 1 : 2)
                     .ThenBy(k => k.Id))
            changes.Add(MopXml.Delete(key));
        changes.AddRange(elements
            .Where(e => !_accepted.TryGetValue(e.Key, out var sent) || !string.Equals(sent, e.Xml, StringComparison.Ordinal))
            .Select(e => e.Xml));
        return new MopPackage(false, changes, state);
    }

    // A <cmp> with splits: its <radio> starts a line (a name or a value never holds a raw «<»).
    private static bool HasRadio(string competitor) => competitor.Contains("\n<radio>", StringComparison.Ordinal);

    /// <summary>The server accepted every part of <paramref name="package"/>: it becomes what the server has.</summary>
    public void Commit(MopPackage package)
    {
        ArgumentNullException.ThrowIfNull(package);
        _accepted = new Dictionary<MopKey, string>(package.State);
        _complete = false;
    }
}

/// <summary>
/// One send: whole (<see cref="Complete"/>) or the changes, as top-level elements. <see cref="Documents"/> cuts it into
/// POST bodies of <see cref="MopDiffer.ChunkSize"/> elements, each a whole XML document — the first of a complete send is
/// <c>&lt;MOPComplete&gt;</c> (the server starts over), the rest <c>&lt;MOPDiff&gt;</c> that add to it, as MeOS does.
/// </summary>
public sealed class MopPackage
{
    internal MopPackage(bool complete, IReadOnlyList<string> elements, IReadOnlyDictionary<MopKey, string> state)
    {
        Complete = complete;
        Elements = elements;
        State = state;
    }

    public bool Complete { get; }

    /// <summary>The top-level elements to send, in order.</summary>
    public IReadOnlyList<string> Elements { get; }

    /// <summary>Nothing to send.</summary>
    public bool IsEmpty => Elements.Count == 0;

    // What the server has once the package is accepted.
    internal IReadOnlyDictionary<MopKey, string> State { get; }

    /// <summary>The POST bodies.</summary>
    public IReadOnlyList<string> Documents(int chunkSize = MopDiffer.ChunkSize)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(chunkSize, 1);
        return Elements.Chunk(chunkSize)
            .Select((chunk, i) => MopXml.Document(Complete && i == 0, chunk))
            .ToList();
    }
}
