using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Pinnacle21.Define.Models;
using Pinnacle21.Define.Models.Arm;
using Pinnacle21.Define.Parsers.Xml.BodyParsers.Arm;
using Pinnacle21.Define.Parsers.Xml.Util;
using Pinnacle21.Define.Util;
using DefineDictionary = Pinnacle21.Define.Models.Dictionary;
using DefineDocument = Pinnacle21.Define.Models.Document;

namespace Pinnacle21.Define.Parsers.Xml.BodyParsers;

public abstract class BodyParser : IStudyParser
{
    protected readonly DefineMetadata Metadata;
    protected readonly XPathEvaluator Evaluator;
    protected Study Study = new();
    private readonly bool forValidation;
    protected BodyParser(DefineMetadata metadata, XDocument document, bool forValidation)
    {
        Metadata = metadata; Evaluator = XPathEvaluator.NewInstance(document, metadata); this.forValidation = forValidation;
    }
    public EventDispatcher Dispatcher { get; set; } = new();
    public void AddGeneratorListener(IGeneratorListener listener) => Dispatcher.Add(listener);
    public Study Parse() => Parse(true);
    public Study Parse(bool armSupport)
    {
        var maximum = armSupport ? 12 : 11;
        var current = 0;
        void Start(string task) => Dispatcher.FireTaskStart(task, ++current, maximum);
        Start("Processing Study...");
        Study = ParseStudy();
        Start("Processing Documents...");
        ParseDocuments();
        Start("Processing Comments...");
        ParseComments();
        Start("Processing Methods...");
        ParseMethods();
        Start("Processing CodeLists...");
        var codeLists = ParseCodeLists();
        Start("Processing Properties...");
        // Java calls /ODM.getNamespaceForPrefix("val"); a missing ODM is an NPE, and a prefix declared only on a descendant does not count.
        var odm = Evaluator.RootElement is { } root && string.Equals(root.Name.LocalName, "ODM", StringComparison.Ordinal) ? root : throw new NullReferenceException();
        if (odm.GetNamespaceOfPrefix("val") is not null)
        {
            var properties = Evaluator.SelectSingleElement("/*[self::ODM or self::odm:ODM]/odm:Study/odm:MetaDataVersion/val:Properties");
            foreach (var property in Evaluator.SelectElements(properties, "val:Property"))
                Study.SetProperty(Attribute(property, "Name"), Attribute(property, "Value"));
        }
        foreach (var list in codeLists.Values)
            if (JavaText.IsBlank(list.Dictionary)) Study.SetCodeList(list);
            else Study.SetDictionary(list.Oid, new DefineDictionary { Oid = list.Oid, Name = list.Name, DataType = list.DataType, DictionaryName = list.Dictionary, Version = list.Version, CommentOid = list.CommentOid });
        var itemLookup = Elements("odm:ItemDef")
            .GroupBy(element => new ValueTuple<string?>(Attribute(element, "OID"))).ToDictionary(group => group.Key, group => group.First());
        Start("Processing ItemGroupDefs...");
        ParseItemGroups(itemLookup);
        Start("Processing WhereClauses...");
        var whereLookup = ParseWhereClauses(itemLookup);
        Start("Processing ValueLevel...");
        ParseValueLists(itemLookup, whereLookup);
        if (armSupport)
        {
            Start("Processing Analysis Results Metadata...");
            if (Metadata.CompareTo(DefineMetadata.V2) >= 0)
            {
                var arm = new ARMParser().SetStudy(Study).SetXPathEvaluator(Evaluator).SetWhereClauseMap(whereLookup);
                foreach (var element in Elements("arm:AnalysisResultDisplays/arm:ResultDisplay"))
                {
                    var display = arm.ParseResultDisplay(element);
                    Study.SetResultDisplay(display.Name, display);
                    foreach (var result in display.GetAnalysisResults()) Study.SetAnalysisResult(display.Name, result.Oid, result);
                }
            }
        }
        Start("Processing Rules...");
        ParseRules();
        ParseStandards();
        Dispatcher.FireTaskIncrement("Generating Define...", ++current, maximum);
        return Study;
    }
    protected List<XElement> Elements(string path) => Evaluator.SelectElements("/*[self::ODM or self::odm:ODM]/odm:Study/odm:MetaDataVersion/" + path);
    internal static string? Attribute(XElement? element, string name) => element?.Attributes().FirstOrDefault(attribute => !attribute.IsNamespaceDeclaration && attribute.Name.LocalName == name)?.Value;
    internal static XElement? Child(XElement? element, string name) => element?.Elements().FirstOrDefault(child => child.Name.LocalName == name);
    internal static IEnumerable<XElement> Children(XElement? element, string name) => element?.Elements().Where(child => child.Name.LocalName == name) ?? [];
    private XElement? OdmChild(XElement? element, string name) => Evaluator.SelectSingleElement(element, "odm:" + name);
    private XElement? OdmTextElement(XElement? element) => Evaluator.SelectSingleElement(element, "odm:Description/odm:TranslatedText");
    private static string? XmlLang(XElement? element)
    {
        var attribute = element?.Attributes().FirstOrDefault(value => !value.IsNamespaceDeclaration && value.Name.LocalName == "lang");
        return attribute?.Name.NamespaceName == XNamespace.Xml.NamespaceName ? attribute.Value : null;
    }
    private static string? XmlNamespaceLanguage(XElement? element)
        => element?.Attribute(XNamespace.Xml + "lang")?.Value;
    private XElement? FirstOdmTranslatedTextWithXmlLanguage()
        => Evaluator.Document.Descendants().FirstOrDefault(element =>
            element.Name.LocalName == "TranslatedText" &&
            element.Name.NamespaceName == Metadata.Namespaces.OdmUri &&
            element.Attribute(XNamespace.Xml + "lang") is not null);
    internal static XElement? TextElement(XElement? element) => Child(Child(element, "Description"), "TranslatedText");
    internal static string? ElementText(XElement? element) => element is null ? null : string.Concat(element.Nodes().OfType<XText>().Select(node => node.Value));
    protected string RemovePrefix(string? value, string prefix) => ParserUtils.SubstringWithPrefix(prefix, value);
    private static string? RemoveNullablePrefix(string? value, string prefix) => value is null ? null : ParserUtils.SubstringWithPrefix(prefix, value);
    public static string? Trim(string? value) => JavaText.Trim(value)?.ToUpper(CultureInfo.CurrentCulture);
    private Study ParseStudy()
    {
        var studies = Evaluator.RootElement?.Elements()
            .Where(element => element.Name.LocalName == "Study" &&
                element.Name.NamespaceName == Metadata.Namespaces.OdmUri)
            .ToList() ?? [];
        var globalVariables = studies.SelectMany(study => study.Elements()
            .Where(element => element.Name.LocalName == "GlobalVariables" &&
                element.Name.NamespaceName == Metadata.Namespaces.OdmUri));
        var name = globalVariables.SelectMany(element => element.Elements()
                .Where(child => child.Name.LocalName == "StudyName" &&
                    child.Name.NamespaceName == Metadata.Namespaces.OdmUri))
            .FirstOrDefault();
        var description = globalVariables.SelectMany(element => element.Elements()
                .Where(child => child.Name.LocalName == "StudyDescription" &&
                    child.Name.NamespaceName == Metadata.Namespaces.OdmUri))
            .FirstOrDefault();
        var protocol = globalVariables.SelectMany(element => element.Elements()
                .Where(child => child.Name.LocalName == "ProtocolName" &&
                    child.Name.NamespaceName == Metadata.Namespaces.OdmUri))
            .FirstOrDefault();
        var version = studies.SelectMany(study => study.Elements()
                .Where(element => element.Name.LocalName == "MetaDataVersion" &&
                    element.Name.NamespaceName == Metadata.Namespaces.OdmUri))
            .FirstOrDefault();
        var result = new Study
        {
            Name = ElementText(name),
            Description = ElementText(description),
            Protocol = ElementText(protocol),
            StandardName = Attribute(version, "StandardName"),
            StandardVersion = Attribute(version, "StandardVersion"),
            Language = XmlNamespaceLanguage(FirstOdmTranslatedTextWithXmlLanguage())
        }.SetMetadata(Metadata);
        if (Metadata.SupportsMultipleStandards)
        {
            result.DefineVersion = Attribute(version, "DefineVersion");
            result.CommentOid = RemoveNullablePrefix(Attribute(version, "CommentOID"), Metadata.Prefixes.Comment);
        }
        return result;
    }
    private void ParseDocuments()
    {
        var annotated = Elements("def:AnnotatedCRF/def:DocumentRef").Select(element => Attribute(element, "leafID")).ToHashSet();
        var supplemental = Elements("def:SupplementalDoc/def:DocumentRef").Select(element => Attribute(element, "leafID")).ToHashSet();
        var documents = new Dictionary<string, DefineDocument>(StringComparer.Ordinal);
        foreach (var element in Elements("def:leaf"))
        {
            var id = Attribute(element, "ID") ?? "";
            var document = new DefineDocument { Oid = RemovePrefix(id, Metadata.Prefixes.Leaf), Title = ElementText(Child(element, "title")), Href = Attribute(element, "href"), Type = annotated.Contains(id) ? DocumentType.AnnotatedCrf : supplemental.Contains(id) ? DocumentType.Supplemental : DocumentType.Leaf };
            documents[Trim(id)!] = document;
        }
        foreach (var document in documents.Values) Study.SetDocument(document.Oid, document);
    }
    private void ParseComments()
    {
        var comments = new Dictionary<string, Comment>(StringComparer.Ordinal);
        if (Metadata == DefineMetadata.V1)
        {
            foreach (var element in Elements("odm:ItemDef"))
                if (!JavaText.IsBlank(Attribute(element, "Comment")))
                {
                    var oid = Attribute(element, "OID") ?? "";
                    var comment = new Comment { Oid = RemovePrefix(oid, Metadata.Prefixes.Item), Description = Attribute(element, "Comment") };
                    comments[Trim(oid)!] = comment;
                }
            foreach (var comment in comments.Values) Study.SetComment(comment.Oid, comment);
            return;
        }
        foreach (var element in Elements("def:CommentDef"))
        {
            var reference = Child(element, "DocumentRef");
            var pages = Child(reference, "PDFPageRef");
            var oid = Attribute(element, "OID") ?? "";
            var comment = new Comment { Oid = RemovePrefix(oid, Metadata.Prefixes.Comment), Description = ElementText(OdmTextElement(element)),
                DocumentOid = reference is null ? null : RemovePrefix(Attribute(reference, "leafID"), Metadata.Prefixes.Leaf),
                Pages = Attribute(pages, "PageRefs"), FirstPage = Attribute(pages, "FirstPage"), LastPage = Attribute(pages, "LastPage") };
            comments[Trim(oid)!] = comment;
        }
        foreach (var comment in comments.Values) Study.SetComment(comment.Oid, comment);
    }
    private void ParseMethods()
    {
        var methods = new Dictionary<string, Method>(StringComparer.Ordinal);
        foreach (var element in Elements(Metadata == DefineMetadata.V1 ? "def:ComputationMethod" : "odm:MethodDef"))
        {
            var oid = Attribute(element, "OID") ?? "";
            var method = new Method { Oid = RemovePrefix(oid, Metadata.Prefixes.Method) };
            if (Metadata == DefineMetadata.V1) { method.Name = "Algorithm to derive " + method.Oid; method.Type = "Computation"; method.Description = ElementText(element); }
            else
            {
                var text = TextElement(element);
                var expression = Child(element, "FormalExpression");
                var reference = Child(element, "DocumentRef");
                var pages = Child(reference, "PDFPageRef");
                method.Name = Attribute(element, "Name"); method.Type = Attribute(element, "Type"); method.Description = ElementText(text); method.Language = XmlLang(text);
                method.ExpressionContext = Attribute(expression, "Context"); method.ExpressionCode = ElementText(expression);
                method.DocumentOid = reference is null ? null : RemovePrefix(Attribute(reference, "leafID"), Metadata.Prefixes.Leaf);
                method.Pages = Attribute(pages, "PageRefs"); method.FirstPage = Attribute(pages, "FirstPage"); method.LastPage = Attribute(pages, "LastPage");
            }
            methods[Trim(oid)!] = method;
        }
        foreach (var method in methods.Values) Study.SetMethod(method.Oid, method);
    }
    private Dictionary<string, CodeList> ParseCodeLists()
    {
        var codeLists = new Dictionary<string, CodeList>(StringComparer.Ordinal);
        foreach (var element in Elements("odm:CodeList"))
        {
            var external = Child(element, "ExternalCodeList");
            var qualifiedExternal = OdmChild(element, "ExternalCodeList");
            var oid = Attribute(element, "OID") ?? "";
            var list = new CodeList { Oid = RemovePrefix(oid, Metadata.Prefixes.Codelist), Name = Attribute(element, "Name"), DataType = Attribute(element, "DataType"),
                IsExternal = external is not null, Code = Attribute(OdmChild(element, "Alias"), "Name"), Dictionary = Attribute(qualifiedExternal, "Dictionary"), Version = Attribute(qualifiedExternal, "Version") };
            list.SetIsExtensible(Attribute(element, "CodeListExtensible"));
            if (Metadata.SupportsMultipleStandards) { list.CommentOid = RemoveNullablePrefix(Attribute(element, "CommentOID"), Metadata.Prefixes.Comment); list.NonStandard = Attribute(element, "IsNonStandard"); list.StandardOid = RemoveNullablePrefix(Attribute(element, "StandardOID"), Metadata.Prefixes.Standard); }
            foreach (var child in element.Elements().Where(child => child.Name.LocalName is "CodeListItem" or "EnumeratedItem"))
            {
                var decode = OdmChild(OdmChild(child, "Decode"), "TranslatedText");
                list.Put(new CodeListItem { CodedValue = Attribute(child, "CodedValue"), ExtendedValue = Attribute(child, "ExtendedValue"), DecodedValue = ElementText(decode),
                    Language = XmlLang(decode), Order = Attribute(child, Metadata == DefineMetadata.V1 ? "Rank" : "OrderNumber"),
                    Code = Metadata == DefineMetadata.V1 ? null : Attribute(OdmChild(child, "Alias"), "Name") });
            }
            codeLists[Trim(oid)!] = list;
        }
        return codeLists;
    }
    private void ParseItemGroups(Dictionary<ValueTuple<string?>, XElement> itemLookup)
    {
        var groups = new Dictionary<string, ItemGroup>(StringComparer.Ordinal);
        var definitions = Elements("odm:ItemGroupDef");
        foreach (var element in definitions)
        {
            var group = new ItemGroup { Oid = RemovePrefix(Attribute(element, "OID"), Metadata.Prefixes.ItemGroup), Name = Attribute(element, "Name"), IsRepeating = Attribute(element, "Repeating"), IsReferenceData = Attribute(element, "IsReferenceData"), Purpose = Attribute(element, "Purpose"), Structure = Attribute(element, "Structure") };
            var keys = new SortedDictionary<int, string>();
            var items = new List<Item>();
            foreach (var reference in Children(element, "ItemRef"))
            {
                var oid = Attribute(reference, "ItemOID");
                if (JavaText.IsBlank(oid)) continue;
                if (!JavaText.IsBlank(Attribute(reference, "RoleCodeListOID"))) Study.AddRoleCodelistOid(RemovePrefix(Attribute(reference, "RoleCodeListOID"), Metadata.Prefixes.Codelist));
                itemLookup.TryGetValue(new(oid), out var itemDef);
                var key = Attribute(reference, "KeySequence");
                if (!group.IsSuppqual)
                {
                    var valueListItem = Elements("def:ValueListDef/odm:ItemRef").FirstOrDefault(value => Attribute(value, "ItemOID") == oid);
                    if (valueListItem is not null && definitions.Any(definition => Attribute(definition, "Name") == group.SuppName))
                    {
                        // dom4j appends a second KeySequence, and attributeValue keeps the first.
                        if (valueListItem.Attribute("KeySequence") is null) valueListItem.SetAttributeValue("KeySequence", key);
                        if (!JavaText.IsBlank(key) && key!.All(char.IsDigit))
                        {
                            var name = itemDef is null ? throw new NullReferenceException() : Attribute(itemDef, "Name");
                            if (!JavaText.IsBlank(name)) keys[JavaText.TryParseInteger(key, out var sequence) ? sequence : throw new FormatException($"Invalid key sequence: {key}")] = name!;
                        }
                        continue;
                    }
                }
                if (itemDef is null) continue;
                if (!JavaText.IsBlank(key) && key!.All(char.IsDigit) && !JavaText.IsBlank(Attribute(itemDef, "Name")))
                    keys[JavaText.TryParseInteger(key, out var parsed) ? parsed : throw new FormatException($"Invalid key sequence: {key}")] = Attribute(itemDef, "Name")!;
                items.Add(ParseItem(reference, itemDef, false));
            }
            if (Metadata == DefineMetadata.V1) { group.Category = Attribute(element, "Class"); group.Description = Attribute(element, "Label"); group.SetKeys(Attribute(element, "DomainKeys")); }
            else
            {
                group.CommentOid = Metadata.SupportsMultipleStandards ? RemoveNullablePrefix(Attribute(element, "CommentOID"), Metadata.Prefixes.Comment) : RemovePrefix(Attribute(element, "CommentOID"), Metadata.Prefixes.Comment); group.Description = ElementText(OdmTextElement(element)); group.SetKeys(string.Join(',', keys.Values));
                if (!Metadata.SupportsMultipleStandards) group.Category = Attribute(element, "Class");
                else
                {
                    group.HasNoDataString = Attribute(element, "HasNoData"); group.NonStandard = Attribute(element, "IsNonStandard"); group.StandardOid = RemoveNullablePrefix(Attribute(element, "StandardOID"), Metadata.Prefixes.Standard);
                    var category = Child(element, "Class"); group.Category = Attribute(category, "Name");
                    group.Subcategories.AddRange(Children(category, "SubClass").Select(child => Attribute(child, "Name")!));
                }
            }
            group.AddAll(items);
            foreach (var reference in Children(element, "ValidationRuleRef")) group.AddRuleRef(new RuleRef(Attribute(reference, "RuleID"), !string.Equals(Attribute(reference, "Active"), "No", StringComparison.OrdinalIgnoreCase)));
            groups[Trim(group.Oid) ?? ""] = group;
        }
        foreach (var group in groups.Values) Study.SetItemGroup(group);
    }
    private Item ParseItem(XElement reference, XElement definition, bool valueLevel)
    {
        var item = new Item { Oid = RemovePrefix(Attribute(definition, "OID"), Metadata.Prefixes.Item), Name = Attribute(definition, "Name"), DataType = Attribute(definition, "DataType"), Length = Attribute(definition, "Length"), SignificantDigits = Attribute(definition, "SignificantDigits"), Format = Attribute(definition, "DisplayFormat"), Blinded = Attribute(definition, "Blinded"), NameOverride = Attribute(definition, "TargetVariable"), Order = Attribute(reference, "OrderNumber"), Mandatory = Attribute(reference, "Mandatory"), Role = valueLevel ? null : Attribute(reference, "Role") };
        var code = RemovePrefix(Attribute(Child(definition, "CodeListRef"), "CodeListOID"), Metadata.Prefixes.Codelist);
        if (!JavaText.IsBlank(code)) { if (Study.HasDictionary(code)) item.DictionaryOid = code; else item.CodeListOid = code; }
        if (StandardType.NonCdisc.IsStandardOfType(Study.StandardName)) item.AssignedValue = Attribute(definition, "AssignedValue");
        if (Metadata == DefineMetadata.V1)
        {
            item.Label = Attribute(definition, "Label");
            var origin = Attribute(definition, "Origin");
            item.Origin = new[] { "Assigned", "CRF", "Derived", "Protocol", "eDT", "Predecessor" }.FirstOrDefault(value => origin?.Contains(value, StringComparison.Ordinal) == true);
            item.Pages = GetPagesFromOrigin(origin);
            item.CommentOid = JavaText.IsBlank(Attribute(definition, "Comment")) ? null : RemovePrefix(Attribute(definition, "OID"), Metadata.Prefixes.Item);
            item.MethodOid = RemovePrefix(Attribute(definition, "ComputationMethodOID"), Metadata.Prefixes.Method);
        }
        else
        {
            item.Label = ElementText(OdmTextElement(definition)); item.CommentOid = RemovePrefix(Attribute(definition, "CommentOID"), Metadata.Prefixes.Comment); item.MethodOid = RemovePrefix(Attribute(reference, "MethodOID"), Metadata.Prefixes.Method);
            var origin = Child(definition, "Origin");
            if (origin is not null)
            {
                // Java calls getOrigin().equals after setOrigin, so a missing Type is an NPE.
                item.Origin = Attribute(origin, "Type") ?? throw new NullReferenceException();
                if (item.Origin == "Predecessor") item.Predecessor = ElementText(OdmTextElement(origin));
                var pages = Child(Child(origin, "DocumentRef"), "PDFPageRef"); item.Pages = Attribute(pages, "PageRefs"); item.FirstPage = Attribute(pages, "FirstPage"); item.LastPage = Attribute(pages, "LastPage");
                if (Metadata.SupportsMultipleStandards) item.Source = Attribute(origin, "Source");
            }
            if (Metadata.SupportsMultipleStandards) { item.HasNoDataString = Attribute(reference, "HasNoData"); item.NonStandard = Attribute(reference, "IsNonStandard"); }
        }
        if (!valueLevel) item.ValueListOid = RemovePrefix(Attribute(Child(definition, "ValueListRef"), "ValueListOID"), Metadata.Prefixes.ValueList);
        return item;
    }
    private static string? GetPagesFromOrigin(string? origin)
    {
        if (origin is null) return null;
        var parts = Regex.Split(origin, "[ \\t\\n\\u000B\\f\\r,]");
        var count = parts.Length;
        if (origin.Length != 0) while (count > 0 && parts[count - 1].Length == 0) count--;
        var pages = new System.Text.StringBuilder();
        for (var index = 0; index < count; index++)
        {
            var page = parts[index];
            if (!JavaText.IsCreatableNumber(page)) continue;
            pages.Append(page);
            if (page != parts[count - 1]) pages.Append(' ');
        }
        return pages.ToString();
    }
    private Dictionary<ValueTuple<string?>, WhereClause> ParseWhereClauses(Dictionary<ValueTuple<string?>, XElement> itemLookup)
    {
        var lookup = new Dictionary<ValueTuple<string?>, WhereClause>();
        foreach (var definition in Elements("def:WhereClauseDef"))
        {
            var where = new WhereClause { CommentOid = RemovePrefix(Attribute(definition, "CommentOID"), Metadata.Prefixes.Comment) };
            foreach (var element in Children(definition, "RangeCheck"))
            {
                var check = new RangeCheck { Comparator = Attribute(element, "Comparator") };
                if (itemLookup.TryGetValue(new(Attribute(element, "ItemOID")), out var item))
                {
                    check.ItemOid = Attribute(item, "Name");
                    var itemOid = Attribute(element, "ItemOID");
                    check.ItemGroupOid = itemOid is null
                        ? null
                        : Attribute(Elements("odm:ItemGroupDef").FirstOrDefault(group => Children(group, "ItemRef").Any(reference => Attribute(reference, "ItemOID") == itemOid)), "Name");
                }
                foreach (var value in Children(element, "CheckValue")) check.AddValue(ElementText(value));
                where.Add(check);
            }
            where.Oid = Templates.GenerateWhereClauseOid(where.GetRangeChecks());
            lookup[new(Trim(Attribute(definition, "OID")))] = where;
        }
        foreach (var where in lookup.Values) Study.SetWhereClause(where.Oid, where);
        return lookup;
    }
    private void ParseValueLists(Dictionary<ValueTuple<string?>, XElement> itemLookup, Dictionary<ValueTuple<string?>, WhereClause> whereLookup)
    {
        var definitions = Elements("def:ValueListDef");
        var remainingOids = new string[definitions.Count];
        Array.Fill(remainingOids, "");
        var index = 0;
        foreach (var definition in definitions)
        {
            var oid = Attribute(definition, "OID");
            if (oid is null) continue;
            remainingOids[index] = oid;
            var parents = Study.GetItemGroups().SelectMany(group => group.GetItems().Select(item => (Group: group, Item: item))).Where(pair => !JavaText.IsBlank(pair.Item.ValueListOid) && !JavaText.IsBlank(oid) && pair.Item.ValueListOid == RemovePrefix(oid, Metadata.Prefixes.ValueList)).ToList();
            foreach (var (group, item) in parents)
            {
                var list = new ValueList(group.Name!, item.Name!); item.ValueListOid = list.Oid;
                PopulateValueList(list, definition, group.Name!, item.Name!, itemLookup, whereLookup);
                Study.SetValueList(group.Name, item.Name, list);
                remainingOids[index] = "";
            }
            index++;
        }
        if (!forValidation) return;
        var unreferenced = new HashSet<string>(remainingOids, StringComparer.Ordinal);
        var itemGroupName = ""; var itemName = "";
        foreach (var definition in definitions)
        {
            var oid = Attribute(definition, "OID");
            if (!unreferenced.Contains(oid ?? "")) continue;
            var remainingOid = RemovePrefix(oid, Metadata.Prefixes.ValueList);
            var parts = SplitOid(remainingOid, '_'); if (parts.Length == 1) parts = SplitOid(parts[0], '.');
            var remaining = new ValueList { Oid = remainingOid };
            if (parts.Length == 3) { itemGroupName = parts[0] + "." + parts[1]; itemName = parts[2]; remaining.SourceItemGroupName = itemGroupName; remaining.SourceItemName = itemName; }
            else if (parts.Length == 2) { itemGroupName = parts[0]; itemName = parts[1]; remaining.SourceItemGroupName = itemGroupName; remaining.SourceItemName = itemName; }
            else { remaining.SourceItemGroupName = remainingOid; remaining.SourceItemName = remainingOid; }
            PopulateValueList(remaining, definition, itemGroupName, itemName, itemLookup, new Dictionary<ValueTuple<string?>, WhereClause>());
            Study.SetValueList(remaining.SourceItemGroupName, remaining.SourceItemName, remaining);
        }
    }
    private static string[] SplitOid(string oid, char separator)
    {
        var parts = oid.Split(separator);
        if (oid.Length == 0) return parts;
        var count = parts.Length;
        while (count > 0 && parts[count - 1].Length == 0) count--;
        return parts[..count];
    }
    private void PopulateValueList(ValueList list, XElement definition, string group, string variable, Dictionary<ValueTuple<string?>, XElement> itemLookup, Dictionary<ValueTuple<string?>, WhereClause> whereLookup)
    {
        foreach (var reference in Children(definition, "ItemRef"))
        {
            var oid = Attribute(reference, "ItemOID");
            if (!itemLookup.TryGetValue(new(oid), out var itemDef)) continue;
            WhereClause? where;
            if (Metadata == DefineMetadata.V1)
            {
                var check = new RangeCheck { ItemGroupOid = group, ItemOid = variable, Comparator = "EQ" }.AddValue(Attribute(itemDef, "Name") ?? "");
                where = new WhereClause().Add(check); where.Oid = Templates.GenerateWhereClauseOid(where.GetRangeChecks());
            }
            else
            {
                var whereReference = Child(reference, "WhereClauseRef");
                where = whereReference is null ? null : whereLookup.GetValueOrDefault(new(Trim(Attribute(whereReference, "WhereClauseOID"))));
            }
            if (where is null) continue;
            Study.SetWhereClause(where.Oid!, where);
            itemDef.SetAttributeValue("Name", variable + "." + where.Oid);
            var item = ParseItem(reference, itemDef, true); item.WhereClauseOid = where.Oid;
            var keySequence = Attribute(reference, "KeySequence");
            if (!JavaText.IsBlank(keySequence)) item.KeySequence = JavaText.TryParseInteger(keySequence, out var sequence) ? sequence : throw new FormatException($"Invalid key sequence: {keySequence}");
            list.Add(item);
        }
    }
    private void ParseRules()
    {
        var rules = Evaluator.SelectSingleElement("/*[self::ODM or self::odm:ODM]/odm:Study/odm:MetaDataVersion/val:ValidationRules");
        foreach (var element in rules?.Elements() ?? [])
        {
            var properties = new Dictionary<string, string?>(StringComparer.Ordinal);
            foreach (var attribute in element.Attributes().Where(attribute => !attribute.IsNamespaceDeclaration))
                properties[attribute.Name.LocalName] = attribute.Value;
            Study.SetRule(new Rule(element.Name.LocalName, Attribute(element, "ID"), Attribute(element, "Category"), Attribute(element, "Message"), Attribute(element, "Description"), Attribute(element, "Type"), Attribute(element, "PublisherId"), Attribute(element, "Impact"), Attribute(element, "IsMetadata") == "Yes", Attribute(element, "IgnoreContext") == "Yes", properties));
        }
    }
    private void ParseStandards()
    {
        if (!Metadata.SupportsMultipleStandards) return;
        var standards = Evaluator.SelectSingleElement("/*[self::ODM or self::odm:ODM]/odm:Study/odm:MetaDataVersion/def:Standards");
        foreach (var element in Children(standards, "Standard"))
        {
            var standard = new Standard { Oid = RemoveNullablePrefix(Attribute(element, "OID"), Metadata.Prefixes.Standard), Name = Attribute(element, "Name"), Type = Attribute(element, "Type"), Version = Attribute(element, "Version"), PublishingSet = Attribute(element, "PublishingSet"), Status = Attribute(element, "Status"), CommentOid = RemoveNullablePrefix(Attribute(element, "CommentOID"), Metadata.Prefixes.Comment) };
            Study.SetStandard(standard.Oid!, standard);
        }
    }
}

