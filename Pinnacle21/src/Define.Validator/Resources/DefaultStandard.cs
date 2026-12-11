using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using Pinnacle21.Define.Models;
using Pinnacle21.Define.Parsers.Xml;
using Pinnacle21.Define.Parsers.Xml.Util;

namespace Pinnacle21.Define.Validator.Resources;

public interface IStandard
{
    string? StandardName { get; }
    string? StandardVersion { get; }
    Item? GetVariableFromItemGroup(ItemGroup? group, Item? item);
    ItemGroup? GetItemGroupByName(string? name);
    bool IsEventsOrInterventionsVariable(CodeListItem item);
    Item? GetVariableFromEventsOrInterventions(CodeListItem item);
    List<string> GetTerminologyRefs();
}

public sealed class DefaultStandard : IStandard
{
    private readonly XPathEvaluator evaluator;
    private readonly Dictionary<ValueTuple<string?>, ItemGroup> groups = [];
    private readonly Dictionary<ValueTuple<string?>, XElement> definitions = [];
    private readonly Dictionary<ValueTuple<string?>, XElement> references = [];
    private readonly Dictionary<ValueTuple<string?>, XElement> referenceGroups = [];
    private DefaultStandard(XDocument document, string? name, string? version) { evaluator = XPathEvaluator.NewInstance(document, DefineMetadata.V2); StandardName = name; StandardVersion = version; }
    public string? StandardName { get; }
    public string? StandardVersion { get; }
    private static string? Attribute(XElement? element, string name) => element?.Attributes().FirstOrDefault(attribute => !attribute.IsNamespaceDeclaration && attribute.Name.LocalName == name)?.Value;
    private static XElement? Child(XElement? element, string name) => element?.Elements().FirstOrDefault(child => child.Name.LocalName == name);
    private List<XElement> Elements(string path) => evaluator.SelectElements("/*[self::ODM or self::odm:ODM]/odm:Study/odm:MetaDataVersion/" + path);
    public static DefaultStandard NewInstance(DefineMetadata metadata, XDocument document)
    {
        var version = XPathEvaluator.NewInstance(document, DefineMetadata.V2).SelectSingleElement("/*[self::ODM or self::odm:ODM]/odm:Study/odm:MetaDataVersion");
        var name = Attribute(version, "StandardName") ?? "";
        return new(document, DefineMetadata.TranslateStandardName(name, DefineMetadata.FindByStandardName(name), metadata), Attribute(version, "StandardVersion") ?? "");
    }
    public static DefaultStandard NewInstance(XDocument document, string? name, string? version) => new(document, name, version);
    public static DefaultStandard ParseFile(DefineMetadata metadata, FileInfo file) => NewInstance(metadata, Load(file));
    public static DefaultStandard ParseFile(FileInfo file, string? name, string? version) => NewInstance(Load(file), name, version);
    private static XDocument Load(FileInfo file) { using var reader = XmlReader.Create(file.FullName, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null }); return XDocument.Load(reader); }
    public List<string> GetTerminologyRefs() => Elements("val:TerminologyRef").Select(element => Attribute(element, "href")).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
    public Item? GetVariableFromItemGroup(ItemGroup? group, Item? item)
    {
        if (group?.Name is null || item?.Name is null) return null;
        var definition = GetDefinition("IT." + group.Name + "." + item.Name) ?? Elements("odm:ItemDef").FirstOrDefault(element => Attribute(element, "Name") == item.Name);
        if (definition is null) return null;
        var reference = GetReference("IT." + group.Name + "." + item.Name);
        var allowed = Attribute(reference, "Core") is "Required" or "Expected" or "Permissible";
        return MapItem(definition, null, allowed);
    }
    public ItemGroup? GetItemGroupByName(string? name)
    {
        if (groups.Count == 0)
            foreach (var element in Elements("odm:ItemGroupDef"))
                groups[new(Attribute(element, "Name"))] = MapGroup(element);
        return groups.GetValueOrDefault(new(name));
    }
    public bool IsEventsOrInterventionsVariable(CodeListItem item) => GetVariableFromEventsOrInterventions(item) is not null;
    public Item? GetVariableFromEventsOrInterventions(CodeListItem item)
    {
        var codedValue = item.CodedValue ?? "null";
        var definition = Elements("odm:ItemDef").FirstOrDefault(element => Attribute(element, "Name") == "__" + codedValue || Attribute(element, "Name") == "--" + codedValue);
        if (definition is null) return null;
        var oid = Attribute(definition, "OID");
        var group = referenceGroups.GetValueOrDefault(new(oid)) ?? (oid is null ? null : Elements("odm:ItemGroupDef").FirstOrDefault(element => element.Elements().Any(reference => reference.Name.LocalName == "ItemRef" && Attribute(reference, "ItemOID") == oid)));
        if (group is not null) referenceGroups[new(oid)] = group;
        return Attribute(group, "Class")?.ToUpper(CultureInfo.CurrentCulture) is "EVENTS" or "INTERVENTIONS" ? MapItem(definition, null, true) : null;
    }
    private XElement? GetDefinition(string? oid)
    {
        if (definitions.Count == 0) foreach (var definition in Elements("odm:ItemDef")) definitions[new(Attribute(definition, "OID"))] = definition;
        return definitions.GetValueOrDefault(new(oid));
    }
    private XElement? GetReference(string oid)
    {
        if (references.Count == 0)
            foreach (var reference in Elements("odm:ItemGroupDef/odm:ItemRef"))
            {
                var key = new ValueTuple<string?>(Attribute(reference, "ItemOID"));
                references[key] = reference; referenceGroups[key] = reference.Parent!;
            }
        return references.GetValueOrDefault(new(oid));
    }
    private ItemGroup MapGroup(XElement element)
    {
        var group = new ItemGroup { Oid = ParserUtils.SubstringWithPrefix("IG.", Attribute(element, "OID")), Name = Attribute(element, "Name"), IsReferenceData = Attribute(element, "IsReferenceData"), Purpose = Attribute(element, "Purpose"), Structure = Attribute(element, "Structure"), CommentOid = ParserUtils.SubstringWithPrefix("COM.", Attribute(element, "CommentOID")), Description = Child(Child(element, "Description"), "TranslatedText")?.Value };
        foreach (var reference in element.Elements().Where(child => child.Name.LocalName == "ItemRef"))
            if (MapItem(GetDefinition(Attribute(reference, "ItemOID")), reference, true) is { } item) group.Add(item);
        return group;
    }
    private static Item? MapItem(XElement? definition, XElement? reference, bool allowed)
    {
        if (definition is null) return null;
        var codelist = Child(definition, "CodeListRef");
        var valueList = Child(definition, "ValueListRef");
        var item = new Item { Oid = ParserUtils.SubstringWithPrefix("IT.", Attribute(definition, "OID")), Name = Attribute(definition, "Name"), DataType = Attribute(definition, "DataType"), Label = Child(Child(definition, "Description"), "TranslatedText")?.Value,
            CodeListOid = codelist is null ? "" : Attribute(codelist, "CodeListOID"), ValueListOid = valueList is null ? "" : Attribute(valueList, "ValueListOID"), DecodedVariableName = Attribute(definition, "DecodedVariable") ?? "", IsCoreAllowed = allowed };
        if (reference is not null)
        {
            item.Mandatory = Attribute(reference, "Mandatory"); item.Order = Attribute(reference, "OrderNumber"); item.Core = Attribute(reference, "Core");
            var key = Attribute(reference, "KeySequence");
            if (!Content.Rules.RuleUtils.IsBlank(key)) item.KeySequence = Content.Rules.RuleUtils.TryParseInteger(key, out var sequence) ? sequence : throw new FormatException($"Invalid key sequence: {key}");
        }
        return item;
    }
}
