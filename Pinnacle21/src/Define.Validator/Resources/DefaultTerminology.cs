using System.Xml;
using System.Xml.Linq;
using Pinnacle21.Define.Models;
using Pinnacle21.Define.Parsers.Xml;
using Pinnacle21.Validator.Api.Model;

namespace Pinnacle21.Define.Validator.Resources;

public interface ITerminology
{
    bool HasNciCode(string? code);
    CodeList? GetCodeListByOid(string? oid);
    CodeListItem? GetCodeListItemByNciCodeAndCodeListOid(string? oid, string? code);
    CodeListItem? GetCodeListItemByCodedValueAndCodeListOid(string? oid, string? value);
    bool HasNamedCodeListWithCodedValue(string? name, string? value);
}

public static class NciCodeStripper
{
    public static string? Strip(string? oid)
    {
        var parts = oid?.Split('.', 3);
        return parts is { Length: 3 } && parts[0] == "CL" && parts[1].StartsWith('C') && parts[1].Length > 1 && parts[1][1..].All(char.IsDigit) && !Content.Rules.RuleUtils.IsBlank(parts[2]) ? parts[0] + "." + parts[2] : oid;
    }
}

public sealed class DefaultTerminology : ITerminology
{
    private readonly HashSet<string?> codes;
    private readonly Dictionary<string, CodeList> lists;
    private readonly Dictionary<ValueTuple<string?>, string> names;
    private DefaultTerminology(Builder builder) { codes = builder.Codes; lists = builder.Lists; names = builder.Names; }
    public bool HasNciCode(string? code) => codes.Contains(code);
    public CodeList? GetCodeListByOid(string? oid) => oid is null ? null : lists.GetValueOrDefault(oid);
    public CodeListItem? GetCodeListItemByNciCodeAndCodeListOid(string? oid, string? code) => oid is null || code is null ? null : GetCodeListByOid(oid)?.GetCodelistItems().FirstOrDefault(item => item.Code == code);
    public CodeListItem? GetCodeListItemByCodedValueAndCodeListOid(string? oid, string? value) => oid is null || value is null ? null : GetCodeListByOid(oid)?.GetCodelistItems().FirstOrDefault(item => item.CodedValue == value);
    public bool HasNamedCodeListWithCodedValue(string? name, string? value) => GetCodeListItemByCodedValueAndCodeListOid(names.GetValueOrDefault(new(name)), value) is not null;
    public static Builder NewBuilder() => new();
    public static ITerminology? FromTerminologySet(TerminologySet? terminologySet)
    {
        if (terminologySet is null) return null;
        var builder = NewBuilder();
        builder.AddTerminology(terminologySet);
        return builder.Build();
    }
    public static ITerminology? ParseFiles(params FileInfo[] files)
    {
        if (files.Length == 0) return null;
        var builder = NewBuilder();
        foreach (var file in files)
        {
            using var reader = XmlReader.Create(file.FullName, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            builder.AddTerminology(XDocument.Load(reader));
        }
        return builder.Build();
    }
    public sealed class Builder
    {
        internal HashSet<string?> Codes { get; } = new(StringComparer.Ordinal);
        internal Dictionary<string, CodeList> Lists { get; } = new(StringComparer.Ordinal);
        internal Dictionary<ValueTuple<string?>, string> Names { get; } = [];
        private static string? Attribute(XElement? element, string name) => element?.Attributes().FirstOrDefault(attribute => !attribute.IsNamespaceDeclaration && attribute.Name.LocalName == name)?.Value;
        private static XElement? Child(XElement? element, string name) => element?.Elements().FirstOrDefault(child => child.Name.LocalName == name);
        public void AddTerminology(XDocument document)
        {
            foreach (var element in XPathEvaluator.NewInstance(document, DefineMetadata.V2).SelectElements("/*[self::ODM or self::odm:ODM]/odm:Study/odm:MetaDataVersion/odm:CodeList"))
            {
                var list = new CodeList { Oid = NciCodeStripper.Strip(Attribute(element, "OID")), Name = Attribute(element, "Name"), DataType = Attribute(element, "DataType"), Code = Child(element, "Alias") is { } alias ? Attribute(alias, "Name") : "" }.SetIsExtensible(Attribute(element, "CodeListExtensible"));
                foreach (var childName in new[] { "CodeListItem", "EnumeratedItem" })
                    foreach (var child in element.Elements().Where(child => child.Name.LocalName == childName))
                    {
                        var decode = Child(Child(child, "Decode"), "TranslatedText");
                        list.Put(new CodeListItem { CodedValue = Attribute(child, "CodedValue"), Order = Attribute(child, "OrderNumber"), DecodedValue = decode?.Value, Language = decode?.Attribute(XNamespace.Xml + "lang")?.Value, Code = Attribute(Child(child, "Alias"), "Name") });
                    }
                AddCodeList(list);
            }
        }
        public void AddTerminology(TerminologySet terminologySet)
        {
            ArgumentNullException.ThrowIfNull(terminologySet);
            foreach (var source in terminologySet.CodeLists)
            {
                var list = new CodeList
                {
                    Oid = NciCodeStripper.Strip(source.Oid),
                    Name = source.Name,
                    DataType = source.DataType,
                    Code = source.Code ?? "",
                    IsExtensible = source.IsExtensible
                };
                foreach (var item in source.Items)
                {
                    list.Put(new CodeListItem
                    {
                        CodedValue = item.CodedValue,
                        Order = item.Order,
                        DecodedValue = item.DecodedValue,
                        Language = item.Language,
                        Code = item.Code
                    });
                }
                AddCodeList(list);
            }
        }
        private void AddCodeList(CodeList list)
        {
            if (Content.Rules.RuleUtils.IsBlank(list.Oid)) return;
            Codes.Add(list.Code);
            Lists[list.Oid] = list;
            Names[new(list.Name)] = list.Oid;
            foreach (var item in list.GetCodelistItems()) Codes.Add(item.Code);
        }
        public DefaultTerminology Build() => new(this);
    }
}
