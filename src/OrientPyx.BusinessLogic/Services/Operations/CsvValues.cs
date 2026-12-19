using System.Globalization;

namespace OrientPyx.BusinessLogic.Services.Operations;

/// <summary>What a cell of a CSV / Excel participant table reads as — shared by the import and its guessers.</summary>
public static class CsvValues
{
    /// <summary>The date spellings the import reads (an Excel date cell arrives as dd.MM.yyyy).</summary>
    public static IReadOnlyList<string> DateFormats { get; } = ["dd.MM.yyyy", "d.M.yyyy", "yyyy-MM-dd", "dd/MM/yyyy", "d/M/yyyy"];

    /// <summary>Reads a date in one of <see cref="DateFormats"/>.</summary>
    public static bool TryDate(string? value, out DateTime date) =>
        DateTime.TryParseExact((value ?? string.Empty).Trim(), DateFormats.ToArray(), CultureInfo.InvariantCulture,
            DateTimeStyles.None, out date);

    /// <summary>True for a date in one of <see cref="DateFormats"/>.</summary>
    public static bool IsDate(string? value) => TryDate(value, out _);

    /// <summary>True for a non-empty run of the digits 0–9 and nothing else.</summary>
    public static bool IsDigits(string? value) => !string.IsNullOrEmpty(value) && value.All(char.IsAsciiDigit);
}
