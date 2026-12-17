namespace OrientPyx.BusinessLogic.Services.Text;

/// <summary>
/// Natural (human) string order: digit runs are compared by numeric value, the rest case-insensitively. So «Ж12» sorts
/// before «Ж105» and «КП-9» before «КП-10», instead of the plain text order («Ж105» before «Ж12»). The tables' sort
/// (SheetTable) and the group list of the team standings use it.
/// </summary>
public static class NaturalText
{
    public static IComparer<string?> Comparer { get; } = Comparer<string?>.Create(Compare);

    public static int Compare(string? sa, string? sb)
    {
        sa ??= string.Empty;
        sb ??= string.Empty;

        int ia = 0, ib = 0;
        while (ia < sa.Length && ib < sb.Length)
        {
            char ca = sa[ia], cb = sb[ib];
            bool da = char.IsDigit(ca), db = char.IsDigit(cb);

            if (da && db)
            {
                // Skip leading zeros so "007" and "7" compare equal in magnitude.
                int sa0 = ia, sb0 = ib;
                while (ia < sa.Length && sa[ia] == '0') ia++;
                while (ib < sb.Length && sb[ib] == '0') ib++;

                int na = ia; while (na < sa.Length && char.IsDigit(sa[na])) na++;
                int nb = ib; while (nb < sb.Length && char.IsDigit(sb[nb])) nb++;

                int lenA = na - ia, lenB = nb - ib;
                if (lenA != lenB)
                    return lenA < lenB ? -1 : 1; // more (non-zero) digits = larger number
                for (int k = 0; k < lenA; k++)
                {
                    char xa = sa[ia + k], xb = sb[ib + k];
                    if (xa != xb)
                        return xa < xb ? -1 : 1;
                }
                ia = na; ib = nb;
                // Equal magnitude: the one with fewer leading zeros sorts first for a stable order.
                if (ia - sa0 != ib - sb0)
                    return (ia - sa0) < (ib - sb0) ? -1 : 1;
            }
            else if (da != db)
            {
                // A digit run sorts before a non-digit at the same position ("1" before "a").
                return da ? -1 : 1;
            }
            else
            {
                char la = char.ToUpperInvariant(ca), lb = char.ToUpperInvariant(cb);
                if (la != lb)
                    return string.Compare(la.ToString(), lb.ToString(), StringComparison.CurrentCulture);
                ia++; ib++;
            }
        }

        return (sa.Length - ia).CompareTo(sb.Length - ib);
    }
}
