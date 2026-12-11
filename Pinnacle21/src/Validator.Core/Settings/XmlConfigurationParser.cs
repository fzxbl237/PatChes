using System.Xml;
using System.Xml.Linq;
using Pinnacle21.Validator.Api.Model;

namespace Pinnacle21.Validator.Settings;

public sealed class XmlConfigurationParser
{
    private const char CodeListDelimiter = '\u001c';
    private const char CodeListPairDelimiter = '\u001f';
    private readonly List<string> errors = [];
    private readonly Dictionary<string, ItemDefinitionInfo> itemDefinitions = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CodeListInfo> codeLists = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CodeListInfo> terminologyCodeLists = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ValueListInfo> valueLists = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<Definition>> valueListDependencies = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> parsedTerminologyFiles = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> processedItemGroups = new(StringComparer.OrdinalIgnoreCase);
    private Func<string, XDocument?>? documentLoader;
    public IReadOnlyList<string> Errors => errors.AsReadOnly();

    public bool Parse(IEnumerable<string> paths, ConfigurationManager manager) => Parse(null, paths, manager, null, null, null);

    public bool Parse(string? definePath, IEnumerable<string> paths, ConfigurationManager manager) =>
        Parse(definePath, paths, manager, null, null, null);

    public bool Parse(
        string? definePath,
        IEnumerable<string> paths,
        ConfigurationManager manager,
        IReadOnlyDictionary<string, string>? standardFiles,
        IReadOnlyDictionary<string, string>? terminologyFiles) =>
        Parse(definePath, paths, manager, standardFiles, terminologyFiles, null);

    public bool Parse(
        string? definePath,
        IEnumerable<string> paths,
        ConfigurationManager manager,
        IReadOnlyDictionary<string, string>? standardFiles,
        IReadOnlyDictionary<string, string>? terminologyFiles,
        IReadOnlyDictionary<string, string>? systemProperties,
        IReadOnlyList<TerminologySet>? defaultTerminologies = null,
        Func<string, XDocument?>? configurationDocumentLoader = null)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(manager);
        errors.Clear();
        itemDefinitions.Clear();
        codeLists.Clear();
        terminologyCodeLists.Clear();
        valueLists.Clear();
        valueListDependencies.Clear();
        parsedTerminologyFiles.Clear();
        processedItemGroups.Clear();
        documentLoader = configurationDocumentLoader;

        var properties = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (systemProperties is not null)
            foreach (var property in systemProperties) properties[property.Key] = property.Value;

