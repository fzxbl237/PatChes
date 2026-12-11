namespace Pinnacle21.Define.Models;

public sealed class CodeList : MappedBeanModel
{
    private readonly Dictionary<ValueTuple<string?>, CodeListItem> items = [];
    public string? Oid { get; set => field = JavaText.Trim(value); }
    public string? Name { get; set => field = JavaText.Trim(value); }
    public string? DataType { get; set => field = JavaText.Trim(value); }
    public string? Code { get; set => field = JavaText.Trim(value); }
    public string? Dictionary { get; set => field = JavaText.Trim(value); }
    public string? Version { get; set => field = JavaText.Trim(value); }
    public string? CommentOid { get; set; }
    public string? Description { get; set; }
    public string? StandardOid { get; set; }
    public string? NonStandard { get; set; }
    public bool IsNonStandard => NonStandard == "Yes";
    public string? GetIsNonStandardString() => NonStandard;
    public bool IsExtensible { get; set; }
    public bool IsExternal { get; set; }
    public CodeList SetOid(string? value) { Oid = value; return this; }
    public CodeList SetName(string? value) { Name = value; return this; }
    public CodeList SetDataType(string? value) { DataType = value; return this; }
    public CodeList SetCode(string? value) { Code = value; return this; }
    public CodeList SetDictionary(string? value) { Dictionary = value; return this; }
    public CodeList SetVersion(string? value) { Version = value; return this; }
    public CodeList SetIsExtensible(bool value) { IsExtensible = value; return this; }
    public CodeList SetIsExternal(bool value) { IsExternal = value; return this; }
    public CodeList SetNonStandard(string? value) { NonStandard = value; return this; }
    public CodeList SetStandardOid(string? value) { StandardOid = value; return this; }
    public CodeList SetCommentOid(string? value) { CommentOid = value; return this; }
    public CodeList SetDescription(string? value) { Description = value; return this; }
    public CodeList SetIsExtensible(string? value) { IsExtensible = JavaText.EqualsIgnoreCase(value, "Yes") || JavaText.EqualsIgnoreCase(value, "True"); return this; }
    public CodeList SetNonStandard(bool value) { NonStandard = value ? "Yes" : null; return this; }
    public void Put(CodeListItem item) => items[new(item.CodedValue)] = item;
    public CodeListItem? GetItem(string? value) => items.GetValueOrDefault(new(value));
    public List<CodeListItem> GetCodelistItems() => items.Values.ToList();
}

public sealed class CodeListItem : MappedBeanModel
{
    public string? CodedValue { get; set => field = JavaText.Trim(value); }
    public string? DecodedValue { get; set => field = JavaText.Trim(value); }
    public string? Language { get; set => field = JavaText.Trim(value); }
    public string? Code { get; set => field = JavaText.Trim(value); }
    public string? Order { get; set => field = JavaText.Trim(value); }
    [Annotations.Terminology]
    public string? PreferredTerm { get; set => field = JavaText.Trim(value); }
    [Annotations.Terminology]
    public string? Definition { get; set => field = JavaText.Trim(value); }
    [Annotations.Terminology]
    public IReadOnlyList<string>? Synonyms { get; set => field = value ?? Array.Empty<string>(); }
    public string? ExtendedValue { get; set; }
    public CodeListItem SetCodedValue(string? value) { CodedValue = value; return this; }
    public CodeListItem SetDecodedValue(string? value) { DecodedValue = value; return this; }
    public CodeListItem SetLanguage(string? value) { Language = value; return this; }
    public CodeListItem SetCode(string? value) { Code = value; return this; }
    [Annotations.Terminology]
    public CodeListItem SetPreferredTerm(string? value) { PreferredTerm = value; return this; }
    [Annotations.Terminology]
    public CodeListItem SetSynonyms(IReadOnlyList<string>? value) { Synonyms = value; return this; }
    [Annotations.Terminology]
    public CodeListItem SetDefinition(string? value) { Definition = value; return this; }
    public CodeListItem SetOrder(string? value) { Order = value; return this; }
    public CodeListItem SetExtendedValue(string? value) { ExtendedValue = value; return this; }
}
