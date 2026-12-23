namespace OrientPyx.BusinessLogic.Models;

/// <summary>A chip number as it is stored: with no spaces anywhere («90 01 234» typed or pasted from a list = «9001234» —
/// a chip never has one, and with it the read-out would not find its runner).</summary>
public static class ChipText
{
    public static string Clean(string? chip)
    {
        if (string.IsNullOrEmpty(chip))
            return string.Empty;
        return chip.Any(IsNoise) ? string.Concat(chip.Where(c => !IsNoise(c))) : chip;
    }

    // White space (the no-break one included) and the invisible characters a copied cell may carry.
    private static bool IsNoise(char c) =>
        char.IsWhiteSpace(c) || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format;
}
