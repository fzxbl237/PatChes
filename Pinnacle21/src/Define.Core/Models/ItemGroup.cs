using System.Globalization;
using System.Text.RegularExpressions;

namespace Pinnacle21.Define.Models;

public sealed class ItemGroup : MappedBeanModel
{
    private readonly Dictionary<string, int> keys = new(StringComparer.Ordinal);
    private Dictionary<ValueTuple<string?>, Item> items = [];
    private readonly Dictionary<string, Item> itemsByOid = new(StringComparer.Ordinal);
    private readonly Dictionary<ValueTuple<string?>, RuleRef> ruleRefs = [];
    public void AddRuleRef(RuleRef reference) => ruleRefs[new(reference.RuleId)] = reference;
    public List<RuleRef> GetRuleRefs() => ruleRefs.Values.ToList();
    public string? Oid { get; set => field = JavaText.Trim(value); }
    public string? GetOID() => Oid;
    public ItemGroup SetOID(string? value) => SetOid(value);
    public string? Name { get; set => field = JavaText.Trim(value); }
    public string? Description { get; set => field = JavaText.Trim(value); }
    public string? Structure { get; set => field = JavaText.Trim(value); }
    public string? Category { get; set => field = JavaText.Trim(value); }
    public string? Purpose { get; set => field = JavaText.Trim(value); }
    public string? IsRepeating { get; set => field = JavaText.Trim(value); }
    public string? IsReferenceData { get; set => field = JavaText.Trim(value); }
    public string? CommentOid { get; set => field = JavaText.Trim(value); }
    public string? StandardOid { get; set; }
    public string? NonStandard { get; set; }
    public bool IsNonStandard => NonStandard == "Yes";
    public string? GetIsNonStandardString() => NonStandard;
    public bool GetHasNoData() => HasNoData;
    public string? HasNoDataString { get; set; }
    public bool HasNoData => HasNoDataString == "Yes";
    public string? GetHasNoDataString() => HasNoDataString;
    public ItemGroup SetNonStandard(bool value) { NonStandard = value ? "Yes" : null; return this; }
    public ItemGroup SetHasNoData(bool value) { HasNoDataString = value ? "Yes" : null; return this; }
    public string? DeveloperNotes { get; set; }
    public string? Filename { get; set; }
    public string? FileFormat { get; set; }
    public string? FileFormatOptions { get; set; }
    public ItemGroup SetOid(string? value) { Oid = value; return this; }
    public ItemGroup SetName(string? value) { Name = value; return this; }
    public ItemGroup SetDescription(string? value) { Description = value; return this; }
    public ItemGroup SetStructure(string? value) { Structure = value; return this; }
    public ItemGroup SetDeveloperNotes(string? value) { DeveloperNotes = value; return this; }
    public ItemGroup SetCategory(string? value) { Category = value; return this; }
    public ItemGroup SetPurpose(string? value) { Purpose = value; return this; }
    public ItemGroup SetIsRepeating(string? value) { IsRepeating = value; return this; }
    public ItemGroup SetIsReferenceData(string? value) { IsReferenceData = value; return this; }
    public ItemGroup SetCommentOid(string? value) { CommentOid = value; return this; }
    public ItemGroup SetNonStandard(string? value) { NonStandard = value; return this; }
    public ItemGroup SetStandardOid(string? value) { StandardOid = value; return this; }
    public ItemGroup SetHasNoData(string? value) { HasNoDataString = value; return this; }
    public ItemGroup SetFilename(string? value) { Filename = value; return this; }
    public ItemGroup SetFileFormat(string? value) { FileFormat = value; return this; }
    public ItemGroup SetFileFormatOptions(string? value) { FileFormatOptions = value; return this; }
    public List<string> Subcategories { get; } = [];
    public string JoinedSubcategories => string.Join(", ", Subcategories.Select(value => value ?? "null"));
    public IReadOnlyCollection<string> KeyVariables => new RangeCheck.ValueSet(keys.Keys);
    public string JoinedKeyVariables => string.Join(',', keys.Keys);
    public void Add(Item item)
    {
        if (item.Name is { } name && keys.TryGetValue(name, out var key)) item.KeySequence = key;
        items[new(item.Name)] = item;
        if (item.Oid is { } oid) itemsByOid[oid] = item;
    }
    public void AddAll(IEnumerable<Item> values) { foreach (var value in values) Add(value); }
    public Item? GetItem(string? name) => items.GetValueOrDefault(new(name));
    public Item? GetItemByOid(string? oid) => oid is null ? null : itemsByOid.GetValueOrDefault(oid);
    public bool HasItemWithOid(string? oid) => GetItemByOid(oid) is not null;
    public Item? GetItemAt(int index) => index < items.Count ? items.Values.ToArray()[index] : null;
    public List<Item> GetItems() => items.Values.ToList();
    public ItemGroup SetKeys(string? value)
    {
        if (JavaText.IsBlank(value)) return this;
        keys.Clear();
        var parts = Regex.Split(value!, "[,.]");
        var count = parts.Length;
        while (count > 0 && parts[count - 1].Length == 0) count--;
        for (var index = 0; index < count; index++)
        {
            var key = JavaText.StripToNull(parts[index]);
            if (key == "QNAM" && value!.Contains('.') && index + 1 < count) key += "." + parts[++index];
            if (key is not null && !keys.ContainsKey(key)) keys[key] = keys.Count + 1;
        }
        return this;
    }
    public void SortItemsByOrder()
    {
        if (items.Values.Any(item => string.IsNullOrEmpty(item.Order) || !item.Order.All(char.IsDigit))) return;
        var snapshot = items.Values.ToArray();
        items = [];
        var ordered = snapshot.Length < 2 ? snapshot : snapshot.OrderBy(item => JavaText.TryParseInteger(item.Order, out var order) ? order : throw new FormatException($"Invalid item order: {item.Order}")).ToArray();
        foreach (var item in ordered) items[new(item.Name)] = item;
    }
    public bool IsSuppqual => Name?.StartsWith("SUPP", StringComparison.Ordinal) == true || Name?.StartsWith("SQ", StringComparison.Ordinal) == true;
    public string? SuppPrefix => IsSuppqual ? null : Name?.StartsWith("AP", StringComparison.Ordinal) == true ? "SQ" : "SUPP";
    public string? SuppName => IsSuppqual ? Name : SuppPrefix + (Name ?? "null");
    public string? Domain
    {
        get
        {
            var name = Name ?? throw new NullReferenceException();
            if (name is "RELSUB" or "APRELSUB") return name;
            if (name.StartsWith("RELREC", StringComparison.Ordinal) || name.StartsWith("POOLDEF", StringComparison.Ordinal)) return name.Length is 8 or 9 ? name[..^2] : name;
            if (name.StartsWith("SUPP", StringComparison.Ordinal)) return name.Length is 6 or 8 ? name[4..6] : name;
            if (name.StartsWith("SQAP", StringComparison.Ordinal)) return name.Length is 6 or 8 ? name[2..6] : name;
            if (name.StartsWith("AP", StringComparison.Ordinal)) return name.Length is 4 or 6 ? name[..4] : name;
            return name.Length == 4 ? name[..2] : name.Length == 6 ? name[..4] : name;
        }
    }
    public string? Alias => Name?.StartsWith("SUPP", StringComparison.Ordinal) == true ? "SUPP" + Domain : Domain;
    public bool IsSplit(string standard)
    {
        var name = Name ?? throw new NullReferenceException();
        if (name.StartsWith("AD", StringComparison.OrdinalIgnoreCase) && standard.Contains("ADAM", StringComparison.OrdinalIgnoreCase)) return false;
        if (name is "RELSUB" or "APRELSUB") return false;
        if (name.StartsWith("SUPP", StringComparison.Ordinal) || name.StartsWith("SQAP", StringComparison.Ordinal)) return name.Length == 8;
        if (name.StartsWith("AP", StringComparison.Ordinal)) return name.Length == 6;
        if (standard.Contains("ADAM", StringComparison.OrdinalIgnoreCase)) return name.Length is 6 or 8 || name.Length == 4 && !name.StartsWith("AD", StringComparison.OrdinalIgnoreCase);
        return Domain != name;
    }
}
