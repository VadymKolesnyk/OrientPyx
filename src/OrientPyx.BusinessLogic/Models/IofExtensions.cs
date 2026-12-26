namespace OrientPyx.BusinessLogic.Models;

/// <summary>
/// OrientPyx's own part of an IOF 3.0 file: what the standard has no element for, written into its <c>Extensions</c>
/// elements in the namespace <see cref="Namespace"/> (prefix <c>ua:</c>). The namespace is an identifier, never fetched;
/// its last number is the format's version — a new element keeps it, a changed meaning gets the next one. The format is
/// described at that address on the documentation site; keep both in step.
/// </summary>
public static class IofExtensions
{
    public const string Namespace = "https://vadymkolesnyk.github.io/OrientPyx/iof/ua/1";
    public const string Prefix = "ua";

    // Person/Extensions
    public const string Club = "Club";
    public const string Region = "Region";
    public const string SportsSchool = "SportsSchool";
    public const string Rank = "Rank";
    public const string Coach = "Coach";
    public const string Representative = "Representative";
    public const string SportsSociety = "SportsSociety";
    public const string FsouMember = "FsouMember";
    public const string ScoringTeamNumber = "ScoringTeamNumber";

    // Result/Extensions
    public const string AwardedRank = "AwardedRank";
    public const string RawTime = "RawTime";
    public const string NeutralTime = "NeutralTime";
    public const string RankingPlace = "RankingPlace";

    // Both: an additional field of the person, a plugin's column of the result.
    public const string Field = "Field";
    public const string KeyAttribute = "key";
    public const string LabelAttribute = "label";
    public const string KindAttribute = "kind";
    public const string NameAttribute = "name";

    // ── What the user can leave out (IofExportSettings.HiddenFields): the element's name, with these exceptions.

    /// <summary>The person's elements, in file order; <see cref="Region"/> stands for the second affiliation, whichever it is.</summary>
    public static readonly IReadOnlyList<string> PersonChoices =
        [Region, SportsSchool, Rank, Coach, Representative, SportsSociety, FsouMember, ScoringTeamNumber];

    /// <summary>The result's elements, in file order.</summary>
    public static readonly IReadOnlyList<string> ResultChoices = [AwardedRank, RawTime, NeutralTime, RankingPlace];

    /// <summary>The choice of one additional participant field.</summary>
    public static string FieldChoice(string key) => "Field:" + key;

    /// <summary>The choice of one plugin column of the results.</summary>
    public static string ColumnChoice(string key) => "Column:" + key;
}

/// <summary>One <c>ua:</c> element: its name, text and attributes in order.</summary>
public sealed record IofExtension(string Name, string Value)
{
    public IReadOnlyList<KeyValuePair<string, string>> Attributes { get; init; } = [];
}
