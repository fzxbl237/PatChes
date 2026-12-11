using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Pinnacle21.Define;
using Pinnacle21.Define.Models;
using Pinnacle21.Define.Parsers.Xml;
using Pinnacle21.Define.Validator.Report;
using Pinnacle21.Define.Validator.Resources;

namespace Pinnacle21.Define.Validator.Content.Rules;

public sealed class XPathRules : AbstractRules
{
    private readonly DefineMetadata metadata;
    private readonly XPathEvaluator xpath;
    private readonly IStandardLookup lookup;
    private readonly string defineFile;
    private readonly Func<string, bool>? defineResourceExists;
    private readonly bool isAdam, isSdtm;
    public XPathRules(string defineFile, IStandardLookup lookup, XPathEvaluator xpath, MessageTransformer transformer,
        Func<string, bool>? defineResourceExists = null) : base(transformer)
    {
        ArgumentNullException.ThrowIfNull(defineFile);
        metadata = lookup.DefineMetadata; this.xpath = xpath; this.lookup = lookup; this.defineFile = defineFile;
        this.defineResourceExists = defineResourceExists;
        isAdam = RuleUtils.HasStandardWithName(lookup, metadata.Standards.IsAdam);
        isSdtm = !isAdam && RuleUtils.HasStandardWithName(lookup, metadata.Standards.IsSdtm);
    }
    public bool HasFatalError { get; private set; }
    private List<XElement> Elements(string path) => xpath.SelectElements("/odm:ODM/odm:Study/odm:MetaDataVersion/" + path);
    private static string? Attribute(XElement? element, string name) => element?.Attributes().FirstOrDefault(attribute => !attribute.IsNamespaceDeclaration && attribute.Name.LocalName == name)?.Value;
    private static XElement? Child(XElement? element, string name) => element?.Elements().FirstOrDefault(child => child.Name.LocalName == name);
    private static IEnumerable<XElement> Children(XElement? element, string name) => element?.Elements().Where(child => child.Name.LocalName == name) ?? [];
    [ValidationRule("DD0002", IsPreCheck = true)]
    public void CheckNamespaces()
    {
        var root = xpath.RootElement;
        if (root?.Name.LocalName != "ODM") return;
        if (RuleUtils.IsBlank(Attribute(root, "ODMVersion"))) Transformer.Map("DD0003", MapOf("attribute", "ODMVersion", "object", "ODM"), MapOf("Element", "ODM"));
        if (metadata == DefineMetadata.V1 && Attribute(root, "FileType") != "Snapshot") Transformer.Map("DD0019", MapOf("FileType", Attribute(root, "FileType") ?? ""));
        if (root.Name.NamespaceName != metadata.Namespaces.OdmUri) { Transformer.Map("DD0002", MapOf("namespace", "xmlns"), MapOf()); HasFatalError = true; }
        foreach (var (prefix, uri) in new[] { ("def", metadata.Namespaces.DefUri), ("xlink", metadata.Namespaces.XlinkUri) })
            if (root.GetNamespaceOfPrefix(prefix) is { } ns && ns.NamespaceName != uri) { Transformer.Map("DD0002", MapOf("namespace", prefix), MapOf()); HasFatalError = true; }
        if (Attribute(root, "schemalocation") is { } location && location != metadata.Namespaces.XsiUri) Transformer.Map("DD0002", MapOf("namespace", "xsi"), MapOf());
    }
    [ValidationRule("DD0020,DD0020A,DD0020B", IsPreCheck = true)]
    public void CheckValidDefineVersion()
    {
        var element = xpath.SelectSingleElement("/odm:ODM/odm:Study/odm:MetaDataVersion");
        var attribute = element?.Attribute(XName.Get("DefineVersion", metadata.Namespaces.DefUri)) ?? element?.Attribute("DefineVersion");
        if (attribute is null) return;
        var value = JavaTrim(Regex.Replace(attribute.Value, "[\r\n\t]", "", RegexOptions.None, TimeSpan.FromSeconds(2)));
        if (RuleUtils.IsBlank(value)) { Transformer.Map("DD0003", MapOf("attribute", "def:DefineVersion", "object", "MetaDataVersion"), MapOf("MetaDataVersion OID", Attribute(element, "OID"))); return; }
        foreach (var (id, supported) in new[] { ("DD0020B", new[] { DefineMetadata.V2, DefineMetadata.V2_1 }), ("DD0020A", new[] { DefineMetadata.V2 }), ("DD0020", new[] { DefineMetadata.V1, DefineMetadata.V2, DefineMetadata.V2_1 }) })
            if (Transformer.IsRuleEnabled(id) && !IsValidDefineVersion(value, supported)) { Transformer.Map(id, MapOf("DefineVersion", value)); HasFatalError = true; return; }
    }
    private static string JavaTrim(string value)
    {
        var start = 0;
        var end = value.Length;
        while (start < end && value[start] <= ' ') start++;
        while (end > start && value[end - 1] <= ' ') end--;
        return value[start..end];
    }
    private static bool IsValidDefineVersion(string value, IEnumerable<DefineMetadata> supported)
    {
        var parsed = DefineVersion.Parse(value);
        return parsed is not null && parsed.Equals(parsed.AsBuild(false)) && supported.Any(version => version.SupportsMultipleStandards ? version.AsVersion().AsMinor(false).Equals(parsed.AsMinor(false)) : version.AsVersion().Equals(parsed));
    }
    [ValidationRule("DD0021", IsPreCheck = true)]
    public void DefineRuleDD0021()
    {
        var element = xpath.SelectSingleElement("/odm:ODM/odm:Study/odm:MetaDataVersion");
        if (element is null || metadata.SupportsMultipleStandards) return;
        var name = Attribute(element, "StandardName"); var version = Attribute(element, "StandardVersion"); var oid = Attribute(element, "OID");
        if (name is not null && RuleUtils.IsBlank(name)) Transformer.Map("DD0003", MapOf("attribute", "def:StandardName", "object", "MetaDataVersion"), MapOf("MetaDataVersion OID", oid));
        if (version is not null && RuleUtils.IsBlank(version)) Transformer.Map("DD0003", MapOf("attribute", "def:StandardVersion", "object", "MetaDataVersion"), MapOf("MetaDataVersion OID", oid));
        if (RuleUtils.IsBlank(name)) return;
        var supported = metadata.Standards.HasStandard(name) || new[] { DefineMetadata.V2, DefineMetadata.V2_1 }.Any(candidate => candidate.Standards.SendNames().Where(send => send != candidate.Standards.Send()).Contains(name));
        if (!supported) Transformer.Map("DD0021", MapOf("value", name), MapOf("MetaDataVersion", oid));
        else if (metadata.Standards.StandardToVersions().TryGetValue(name, out var versions) && !versions.Contains(version!)) Transformer.Map("DD0022", MapOf("standard", name, "value", version), MapOf("MetaDataVersion", oid));
    }
    [ValidationRule("DD0041", IsPreCheck = true)]
    public void DuplicateKeySequence()
    {
        foreach (var group in Elements("odm:ItemGroupDef"))
        {
            var keys = new HashSet<string>();
            foreach (var reference in Children(group, "ItemRef")) if (Attribute(reference, "KeySequence") is { } key && !RuleUtils.IsBlank(key) && !keys.Add(key)) Transformer.Map("DD0041", MapOf("ItemRef", Attribute(reference, "ItemOID")));
        }
    }
    [ValidationRule("DD0004")]
    public void AttributeNotAllowed()
    {
        if (RuleUtils.IsBlank(Attribute(xpath.SelectSingleElement("/odm:ODM/odm:Study/odm:MetaDataVersion"), "DefineVersion"))) return;
        if (xpath.RootElement is not { Name.LocalName: "ODM" } root) return;
        ValidateAllMetadata(root, ResourceManager.GetDefineMetadata(metadata).Root, ResourceManager.GetOdmMetadata(metadata).Root);
    }
    private static string QualifiedName(XElement element) => QualifiedName(element.Name, element);
    private static string QualifiedName(XName name, XElement context)
    {
        if (name.Namespace == XNamespace.None || name.Namespace == context.GetDefaultNamespace()) return name.LocalName;
        var prefix = name.Namespace == XNamespace.Xml ? "xml" : context.GetPrefixOfNamespace(name.Namespace);
        return string.IsNullOrEmpty(prefix) ? name.LocalName : prefix + ":" + name.LocalName;
    }
    [SupplementalValidationRule("DD0007")]
    private void ValidateAllMetadata(XElement element, XElement? defineParent, XElement? odmParent)
    {
        var name = QualifiedName(element);
        var define = defineParent?.Elements("element").FirstOrDefault(child => (string?)child.Attribute("name") == name);
        var odm = odmParent?.Elements("element").FirstOrDefault(child => (string?)child.Attribute("name") == name);
        if (define is null)
        {
            Transformer.Map(odm is null ? "DD0007" : "DD0011", MapOf("element", name), MapOf("Element", name));
            return;
        }
        var allowed = define.Elements("attribute").Select(child => (string?)child.Attribute("name")).ToHashSet();
        var odmAttributes = odm?.Elements("attribute").Select(child => (string?)child.Attribute("name")).ToHashSet() ?? [];
        foreach (var attribute in element.Attributes().Where(attribute => !attribute.IsNamespaceDeclaration))
            ValidateAttribute(element, name, attribute, allowed, odmAttributes);
        foreach (var child in element.Elements()) ValidateAllMetadata(child, define, odm);
    }
    [SupplementalValidationRule("DD0086, DD0010, DD0004")]
    private void ValidateAttribute(XElement element, string elementName, XAttribute attribute, HashSet<string?> allowed, HashSet<string?> odmAttributes)
    {
        var name = QualifiedName(attribute.Name, element);
        if (attribute.Value.Length > 1000) Transformer.Map("DD0086", MapOf("Value", attribute.Value, "Attribute", name));
        if (allowed.Contains(name)) return;
        if (odmAttributes.Contains(name)) Transformer.Map("DD0010", MapOf("attribute", name), MapOf("Value", attribute.Value, "Attribute", name, "Element", elementName));
        else if (name != "DD0024flag")
        {
            var identifier = Attribute(element, "OID");
            if (RuleUtils.IsBlank(identifier)) identifier = Attribute(element, "Name");
            Transformer.Map("DD0004", MapOf("attribute", name, "element", elementName), MapOf("Element", elementName, "Element Identifier", RuleUtils.IsBlank(identifier) ? "Could Not Find a Unique Identifier" : identifier, "Attribute", name, "Value", attribute.Value));
        }
    }
    [ValidationRule("DD0006")]
    public void RequiredElements()
    {
        var root = xpath.RootElement;
        if (root is null) return;
        if (root.Name.LocalName == "ODM")
        {
            var study = xpath.SelectSingleElement("/odm:ODM/odm:Study");
            var version = xpath.SelectSingleElement("/odm:ODM/odm:Study/odm:MetaDataVersion");
            if (study is null) MissingElement("Study", "Element", "Study");
            else if (version is null) MissingElement("MetaDataVersion", "Element", "MetaDataVersion");
            else
            {
                if (metadata.SupportsMultipleStandards && !xpath.HasNodes("/odm:ODM/odm:Study/odm:MetaDataVersion/def:Standards")) MissingElement("Standards", "Element", "Standards");
                if (Elements("odm:ItemDef").Count == 0) MissingElement("ItemDef", "Element", "ItemDef");
                var groups = Elements("odm:ItemGroupDef");
                if (groups.Count == 0) MissingElement("ItemGroupDef", "Element", "ItemGroupDef");
                foreach (var group in groups) if (!Children(group, "ItemRef").Any()) MissingElement("ItemRef", "ItemGroupDef OID", Attribute(group, "OID"));
            }
        }
        var global = xpath.SelectSingleElement("/odm:ODM/odm:Study/odm:GlobalVariables");
        if (global is null) return;
        var oid = Attribute(global.Parent, "OID");
        if (Child(global, "StudyName") is { } name && RuleUtils.IsBlank(name.Value)) MissingElement("StudyName", "Study OID", oid);
        foreach (var child in new[] { "StudyDescription", "ProtocolName" }) if (RuleUtils.IsBlank(Child(global, child)?.Value)) MissingElement(child, "Study OID", oid);
    }
    private void MissingElement(string name, string key, string? value) => Transformer.Map("DD0006", MapOf("element", name), MapOf(key, value));
    [ValidationRule("DD0013")]
    public void DuplicateMethodDefs() => CheckDuplicates(Elements(metadata == DefineMetadata.V1 ? "def:ComputationMethod" : "odm:MethodDef"), "DD0013", "Method");
    private void CheckDuplicates(IEnumerable<XElement> elements, string id, string key)
    {
        var seen = new HashSet<string>();
        foreach (var element in elements) if (Attribute(element, "OID") is { } oid && !RuleUtils.IsBlank(oid) && !seen.Add(oid)) Transformer.Map(id, MapOf(key, oid));
    }
    [ValidationRule("DD0014")]
    public void DuplicateValueListDefs()
    {
        var lists = Elements("def:ValueListDef");
        CheckDuplicates(lists, "DD0014", "Value Level");
        foreach (var list in lists) if (!RuleUtils.IsBlank(Attribute(list, "OID"))) DefineRuleOD0041(list);
    }
    [SupplementalValidationRule("OD0041")]
    public void DefineRuleOD0041(XElement element)
    {
        var seen = new HashSet<string?>();
        foreach (var reference in Children(element, "ItemRef")) if (!seen.Add(Attribute(reference, "ItemOID"))) Transformer.Map("OD0041", MapOf("Variables", Attribute(reference, "ItemOID")));
    }
    [ValidationRule("DD0015")]
    public void ReferencedDocumentMissing()
    {
        var ids = Elements(".//def:leaf").Select(element => Attribute(element, "ID")).ToHashSet();
        foreach (var reference in Elements(".//def:DocumentRef")) if (Attribute(reference, "leafID") is { } id && !RuleUtils.IsBlank(id) && !ids.Contains(id)) Transformer.Map("DD0015", MapOf("Document", id));
    }
    [ValidationRule("DD0017")]
    public void ReferencedValueLevelMetadataIsMissing()
    {
        var ids = Elements(".//def:ValueListDef").Select(element => Attribute(element, "OID")).ToHashSet();
        foreach (var reference in Elements(".//def:ValueListRef"))
        {
            var oid = Attribute(reference, "ValueListOID");
            if (oid is not null && RuleUtils.IsBlank(oid)) Transformer.Map("DD0003", MapOf("attribute", "ValueListOID", "object", "def:ValueListRef"), MapOf("Variable", Attribute(reference.Parent, "OID")));
            else if (!ids.Contains(oid)) Transformer.Map("DD0017", MapOf("Value Level", oid));
        }
    }
    [ValidationRule("DD0018")]
    public void ArchiveLocationVsLeaf()
    {
        foreach (var group in Elements("odm:ItemGroupDef"))
        {
            var noData = metadata.SupportsMultipleStandards && Attribute(group, "HasNoData") == "Yes";
            var leaf = Child(group, "leaf");
            if (leaf is null) { if (!noData) Transformer.Map("DD0006", MapOf("element", "def:leaf"), MapOf("Element", "ItemGroupDef", "LeafID", Attribute(group, "OID"))); continue; }
            var archive = Attribute(group, "ArchiveLocationID");
            if (RuleUtils.IsBlank(archive) && !noData) { Transformer.Map("DD0056", MapOf("Datasets", Attribute(group, "OID"))); continue; }
            if (!RuleUtils.IsBlank(archive) && archive != (Attribute(leaf, "ID") ?? "")) Transformer.Map("DD0018", MapOf("LeafID", Attribute(leaf, "ID"), "ItemGroupDef", Attribute(group, "OID"), "ArchiveLocationID", archive));
        }
    }
    [ValidationRule("DD0025")]
    public void MeddraVersion()
    {
        foreach (var element in Elements("odm:CodeList/odm:ExternalCodeList"))
        {
            var dictionary = Attribute(element, "Dictionary") ?? throw new NullReferenceException();
            if (!dictionary.Replace("\u1E9A", "A\u02BE", StringComparison.Ordinal).ToUpper(CultureInfo.CurrentCulture).Contains("MEDDRA", StringComparison.Ordinal)) continue;
            var version = Attribute(element, "Version") ?? throw new NullReferenceException();
            if (!Regex.IsMatch(version, "\\A[0-9]*\\.[0-1]\\z", RegexOptions.None, TimeSpan.FromSeconds(2))) Transformer.Map("DD0025", MapOf("version", version), MapOf());
        }
    }
    [ValidationRule("DD0009")]
    public void ValidateVariableOrigin()
    {
        foreach (var item in Elements("odm:ItemDef")) foreach (var reference in Children(item, "ValueListRef").Skip(1)) Transformer.Map("DD0009", MapOf("ItemDef", Attribute(item, "OID"), "ValueListOID", Attribute(reference, "ValueListOID")));
    }
    private IStandard? GetStandard(XElement group)
    {
        if (!metadata.SupportsMultipleStandards || IsNonStandardGroup(group)) return lookup.DefaultStandard;
        var oid = JavaTrimToNull(Attribute(group, "StandardOID"));
        if (oid?.StartsWith(metadata.Prefixes.Standard, StringComparison.Ordinal) == true) oid = oid[metadata.Prefixes.Standard.Length..];
        return lookup.GetStandard(oid);
    }
    private bool IsNonStandardGroup(XElement group) => RuleUtils.IsNonStandard(lookup, Attribute(group, "IsNonStandard") == "Yes", JavaTrimToNull(Attribute(group, "StandardOID")));
    private static string? JavaTrimToNull(string? value) => value is null ? null : JavaTrim(value) is { Length: > 0 } trimmed ? trimmed : null;
    [ValidationRule("DD0045")]
    public void MissingDomain()
    {
        if (metadata == DefineMetadata.V1) return;
        var allowed = metadata.Standards.SendNames().Concat(metadata.Standards.SdtmNames()).ToHashSet();
        foreach (var group in Elements("odm:ItemGroupDef"))
        {
            if (IsNonStandardGroup(group)) continue;
            var standard = GetStandard(group);
            var name = standard?.StandardName;
            if (RuleUtils.IsBlank(name) || !(metadata.Standards.HasStandard(name) || new[] { DefineMetadata.V2, DefineMetadata.V2_1 }.Any(candidate => candidate.Standards.SendNames().Where(send => send != candidate.Standards.Send()).Contains(name)))) continue;
            var domain = Attribute(group, "Domain");
            if (allowed.Contains(name) && RuleUtils.IsBlank(domain)) Transformer.Map("DD0045", MapOf("ItemGroupDef", Attribute(group, "Name")));
            else if (!allowed.Contains(name) && !RuleUtils.IsBlank(domain)) Transformer.Map("DD0046", MapOf("Domain", domain, "Dataset", Attribute(group, "Name")));
        }
    }
    [ValidationRule("DD0047")]
    public void MissingSasDatasetName()
    {
        if (metadata == DefineMetadata.V1) return;
        foreach (var group in Elements("odm:ItemGroupDef")) if (RuleUtils.IsBlank(Attribute(group, "SASDatasetName"))) Transformer.Map("DD0047", MapOf("ItemGroupDef", Attribute(group, "Name")));
    }
    [ValidationRule("DD0049")]
    public void NameDomainSasDataset()
    {
        foreach (var group in Elements("odm:ItemGroupDef"))
        {
            var name = Attribute(group, "Name"); var domain = Attribute(group, "Domain"); var sas = Attribute(group, "SASDatasetName"); var standard = GetStandard(group);
            if (standard is not null && !RuleUtils.IsBlank(name) && !RuleUtils.IsBlank(domain) && !RuleUtils.IsBlank(sas) && !RuleUtils.IsAdam(metadata, standard) && !new ItemGroup { Name = name }.IsSplit(standard.StandardName ?? "") && !name.StartsWith("SUPP", StringComparison.Ordinal) && !name.StartsWith("SQAP", StringComparison.Ordinal) && (sas != domain || domain != name))
                Transformer.Map("DD0049", MapOf("ItemGroupDef", name, "Domain", domain, "SASDatasetName", sas, "Name", name));
            foreach (var leaf in Children(group, "leaf").Skip(1)) Transformer.Map("DD0009", MapOf("ItemGroupDef", Attribute(group, "OID"), "LeafID", Attribute(leaf, "ID")));
        }
    }
    [ValidationRule("DD0050")]
    public void NameSasDatasetMismatch()
    {
        if (metadata == DefineMetadata.V1) return;
        foreach (var group in Elements("odm:ItemGroupDef"))
            if (GetStandard(group) is { } standard && RuleUtils.IsMismatch(Attribute(group, "Name") ?? "", Attribute(group, "Domain"), Attribute(group, "SASDatasetName") ?? "", standard.StandardName ?? ""))
                Transformer.Map("DD0050", MapOf("SASDatasetName", Attribute(group, "SASDatasetName"), "Domain", Attribute(group, "Domain"), "ItemGroupDef", Attribute(group, "Name")));
    }
    [ValidationRule("DD0051")]
    public void DuplicateSasDatasetNames()
    {
        if (metadata == DefineMetadata.V1) return;
        foreach (var version in xpath.SelectElements("/odm:ODM/odm:Study/odm:MetaDataVersion"))
        {
            var seen = new HashSet<string?>();
            foreach (var group in Children(version, "ItemGroupDef")) if (!seen.Add(Attribute(group, "SASDatasetName"))) Transformer.Map("DD0051", MapOf("ItemGroupDef", Attribute(group, "Name"), "SASDatasetName", Attribute(group, "SASDatasetName")));
        }
    }
    [ValidationRule("DD0052")]
    public void SasDatasetArchiveLocation()
    {
        foreach (var group in Elements("odm:ItemGroupDef"))
        {
            var sas = Attribute(group, "SASDatasetName"); var leaf = Child(group, "leaf"); var archive = RuleUtils.GetBaseHref(leaf);
            if (!RuleUtils.IsBlank(sas) && !RuleUtils.IsBlank(archive) && !JavaText.EqualsIgnoreCase(sas, archive)) Transformer.Map("DD0052", MapOf("Dataset", Attribute(group, "OID"), "SASDatasetName", sas, "ArchiveLocationID", Attribute(leaf, "href")));
        }
    }
    [ValidationRule("DD0050, DD0063, DD0064")]
    public void MissingAlias()
    {
        foreach (var group in Elements("odm:ItemGroupDef"))
        {
            var standard = GetStandard(group); var name = Attribute(group, "Name");
            if (standard is null || !new ItemGroup { Name = name }.IsSplit(standard.StandardName ?? "")) continue;
            var alias = Child(group, "Alias");
            if (alias is null) { if (metadata != DefineMetadata.V1 && !RuleUtils.IsAdam(metadata, standard)) Transformer.Map("DD0063", MapOf("Dataset", name)); }
            else if (Attribute(alias, "Context") != "DomainDescription") Transformer.Map("DD0064", MapOf("Dataset", name, "Context", Attribute(alias, "Context")));
        }
    }
    [ValidationRule("DD0067"), ForExternalVendor]
    public void VariableReferences()
    {
        var referenced = Elements("*[self::odm:ItemGroupDef or self::def:ValueListDef]/odm:ItemRef").Select(element => Attribute(element, "ItemOID")).ToHashSet();
        foreach (var oid in Elements("odm:ItemDef").Select(element => Attribute(element, "OID")).Where(oid => !RuleUtils.IsBlank(oid)).Distinct()) if (!referenced.Contains(oid)) Transformer.Map("DD0067", MapOf("variable", oid), MapOf());
    }
    [ValidationRule("DD0070")]
    public void MissingSasFieldName()
    {
        if (metadata == DefineMetadata.V1) return;
        foreach (var item in Elements("odm:ItemDef")) if (RuleUtils.IsBlank(Attribute(item, "SASFieldName"))) Transformer.Map("DD0070", MapOf("Variable", Attribute(item, "OID")));
    }
    private bool IsAnnotatedCrf(XElement? origin) => Child(origin, "DocumentRef") is not null && (metadata.SupportsMultipleStandards ? Attribute(origin, "Type") == "Collected" && Attribute(origin, "Source") is "Investigator" or "Subject" : Attribute(origin, "Type") == "CRF");
    [ValidationRule("DD0075")]
    public void DefineRuleDD0075()
    {
        var crf = Attribute(Elements("def:AnnotatedCRF/def:DocumentRef").FirstOrDefault(), "leafID");
        if (RuleUtils.IsBlank(crf)) return;
        foreach (var origin in Elements("odm:ItemDef/def:Origin").Where(IsAnnotatedCrf))
            foreach (var reference in Children(origin, "DocumentRef")) if (Attribute(reference, "leafID") != crf) Transformer.Map("DD0075", MapOf("Variable", QualifiedName(origin) == "def:Origin" && origin.Parent is { } item && QualifiedName(item) == "ItemDef" ? Attribute(item, "OID") : ""));
    }
    [ValidationRule("DD0081")]
    public void DefineRuleDD0081()
    {
        var referenced = Elements("odm:ItemDef/def:ValueListRef[@ValueListOID]").Select(element => Attribute(element, "ValueListOID")).ToHashSet();
        var reported = new HashSet<string>();
        foreach (var list in Elements("def:ValueListDef"))
        {
            var oid = Attribute(list, "OID");
            if (oid is not null && RuleUtils.IsBlank(oid)) Transformer.Map("DD0003", MapOf("attribute", "OID", "object", "def:ValueListDef"), MapOf("Element", "def:ValueListDef"));
            else if (!RuleUtils.IsBlank(oid) && !referenced.Contains(oid) && reported.Add(oid)) Transformer.Map("DD0081", MapOf("value level", oid), MapOf("ValueList", oid));
        }
    }
    [ValidationRule("DD0076")]
    public void DefineRuleDD0076()
    {
        foreach (var list in Elements("odm:CodeList"))
        {
            var terms = Children(list, "EnumeratedItem").Concat(Children(list, "CodeListItem")).ToList();
            var ranks = terms.Count(term => !RuleUtils.IsBlank(Attribute(term, "Rank")));
            foreach (var term in terms) if (Child(Child(term, "Decode"), "TranslatedText") is { } text && RuleUtils.IsBlank(text.Value)) MissingElement("TranslatedText", "Identifier", Attribute(list, "OID"));
            if (ranks > 0 && ranks != terms.Count) Transformer.Map("DD0076", MapOf("CodeList Name", Attribute(list, "Name")));
        }
    }
    [ValidationRule("DD0083")]
    public void DefineRuleDD0083() => ReportDuplicates(Elements("def:CommentDef"), "OID", "DD0083", "Comment");
    private void ReportDuplicates(IEnumerable<XElement> elements, string attribute, string id, string key)
    {
        var seen = new HashSet<string?>();
        foreach (var element in elements) if (!seen.Add(Attribute(element, attribute))) Transformer.Map(id, MapOf(key, Attribute(element, attribute)));
    }
    [ValidationRule("DD0084")]
    public void DefineRuleDD0084()
    {
        var leaves = Elements("def:leaf").Concat(Elements("odm:ItemGroupDef").Where(group => !metadata.SupportsMultipleStandards || Attribute(group, "HasNoData") != "Yes").SelectMany(group => Children(group, "leaf")));
        foreach (var leaf in leaves)
        {
            if (Child(leaf, "title") is { } title && RuleUtils.IsBlank(title.Value)) Transformer.Map("DD0006", MapOf("element", "def:title"), MapOf("Element", "Leaf", "LeafID", Attribute(leaf, "ID")));
            if (Attribute(leaf, "href") is { } href && !RuleUtils.IsBlank(href) && !ResourceExists(href)) Transformer.Map("DD0084", MapOf("File", href));
        }
    }
    private bool ResourceExists(string href) => defineResourceExists?.Invoke(href) ?? File.Exists(GetDefineResource(href));