        var loaded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var configurationPaths = paths
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(Path.GetFullPath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var configuredTerminologyFiles = terminologyFiles?.Values
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(Path.GetFullPath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList() ?? [];
        var terminologyDirectory = properties.GetValueOrDefault("TerminologyDirectory");
        var terminologyVersion = properties.GetValueOrDefault("CDISC SDTM CT.Version");
        if (!string.IsNullOrWhiteSpace(terminologyDirectory) && !string.IsNullOrWhiteSpace(terminologyVersion))
        {
            var terminologyPath = Path.Combine(
                terminologyDirectory,
                "data",
                "CDISC",
                "SDTM",
                terminologyVersion,
                "SDTM Terminology.odm.xml");
            if (!configuredTerminologyFiles.Contains(terminologyPath, StringComparer.OrdinalIgnoreCase))
                configuredTerminologyFiles.Add(terminologyPath);
        }

        // Load project-selected CT before processing Define or IG code-list references.
        foreach (var terminology in defaultTerminologies ?? [])
        foreach (var list in terminology.CodeLists)
        {
            var oid = StripNciCode(list.Oid.Trim());
            if (oid.Length == 0) continue;
            var values = list.Items
                .Where(item => !string.IsNullOrWhiteSpace(item.CodedValue))
                .Select(item => (item.CodedValue!.Trim(), item.DecodedValue?.Trim()))
                .ToArray();
            terminologyCodeLists[oid] = new CodeListInfo(oid, list.Name ?? oid, list.DataType ?? "text",
                values, null, null, list.IsExtensible);
        }

        var normalizedDefine = string.IsNullOrWhiteSpace(definePath) ? null : Path.GetFullPath(definePath);
        if (normalizedDefine is not null && loaded.Add(normalizedDefine)) ParseFile(normalizedDefine, manager, true, properties);

        foreach (var path in configuredTerminologyFiles)
            if (loaded.Add(path)) ParseTerminologyFile(path);

        foreach (var pair in standardFiles?.Where(x => !string.IsNullOrWhiteSpace(x.Value)) ?? [])
        {
            var path = Path.GetFullPath(pair.Value);
            if (configurationPaths.Contains(path, StringComparer.OrdinalIgnoreCase))
                continue;
            ParseFile(path, manager, false, properties, pair.Key);
        }

        foreach (var path in configurationPaths)
            ParseFile(path, manager, false, properties);

        return errors.Count == 0;
    }

    private void ParseFile(string path, ConfigurationManager manager, bool isDefine, IReadOnlyDictionary<string, string> systemProperties, string? standardOid = null)
    {
        if (!isDefine && documentLoader?.Invoke(path) is { } loadedDocument)
        {
            ParseDocument(loadedDocument, path, manager, isDefine, systemProperties, standardOid);
            return;
        }

        if (!File.Exists(path))
        {
            errors.Add($"Configuration file does not exist: {path}.");
            return;
        }

        try
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                IgnoreComments = true,
                IgnoreWhitespace = true,
                MaxCharactersFromEntities = 0
            };
            using var stream = File.OpenRead(path);
            using var reader = XmlReader.Create(stream, settings, path);
            var document = XDocument.Load(reader, LoadOptions.PreserveWhitespace);
            ParseDocument(document, path, manager, isDefine, systemProperties, standardOid);
        }
        catch (XmlException exception)
        {
            errors.Add($"Unable to parse configuration {path}: {exception.Message}");
        }
        catch (IOException exception)
        {
            errors.Add($"Unable to read configuration {path}: {exception.Message}");
        }
        catch (UnauthorizedAccessException exception)
        {
            errors.Add($"Unable to read configuration {path}: {exception.Message}");
        }
    }

    private void ParseTerminologyFile(string path, bool required = true)
    {
        if (!parsedTerminologyFiles.Add(path)) return;
        if (documentLoader?.Invoke(path) is { } loadedDocument)
        {
            foreach (var metadata in loadedDocument.Descendants().Where(Is("MetaDataVersion")))
                ParseCodeLists(metadata, terminologyCodeLists);
            return;
        }
        if (!File.Exists(path))
        {
            if (required) errors.Add($"Terminology file does not exist: {path}.");
            return;
        }

        try
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                IgnoreComments = true,
                IgnoreWhitespace = true,
                MaxCharactersFromEntities = 0
            };
            using var stream = File.OpenRead(path);
            using var reader = XmlReader.Create(stream, settings, path);
            var document = XDocument.Load(reader, LoadOptions.PreserveWhitespace);
            foreach (var metadata in document.Descendants().Where(Is("MetaDataVersion")))
                ParseCodeLists(metadata, terminologyCodeLists);
        }
        catch (XmlException exception)
        {
            errors.Add($"Unable to parse terminology {path}: {exception.Message}");
        }
        catch (IOException exception)
        {
            errors.Add($"Unable to read terminology {path}: {exception.Message}");
        }
        catch (UnauthorizedAccessException exception)
        {
            errors.Add($"Unable to read terminology {path}: {exception.Message}");
        }
    }

    private void ParseDocument(
        XDocument document,
        string path,
        ConfigurationManager manager,
        bool isDefine,
        IReadOnlyDictionary<string, string> systemProperties,
        string? standardOid = null)
    {
        var metadataVersions = document.Descendants().Where(Is("MetaDataVersion")).ToArray();
        if (metadataVersions.Length == 0)
        {
            errors.Add($"Configuration {path} does not contain MetaDataVersion.");
            return;
        }

        foreach (var metadata in metadataVersions)
        {
            if (!isDefine)
            {
                manager.RegisterMetadata(new ConfigurationMetadata(
                    metadata.Attributes().FirstOrDefault(attribute => attribute.Name.LocalName.Equals("StandardName", StringComparison.OrdinalIgnoreCase))?.Value.Trim(),
                    metadata.Attributes().FirstOrDefault(attribute => attribute.Name.LocalName.Equals("StandardVersion", StringComparison.OrdinalIgnoreCase))?.Value.Trim(),
                    metadata.Attributes().FirstOrDefault(attribute => attribute.Name.LocalName.Equals("Prefix", StringComparison.OrdinalIgnoreCase))?.Value.Trim()));
            }
            var documentProperties = CreateDocumentProperties(document, metadata, path, systemProperties);
            var itemElements = metadata.Descendants().Where(Is("ItemDef")).ToArray();
            var itemsByOid = IndexByOid(itemElements);
            foreach (var item in itemElements.Select(ReadItemDefinition)
                         .Where(x => x is not null)
                         .Cast<ItemDefinitionInfo>())
            {
                itemDefinitions[item.Oid] = itemDefinitions.TryGetValue(item.Oid, out var existing)
                    ? MergeItemDefinitions(existing, item)
                    : item;
            }

            ParseTerminologyReferences(metadata, path, documentProperties);
            if (isDefine || standardOid is null)
                ParseValueLists(metadata, itemsByOid, isDefine);
            ParseCodeLists(metadata, codeLists);
            BindCodeLists(itemsByOid, isDefine);
            if (!isDefine)
                ParseSupplements(metadata, manager);
            if (!isDefine) ParseRules(metadata, manager, documentProperties, path);
            ParseTemplates(metadata, itemDefinitions, manager, isDefine, documentProperties, path, standardOid);
        }
    }

    private void ParseSupplements(XElement metadata, ConfigurationManager manager)
    {
        foreach (var supplements in metadata.Descendants().Where(Is("DataSupplements")))
        {
            foreach (var element in supplements.Elements().Where(Is("DataSupplement")))
            {
                var source = Attribute(element, "Source");
                if (source.Length == 0)
                {
                    errors.Add("DataSupplement is missing Source.");
                    continue;
                }

                var prefix = Attribute(element, "Prefix");
                var keys = element.Elements().Where(Is("KeyVariable"))
                    .Select(x => Attribute(x, "Name"))
                    .Where(x => x.Length > 0)
                    .ToArray();
                var variables = new List<SupplementVariableDefinition>();
                foreach (var variable in element.Elements().Where(Is("Variable")))
                {
                    var name = Attribute(variable, "Name");
                    if (name.Length == 0)
                    {
                        errors.Add($"DataSupplement {source} contains a Variable without Name.");
                        continue;
                    }

                    var alias = Attribute(variable, "Alias");
                    var strategyText = Attribute(variable, "Strategy");
                    var strategy = string.IsNullOrWhiteSpace(strategyText)
                        ? SupplementMergeStrategy.Last
                        : Enum.TryParse<SupplementMergeStrategy>(strategyText, true, out var parsed)
                            ? parsed
                            : throw new ConfigurationException($"Unknown supplement merge strategy {strategyText}.");
                    variables.Add(new SupplementVariableDefinition(name, alias, strategy));
                }
                manager.DefineSupplement(new SupplementDefinition(source, prefix, keys, variables));
            }
        }
    }

    private void ParseRules(
        XElement metadata,
        ConfigurationManager manager,
        IReadOnlyDictionary<string, string> properties,
        string configurationPath)
    {
        foreach (var rulesSection in metadata.Descendants().Where(Is("ValidationRules")))
        {
            foreach (var element in rulesSection.Elements())
            {
                var id = Attribute(element, "ID");
                if (string.IsNullOrWhiteSpace(id))
                {
                    errors.Add("Validation rule is missing ID.");
                    continue;
                }

                if (manager.GetRule(id) is not null) continue;
                var rule = new RuleDefinition(id, element.Name.LocalName, ParseDiagnosticType(Attribute(element, "Type")));
                foreach (var attribute in element.Attributes())
                {
                    var name = attribute.Name.LocalName;
                    if (name.Equals("ID", StringComparison.OrdinalIgnoreCase)) continue;
                    rule.SetProperty(name, ReplaceConfigurationProperties(attribute.Value, properties, configurationPath));
                }

                var description = TextValue(element, "Description");
                if (!rule.HasProperty("Message") && !string.IsNullOrWhiteSpace(description)) rule.SetProperty("Message", description);

                foreach (var condition in element.Elements().Where(Is("Condition")))
                {
                    var domain = Attribute(condition, "ItemGroupDef");
                    var context = Attribute(condition, "Context");
                    var definition = new Definition(DefinitionTarget.Domain, string.IsNullOrWhiteSpace(domain) ? "*" : domain);
                    if (!string.IsNullOrWhiteSpace(context)) definition.SetProperty("Context", context);
                    foreach (var attribute in condition.Attributes())
                    {
                        var property = attribute.Name.LocalName;
                        if (property.Equals("ItemGroupDef", StringComparison.OrdinalIgnoreCase) ||
                            property.Equals("Context", StringComparison.OrdinalIgnoreCase) ||
                            property.Equals("Type", StringComparison.OrdinalIgnoreCase)) continue;
                        definition.SetProperty(property, attribute.Value.Trim());
                    }
                    var type = Attribute(condition, "Type");
                    if (!string.IsNullOrWhiteSpace(type)) definition.SetProperty("Type", type);
                    rule.Contexts.Add(definition);
                }

                manager.Store(rule);
            }
        }
    }

    private void ParseTemplates(
        XElement metadata,
        IReadOnlyDictionary<string, ItemDefinitionInfo> itemDefinitions,
        ConfigurationManager manager,
        bool isDefine,
        IReadOnlyDictionary<string, string> properties,
        string configurationPath,
        string? standardOid)
    {
        var metadataProperties = metadata.Descendants().Where(Is("Properties"))
            .SelectMany(x => x.Elements().Where(Is("Property")))
            .Select(x => (Name: Attribute(x, "Name"), Value: ReplaceConfigurationProperties(Attribute(x, "Value"), properties, configurationPath)))
            .Where(x => !string.IsNullOrWhiteSpace(x.Name))
            .ToArray();

        var prototypesByOid = new Dictionary<string, PrototypeCriteria>(StringComparer.OrdinalIgnoreCase);
        if (!isDefine)
        {
            foreach (var prototype in metadata.Descendants().Where(Is("Prototype")))
            {
                var oid = Attribute(prototype, "ItemGroupOID");
                if (oid.Length == 0) continue;
                var variables = Attribute(prototype, "KeyVariables")
                    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                var subclasses = Attribute(prototype, "SubClass")
                    .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                prototypesByOid[oid] = new PrototypeCriteria(Attribute(prototype, "DatasetName"), variables, subclasses);
            }
        }

        foreach (var itemGroup in metadata.Descendants().Where(Is("ItemGroupDef")))
        {
            var name = Attribute(itemGroup, "Name");
            if (string.IsNullOrWhiteSpace(name))
            {
                errors.Add("ItemGroupDef is missing Name.");
                continue;
            }

            var oid = Attribute(itemGroup, "OID");
            PrototypeCriteria? prototypeCriteria = null;
            var isPrototype = !isDefine && prototypesByOid.TryGetValue(oid, out prototypeCriteria);
            var existingTemplate = manager.GetConfiguration(name);
            if (!isDefine && !isPrototype && ShouldSkipItemGroup(name, existingTemplate?.StandardOid, standardOid))
                continue;

            var template = existingTemplate;
            if (template is null)
            {
                template = new Template(name);
                if (isPrototype) template.SetPrototypeCriteria(prototypeCriteria!);
                if (!isPrototype || isDefine) manager.Define(template);
            }
            else if (isPrototype)
            {
                template.SetPrototypeCriteria(prototypeCriteria!);
            }
            template.IsDefined |= isDefine;
            template.IsConfigured |= !isDefine;
            if (isDefine && !string.IsNullOrWhiteSpace(standardOid)) template.StandardOid = standardOid;
            foreach (var property in metadataProperties) template.SetProperty(property.Name, property.Value);
            foreach (var attribute in itemGroup.Attributes())
            {
                var property = attribute.Name.LocalName;
                if (property.Equals("OID", StringComparison.OrdinalIgnoreCase) || property.Equals("Name", StringComparison.OrdinalIgnoreCase)) continue;
                template.SetProperty(property, ReplaceConfigurationProperties(attribute.Value.Trim(), properties, configurationPath));
            }
            template.SetProperty("Name", name);
            template.SetProperty(isDefine ? "Define" : "Config", "Y");
            if (isDefine)
            {
                var standard = itemGroup.Attributes().FirstOrDefault(attribute => attribute.Name.LocalName.Equals("StandardOID", StringComparison.OrdinalIgnoreCase))?.Value.Trim();
                if (!string.IsNullOrWhiteSpace(standard)) template.StandardOid = standard;
                var classElement = itemGroup.Elements().FirstOrDefault(Is("Class"));
                if (classElement is not null)
                {
                    var className = Attribute(classElement, "Name");
                    if (className.Length > 0) template.SetProperty("Class", className);
                    foreach (var subclass in classElement.Descendants().Where(Is("SubClass")))
                    {
                        var subclassName = Attribute(subclass, "Name");
                        if (subclassName.Length > 0) template.AddSubclass(subclassName);
                    }
                }
            }

            var label = Attribute(itemGroup, "Label");
            if (string.IsNullOrWhiteSpace(label)) label = TextValue(itemGroup, "Description");
            if (!string.IsNullOrWhiteSpace(label))
            {
                template.SetProperty("Label", label);
                if (isDefine) template.SetProperty("Define.Label", label);
            }

            var keyVariables = new List<(int Sequence, string Name)>();
            foreach (var itemRef in itemGroup.Descendants().Where(Is("ItemRef")))
            {
                var itemOid = Attribute(itemRef, "ItemOID");
                if (string.IsNullOrWhiteSpace(itemOid) || !itemDefinitions.TryGetValue(itemOid, out var item))
                {
                    errors.Add($"ItemGroupDef {name} references unknown ItemDef {itemOid}.");
                    continue;
                }

                var variable = new Definition(DefinitionTarget.Variable, item.Name);
                foreach (var property in item.Properties) variable.SetProperty(property.Key, property.Value);
                foreach (var attribute in itemRef.Attributes())
                {
                    var property = attribute.Name.LocalName;
                    if (property.Equals("ItemOID", StringComparison.OrdinalIgnoreCase)) continue;
                    variable.SetProperty(property, attribute.Value);
                }
                variable.SetProperty("Present", "Y");
                variable.SetProperty(isDefine ? "Define" : "Config", "Y");
                if (valueListDependencies.TryGetValue(item.Oid, out var dependencies))
                    foreach (var dependency in dependencies.Where(dependency =>
                                 dependency.HasProperty(
                                     "ValueLevel.Define",
                                     isDefine ? "Y" : "N")))
                        variable.AddDependency(dependency);
                template.DefineVariable(variable);

                if (int.TryParse(Attribute(itemRef, "KeySequence"), out var sequence)) keyVariables.Add((sequence, item.Name));
            }

            var declaredKeys = Attribute(itemGroup, "DomainKeys");
            if (keyVariables.Count > 0) declaredKeys = string.Join(',', keyVariables.OrderBy(x => x.Sequence).Select(x => x.Name));
            if (!string.IsNullOrWhiteSpace(declaredKeys))
            {
                template.SetProperty("DomainKeys", declaredKeys);
                if (isDefine) template.SetProperty("Define.DomainKeys", declaredKeys);
            }

            if (isDefine)
            {
                manager.Define(template);
                continue;
            }

            foreach (var reference in itemGroup.Descendants().Where(Is("ValidationRuleRef")))
            {
                var ruleId = Attribute(reference, "RuleID");
                if (string.IsNullOrWhiteSpace(ruleId))
                {
                    errors.Add($"ItemGroupDef {name} contains a ValidationRuleRef without RuleID.");
                    continue;
                }
                var sourceRule = manager.GetRule(ruleId);
                if (sourceRule is null)
                {
                    errors.Add($"ItemGroupDef {name} references unknown rule {ruleId}.");
                    continue;
                }
                if (Attribute(reference, "Active").Equals("No", StringComparison.OrdinalIgnoreCase) ||
                    sourceRule.HasProperty("Active", "No")) continue;

                var rule = sourceRule.Copy();
                var target = Attribute(reference, "Target");
                var isFilter = target.Equals("Filter", StringComparison.OrdinalIgnoreCase) ||
                    sourceRule.HasProperty("Target", "Filter") ||
                    sourceRule.HasProperty("Filter", "true") ||
                    Attribute(reference, "Filter").Equals("true", StringComparison.OrdinalIgnoreCase) ||
                    Attribute(reference, "Filter").Equals("Yes", StringComparison.OrdinalIgnoreCase);
                var isMetadata = !isFilter &&
                    (target.Equals("Metadata", StringComparison.OrdinalIgnoreCase) ||
                     (!target.Equals("Metadata", StringComparison.OrdinalIgnoreCase) &&
                      rule.GetProperty("Target", "Data").Equals("Metadata", StringComparison.OrdinalIgnoreCase)));
                rule.SetProperty("Target", isMetadata ? "Metadata" : "Data");
                if (isFilter) rule.SetProperty("Filter", "true");
                rule.SetProperty("Domain", name);
                var context = Attribute(reference, "Context");
                if (!string.IsNullOrWhiteSpace(context)) rule.SetProperty("Context", context);
                AddRule(template, rule);
            }
            if (isPrototype)
            {
                manager.RegisterPrototype(standardOid, template);
                continue;
            }
            manager.Define(template);
            if (template.StandardOid is not null) processedItemGroups.Add(name);
        }
    }

    private bool ShouldSkipItemGroup(string name, string? actualStandardOid, string? expectedStandardOid)
    {
        if (actualStandardOid is null)
            return expectedStandardOid is not null;
        if (expectedStandardOid is null)
            return processedItemGroups.Contains(name);
        return !actualStandardOid.Equals(expectedStandardOid, StringComparison.OrdinalIgnoreCase);
    }

    private static void AddRule(Template template, RuleDefinition rule)
    {
        var duplicate = template.Rules.Any(existing =>
            existing.Id.Equals(rule.Id, StringComparison.OrdinalIgnoreCase) &&
            existing.GetProperty("Target", "Data").Equals(rule.GetProperty("Target", "Data"), StringComparison.OrdinalIgnoreCase));
        if (!duplicate) template.Rules.Add(rule);
    }

    private static ItemDefinitionInfo MergeItemDefinitions(ItemDefinitionInfo existing, ItemDefinitionInfo incoming)
    {
        var properties = new Dictionary<string, string>(existing.Properties, StringComparer.OrdinalIgnoreCase);
        foreach (var property in incoming.Properties) properties[property.Key] = property.Value;
        return new ItemDefinitionInfo(existing.Oid, incoming.Name, properties);
    }

    private static ItemDefinitionInfo? ReadItemDefinition(XElement element)
    {
        var oid = Attribute(element, "OID");
        var name = Attribute(element, "Name");
        if (string.IsNullOrWhiteSpace(oid) || string.IsNullOrWhiteSpace(name)) return null;

        var properties = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var attribute in element.Attributes())
        {
            var property = attribute.Name.LocalName;
            if (property.Equals("OID", StringComparison.OrdinalIgnoreCase) || property.Equals("Name", StringComparison.OrdinalIgnoreCase)) continue;
            properties[property] = attribute.Value.Trim();
        }
        var description = TextValue(element, "Description");
        if (!string.IsNullOrWhiteSpace(description)) properties["Label"] = description;
        if (properties.TryGetValue("DataType", out var dataType))
        {
            properties["Type"] = dataType;
            properties["Type.Basic"] = dataType.Equals("Integer", StringComparison.OrdinalIgnoreCase) || dataType.Equals("Float", StringComparison.OrdinalIgnoreCase) ? "Num" : "Char";
            properties["Type.Regex"] = dataType.ToUpperInvariant() switch
            {
                "INTEGER" => @"-?\d+",
                "FLOAT" => @"-?(?:\d+(?:\.\d+)?|\.\d+)",
                "DATE" => @"(?:-|\d{4})(?:-(?:-|(?:0[1-9]|1[0-2]))(?:-(?:-|(?:0[1-9]|[12]\d|3[01])))?)?",
                "TIME" => @"T?(?:-|(?:[01]\d|2[0-3]))(?::(?:-|[0-5]\d)(?::[0-5]\d(?:\.\d+)?(?:Z|[+-](?:[01]\d|2[0-3]):?[0-5]\d)?)?)?",
                "DATETIME" => @"(?:-|\d{4})(?:-(?:-|(?:0[1-9]|1[0-2]))(?:-(?:-|(?:0[1-9]|[12]\d|3[01]))(?:T(?:-|(?:[01]\d|2[0-3]))(?::(?:-|[0-5]\d)(?::[0-5]\d(?:\.\d+)?(?:Z|[+-](?:[01]\d|2[0-3]):?[0-5]\d)?)?)?)?)?",
                _ => ".*"
            };
        }
        return new ItemDefinitionInfo(oid, name, properties);
    }

    private void ParseTerminologyReferences(
        XElement metadata,
        string configurationPath,
        IReadOnlyDictionary<string, string> properties)
    {
        var baseDirectory = Path.GetDirectoryName(configurationPath) ?? Directory.GetCurrentDirectory();
        foreach (var reference in metadata.Descendants().Where(Is("TerminologyRef")))
        {
            var rawHref = reference.Attributes()
                .FirstOrDefault(x => x.Name.LocalName.Equals("href", StringComparison.OrdinalIgnoreCase))?
                .Value.Trim();
            if (string.IsNullOrWhiteSpace(rawHref)) continue;

            var href = ReplaceConfigurationProperties(rawHref, properties, configurationPath);
            if (href.Contains("%System.", StringComparison.OrdinalIgnoreCase))
                continue;

            var path = Path.IsPathRooted(href)
                ? href
                : Path.GetFullPath(Path.Combine(baseDirectory, href));
            ParseTerminologyFile(path, required: false);
        }
    }

    private static void ParseCodeLists(XElement metadata, Dictionary<string, CodeListInfo> targetCodeLists)
    {
        foreach (var element in metadata.Descendants().Where(Is("CodeList")))
        {
            var oid = StripNciCode(Attribute(element, "OID"));
            if (oid.Length == 0) continue;
            var name = Attribute(element, "Name");
            var type = Attribute(element, "DataType");
            var extensible = Attribute(element, "CodeListExtensible");
            if (string.IsNullOrWhiteSpace(extensible)) extensible = element.Attributes().FirstOrDefault(x => x.Name.LocalName.Equals("CodeListExtensible", StringComparison.OrdinalIgnoreCase))?.Value ?? "";
            var values = new List<(string Value, string? Decode)>();
            var codeItems = element.Elements().Where(x => Is("CodeListItem")(x) || Is("EnumeratedItem")(x));
            foreach (var item in codeItems)
            {
                var value = Attribute(item, "CodedValue");
                if (value.Length == 0) continue;
                var translations = item.Descendants().Where(Is("TranslatedText"))
                    .Select(x =>
                    {
                        var language = x.Attributes().FirstOrDefault(attribute => attribute.Name.LocalName.Equals("lang", StringComparison.OrdinalIgnoreCase))?.Value.Trim();
                        return (Language: language, Text: x.Value.Trim());
                    })
                    .Where(x => x.Text.Length > 0)
                    .ToArray();
                var decode = translations.FirstOrDefault(x => x.Language is "en" or "en-US" or "en-GB").Text;
                if (string.IsNullOrWhiteSpace(decode)) decode = translations.FirstOrDefault().Text;
                values.Add((value, string.IsNullOrWhiteSpace(decode) ? null : decode));
            }
            var external = element.Elements().Where(Is("ExternalCodeList")).ToArray();
            targetCodeLists[oid] = new CodeListInfo(oid, name, type, values, external.Length == 1 ? Attribute(external[0], "Dictionary") : null, external.Length == 1 ? Attribute(external[0], "Version") : null, extensible.Equals("yes", StringComparison.OrdinalIgnoreCase));
        }
    }

    private void BindCodeLists(IReadOnlyDictionary<string, XElement> itemsByOid, bool isDefine)
    {
        foreach (var item in itemDefinitions.Values)
        {
            var itemElement = itemsByOid.GetValueOrDefault(item.Oid);
            var codeListOid = itemElement?.Descendants().Where(Is("CodeListRef")).Select(x => Attribute(x, "CodeListOID")).FirstOrDefault();
            if (string.IsNullOrWhiteSpace(codeListOid)) continue;
            var normalizedCodeListOid = StripNciCode(codeListOid);
            CodeListInfo? codeList = null;
            CodeListInfo? terminologyCodeList = null;
            var usesTerminologyCodeList = terminologyCodeLists.TryGetValue(normalizedCodeListOid, out terminologyCodeList);
            if (usesTerminologyCodeList)
                codeList = terminologyCodeList;
            else if (!codeLists.TryGetValue(normalizedCodeListOid, out codeList))
                continue;
            if (codeList is null) continue;
            var properties = item.Properties as Dictionary<string, string>;
            if (properties is null) continue;
            if (usesTerminologyCodeList)
                properties.Remove("Define.WithCodeList");
            ApplyCodeListProperties(properties, codeList, usesTerminologyCodeList ? false : isDefine);
            foreach (var dependency in valueListDependencies.Values.SelectMany(items => items)
                         .Where(dependency =>
                             dependency.TargetName.Equals(item.Name, StringComparison.OrdinalIgnoreCase) &&
                             dependency.HasProperty("ValueLevel.Define", isDefine ? "Y" : "N")))
            {
                foreach (var property in properties)
                    dependency.SetProperty(property.Key, property.Value);
                if (usesTerminologyCodeList)
                {
                    dependency.RemoveProperty("Define.WithCodeList");
                    dependency.SetProperty("ValueLevel.Standardized", "Y");
                }
            }
        }
    }

    private static void ApplyCodeListProperties(Dictionary<string, string> properties, CodeListInfo codeList, bool isDefine)
    {
        var terminology = codeList.Values.Count == 0 && codeList.Dictionary is null
            ? null
            : codeList;
        if (terminology is null) return;
        var prefix = isDefine ? "Define." : "Config.";
        if (codeList.Values.Count > 0)
        {
            properties["CodeList"] = "Y";
            properties["CodeList.Name"] = codeList.Name;
            properties["CodeList.Values"] = string.Join(CodeListDelimiter, codeList.Values.Select(x => x.Value));
            properties["CodeList.Delimiter"] = CodeListDelimiter.ToString();
            properties["CodeList.PairDelimiter"] = CodeListPairDelimiter.ToString();
            properties["CodeList.Extensible"] = codeList.Extensible ? "Y" : "N";
            properties[prefix + "CodeList"] = "Y";
            properties[prefix + "CodeList.Name"] = codeList.Name;
            properties[prefix + "CodeList.Values"] = string.Join(CodeListDelimiter, codeList.Values.Select(x => x.Value));
            properties[prefix + "CodeList.Delimiter"] = CodeListDelimiter.ToString();
            properties[prefix + "CodeList.PairDelimiter"] = CodeListPairDelimiter.ToString();
            properties[prefix + "CodeList.Extensible"] = codeList.Extensible ? "Y" : "N";
            var paired = codeList.Values.Where(x => !string.IsNullOrWhiteSpace(x.Decode)).Select(x => x.Value + CodeListPairDelimiter + x.Decode).ToArray();
            if (paired.Length > 0)
            {
                properties["CodeList.PairedValues"] = string.Join(CodeListDelimiter, paired);
                properties[prefix + "CodeList.PairedValues"] = string.Join(CodeListDelimiter, paired);
            }
            if (isDefine) properties["Define.WithCodeList"] = "Y";
        }
        else if (codeList.Dictionary is not null)
        {
            properties["CodeList.External"] = "Y";
            properties["CodeList.Name"] = codeList.Name;
            properties["CodeList.Dictionary"] = codeList.Dictionary;
            properties["CodeList.Version"] = codeList.Version ?? "";
            properties[prefix + "CodeList.External"] = "Y";
            properties[prefix + "CodeList.Name"] = codeList.Name;
            properties[prefix + "CodeList.Dictionary"] = codeList.Dictionary;
            properties[prefix + "CodeList.Version"] = codeList.Version ?? "";
        }
    }

    private void ParseValueLists(XElement metadata, IReadOnlyDictionary<string, XElement> itemsByOid, bool isDefine)
    {
        var clausesByOid = IndexByOid(metadata.Descendants().Where(Is("WhereClauseDef")));
        foreach (var valueList in metadata.Descendants().Where(Is("ValueListDef")))
        {
            var oid = Attribute(valueList, "OID");
            if (oid.Length == 0) continue;
            var clauses = new List<ValueListClauseInfo>();
            foreach (var itemRef in valueList.Descendants().Where(Is("ItemRef")))
            {
                var itemOid = Attribute(itemRef, "ItemOID");
                var whereOid = itemRef.Descendants().Where(Is("WhereClauseRef")).Select(x => Attribute(x, "WhereClauseOID")).FirstOrDefault();
                if (itemOid.Length == 0 || string.IsNullOrWhiteSpace(whereOid)) continue;
                var where = clausesByOid.GetValueOrDefault(whereOid);
                if (where is null) continue;
                var checks = new List<ValueListCheckInfo>();
                foreach (var check in where.Descendants().Where(Is("RangeCheck")))
                {
                    var comparator = Attribute(check, "Comparator").Trim().ToLowerInvariant();
                    var checkItemOid = Attribute(check, "ItemOID");
                    var values = check.Descendants().Where(Is("CheckValue")).Select(x => x.Value.Trim()).Where(x => x.Length > 0).Distinct(StringComparer.Ordinal).ToArray();
                    if (checkItemOid.Length == 0) continue;
                    if (comparator is not ("lt" or "le" or "gt" or "ge" or "eq" or "ne" or "in" or "notin" or "is null" or "is not null")) continue;
                    if (values.Length == 0 && comparator is not ("is null" or "is not null")) continue;
                    if (values.Length > 1 && comparator is not ("in" or "notin")) continue;
                    if (values.Length > 0 && comparator is "is null" or "is not null") continue;
                    checks.Add(new ValueListCheckInfo(checkItemOid, comparator, values));
                }
                if (checks.Count > 0) clauses.Add(new ValueListClauseInfo(itemOid, Attribute(itemRef, "Mandatory").Equals("yes", StringComparison.OrdinalIgnoreCase), checks));
            }
            if (clauses.Count > 0) valueLists[oid] = new ValueListInfo(oid, clauses);
        }

        foreach (var item in itemDefinitions.Values)
        {
            var itemElement = itemsByOid.GetValueOrDefault(item.Oid);
            var valueListOid = itemElement?.Descendants().Where(Is("ValueListRef")).Select(x => Attribute(x, "ValueListOID")).FirstOrDefault();
            if (string.IsNullOrWhiteSpace(valueListOid) || !valueLists.TryGetValue(valueListOid, out var valueList)) continue;
            if (item.Properties is not Dictionary<string, string> properties) continue;
            var dependencies = new List<Definition>();
            foreach (var clause in valueList.Clauses)
            {
                if (!itemDefinitions.TryGetValue(clause.ItemOid, out var target)) continue;
                var expressionParts = new List<string>();
                foreach (var check in clause.Checks)
                {
                    if (!itemDefinitions.TryGetValue(check.ItemOid, out var checkItem)) continue;
                    var expression = BuildValueListExpression(checkItem.Name, check.Comparator, check.Values);
                    if (expression.Length > 0) expressionParts.Add(expression);
                }
                if (expressionParts.Count == 0) continue;
                var dependency = new Definition(DefinitionTarget.Variable, target.Name);
                foreach (var property in target.Properties)
                    dependency.SetProperty(property.Key, property.Value);
                dependency
                    .WithProperty("Prefix", "")
                    .WithProperty("Expression", string.Join(" @and ", expressionParts))
                    .WithProperty("Variable", target.Name)
                    .WithProperty("Mandatory", clause.Mandatory ? "Y" : "N")
                    .WithProperty("@Clause", "Y")
                    .WithProperty("ValueLevel.Define", isDefine ? "Y" : "N");
                dependencies.Add(dependency);
            }
            if (dependencies.Count > 0) valueListDependencies[item.Oid] = dependencies;
        }
    }

    private static string BuildValueListExpression(string variable, string comparator, IReadOnlyList<string> values)
    {
        var op = comparator switch { "ne" or "notin" or "is not null" => "!=", "lt" or "le" or "gt" or "ge" => "@" + comparator, _ => "==" };
        if (comparator is "is null" or "is not null") return $"{variable} {op} ''";
        var joiner = comparator is "notin" ? " @and " : " @or ";
        var expressions = values.Select(x => $"{variable} {op} '{x.Replace("'", "\\'", StringComparison.Ordinal)}'").ToArray();
        return expressions.Length == 1 ? expressions[0] : "(" + string.Join(joiner, expressions) + ")";
    }

    private static string StripNciCode(string value)
    {
        var parts = value.Split('.', 3);
        return parts.Length == 3 && parts[0].Equals("CL", StringComparison.Ordinal) && parts[1].StartsWith('C') && parts[1][1..].All(char.IsDigit) && parts[2].Length > 0 ? parts[0] + "." + parts[2] : value;
    }

    private static Dictionary<string, string> CreateDocumentProperties(
        XDocument document,
        XElement metadata,
        string configurationPath,
        IReadOnlyDictionary<string, string> systemProperties)
    {
        var properties = new Dictionary<string, string>(systemProperties, StringComparer.OrdinalIgnoreCase);
        var language = document.Root?.Attributes().FirstOrDefault(attribute =>
            attribute.Name.NamespaceName.Equals("http://www.w3.org/XML/1998/namespace", StringComparison.Ordinal) &&
            attribute.Name.LocalName.Equals("lang", StringComparison.OrdinalIgnoreCase))?.Value;
        if (!string.IsNullOrWhiteSpace(language)) properties["ConfigLanguage"] = language.Trim();

        foreach (var property in metadata.Descendants().Where(Is("Properties"))
                     .SelectMany(element => element.Elements().Where(Is("Property"))))
        {
            var name = Attribute(property, "Name");
            if (name.Length > 0) properties[name] = Attribute(property, "Value");
        }

        properties["ConfigDirectory"] = Path.GetDirectoryName(Path.GetFullPath(configurationPath)) ?? Directory.GetCurrentDirectory();
        return properties;
    }

    private static string ReplaceConfigurationProperties(
        string value,
        IReadOnlyDictionary<string, string> properties,
        string configurationPath)
    {
        var replacer = new PropertyReplacer("System", key =>
        {
            if (key.Equals("ConfigDirectory", StringComparison.OrdinalIgnoreCase))
                return Path.GetDirectoryName(Path.GetFullPath(configurationPath)) ?? Directory.GetCurrentDirectory();
            return properties.GetValueOrDefault(key);
        });
        return replacer.Replace(value);
    }

    private sealed record CodeListInfo(string Oid, string Name, string Type, IReadOnlyList<(string Value, string? Decode)> Values, string? Dictionary, string? Version, bool Extensible);
    private sealed record ValueListInfo(string Oid, IReadOnlyList<ValueListClauseInfo> Clauses);
    private sealed record ValueListClauseInfo(string ItemOid, bool Mandatory, IReadOnlyList<ValueListCheckInfo> Checks);
    private sealed record ValueListCheckInfo(string ItemOid, string Comparator, IReadOnlyList<string> Values);

    private static DiagnosticType ParseDiagnosticType(string value) => value.Trim().ToUpperInvariant() switch
    {
        "WARNING" or "WARN" or "MEDIUM" => DiagnosticType.Warning,
        "NOTICE" or "LOW" => DiagnosticType.Notice,
        "INFO" or "INFORMATION" => DiagnosticType.Info,
        "REJECT" => DiagnosticType.Reject,
        "ERROR" or "HIGH" or "" => DiagnosticType.Error,
        _ => DiagnosticType.Error
    };

    // Keep the first match as before, without rescanning the IG for each referenced OID.
    private static Dictionary<string, XElement> IndexByOid(IEnumerable<XElement> elements)
    {
        var byOid = new Dictionary<string, XElement>(StringComparer.OrdinalIgnoreCase);
        foreach (var element in elements)
            byOid.TryAdd(Attribute(element, "OID"), element);
        return byOid;
    }

    private static string Attribute(XElement element, string name) =>
        element.Attributes().FirstOrDefault(attribute => attribute.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase))?.Value.Trim() ?? "";

    private static string TextValue(XElement element, string localName)
    {
        var container = element.Elements().FirstOrDefault(Is(localName));
        if (container is null) return "";
        var translated = container.Descendants().FirstOrDefault(Is("TranslatedText"));
        return (translated ?? container).Value.Trim();
    }

    private static Func<XElement, bool> Is(string localName) => element => element.Name.LocalName.Equals(localName, StringComparison.OrdinalIgnoreCase);

    private sealed record ItemDefinitionInfo(string Oid, string Name, IReadOnlyDictionary<string, string> Properties);
}
