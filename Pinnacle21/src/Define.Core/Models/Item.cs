using System.Globalization;
using Pinnacle21.Define.Parsers.Xml.Util;

namespace Pinnacle21.Define.Models;

public sealed class Item : MappedBeanModel
{
    public static readonly IComparer<Item> ByOrderComparer = Comparer<Item>.Create((left, right) =>
    {
        var lhs = TryParseOrder(left.Order);
        var rhs = TryParseOrder(right.Order);
        return lhs.HasValue ? rhs.HasValue ? lhs.Value.CompareTo(rhs.Value) : -1 : rhs.HasValue ? 1 : 0;
    });

    public string? Oid { get; set; }
    public string? GetOID() => Oid;
    public string? GetBaseName() => BaseName;
    public Item SetOID(string? value) => SetOid(value);
    public string? Order { get; set => field = JavaText.Trim(value); }
    public string? Name { get; set => field = JavaText.Trim(value); }
    public string? BaseName => Name?.StartsWith("QNAM.", StringComparison.Ordinal) == true ? Name[5..] : Name;
    public string? Label { get; set => field = JavaText.Trim(value); }
    public string? DataType { get; set => field = JavaText.Trim(value); }
    public string? Length { get; set => field = JavaText.Trim(value); }
    public string? SignificantDigits { get; set => field = JavaText.Trim(value); }
    public string? Format { get; set => field = JavaText.Trim(value); }
    public string? CodeListOid { get; set => field = JavaText.Trim(value); }
    public string? DictionaryOid { get; set => field = JavaText.Trim(value); }
    public string? ValueListOid { get; set => field = JavaText.Trim(value); }
    public string? Origin { get; set => field = JavaText.Trim(value); }
    public string? Source { get; set; }
    public string? Pages { get; set => field = JavaText.Trim(value); }
    public string? FirstPage { get; set; }
    public string? LastPage { get; set; }
    public string? AnyPages => ParserUtils.AggregatePages(Pages, FirstPage, LastPage);
    public string? MethodOid { get; set => field = JavaText.Trim(value); }
    public string? Predecessor { get; set => field = JavaText.Trim(value); }
    public string? Role { get; set => field = JavaText.Trim(value); }
    public string? Mandatory { get; set => field = JavaText.Trim(value); }
    public string? CommentOid { get; set => field = JavaText.Trim(value); }
    public string? WhereClauseOid { get; set => field = JavaText.Trim(value); }
    public string? Core { get; set => field = JavaText.Trim(value); }
    public string? AssignedValue { get; set; }
    public string? DeveloperNotes { get; set; }
    public string? Blinded { get; set; }
    public string? AssignedNullString { get; set; }
    public bool IsAssignedNull => JavaText.EqualsIgnoreCase(AssignedNullString, "Yes");
    public bool IsCoreAllowed { get; set; }
    public string? NonStandard { get; set; }
    public bool IsNonStandard => NonStandard == "Yes";
    public string? GetIsNonStandardString() => NonStandard;
    public string? HasNoDataString { get; set; }
    public bool HasNoData => HasNoDataString == "Yes";
    public bool GetHasNoData() => HasNoData;
    public string? GetHasNoDataString() => HasNoDataString;
    public string? NameOverride { get; set; }
    public string? DecodedVariableName { get; set; }
    public int? KeySequence { get; set; }
    public Item SetOid(string? value) { Oid = value; return this; }
    public Item SetKeySequence(int? value) { KeySequence = value; return this; }
    public Item SetOrder(string? value) { Order = value; return this; }
    public Item SetName(string? value) { Name = value; return this; }
    public Item SetLabel(string? value) { Label = value; return this; }
    public Item SetDataType(string? value) { DataType = value; return this; }
    public Item SetLength(string? value) { Length = value; return this; }
    public Item SetSignificantDigits(string? value) { SignificantDigits = value; return this; }
    public Item SetFormat(string? value) { Format = value; return this; }
    public Item SetCodeListOid(string? value) { CodeListOid = value; return this; }
    public Item SetDictionaryOid(string? value) { DictionaryOid = value; return this; }
    public Item SetValueListOid(string? value) { ValueListOid = value; return this; }
    public Item SetOrigin(string? value) { Origin = value; return this; }
    public Item SetSource(string? value) { Source = value; return this; }
    public Item SetPages(string? value) { Pages = value; return this; }
    public Item SetFirstPage(string? value) { FirstPage = value; return this; }
    public Item SetLastPage(string? value) { LastPage = value; return this; }
    public Item SetMethodOid(string? value) { MethodOid = value; return this; }
    public Item SetPredecessor(string? value) { Predecessor = value; return this; }
    public Item SetRole(string? value) { Role = value; return this; }
    public Item SetMandatory(string? value) { Mandatory = value; return this; }
    public Item SetCommentOid(string? value) { CommentOid = value; return this; }
    public Item SetWhereClauseOid(string? value) { WhereClauseOid = value; return this; }
    public Item SetCore(string? value) { Core = value; return this; }
    public Item SetAssignedValue(string? value) { AssignedValue = value; return this; }
    public Item SetDeveloperNotes(string? value) { DeveloperNotes = value; return this; }
    public Item SetBlinded(string? value) { Blinded = value; return this; }
    public Item SetAssignedNull(string? value) { AssignedNullString = value; return this; }
    public Item SetCoreAllowed(bool value) { IsCoreAllowed = value; return this; }
    public Item SetNonStandard(string? value) { NonStandard = value; return this; }
    public Item SetHasNoData(string? value) { HasNoDataString = value; return this; }
    public void SetNameOverride(string? value) { NameOverride = value; }
    public Item SetDecodedVariableName(string? value) { DecodedVariableName = value; return this; }
    public Item SetAssignedNull(bool value) { AssignedNullString = value ? "Yes" : "No"; return this; }
    public Item SetNonStandard(bool value) { NonStandard = value ? "Yes" : null; return this; }
    public Item SetHasNoData(bool value) { HasNoDataString = value ? "Yes" : null; return this; }

    private static int? TryParseOrder(string? order) =>
        JavaText.TryParseInteger(order, out var parsed) ? parsed : null;
}