    public string GetDefineResource(string path)
    {
        var parent = JavaParent(NormalizeWindowsPath(defineFile));
        var child = NormalizeWindowsPath(path);
        return parent is null ? child : ResolveWindowsPath(parent, child);
    }
    [ValidationRule("DD0085")]
    public void DefineRuleDD0085()
    {
        foreach (var instruction in xpath.Document.Nodes().OfType<XProcessingInstruction>().Where(instruction => instruction.Target == "xml-stylesheet"))
        {
            var match = Regex.Match(instruction.Data, "href=([\"'])(?<href>.*?)\\1", RegexOptions.None, TimeSpan.FromSeconds(2));
            if (match.Success && !ResourceExists(match.Groups["href"].Value)) Transformer.Map("DD0085", MapOf("File", match.Groups["href"].Value));
        }
    }
    private const string AnalysisPath = "arm:AnalysisResultDisplays/arm:ResultDisplay/arm:AnalysisResult";
    private IEnumerable<XElement> AnalysisResults() => isAdam ? Elements(AnalysisPath) : [];
    [ValidationRule("DD0087")]
    public void ExecuteDD0087()
    {
        if (!isAdam && Elements("arm:AnalysisResultDisplays").Count > 0) Transformer.Map("DD0087", MapOf());
    }
    private void CheckAnalysisDuplicates(string path, string attribute, string id, string key)
    {
        if (!isAdam) return;
        var display = Elements("arm:AnalysisResultDisplays").FirstOrDefault();
        if (display is not null) ReportDuplicates(xpath.SelectElements(display, path).Where(element => Attribute(element, attribute) is not null), attribute, id, key);
    }
    [ValidationRule("DD0088")]
    public void ExecuteDD0088() => CheckAnalysisDuplicates("arm:ResultDisplay", "OID", "DD0088", "arm:ResultDisplay OID");
    [ValidationRule("DD0089")]
    public void ExecuteDD0089() => CheckAnalysisDuplicates("arm:ResultDisplay", "Name", "DD0089", "arm:ResultDisplay Name");
    [ValidationRule("DD0090")]
    public void ExecuteDD0090()
    {
        if (!isAdam) return;
        foreach (var display in Children(Elements("arm:AnalysisResultDisplays").FirstOrDefault(), "ResultDisplay")) if (Child(display, "Description") is null) Transformer.Map("DD0090", MapOf());
    }
    [ValidationRule("DD0091")]
    public void ExecuteDD0091() => CheckAnalysisDuplicates("arm:ResultDisplay/arm:AnalysisResult", "OID", "DD0091", "arm:AnalysisResult OID");
    private bool IsBasicDataStructure(XElement group) => metadata.SupportsMultipleStandards ? Children(group, "Class").Any(element => Attribute(element, "Name") == "BASIC DATA STRUCTURE") : Attribute(group, "Class") == "BASIC DATA STRUCTURE";
    [ValidationRule("DD0092")]
    public void ExecuteDD0092()
    {
        foreach (var result in AnalysisResults().Where(result => RuleUtils.IsBlank(Attribute(result, "ParameterOID"))))
            foreach (var dataset in xpath.SelectElements(result, "arm:AnalysisDatasets/arm:AnalysisDataset[@ItemGroupOID]"))
                if (Elements("odm:ItemGroupDef").Any(group => Attribute(group, "OID") == Attribute(dataset, "ItemGroupOID") && IsBasicDataStructure(group))) Transformer.Map("DD0092", MapOf("arm:AnalysisResult OID", Attribute(result, "OID")));
    }
    [ValidationRule("DD0093")]
    public void ExecuteDD0093()
    {
        foreach (var result in AnalysisResults())
        {
            var parameter = Attribute(result, "ParameterOID");
            if (RuleUtils.IsBlank(parameter)) continue;
            var passed = xpath.SelectElements(result, "arm:AnalysisDatasets/arm:AnalysisDataset[@ItemGroupOID]").Any(dataset =>
            {
                var group = Elements("odm:ItemGroupDef").FirstOrDefault(group => Attribute(group, "OID") == Attribute(dataset, "ItemGroupOID"));
                return group is not null && IsBasicDataStructure(group) && Children(group, "ItemRef").Any(reference => Attribute(reference, "ItemOID") == parameter) && Elements("odm:ItemDef").FirstOrDefault(item => Attribute(item, "OID") == parameter) is { } item && Attribute(item, "Name") == "PARAMCD";
            });
            if (!passed) Transformer.Map("DD0093", MapOf("arm:AnalysisResult OID", Attribute(result, "OID")));
        }
    }
    [ValidationRule("DD0094")]
    public void ExecuteDD0094()
    {
        foreach (var result in AnalysisResults()) if (xpath.SelectElements(result, "arm:AnalysisDatasets/arm:AnalysisDataset").Count > 1 && Child(result, "AnalysisDatasets") is { } datasets && RuleUtils.IsBlank(Attribute(datasets, "CommentOID"))) Transformer.Map("DD0094", MapOf("arm:AnalysisResult OID", Attribute(result, "OID")));
    }
    [ValidationRule("DD0095")]
    public void ExecuteDD0095()
    {
        if (!isAdam) return;
        var groups = Elements("odm:ItemGroupDef").Select(group => Attribute(group, "OID")).ToHashSet();
        foreach (var dataset in Elements(AnalysisPath + "/arm:AnalysisDatasets/arm:AnalysisDataset[@ItemGroupOID]")) if (!groups.Contains(Attribute(dataset, "ItemGroupOID"))) Transformer.Map("DD0095", MapOf("ItemGroupOID", Attribute(dataset, "ItemGroupOID")));
    }
    [ValidationRule("DD0096")]
    public void ExecuteDD0096()
    {
        foreach (var result in AnalysisResults())
        {
            if (xpath.SelectElements(result, "arm:AnalysisDatasets/arm:AnalysisDataset").Count == 0) continue;
            var variables = xpath.SelectElements(result, "arm:AnalysisDatasets/arm:AnalysisDataset/arm:AnalysisVariable");
            if (variables.Count == 0) Transformer.Map("DD0096", MapOf("arm:AnalysisResult OID", Attribute(result, "OID")));
            var seen = new HashSet<string?>();
            foreach (var variable in variables) if (!seen.Add(Attribute(variable, "ItemOID"))) Transformer.Map("DD0096", MapOf("arm:AnalysisResult OID", Attribute(result, "OID")));
        }
    }
    [ValidationRule("DD0097")]
    public void ExecuteDD0097()
    {
        if (!isAdam) return;
        var items = Elements("odm:ItemDef").Select(item => Attribute(item, "OID")).ToHashSet();
        foreach (var variable in Elements(AnalysisPath + "/arm:AnalysisDatasets/arm:AnalysisDataset/arm:AnalysisVariable[@ItemOID]")) if (!items.Contains(Attribute(variable, "ItemOID"))) Transformer.Map("DD0097", MapOf("ItemOID", Attribute(variable, "ItemOID")));
    }
    [ValidationRule("DD0098")]
    public void ExecuteDD0098()
    {
        if (!isAdam) return;
        foreach (var code in Elements(AnalysisPath + "/arm:ProgrammingCode[arm:Code]")) if (RuleUtils.IsBlank(Attribute(code, "Context"))) Transformer.Map("DD0098", MapOf("arm:AnalysisResult OID", Attribute(code.Parent, "OID")));
    }
    [ValidationRule("DD0099")]
    public void CheckAnalysisReason() => CheckAnalysisTerm("AnalysisReason", "Analysis Reason", "DD0099");
    [ValidationRule("DD0100")]
    public void CheckAnalysisPurpose() => CheckAnalysisTerm("AnalysisPurpose", "Analysis Purpose", "DD0100");
    private void CheckAnalysisTerm(string attribute, string list, string id)
    {
        var terminology = lookup.DefineTerminology ?? lookup.DefaultTerminology;
        if (terminology is null) return;
        foreach (var result in AnalysisResults()) if (Attribute(result, attribute) is { } value && !terminology.HasNamedCodeListWithCodedValue(list, value)) Transformer.Map(id, MapOf(attribute, value));
    }
    [ValidationRule("DD0103")]
    public void ExecuteDD0103()
    {
        if (!isSdtm) return;
        var referenced = Elements("odm:ItemDef").Select(item => Child(item, "Origin")).Where(IsAnnotatedCrf).Any(origin => Child(Child(origin, "DocumentRef"), "PDFPageRef") is { } page && (!RuleUtils.IsBlank(Attribute(page, "PageRefs")) || !RuleUtils.IsBlank(Attribute(page, "FirstPage")) && !RuleUtils.IsBlank(Attribute(page, "LastPage"))));
        if (!referenced) return;
        var reference = Elements("def:AnnotatedCRF/def:DocumentRef").FirstOrDefault();
        if (reference is null) return;
        var leaf = Elements("def:leaf").FirstOrDefault(leaf => Attribute(leaf, "ID") == Attribute(reference, "leafID"));
        if (leaf is not null && Attribute(leaf, "href") is not ("acrf.pdf" or "blankcrf.pdf")) Transformer.Map("DD0103", MapOf());
    }
    [ValidationRule("OD0010")]
    public void DefineRuleOD0010()
    {
        var firstLine = Transformer.LineReader.GetLine(1);
        if (firstLine is null) return;
        if (!firstLine.StartsWith("<?xml ", StringComparison.Ordinal)) Transformer.Map("OD0010", MapOf());
        DefineRuleOD0011(firstLine);
    }
    [SupplementalValidationRule("OD0011")]
    public void DefineRuleOD0011(string declaration)
    {
        var match = Regex.Match(declaration, "encoding=([\"'])(?<encoding>.*?)\\1", RegexOptions.None, TimeSpan.FromSeconds(2));
        if (match.Success && match.Groups["encoding"].Value is not ("UTF-8" or "UTF-16" or "ISO-8859-1")) Transformer.Map("OD0011", MapOf());
    }
    [ValidationRule("OD0012")]
    public void DefineRuleOD0012()
    {
        if (xpath.RootElement?.Name.LocalName != "ODM") { Transformer.Map("OD0012", MapOf()); HasFatalError = true; }
    }
    private static readonly HashSet<string> IsoLanguages = new("aa ab ae af ak am an ar as av ay az ba be bg bh bi bm bn bo br bs ca ce ch co cr cs cu cv cy da de dv dz ee el en eo es et eu fa ff fi fj fo fr fy ga gd gl gn gu gv ha he hi ho hr ht hu hy hz ia id ie ig ii ik io is it iu ja jv ka kg ki kj kk kl km kn ko kr ks ku kv kw ky la lb lg li ln lo lt lu lv mg mh mi mk ml mn mr ms mt my na nb nd ne ng nl nn no nr nv ny oc oj om or os pa pi pl ps pt qu rm rn ro ru rw sa sc sd se sg si sk sl sm sn so sq sr ss st su sv sw ta te tg th ti tk tl tn to tr ts tt tw ty ug uk ur uz ve vi vo wa wo xh yi yo za zh zu".Split(' '), StringComparer.Ordinal);
    [ValidationRule("OD0021")]
    public void ValidateTranslatedTextLang()
    {
        var texts = Elements("*[self::odm:ItemGroupDef or self::odm:ItemDef or self::odm:MethodDef or self::def:CommentDef]/odm:Description/odm:TranslatedText").Concat(Elements("odm:CodeList/odm:CodeListItem/odm:Decode/odm:TranslatedText"));
        foreach (var text in texts)
        {
            var lang = Attribute(text, "lang");
            if (RuleUtils.IsBlank(lang) || IsoLanguages.Contains(lang)) continue;
            var parent = text.Parent?.Parent;
            if (metadata == DefineMetadata.V1) Transformer.Map("OD0021", MapOf("CodeList", Attribute(parent?.Parent, "OID"), "CodedValue", Attribute(parent, "CodedValue"), "Lang", lang));
            else Transformer.Map("OD0021", MapOf("OID", !RuleUtils.IsBlank(Attribute(parent, "OID")) ? Attribute(parent, "OID") : Attribute(parent?.Parent, "CodedValue"), "Lang", lang));
        }
    }
    [ValidationRule("OD0022")]
    public void DefineRuleOD0022() => ReportDuplicates(xpath.SelectElements("/odm:ODM/odm:Study"), "OID", "OD0022", "Study");
    [ValidationRule("OD0027")]
    public void DefineRuleOD0027()
    {
        foreach (var study in xpath.SelectElements("/odm:ODM/odm:Study")) ReportDuplicates(Children(study, "MetaDataVersion"), "OID", "OD0027", "MetaDataVersion");
    }
    [ValidationRule("OD0030")]
    public void DefineRuleOD0030()
    {
        foreach (var version in xpath.SelectElements("/odm:ODM/odm:Study/odm:MetaDataVersion"))
        {
            var groups = Children(version, "ItemGroupDef").ToList();
            ReportDuplicates(groups, "OID", "OD0030", "Dataset");
            foreach (var group in groups) DefineRuleOD0041(group);
        }
    }
    [ValidationRule("OD0031")]
    public void DefineRuleOD0031()
    {
        foreach (var version in xpath.SelectElements("/odm:ODM/odm:Study/odm:MetaDataVersion")) ReportDuplicates(Children(version, "ItemDef"), "OID", "OD0031", "Variable");
    }
    [ValidationRule("OD0032")]
    public void DefineRuleOD0032()
    {
        foreach (var version in xpath.SelectElements("/odm:ODM/odm:Study/odm:MetaDataVersion"))
        {
            var lists = Children(version, "CodeList").ToList();
            ReportDuplicates(lists, "OID", "OD0032", "Codelist");
            foreach (var list in lists)
            {
                InvalidSASFormatName(list);
                DefineRuleOD0079(Attribute(list, "OID"), Children(list, "EnumeratedItem").Concat(Children(list, "CodeListItem")).ToList());
            }
        }
    }
    [SupplementalValidationRule("OD0078")]
    public void InvalidSASFormatName(XElement list)
    {
        if (Attribute(list, "DataType") == "text" && Attribute(list, "SASFormatName") is { } name && !RuleUtils.IsBlank(name) && !name.StartsWith("$", StringComparison.Ordinal)) Transformer.Map("OD0078", MapOf("CodeList Name", Attribute(list, "Name"), "SASFormatName", name));
    }
    [SupplementalValidationRule("OD0079")]
    public void DefineRuleOD0079(string? oid, IReadOnlyList<XElement> terms)
    {
        var seen = new HashSet<string?>();
        foreach (var term in terms) if (!seen.Add(Attribute(term, "CodedValue"))) Transformer.Map("OD0079", MapOf("codelist", oid), MapOf("CodeList", Attribute(term, "CodedValue")));
    }
    private static bool IsWindowsPathSlash(char value) => value is '\\' or '/';
    private static bool IsAsciiLetter(char value) => value is >= 'A' and <= 'Z' or >= 'a' and <= 'z';
    private static string NormalizeWindowsPath(string path)
    {
        var length = path.Length;
        if (length == 0) return path;
        var previous = '\0';
        for (var index = 0; index < length; index++)
        {
            var character = path[index];
            if (character == '/') return NormalizeWindowsPath(path, length, previous == '\\' ? index - 1 : index);
            if (character == '\\' && previous == '\\' && index > 1) return NormalizeWindowsPath(path, length, index - 1);
            if (character == ':' && index > 1) return NormalizeWindowsPath(path, length, 0);
            previous = character;
        }
        return previous == '\\' ? NormalizeWindowsPath(path, length, length - 1) : path;
    }
    private static string NormalizeWindowsPath(string path, int length, int offset)
    {
        if (length == 0) return path;
        if (offset < 3) offset = 0;
        var builder = new StringBuilder(length);
        var source = offset == 0 ? NormalizeWindowsPrefix(path, length, builder) : offset;
        if (offset != 0) builder.Append(path, 0, offset);
        while (source < length)
        {
            var character = path[source++];
            if (!IsWindowsPathSlash(character)) { builder.Append(character); continue; }
            while (source < length && IsWindowsPathSlash(path[source])) source++;
            if (source == length)
            {
                var size = builder.Length;
                if (size == 2 && builder[1] == ':' || size == 0 || size == 1 && IsWindowsPathSlash(builder[0])) builder.Append('\\');
                break;
            }
            builder.Append('\\');
        }
        return builder.ToString();
    }
    private static int NormalizeWindowsPrefix(string path, int length, StringBuilder builder)
    {
        var source = 0;
        while (source < length && IsWindowsPathSlash(path[source])) source++;
        if (length - source >= 2 && IsAsciiLetter(path[source]) && path[source + 1] == ':')
        {
            builder.Append(path[source]);
            builder.Append(':');
            return source + 2;
        }
        if (length >= 2 && IsWindowsPathSlash(path[0]) && IsWindowsPathSlash(path[1])) { builder.Append('\\'); return 1; }
        return 0;
    }
    private static int WindowsPrefixLength(string path)
    {
        if (path.Length == 0) return 0;
        var first = path[0];
        var second = path.Length > 1 ? path[1] : '\0';
        if (first == '\\') return second == '\\' ? 2 : 1;
        return IsAsciiLetter(first) && second == ':' ? path.Length > 2 && path[2] == '\\' ? 3 : 2 : 0;
    }
    private static string? JavaParent(string path)
    {
        var prefix = WindowsPrefixLength(path);
        var index = path.LastIndexOf('\\');
        if (index < prefix) return prefix > 0 && path.Length > prefix ? path[..prefix] : null;
        return path[..index];
    }
    private static string ResolveWindowsPath(string parent, string child)
    {
        if (parent.Length == 0) return child;
        if (child.Length == 0) return parent;
        var childStart = 0;
        if (child.Length > 1 && IsWindowsPathSlash(child[0]))
        {
            childStart = IsWindowsPathSlash(child[1]) ? 2 : 1;
            if (child.Length == childStart) return parent[^1] == '\\' ? parent[..^1] : parent;
        }
        var parentEnd = parent[^1] == '\\' ? parent.Length - 1 : parent.Length;
        var insertSeparator = child[childStart] != '\\';
        var resolved = new char[parentEnd + child.Length - childStart + (insertSeparator ? 1 : 0)];
        parent.CopyTo(0, resolved, 0, parentEnd);
        var destination = parentEnd;
        if (insertSeparator) resolved[destination++] = '\\';
        child.CopyTo(childStart, resolved, destination, child.Length - childStart);
        return new string(resolved);
    }
    [ValidationRule("OD0046")]
    public void ReferencedItemDefNotFound()
    {
        foreach (var version in xpath.SelectElements("/odm:ODM/odm:Study/odm:MetaDataVersion"))
        {
            var ids = Children(version, "ItemDef").Select(element => Attribute(element, "OID")).Where(oid => !RuleUtils.IsBlank(oid)).ToHashSet();
            var references = xpath.SelectElements(version, "*[self::odm:ItemGroupDef or self::def:ValueListDef]/odm:ItemRef | def:WhereClauseDef/odm:RangeCheck");
            foreach (var group in references.Where(reference => !RuleUtils.IsBlank(Attribute(reference, "ItemOID"))).GroupBy(reference => Attribute(reference, "ItemOID")))
                if (!ids.Contains(group.Key))
                {
                    var reference = group.First();
                    Transformer.Map("OD0046", MapOf("Referencing Element", reference.Parent?.Name.LocalName, "Referencing Element OID", Attribute(reference.Parent, "OID"), "Variable", group.Key));
                }
        }
    }
}
