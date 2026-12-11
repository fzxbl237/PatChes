using System.Globalization;
using Pinnacle21.Define.Models;

namespace Pinnacle21.Define.Util;

public static class KeyVariableUtils
{
    private static readonly IList<string> EmptyKeys = Array.AsReadOnly(Array.Empty<string>());
    public static IList<string> ParseKeyVariables(string? keys) => JavaText.IsBlank(keys) ? EmptyKeys : keys!.Split(',').Select(JavaText.TrimToNull).Where(key => key is not null).Select(key => key!.ToUpper(CultureInfo.CurrentCulture)).ToList();
    public static List<Item> GetKeyVariables(Study study, ItemGroup group, string? keys) => ParseKeyVariables(keys).Select(key => GetKeyVariable(study, group, key)).OfType<Item>().ToList();
    public static List<Item> GetKeyVariableItems(Study study, ItemGroup group) => SortedKeys(study, group).Select(key => key.Item).ToList();
    public static string? GetKeyVariablesText(Study study, ItemGroup group)
    {
        var text = string.Join(", ", SortedKeys(study, group).Select(key => key.Name ?? "null"));
        return text.Length == 0 ? null : text;
    }
    private static Item? GetKeyVariable(Study study, ItemGroup group, string key)
    {
        if (!key.StartsWith("QNAM.", StringComparison.Ordinal)) return group.GetItem(key);
        if (group.IsSuppqual) return null;
        var supplement = study.GetItemGroup(group.SuppName);
        var qval = supplement?.GetItem("QVAL");
        var list = qval is null ? null : study.GetValueList(qval.ValueListOid);
        var item = list?.GetItems().FirstOrDefault();
        var where = item is null ? null : study.GetWhereClause(item.WhereClauseOid);
        if (where?.GetRangeChecks().Count != 1) return null;
        var check = where.GetRangeCheck(0);
        var compared = study.GetItemByOid((check.ItemGroupOid ?? "null") + "." + (check.ItemOid ?? "null"));
        return compared?.Name == "QNAM" && check.Comparator == "EQ" && check.GetValues().Count == 1 && check.GetValues().First() == key[5..] ? item : null;
    }
    private static IEnumerable<KeyVariable> SortedKeys(Study study, ItemGroup group)
    {
        var keys = group.GetItems().Where(item => item.KeySequence.HasValue).Select(item => new KeyVariable(item, item.Name, false)).ToList();
        var supplement = group.SuppName == group.Name ? null : study.GetItemGroup(group.SuppName);
        var qval = supplement?.GetItem("QVAL");
        var list = qval?.ValueListOid is null ? null : study.GetValueList(qval.ValueListOid);
        if (supplement is not null && list is not null)
            foreach (var item in list.GetItems())
            {
                if (item.KeySequence is null || item.WhereClauseOid is null) continue;
                var where = study.GetWhereClause(item.WhereClauseOid);
                if (where?.GetRangeChecks().Count != 1) continue;
                var check = where.GetRangeCheck(0);
                if (check.Comparator != "EQ" || check.GetValues().Count != 1 || supplement.GetItem(check.ItemOid)?.Name != "QNAM") continue;
                keys.Add(new KeyVariable(item, "QNAM." + check.Value, true));
            }
        return keys.OrderBy(key => key.Item.KeySequence).ThenBy(key => key.Supplemental)
            .ThenBy(key => Order(key.Item.Order) is null).ThenBy(key => Order(key.Item.Order))
            .ThenBy(key => key.Name is null).ThenBy(key => key.Name, StringComparer.Ordinal);
    }
    private static int? Order(string? value) => JavaText.TryParseInteger(value, out var parsed) ? parsed : null;
    private sealed record KeyVariable(Item Item, string? Name, bool Supplemental);
}
