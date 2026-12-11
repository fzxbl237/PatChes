using Pinnacle21.Define.Models;

namespace Pinnacle21.Define.Util;

public static class Templates
{
    public const string RangeCheckDelimiter = ", ";
    public static string GenerateWhereClauseOid(IEnumerable<RangeCheck> checks)
    {
        var sorted = Sort(checks);
        return string.Concat(sorted.Select(check => $"{check.ItemGroupOid ?? "null"}.{check.ItemOid}.{check.Comparator ?? "null"}."))
            + string.Concat(sorted.SelectMany(check => check.GetValues()));
    }
    public static string GenerateWhereClauseString(IEnumerable<RangeCheck> checks) => string.Join(" AND ", Sort(checks).Select(check =>
        $"{check.ItemGroupOid ?? "null"}.{check.ItemOid}.{check.Comparator ?? "null"}." + (check.GetValues().Count > 1 ? " (" + string.Join(", ", check.GetValues()) + ") " : string.Join(", ", check.GetValues()))));
    private static List<RangeCheck> Sort(IEnumerable<RangeCheck> checks)
    {
        var sorted = new List<RangeCheck>();
        foreach (var check in checks)
        {
            if (check.ItemOid is null) continue;
            if (check.ItemOid.EndsWith("testcd", StringComparison.OrdinalIgnoreCase) || check.ItemOid.EndsWith("qnam", StringComparison.OrdinalIgnoreCase)) sorted.Insert(0, check);
            else sorted.Add(check);
        }
        return sorted;
    }
}