internal sealed class DefineV1BodyParser(XDocument document, bool forValidation) : BodyParser(DefineMetadata.V1, document, forValidation);
internal sealed class DefineV2BodyParser(XDocument document, bool forValidation) : BodyParser(DefineMetadata.V2, document, forValidation);
internal sealed class DefineV2_1BodyParser(XDocument document, bool forValidation) : BodyParser(DefineMetadata.V2_1, document, forValidation);

public static class BodyParserFactory
{
    public static BodyParser NewBodyParser(XDocument document, bool forValidation)
    {
        var root = document.Root;
        if (root is not null && string.Equals(root.Name.LocalName, "ODM", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var metadata in new[] { DefineMetadata.V1, DefineMetadata.V2, DefineMetadata.V2_1 })
                if (string.Equals(root.Name.NamespaceName, metadata.Namespaces.DefUri, StringComparison.Ordinal)
                    || root.Attributes().Any(attribute => attribute.IsNamespaceDeclaration && attribute.Value == metadata.Namespaces.DefUri))
                    return metadata == DefineMetadata.V1 ? new DefineV1BodyParser(document, forValidation) : metadata == DefineMetadata.V2 ? new DefineV2BodyParser(document, forValidation) : new DefineV2_1BodyParser(document, forValidation);
        }
        return new DefineV2BodyParser(document, forValidation);
    }
}
