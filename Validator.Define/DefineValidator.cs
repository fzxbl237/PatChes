using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using System.Xml.Schema;

namespace Validator.Define;

public sealed class DefineValidator : IDefineValidator
{
    private static readonly XNamespace Odm = "http://www.cdisc.org/ns/odm/v1.3";
    private static readonly XNamespace Def = "http://www.cdisc.org/ns/def/v2.1";
    private static readonly XNamespace XLink = "http://www.w3.org/1999/xlink";
    private static readonly HashSet<string> ItemDataTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "text", "integer", "float", "datetime", "date", "time", "partialDate", "partialTime",
        "partialDatetime", "incompleteDatetime", "durationDatetime", "intervalDatetime"
    };
    private static readonly HashSet<string> CodeListDataTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "text", "integer", "float"
    };
    private static readonly HashSet<string> OriginTypes = new(StringComparer.Ordinal)
    {
        "Collected", "Derived", "Assigned", "Protocol", "Predecessor", "Not Available"
    };
    private static readonly Regex MeddraCodingVariable = new(
        "^(AE|MH)(LLT|LLTCD|DECOD|PTCD|HLT|HLTCD|HLGT|HLGTCD|BODSYS|BDSYCD|SOC|SOCCD)$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex SasNamePattern = new("^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.Compiled);
    private static readonly Regex MeddraVersionPattern = new(@"^[0-9]*\.[01]$", RegexOptions.Compiled);
    private static readonly Regex PredecessorPattern = new(
        @"^[A-Za-z_][A-Za-z0-9_]*\.[A-Za-z_][A-Za-z0-9_]*(?:\s+\[.+\])?$",
        RegexOptions.Compiled);
    private static readonly Regex IntegerValuePattern = new(@"^-?\d+$", RegexOptions.Compiled);
    private static readonly Regex FloatValuePattern = new(@"^-?(?:\d*\.)?\d+$", RegexOptions.Compiled);
    private static readonly HashSet<string> SdtmClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "EVENTS", "FINDINGS", "FINDINGS ABOUT", "INTERVENTIONS",
        "RELATIONSHIP", "SPECIAL PURPOSE", "STUDY REFERENCE", "TRIAL DESIGN"
    };
    private static readonly HashSet<string> AdamClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "SUBJECT LEVEL ANALYSIS DATASET", "BASIC DATA STRUCTURE", "OCCURRENCE DATA STRUCTURE",
        "ADAM OTHER", "DEVICE LEVEL ANALYSIS DATASET",
        "MEDICAL DEVICE BASIC DATA STRUCTURE", "MEDICAL DEVICE OCCURRENCE DATA STRUCTURE"
    };
    private static readonly HashSet<string> SplitClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "FINDINGS", "FINDINGS ABOUT", "EVENTS", "INTERVENTIONS"
    };
    private static readonly HashSet<string> StandardStatuses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Final", "Draft"
    };
    private static readonly HashSet<string> OdmOnlyElements = new(StringComparer.Ordinal)
    {
        "ClinicalData", "AdminData", "ReferenceData", "Association", "Presentation",
        "StudyEventGroupDef", "StudyEventDef", "FormDef", "ItemGroupData", "SignatureDef"
    };
    private static readonly HashSet<string> OdmOnlyAttributes = new(StringComparer.Ordinal)
    {
        "Granularity", "PriorFileOID", "Archival", "DatasetName"
    };
    private static readonly HashSet<string> DateTimeDataTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "datetime", "date", "time", "partialDate", "partialTime",
        "partialDatetime", "incompleteDatetime", "durationDatetime", "intervalDatetime"
    };
    private static readonly Regex SasFormatPattern = new(@"^[A-Za-z_$][A-Za-z0-9_.]*$", RegexOptions.Compiled);
    private static readonly HashSet<string> VisitnumIgnoredDatasets = new(StringComparer.OrdinalIgnoreCase)
    {
        "TV", "SV"
    };

    public DefineValidationResult Validate(string xml, DefineValidationOptions options)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(xml);
        ArgumentNullException.ThrowIfNull(options);

        var diagnostics = new List<DefineDiagnostic>();
        ValidateXmlDeclaration(xml, diagnostics);
        ValidateSchema(xml, options, diagnostics);

        XDocument document;
        try
        {
            document = XDocument.Parse(xml, LoadOptions.SetLineInfo | LoadOptions.PreserveWhitespace);
        }
        catch (XmlException exception)
        {
            Add(diagnostics, "OD0001", "XML", "XML is not well-formed: " + exception.Message);
            return new DefineValidationResult(Distinct(diagnostics));
        }

        ValidateDocument(document, options, diagnostics);
        return new DefineValidationResult(Distinct(diagnostics));
    }

    private static void ValidateXmlDeclaration(string xml, ICollection<DefineDiagnostic> diagnostics)
    {
        if (!xml.TrimStart().StartsWith("<?xml", StringComparison.OrdinalIgnoreCase))
            Add(diagnostics, "OD0010", "XML", "Missing XML declaration.");

        var declaration = Regex.Match(xml, "^\\s*<\\?xml\\s+version\\s*=\\s*['\\\"][^'\\\"]+['\\\"](?:\\s+encoding\\s*=\\s*['\\\"](?<encoding>[^'\\\"]+)['\\\"])?", RegexOptions.IgnoreCase);
        if (declaration.Success && declaration.Groups["encoding"].Success &&
            !new[] { "UTF-8", "UTF-16", "ISO-8859-1" }.Contains(declaration.Groups["encoding"].Value, StringComparer.OrdinalIgnoreCase))
        {
            Add(diagnostics, "OD0011", "XML", "Invalid XML encoding.");
        }
    }

    private static void ValidateSchema(string xml, DefineValidationOptions options, ICollection<DefineDiagnostic> diagnostics)
    {
        // XmlResolver is required so the XSD xs:include/xs:import references (e.g. the ODM
        // foundation schema that declares the ODM root element) are resolved. Without it the
        // schema set is incomplete and every document is reported as "ODM element is not declared".
        var schemas = new XmlSchemaSet { XmlResolver = new XmlUrlResolver() };
        schemas.Add(Odm.NamespaceName, options.OdmSchemaPath);
        schemas.Add(Odm.NamespaceName, options.DefineSchemaPath);
        schemas.Compile();

        var settings = new XmlReaderSettings
        {
            ValidationType = ValidationType.Schema,
            Schemas = schemas,
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null
        };
        settings.ValidationFlags |= XmlSchemaValidationFlags.ReportValidationWarnings;
        settings.ValidationEventHandler += (_, args) =>
        {
            var exception = args.Exception;
            var location = exception == null ? "XML" : $"Line {exception.LineNumber}, Position {exception.LinePosition}";
            var severity = args.Severity == XmlSeverityType.Warning ? DefineDiagnosticSeverity.Warning : DefineDiagnosticSeverity.Error;
            Add(diagnostics, ClassifySchemaMessage(args.Message), location, args.Message, severity);
        };

        try
        {
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
            using var reader = XmlReader.Create(stream, settings);
            while (reader.Read()) { }
        }
        catch (XmlException exception)
        {
            Add(diagnostics, "OD0001", $"Line {exception.LineNumber}, Position {exception.LinePosition}", exception.Message);
        }
        catch (XmlSchemaException exception)
        {
            Add(diagnostics, ClassifySchemaMessage(exception.Message), $"Line {exception.LineNumber}, Position {exception.LinePosition}", exception.Message);
        }
    }

    private static string ClassifySchemaMessage(string message)
    {
        if (string.IsNullOrWhiteSpace(message))
            return "DD0001";

        // "The required attribute 'X' is missing." -> missing required attribute
        if (message.StartsWith("The required attribute '", StringComparison.Ordinal))
            return "DD0003";

        // "The 'X' attribute is invalid - The value 'Y' is invalid according to its datatype 'Z' - ..."
        if (message.StartsWith("The '", StringComparison.Ordinal) && message.Contains(" attribute is invalid - ", StringComparison.Ordinal))
            return ClassifyInvalidAttributeValue(message);

        // "The 'X' attribute is not declared." -> attribute not allowed
        if (message.EndsWith(" attribute is not declared.", StringComparison.Ordinal))
            return "DD0004";

        // "... has invalid child element ... List of possible elements expected: ..." -> invalid content
        if (message.Contains(" has invalid child element ", StringComparison.Ordinal))
            return "DD0007";

        if (message.Contains("'def:ExtendedValue'", StringComparison.Ordinal) &&
            (message.Contains("The value ''", StringComparison.Ordinal) || message.Contains("value ''", StringComparison.Ordinal)))
            return "DD0029";
        if (message.Contains("'def:ExtendedValue'", StringComparison.Ordinal))
            return "DD0030";
        if (message.Contains("enumeration '[Soft, Hard]'", StringComparison.Ordinal) ||
            message.Contains("'SoftHard'", StringComparison.Ordinal))
            return "DD0044";
        if (message.Contains("type 'sasName'", StringComparison.Ordinal) ||
            message.Contains("pattern '[A-Za-z_][A-Za-z0-9_]*'", StringComparison.Ordinal))
            return "DD0048";
        if (message.Contains("Attribute \"lang\" bound to namespace", StringComparison.Ordinal) ||
            (message.Contains("xml:lang", StringComparison.Ordinal) && message.Contains("Duplicate", StringComparison.Ordinal)))
            return "DD0062";
        if (message.Contains("'def:IsNonStandard'", StringComparison.Ordinal))
            return "DD0130";
        if (message.Contains("datetime", StringComparison.OrdinalIgnoreCase) &&
            message.Contains("is not valid", StringComparison.Ordinal))
            return "OD0017";
        if (message.Contains("sasFormat", StringComparison.Ordinal))
            return "OD0019";

        // Unrecognized schema message -> generic schema violation.
        return "DD0001";
    }

    private static string ClassifyInvalidAttributeValue(string message)
    {
        var dataType = ExtractDataType(message);
        if (dataType == null)
            return "DD0003";

        var localName = dataType[(dataType.LastIndexOf(':') + 1)..];
        return localName switch
        {
            "CLDataType" => "OD0076",
            "DataType" => "OD0075",
            "YesOrNo" => message.Contains("'Repeating'", StringComparison.Ordinal) ? "OD0072"
                : message.Contains("'IsReferenceData'", StringComparison.Ordinal) ? "OD0073"
                : message.Contains("'Mandatory'", StringComparison.Ordinal) ? "OD0074"
                : "DD0003",
            "YesOnly" => "DD0130",
            "sasName" => "DD0048",
            "sasFormat" => "OD0019",
            "SoftHard" => "DD0044",
            "datetime" or "dateTime" => "OD0017",
            "language" => "OD0021",
            "positiveInteger" or "integer" or "decimal" => message.Contains("'Length'", StringComparison.Ordinal) ? "OD0013" : "DD0003",
            _ => "DD0003"
        };
    }

    private static string? ExtractDataType(string message)
    {
        const string marker = " according to its datatype '";
        var start = message.IndexOf(marker, StringComparison.Ordinal);
        if (start < 0)
            return null;

        start += marker.Length;
        var end = message.IndexOf('\'', start);
        return end < 0 ? null : message[start..end];
    }

    private static void ValidateDocument(XDocument document, DefineValidationOptions options, ICollection<DefineDiagnostic> diagnostics)
    {
        var root = document.Root;
        if (root == null || root.Name != Odm + "ODM")
        {
            Add(diagnostics, "OD0012", "ODM", "Invalid root element; Define.xml must contain an ODM root element.");
            return;
        }

        ValidateNamespaces(root, diagnostics);
        ValidateRoot(root, diagnostics);
        ValidateDisallowedOdmContent(root, diagnostics);
        ValidateLongAttributes(root, diagnostics);
        ValidateTranslatedTextLanguages(root, diagnostics);

        var studies = root.Elements(Odm + "Study").ToList();
        DuplicateAttribute(studies, "OID", "OD0022", "Study", diagnostics);
        ValidateRequiredStructure(root, studies, diagnostics);

        var metadata = root.Descendants(Odm + "MetaDataVersion").ToList();
        DuplicateAttribute(metadata, "OID", "OD0027", "MetaDataVersion", diagnostics);
        foreach (var version in metadata)
            ValidateMetadataVersion(version, options, diagnostics);
    }

    private static void ValidateRequiredStructure(XElement root, IReadOnlyList<XElement> studies, ICollection<DefineDiagnostic> diagnostics)
    {
        if (studies.Count == 0)
        {
            Add(diagnostics, "DD00006", Location(root), "Missing required Study element.");
            return;
        }

        foreach (var study in studies)
        {
            var metadata = study.Elements(Odm + "MetaDataVersion").ToList();
            if (metadata.Count == 0)
                Add(diagnostics, "DD00006", Location(study), "Missing required MetaDataVersion element.");

            var globals = study.Element(Odm + "GlobalVariables");
            if (globals != null)
            {
                RequiredText(globals, Odm + "StudyName", "DD00006", diagnostics);
                RequiredText(globals, Odm + "StudyDescription", "DD00006", diagnostics);
                RequiredText(globals, Odm + "ProtocolName", "DD00006", diagnostics);
            }

            foreach (var version in metadata)
            {
                if (version.Element(Def + "Standards") == null)
                    Add(diagnostics, "DD00006", Location(version), "Missing required Standards element.");
                if (!version.Elements(Odm + "ItemDef").Any())
                    Add(diagnostics, "DD00006", Location(version), "Missing required ItemDef element.");
                var groups = version.Elements(Odm + "ItemGroupDef").ToList();
                if (groups.Count == 0)
                    Add(diagnostics, "DD00006", Location(version), "Missing required ItemGroupDef element.");
                foreach (var group in groups.Where(x => !EqualsValue(x.Attribute(Def + "HasNoData")?.Value, "Yes")))
                {
                    if (!group.Elements(Odm + "ItemRef").Any())
                        Add(diagnostics, "DD00006", Location(group), "Missing required ItemRef element.");
                }
            }
        }
    }

    private static void ValidateNamespaces(XElement root, ICollection<DefineDiagnostic> diagnostics)
    {
        if (root.GetDefaultNamespace() != Odm)
            Add(diagnostics, "DD0002", Location(root), "Missing or invalid ODM namespace reference.");
        if (root.GetNamespaceOfPrefix("def") != Def)
            Add(diagnostics, "DD0002", Location(root), "Missing or invalid Define-XML 2.1 namespace reference.");
        var requiresXLink = root.Descendants(Def + "DocumentRef").Any() || root.Descendants(Def + "leaf").Any();
        if (requiresXLink && root.GetNamespaceOfPrefix("xlink")?.NamespaceName != "http://www.w3.org/1999/xlink")
            Add(diagnostics, "DD0002", Location(root), "Missing or invalid XLink namespace reference.");
    }

    private static void ValidateTranslatedTextLanguages(XElement root, ICollection<DefineDiagnostic> diagnostics)
    {
        var validLanguages = CultureInfo.GetCultures(CultureTypes.NeutralCultures)
            .Select(x => x.TwoLetterISOLanguageName)
            .Where(x => !string.IsNullOrWhiteSpace(x) && x != "iv")
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var translatedText in root.Descendants(Odm + "TranslatedText"))
        {
            var language = translatedText.Attribute(XNamespace.Xml + "lang")?.Value;
            if (!string.IsNullOrWhiteSpace(language) && !validLanguages.Contains(language.Split('-')[0]))
                Add(diagnostics, "OD0021", Location(translatedText), $"Invalid Language value '{language}'.");
        }

        foreach (var parent in root.Descendants().Where(x => x.Elements(Odm + "TranslatedText").Count() > 1))
        {
            foreach (var duplicate in parent.Elements(Odm + "TranslatedText")
                         .Select(x => x.Attribute(XNamespace.Xml + "lang")?.Value ?? string.Empty)
                         .GroupBy(x => x, StringComparer.OrdinalIgnoreCase)
                         .Where(x => x.Count() > 1))
            {
                Add(diagnostics, "DD0062", Location(parent), $"Duplicate xml:lang '{duplicate.Key}'.");
            }
        }
    }

    private static void ValidateRoot(XElement root, ICollection<DefineDiagnostic> diagnostics)
    {
        Required(root, "ODMVersion", "DD0003", diagnostics);
        Required(root, "FileType", "DD0003", diagnostics);
        Required(root, "FileOID", "DD0003", diagnostics);
        Required(root, "CreationDateTime", "DD0003", diagnostics);
        if (!EqualsValue(root.Attribute("FileType")?.Value, "Snapshot"))
            Add(diagnostics, "DD0019", Location(root), "Invalid FileType value; it must be Snapshot.");
    }

    private static void ValidateMetadataVersion(XElement metadata, DefineValidationOptions options, ICollection<DefineDiagnostic> diagnostics)
    {
        var defineVersion = metadata.Attribute(Def + "DefineVersion")?.Value;
        if (string.IsNullOrWhiteSpace(defineVersion) || !Regex.IsMatch(defineVersion, @"^2\.1\.\d+$"))
            Add(diagnostics, "DD0020", Location(metadata), "Invalid def:DefineVersion value; Define-XML 2.1 requires 2.1.n.");

        var standards = metadata.Elements(Def + "Standards").Elements(Def + "Standard").ToList();
        ValidateStandards(metadata, standards, diagnostics);

        var itemGroups = metadata.Elements(Odm + "ItemGroupDef").ToList();
        var items = metadata.Elements(Odm + "ItemDef").ToList();
        var codeLists = metadata.Elements(Odm + "CodeList").ToList();
        var methods = metadata.Elements(Odm + "MethodDef").ToList();
        var valueLists = metadata.Elements(Def + "ValueListDef").ToList();
        var leaves = metadata.Descendants(Def + "leaf").ToList();
        var documentLeaves = metadata.Elements(Def + "leaf").ToList();

        DuplicateAttribute(itemGroups, "OID", "OD0030", "ItemGroupDef", diagnostics);
        DuplicateAttribute(items, "OID", "OD0031", "ItemDef", diagnostics);
        DuplicateAttribute(codeLists, "OID", "OD0032", "CodeList", diagnostics);
        DuplicateAttribute(methods, "OID", "DD0013", "MethodDef", diagnostics);
        DuplicateAttribute(valueLists, "OID", "DD0014", "ValueListDef", diagnostics);
        DuplicateAttribute(leaves, "ID", "DD0012", "def:leaf", diagnostics);

        var itemOids = Oids(items);
        var codeListOids = Oids(codeLists);
        var methodOids = Oids(methods);
        var valueListOids = Oids(valueLists);
        var leafIds = leaves.Select(x => x.Attribute("ID")?.Value).OfType<string>().Where(x => !string.IsNullOrWhiteSpace(x)).ToHashSet(StringComparer.Ordinal);

        var methodReferencesByItemOid = metadata.Descendants(Odm + "ItemRef")
            .Where(x => !string.IsNullOrWhiteSpace(x.Attribute("ItemOID")?.Value))
            .GroupBy(x => x.Attribute("ItemOID")!.Value, StringComparer.Ordinal)
            .ToDictionary(x => x.Key, x => (IReadOnlyList<XElement>)x.ToList(), StringComparer.Ordinal);

        foreach (var group in itemGroups)
            ValidateItemGroup(group, itemOids, methodOids, leafIds, diagnostics);
        ValidateDuplicateSasDatasetNames(itemGroups, diagnostics);
        foreach (var item in items)
            ValidateItem(item, metadata, codeListOids, valueListOids, leafIds, methodReferencesByItemOid, diagnostics);
        ValidateValueLevelOriginConsistency(items, metadata, diagnostics);
        foreach (var valueList in valueLists)
            ValidateValueList(valueList, itemOids, methodOids, diagnostics);
        foreach (var codeList in codeLists)
            ValidateCodeList(codeList, options, diagnostics);
        ValidateDuplicateCodeListNames(codeLists, diagnostics);
        foreach (var method in methods)
            ValidateDocumentReferences(method, leafIds, diagnostics);
        foreach (var comment in metadata.Elements(Def + "CommentDef"))
            ValidateDocumentReferences(comment, leafIds, diagnostics);

        ValidateUnreferencedObjects(metadata, items, codeLists, methods, valueLists, documentLeaves, diagnostics);
        ValidateAnnotatedCrfDocumentName(metadata, documentLeaves, diagnostics);
        ValidateMeddraDictionary(metadata, itemGroups, items, codeLists, diagnostics);
        ValidateStandardLabels(metadata, itemGroups, items, options, diagnostics);
        ValidateComments(metadata, diagnostics);
        ValidateMethods(methods, diagnostics);
        ValidateDatasetRules(metadata, itemGroups, items, valueLists, diagnostics);
        ValidateSubclass(itemGroups, options, diagnostics);
        ValidateOriginVariableRules(metadata, itemGroups, items, diagnostics);
        ValidateCodeListRules(metadata, itemGroups, items, codeLists, diagnostics);
        ValidateValueLevelRules(metadata, itemGroups, items, valueLists, codeLists, diagnostics);
        ValidateStandardUsage(metadata, itemGroups, codeLists, standards, diagnostics);
    }

    private static void ValidateDisallowedOdmContent(XElement root, ICollection<DefineDiagnostic> diagnostics)
    {
        foreach (var element in root.Descendants().Where(x => x.Name.Namespace == Odm && OdmOnlyElements.Contains(x.Name.LocalName)))
            Add(diagnostics, "DD0011", Location(element), $"ODM element '{element.Name.LocalName}' is not allowed in Define-XML.");

        foreach (var element in root.DescendantsAndSelf())
        {
            foreach (var attribute in element.Attributes())
            {
                if (attribute.IsNamespaceDeclaration || attribute.Name.Namespace == XNamespace.Xmlns || attribute.Name.Namespace == XNamespace.Xml)
                    continue;
                if (attribute.Name.Namespace == Odm && OdmOnlyAttributes.Contains(attribute.Name.LocalName))
                    Add(diagnostics, "DD0010", Location(attribute), $"ODM attribute '{attribute.Name.LocalName}' is not allowed on '{element.Name.LocalName}'.");
            }
        }
    }

    private static void ValidateLongAttributes(XElement root, ICollection<DefineDiagnostic> diagnostics)
    {
        foreach (var attribute in root.DescendantsAndSelf().Attributes().Where(x => x.Value.Length > 1000))
            Add(diagnostics, "DD0086", Location(attribute), $"Attribute '{attribute.Name.LocalName}' exceeds the maximum length of 1000 characters.");
    }

    private static void ValidateDatasetRules(XElement metadata, IReadOnlyList<XElement> itemGroups, IReadOnlyList<XElement> items, IReadOnlyList<XElement> valueLists, ICollection<DefineDiagnostic> diagnostics)
    {
        var standards = metadata.Elements(Def + "Standards").Elements(Def + "Standard").ToList();
        var standardOids = standards.Select(x => x.Attribute("OID")?.Value).Where(x => !string.IsNullOrWhiteSpace(x)).ToHashSet(StringComparer.Ordinal);
        var groupsByName = itemGroups.Where(x => !string.IsNullOrWhiteSpace(x.Attribute("Name")?.Value))
            .GroupBy(x => x.Attribute("Name")!.Value, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(x => x.Key, x => x.First(), StringComparer.OrdinalIgnoreCase);

        foreach (var group in itemGroups)
        {
            var name = group.Attribute("Name")?.Value;
            var domain = group.Attribute("Domain")?.Value;
            var sasName = group.Attribute("SASDatasetName")?.Value;
            var isNonStandard = EqualsValue(group.Attribute(Def + "IsNonStandard")?.Value, "Yes");
            var standardOid = group.Attribute(Def + "StandardOID")?.Value;

            if (!isNonStandard && !string.IsNullOrWhiteSpace(domain) && !IsSdtmOrSend(group) && !IsAdamDefine(metadata))
                Add(diagnostics, "DD0046", Location(group), $"Domain '{domain}' is not allowed for non-CDISC dataset '{name}'.");

            if (!string.IsNullOrWhiteSpace(name) && name.StartsWith("SUPP", StringComparison.OrdinalIgnoreCase) &&
                IsCdiscGroup(group) && !HasValidSupplementalValueLevelMetadata(group, items, valueLists, metadata))
            {
                Add(diagnostics, "DD0038", Location(group), $"Supplemental dataset '{name}' has invalid or missing Value Level metadata.");
            }

            var isSplit = !string.IsNullOrWhiteSpace(name) && IsSplitDataset(name, domain);
            if (isSplit)
            {
                var alias = group.Elements(Odm + "Alias").FirstOrDefault();
                if (alias == null)
                {
                    if (!IsAdamDefine(metadata))
                        Add(diagnostics, "DD0063", Location(group), $"Split dataset '{name}' is missing Alias.");
                }
                else if (!EqualsValue(alias.Attribute("Context")?.Value, "DomainDescription"))
                {
                    Add(diagnostics, "DD0064", Location(alias), $"Split dataset '{name}' has invalid Alias Context '{alias.Attribute("Context")?.Value}'.");
                }

                var fullName = name!.StartsWith("SUPP", StringComparison.OrdinalIgnoreCase) && name.Length >= 6 ? name[..6] : name[..Math.Min(2, name.Length)];
                if (!string.Equals(fullName, name, StringComparison.OrdinalIgnoreCase) && groupsByName.ContainsKey(fullName))
                    Add(diagnostics, "DD0115", Location(group), $"Split dataset '{name}' cannot be used together with full dataset '{fullName}'.");
            }

            if (!isNonStandard && string.IsNullOrWhiteSpace(standardOid))
                Add(diagnostics, "DD0121", Location(group), $"StandardOID is required for standard dataset '{name}'.");
            if (isNonStandard && !string.IsNullOrWhiteSpace(standardOid))
                Add(diagnostics, "DD0120", Location(group), $"Non-standard dataset '{name}' must not specify StandardOID.");
            if (!string.IsNullOrWhiteSpace(standardOid) && !standardOids.Contains(standardOid))
                Add(diagnostics, "DD0122", Location(group), $"Dataset '{name}' references missing StandardOID '{standardOid}'.");

            if (!isNonStandard && IsSdtmOrSend(group) && isSplit &&
                !string.IsNullOrWhiteSpace(sasName) && !string.IsNullOrWhiteSpace(domain) &&
                !string.Equals(GetSasDomain(sasName), domain, StringComparison.Ordinal) &&
                !sasName.StartsWith(domain, StringComparison.Ordinal))
            {
                Add(diagnostics, "DD0050", Location(group), $"SASDatasetName '{sasName}' does not match Domain '{domain}' for split dataset '{name}'.");
            }

            var standard = standards.FirstOrDefault(x => string.Equals(x.Attribute("OID")?.Value, standardOid, StringComparison.Ordinal));
            if (!isNonStandard && standard != null)
            {
                var purpose = group.Attribute("Purpose")?.Value;
                if (!string.IsNullOrWhiteSpace(purpose))
                {
                    var standardName = standard.Attribute("Name")?.Value;
                    var expectedPurpose = standardName?.Contains("ADAM", StringComparison.OrdinalIgnoreCase) == true ? "Analysis" :
                        standardName?.Contains("SDTM", StringComparison.OrdinalIgnoreCase) == true || standardName?.Contains("SEND", StringComparison.OrdinalIgnoreCase) == true ? "Tabulation" :
                        null;
                    if (expectedPurpose != null && !EqualsValue(purpose, expectedPurpose))
                        Add(diagnostics, "DD0053", Location(group), $"Dataset '{name}' has Purpose '{purpose}', expected '{expectedPurpose}'.");
                }

                var className = group.Element(Def + "Class")?.Attribute("Name")?.Value;
                if (!string.IsNullOrWhiteSpace(className))
                {
                    var standardClasses = standard.Attribute("Name")?.Value?.Contains("ADAM", StringComparison.OrdinalIgnoreCase) == true ? AdamClasses :
                        standard.Attribute("Name")?.Value?.Contains("SDTM", StringComparison.OrdinalIgnoreCase) == true || standard.Attribute("Name")?.Value?.Contains("SEND", StringComparison.OrdinalIgnoreCase) == true ? SdtmClasses :
                        null;
                    if (standardClasses != null && !standardClasses.Contains(className))
                        Add(diagnostics, "DD0055", Location(group.Element(Def + "Class")!), $"Dataset '{name}' has invalid Class '{className}'.");
                    if (isSplit && standard.Attribute("Name")?.Value?.Contains("ADAM", StringComparison.OrdinalIgnoreCase) != true &&
                        !SplitClasses.Contains(className) && !name!.StartsWith("SUPP", StringComparison.OrdinalIgnoreCase))
                    {
                        Add(diagnostics, "DD0114", Location(group.Element(Def + "Class")!), $"Split dataset '{name}' has invalid Class '{className}'.");
                    }
                }
            }
        }
    }

    private static void ValidateSubclass(
        IReadOnlyList<XElement> itemGroups,
        DefineValidationOptions options,
        ICollection<DefineDiagnostic> diagnostics)
    {
        var terminology = options.DefineXmlTerminology;
        if (terminology == null || terminology.Count == 0)
            return;
        if (!terminology.TryGetValue("CL.CSCCLMAP", out var classToSubclass) || classToSubclass.Count == 0)
            return;

        foreach (var group in itemGroups)
        {
            var classElement = group.Element(Def + "Class");
            var className = classElement?.Attribute("Name")?.Value;
            if (string.IsNullOrWhiteSpace(className) ||
                !classToSubclass.TryGetValue(className, out var subclassCodeListOid) ||
                string.IsNullOrWhiteSpace(subclassCodeListOid) ||
                !terminology.TryGetValue(subclassCodeListOid, out var validSubclasses))
                continue;

            foreach (var subclass in classElement!.Elements(Def + "SubClass"))
            {
                var subclassName = subclass.Attribute("Name")?.Value;
                if (string.IsNullOrWhiteSpace(subclassName) || validSubclasses.ContainsKey(subclassName))
                    continue;

                Add(diagnostics, "DD0140", Location(subclass),
                    $"Invalid use of Subclass '{subclassName}' for Class '{className}'.");
            }
        }
    }

    private static void ValidateOriginVariableRules(XElement metadata, IReadOnlyList<XElement> itemGroups, IReadOnlyList<XElement> items, ICollection<DefineDiagnostic> diagnostics)
    {
        var usubjidOrigins = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var visitnumOrigins = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        string? commonUsubjidOrigin = null;
        string? commonVisitnumOrigin = null;

        foreach (var group in itemGroups)
        {
            var groupName = group.Attribute("Name")?.Value ?? string.Empty;
            var domain = group.Attribute("Domain")?.Value;
            var isSend = group.Attribute(Def + "StandardOID")?.Value?.Contains("SEND", StringComparison.OrdinalIgnoreCase) == true;
            foreach (var itemRef in group.Elements(Odm + "ItemRef"))
            {
                var oid = itemRef.Attribute("ItemOID")?.Value;
                var item = items.FirstOrDefault(x => string.Equals(x.Attribute("OID")?.Value, oid, StringComparison.Ordinal));
                if (item == null)
                    continue;
                var name = item.Attribute("Name")?.Value ?? string.Empty;
                var origin = item.Element(Def + "Origin")?.Attribute("Type")?.Value;
                if (string.IsNullOrWhiteSpace(origin))
                    continue;

                if (name.Equals("DOMAIN", StringComparison.OrdinalIgnoreCase) && !isSend && !EqualsValue(origin, "Assigned"))
                    Add(diagnostics, "DD0106", Location(item), $"DOMAIN must have Assigned Origin; actual Origin is '{origin}'.");
                else if (name.Equals("RDOMAIN", StringComparison.OrdinalIgnoreCase) && !isSend && !EqualsValue(origin, "Assigned"))
                    Add(diagnostics, "DD0107", Location(item), $"RDOMAIN must have Assigned Origin; actual Origin is '{origin}'.");
                else if (name.Equals("STUDYID", StringComparison.OrdinalIgnoreCase) && !IsAdamDefine(metadata) && !isSend && !EqualsValue(origin, "Protocol"))
                    Add(diagnostics, "DD0108", Location(item), $"STUDYID must have Protocol Origin; actual Origin is '{origin}'.");
                else if (name.Equals("USUBJID", StringComparison.OrdinalIgnoreCase) && !EqualsValue(domain, "RELREC"))
                {
                    usubjidOrigins[groupName] = origin;
                    commonUsubjidOrigin ??= origin;
                }
                else if (name.Equals("VISITNUM", StringComparison.OrdinalIgnoreCase) && !VisitnumIgnoredDatasets.Contains(groupName))
                {
                    visitnumOrigins[groupName] = origin;
                    commonVisitnumOrigin ??= origin;
                }

                var sourceName = name;
                if (name.EndsWith("STDY", StringComparison.OrdinalIgnoreCase) || name.EndsWith("ENDY", StringComparison.OrdinalIgnoreCase) ||
                    (!string.IsNullOrWhiteSpace(groupName) && name.Equals(groupName + "DY", StringComparison.OrdinalIgnoreCase)))
                {
                    if (!EqualsValue(origin, "Derived"))
                        Add(diagnostics, "DD0105", Location(item), $"Day variable '{name}' must have Derived Origin; actual Origin is '{origin}'.");
                }
            }
        }

        if (commonUsubjidOrigin != null)
            foreach (var pair in usubjidOrigins.Where(x => !EqualsValue(x.Value, commonUsubjidOrigin)))
                Add(diagnostics, "DD0109", Location(itemGroups.First(x => string.Equals(x.Attribute("Name")?.Value, pair.Key, StringComparison.OrdinalIgnoreCase))), $"USUBJID Origin '{pair.Value}' differs from the common Origin '{commonUsubjidOrigin}'.");
        if (commonVisitnumOrigin != null)
            foreach (var pair in visitnumOrigins.Where(x => !EqualsValue(x.Value, commonVisitnumOrigin)))
                Add(diagnostics, "DD0110", Location(itemGroups.First(x => string.Equals(x.Attribute("Name")?.Value, pair.Key, StringComparison.OrdinalIgnoreCase))), $"VISITNUM Origin '{pair.Value}' differs from the common Origin '{commonVisitnumOrigin}'.");
    }

    private static void ValidateCodeListRules(XElement metadata, IReadOnlyList<XElement> itemGroups, IReadOnlyList<XElement> items, IReadOnlyList<XElement> codeLists, ICollection<DefineDiagnostic> diagnostics)
    {
        var codeListsByOid = codeLists.Where(x => !string.IsNullOrWhiteSpace(x.Attribute("OID")?.Value))
            .ToDictionary(x => x.Attribute("OID")!.Value, x => x, StringComparer.Ordinal);
        var codeListTypes = codeListsByOid.ToDictionary(x => x.Key, x => x.Value.Attribute("DataType")?.Value, StringComparer.Ordinal);
        var allItems = items.Concat(metadata.Elements(Def + "ValueListDef").Elements(Odm + "ItemRef")
            .SelectMany(_ => Enumerable.Empty<XElement>())).ToList();

        foreach (var item in items.Concat(metadata.Elements(Def + "ValueListDef").Elements(Odm + "ItemRef")
                     .SelectMany(reference => items.Where(x => string.Equals(x.Attribute("OID")?.Value, reference.Attribute("ItemOID")?.Value, StringComparison.Ordinal))).Distinct()))
        {
            var codeListOid = item.Element(Odm + "CodeListRef")?.Attribute("CodeListOID")?.Value;
            if (!string.IsNullOrWhiteSpace(codeListOid) && codeListTypes.TryGetValue(codeListOid, out var codeListType) &&
                !string.IsNullOrWhiteSpace(codeListType) && !EqualsValue(codeListType, item.Attribute("DataType")?.Value))
                Add(diagnostics, "OD0080", Location(item), $"Variable DataType '{item.Attribute("DataType")?.Value}' does not match CodeList DataType '{codeListType}'.");

            var assignedValue = item.Attribute(Def + "AssignedValue")?.Value;
            if (!string.IsNullOrWhiteSpace(assignedValue) && !string.IsNullOrWhiteSpace(codeListOid))
            {
                if (!codeListsByOid.TryGetValue(codeListOid, out var codeList) ||
                    !codeList.Elements().Where(x => x.Name == Odm + "EnumeratedItem" || x.Name == Odm + "CodeListItem")
                        .Any(x => string.Equals(x.Attribute("CodedValue")?.Value, assignedValue, StringComparison.Ordinal)))
                    Add(diagnostics, "DD0147", Location(item), $"Assigned value '{assignedValue}' is not present in CodeList '{codeListOid}'.");
            }
        }
    }

    private static void ValidateValueLevelRules(XElement metadata, IReadOnlyList<XElement> itemGroups, IReadOnlyList<XElement> items, IReadOnlyList<XElement> valueLists, IReadOnlyList<XElement> codeLists, ICollection<DefineDiagnostic> diagnostics)
    {
        var itemsByOid = items.Where(x => !string.IsNullOrWhiteSpace(x.Attribute("OID")?.Value))
            .ToDictionary(x => x.Attribute("OID")!.Value, x => x, StringComparer.Ordinal);
        var codeListsByOid = codeLists.Where(x => !string.IsNullOrWhiteSpace(x.Attribute("OID")?.Value))
            .ToDictionary(x => x.Attribute("OID")!.Value, x => x, StringComparer.Ordinal);
        foreach (var valueList in valueLists)
        {
            var sourceReference = itemGroups.SelectMany(group => group.Elements(Odm + "ItemRef")
                    .Select(reference => (Group: group, Reference: reference)))
                .FirstOrDefault(x => string.Equals(x.Reference.Element(Def + "ValueListRef")?.Attribute("ValueListOID")?.Value,
                    valueList.Attribute("OID")?.Value, StringComparison.Ordinal));
            var sourceReferenceElement = sourceReference.Reference;
            var sourceOid = sourceReferenceElement?.Attribute("ItemOID")?.Value;
            var source = sourceOid != null && itemsByOid.TryGetValue(sourceOid, out var sourceItem) ? sourceItem : null;
            var sourceLength = ParsePositiveInt(source?.Attribute("Length")?.Value);
            var sourceType = source?.Attribute("DataType")?.Value;
            var sourceGroup = sourceReferenceElement == null ? null : sourceReference.Group;

            foreach (var itemRef in valueList.Elements(Odm + "ItemRef"))
            {
                if (!itemsByOid.TryGetValue(itemRef.Attribute("ItemOID")?.Value ?? string.Empty, out var item))
                    continue;
                var length = ParsePositiveInt(item.Attribute("Length")?.Value);
                if (sourceLength.HasValue && length.HasValue && length.Value > sourceLength.Value)
                    Add(diagnostics, "DD0123", Location(item), $"Value Level Length '{length}' exceeds source variable Length '{sourceLength}'.");

                ValidateAssignedValue(item, source, sourceType, codeListsByOid, diagnostics);
                ValidateWhereClauseCodeList(metadata, itemGroups, sourceGroup, item, source, codeListsByOid, diagnostics);
            }
        }

        foreach (var item in items.Where(x => !valueLists.Any(valueList => valueList.Elements(Odm + "ItemRef")
                     .Any(reference => string.Equals(reference.Attribute("ItemOID")?.Value, x.Attribute("OID")?.Value, StringComparison.Ordinal)))))
            ValidateAssignedValue(item, null, item.Attribute("DataType")?.Value, codeListsByOid, diagnostics);

        foreach (var group in itemGroups)
        {
            var standardOid = group.Attribute(Def + "StandardOID")?.Value;
            var standardName = metadata.Elements(Def + "Standards").Elements(Def + "Standard")
                .Where(x => string.Equals(x.Attribute("OID")?.Value, standardOid, StringComparison.Ordinal))
                .Select(x => x.Attribute("Name")?.Value)
                .FirstOrDefault();
            var isAdamGroup = standardName?.Contains("ADAM", StringComparison.OrdinalIgnoreCase) == true ||
                              standardOid?.Contains("ADAM", StringComparison.OrdinalIgnoreCase) == true;
            if (isAdamGroup)
                continue;

            foreach (var reference in group.Elements(Odm + "ItemRef"))
            {
                var item = itemsByOid.GetValueOrDefault(reference.Attribute("ItemOID")?.Value ?? string.Empty);
                var name = item?.Attribute("Name")?.Value;
                if (item != null && !string.IsNullOrWhiteSpace(name) &&
                    (name.EndsWith("DTC", StringComparison.OrdinalIgnoreCase) || name.EndsWith("DUR", StringComparison.OrdinalIgnoreCase)) &&
                    !reference.Elements(Def + "WhereClauseRef").Any() &&
                    !DateTimeDataTypes.Contains(item.Attribute("DataType")?.Value ?? string.Empty))
                {
                    Add(diagnostics, "DD0149", Location(item), $"Time variable '{name}' has invalid DataType '{item.Attribute("DataType")?.Value}'.");
                }
            }
        }
    }

    private static void ValidateAssignedValue(XElement item, XElement? source, string? sourceType, IReadOnlyDictionary<string, XElement> codeListsByOid, ICollection<DefineDiagnostic> diagnostics)
    {
        var assignedValue = item.Attribute(Def + "AssignedValue")?.Value;
        if (string.IsNullOrWhiteSpace(assignedValue))
            return;

        var length = ParsePositiveInt(item.Attribute("Length")?.Value) ?? ParsePositiveInt(source?.Attribute("Length")?.Value);
        if (length.HasValue && assignedValue.Length > length.Value)
            Add(diagnostics, "DD0146", Location(item), $"Assigned value '{assignedValue}' exceeds Length '{length}'.");

        var dataType = item.Attribute("DataType")?.Value ?? sourceType;
        if ((EqualsValue(dataType, "integer") && !IntegerValuePattern.IsMatch(assignedValue)) ||
            (EqualsValue(dataType, "float") && !FloatValuePattern.IsMatch(assignedValue)))
            Add(diagnostics, "DD0145", Location(item), $"Assigned value '{assignedValue}' does not match DataType '{dataType}'.");

        var codeListOids = new List<string>();
        var itemCodeListOid = item.Element(Odm + "CodeListRef")?.Attribute("CodeListOID")?.Value;
        if (!string.IsNullOrWhiteSpace(itemCodeListOid))
            codeListOids.Add(itemCodeListOid);
        var sourceCodeListOid = source?.Element(Odm + "CodeListRef")?.Attribute("CodeListOID")?.Value;
        if (!string.IsNullOrWhiteSpace(sourceCodeListOid) && !codeListOids.Contains(sourceCodeListOid, StringComparer.Ordinal))
            codeListOids.Add(sourceCodeListOid);

        foreach (var codeListOid in codeListOids)
        {
            if (!codeListsByOid.TryGetValue(codeListOid, out var codeList) ||
                !codeList.Elements().Where(x => x.Name == Odm + "EnumeratedItem" || x.Name == Odm + "CodeListItem")
                    .Any(x => string.Equals(x.Attribute("CodedValue")?.Value, assignedValue, StringComparison.Ordinal)))
                Add(diagnostics, "DD0147", Location(item), $"Assigned value '{assignedValue}' is not present in CodeList '{codeListOid}'.");
        }
    }

    private static void ValidateWhereClauseCodeList(XElement metadata, IReadOnlyList<XElement> itemGroups, XElement? group, XElement valueItem, XElement? source, IReadOnlyDictionary<string, XElement> codeListsByOid, ICollection<DefineDiagnostic> diagnostics)
    {
        if (group == null || IsCdiscGroup(group))
            return;
        foreach (var whereRef in valueItem.Elements(Def + "WhereClauseRef"))
        {
            var oid = whereRef.Attribute("WhereClauseOID")?.Value;
            var whereClause = metadata.Elements(Def + "WhereClauseDef").FirstOrDefault(x => string.Equals(x.Attribute("OID")?.Value, oid, StringComparison.Ordinal));
            if (whereClause == null)
                continue;
            foreach (var rangeCheck in whereClause.Elements(Odm + "RangeCheck").Where(x => EqualsValue(x.Attribute("Comparator")?.Value, "EQ") && x.Elements(Odm + "CheckValue").Count() == 1))
            {
                var itemOid = rangeCheck.Attribute(Def + "ItemOID")?.Value;
                var constrainedItem = itemGroups.SelectMany(x => x.Elements(Odm + "ItemRef"))
                    .Select(x => x.Attribute("ItemOID")?.Value)
                    .Where(x => x != null && string.Equals(x, itemOid, StringComparison.Ordinal))
                    .Select(x => metadata.Elements(Odm + "ItemDef").FirstOrDefault(item => string.Equals(item.Attribute("OID")?.Value, x, StringComparison.Ordinal)))
                    .FirstOrDefault();
                var codeListOid = constrainedItem?.Element(Odm + "CodeListRef")?.Attribute("CodeListOID")?.Value;
                if (string.IsNullOrWhiteSpace(codeListOid) || !codeListsByOid.TryGetValue(codeListOid, out var codeList))
                    continue;
                foreach (var checkValue in rangeCheck.Elements(Odm + "CheckValue"))
                {
                    var value = checkValue.Value;
                    if (!codeList.Elements().Where(x => x.Name == Odm + "EnumeratedItem" || x.Name == Odm + "CodeListItem")
                        .Any(x => string.Equals(x.Attribute("CodedValue")?.Value, value, StringComparison.Ordinal)))
                        Add(diagnostics, "DD0151", Location(valueItem), $"WhereClause value '{value}' is not present in CodeList '{codeListOid}'.");
                }
            }
        }
    }

    private static void ValidateStandardUsage(XElement metadata, IReadOnlyList<XElement> itemGroups, IReadOnlyList<XElement> codeLists, IReadOnlyCollection<XElement> standards, ICollection<DefineDiagnostic> diagnostics)
    {
        var standardOids = standards.Select(x => x.Attribute("OID")?.Value).Where(x => !string.IsNullOrWhiteSpace(x)).ToHashSet(StringComparer.Ordinal);
        foreach (var standard in standards)
        {
            var type = standard.Attribute("Type")?.Value;
            if (EqualsValue(type, "CT") && string.IsNullOrWhiteSpace(standard.Attribute("PublishingSet")?.Value))
                Add(diagnostics, "DD0119", Location(standard), "Controlled Terminology Standard is missing PublishingSet.");
        }

        foreach (var codeList in codeLists)
        {
            var standardOid = codeList.Attribute(Def + "StandardOID")?.Value;
            var isNonStandard = EqualsValue(codeList.Attribute(Def + "IsNonStandard")?.Value, "Yes");
            var oid = codeList.Attribute("OID")?.Value;
            if (!string.IsNullOrWhiteSpace(standardOid) && (!standardOids.Contains(standardOid) || !standards.Any(x => string.Equals(x.Attribute("OID")?.Value, standardOid, StringComparison.Ordinal) && EqualsValue(x.Attribute("Type")?.Value, "CT"))))
                Add(diagnostics, "DD0125", Location(codeList), $"CodeList '{oid}' references a missing or non-CT StandardOID '{standardOid}'.");
            if (isNonStandard && !string.IsNullOrWhiteSpace(standardOid))
                Add(diagnostics, "DD0126", Location(codeList), $"Non-standard CodeList '{oid}' must not specify StandardOID.");
            if (!isNonStandard && string.IsNullOrWhiteSpace(standardOid))
                Add(diagnostics, "DD0128", Location(codeList), $"CodeList '{oid}' is missing StandardOID.");
        }

        foreach (var group in itemGroups)
        {
            var oid = group.Attribute(Def + "StandardOID")?.Value;
            if (!EqualsValue(group.Attribute(Def + "IsNonStandard")?.Value, "Yes") && string.IsNullOrWhiteSpace(oid))
                Add(diagnostics, "DD0121", Location(group), $"Dataset '{group.Attribute("Name")?.Value}' is missing StandardOID.");
        }

        var referencedStandardOids = itemGroups
            .Concat(codeLists)
            .Select(x => x.Attribute(Def + "StandardOID")?.Value)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .ToHashSet(StringComparer.Ordinal);
        foreach (var standard in standards)
        {
            var oid = standard.Attribute("OID")?.Value;
            if (!string.IsNullOrWhiteSpace(oid) && !referencedStandardOids.Contains(oid))
                Add(diagnostics, "DD0139", Location(standard), $"Standard '{oid}' is not referenced by an ItemGroupDef or CodeList.");
        }
    }

    private static bool HasValidSupplementalValueLevelMetadata(
        XElement group,
        IReadOnlyList<XElement> items,
        IReadOnlyList<XElement> valueLists,
        XElement metadata)
    {
        var itemsByOid = items.Where(x => !string.IsNullOrWhiteSpace(x.Attribute("OID")?.Value))
            .ToDictionary(x => x.Attribute("OID")!.Value, x => x, StringComparer.Ordinal);
        var valueListsByOid = valueLists.Where(x => !string.IsNullOrWhiteSpace(x.Attribute("OID")?.Value))
            .ToDictionary(x => x.Attribute("OID")!.Value, x => x, StringComparer.Ordinal);
        var groupsByOid = metadata.Elements(Odm + "ItemGroupDef")
            .Where(x => !string.IsNullOrWhiteSpace(x.Attribute("OID")?.Value))
            .ToDictionary(x => x.Attribute("OID")!.Value, x => x, StringComparer.Ordinal);

        foreach (var sourceRef in group.Elements(Odm + "ItemRef"))
        {
            if (!itemsByOid.TryGetValue(sourceRef.Attribute("ItemOID")?.Value ?? string.Empty, out var sourceItem))
                continue;

            var valueListOid = sourceItem.Element(Def + "ValueListRef")?.Attribute("ValueListOID")?.Value;
            if (string.IsNullOrWhiteSpace(valueListOid) || !valueListsByOid.TryGetValue(valueListOid, out var valueList))
                continue;

            foreach (var valueRef in valueList.Elements(Odm + "ItemRef"))
            {
                if (!itemsByOid.TryGetValue(valueRef.Attribute("ItemOID")?.Value ?? string.Empty, out var valueItem))
                    continue;

                var valueName = valueItem.Attribute("Name")?.Value ?? string.Empty;
                if (valueName.Contains("QVAL", StringComparison.Ordinal))
                    return true;
                if (valueName.Contains("QNAM", StringComparison.Ordinal) &&
                    !string.IsNullOrWhiteSpace(valueRef.Attribute("KeySequence")?.Value))
                    return true;

                foreach (var whereRef in valueItem.Elements(Def + "WhereClauseRef"))
                {
                    var whereOid = whereRef.Attribute("WhereClauseOID")?.Value;
                    var whereClause = metadata.Elements(Def + "WhereClauseDef")
                        .FirstOrDefault(x => string.Equals(x.Attribute("OID")?.Value, whereOid, StringComparison.Ordinal));
                    var rangeChecks = whereClause?.Elements(Odm + "RangeCheck").ToList();
                    if (rangeChecks?.Count != 1 ||
                        !EqualsValue(rangeChecks[0].Attribute("Comparator")?.Value, "EQ") ||
                        rangeChecks[0].Elements(Odm + "CheckValue").Count() != 1)
                        continue;

                    var rangeCheck = rangeChecks[0];
                    var itemGroupOid = rangeCheck.Attribute("ItemGroupOID")?.Value;
                    var itemOid = rangeCheck.Attribute(Def + "ItemOID")?.Value;
                    if (string.IsNullOrWhiteSpace(itemGroupOid) || string.IsNullOrWhiteSpace(itemOid) ||
                        !groupsByOid.TryGetValue(itemGroupOid, out var rangeGroup))
                        continue;
                    var rangeItemRef = rangeGroup.Elements(Odm + "ItemRef")
                        .FirstOrDefault(x => string.Equals(x.Attribute("ItemOID")?.Value, itemOid, StringComparison.Ordinal));
                    if (rangeItemRef != null && itemsByOid.TryGetValue(itemOid, out var rangeItem) &&
                        (rangeItem.Attribute("Name")?.Value ?? string.Empty).Contains("QNAM", StringComparison.Ordinal))
                        return true;
                }
            }
        }

        return false;
    }

    private static int? ParsePositiveInt(string? value) => int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var result) && result > 0 ? result : null;

    private static void ValidateUnreferencedObjects(
        XElement metadata,
        IReadOnlyList<XElement> items,
        IReadOnlyList<XElement> codeLists,
        IReadOnlyList<XElement> methods,
        IReadOnlyList<XElement> valueLists,
        IReadOnlyList<XElement> leaves,
        ICollection<DefineDiagnostic> diagnostics)
    {
        var referencedItems = metadata.Descendants(Odm + "ItemRef")
            .Select(x => x.Attribute("ItemOID")?.Value)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .ToHashSet(StringComparer.Ordinal);
        foreach (var item in items.Where(x => !referencedItems.Contains(x.Attribute("OID")?.Value ?? string.Empty)))
            Add(diagnostics, "DD0067", Location(item), $"Variable '{item.Attribute("OID")?.Value}' is not referenced.");

        var referencedValueLists = metadata.Descendants(Def + "ValueListRef")
            .Select(x => x.Attribute("ValueListOID")?.Value)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .ToHashSet(StringComparer.Ordinal);
        foreach (var valueList in valueLists.Where(x => !referencedValueLists.Contains(x.Attribute("OID")?.Value ?? string.Empty)))
            Add(diagnostics, "DD0081", Location(valueList), $"Value Level metadata '{valueList.Attribute("OID")?.Value}' is not referenced.");

        var referencedCodeLists = metadata.Descendants(Odm + "CodeListRef")
            .Select(x => x.Attribute("CodeListOID")?.Value)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .ToHashSet(StringComparer.Ordinal);
        foreach (var codeList in codeLists.Where(x => !referencedCodeLists.Contains(x.Attribute("OID")?.Value ?? string.Empty)))
            Add(diagnostics, "DD0082", Location(codeList), $"Codelist '{codeList.Attribute("OID")?.Value}' is not referenced.");

        var referencedMethods = metadata.Descendants(Odm + "ItemRef")
            .Select(x => x.Attribute("MethodOID")?.Value)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .ToHashSet(StringComparer.Ordinal);
        foreach (var method in methods.Where(x => !referencedMethods.Contains(x.Attribute("OID")?.Value ?? string.Empty)))
            Add(diagnostics, "DD0080", Location(method), $"Method '{method.Attribute("OID")?.Value}' is not referenced.");

        var referencedLeaves = metadata.Descendants(Def + "DocumentRef")
            .Select(x => x.Attribute("leafID")?.Value)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .ToHashSet(StringComparer.Ordinal);
        foreach (var leaf in leaves.Where(x => !referencedLeaves.Contains(x.Attribute("ID")?.Value ?? string.Empty)))
            Add(diagnostics, "DD0078", Location(leaf), $"Document '{leaf.Attribute("ID")?.Value}' is not referenced.");
    }

    private static void ValidateAnnotatedCrfDocumentName(XElement metadata, IReadOnlyList<XElement> documentLeaves, ICollection<DefineDiagnostic> diagnostics)
    {
        if (!IsSdtmDefine(metadata))
            return;

        var annotatedRefs = metadata.Element(Def + "AnnotatedCRF")?.Elements(Def + "DocumentRef").ToList()
            ?? new List<XElement>();
        var leavesById = documentLeaves
            .Select(x => (Id: x.Attribute("ID")?.Value, Leaf: x))
            .Where(x => !string.IsNullOrWhiteSpace(x.Id))
            .GroupBy(x => x.Id!, StringComparer.Ordinal)
            .ToDictionary(x => x.Key, x => x.First().Leaf, StringComparer.Ordinal);

        XElement? issueNode = metadata.Element(Def + "AnnotatedCRF");
        foreach (var reference in annotatedRefs)
        {
            var id = reference.Attribute("leafID")?.Value;
            if (id == null || !leavesById.TryGetValue(id, out var leaf))
                continue;
            if (string.Equals(LeafHref(leaf), "acrf.pdf", StringComparison.Ordinal))
                return;
            issueNode ??= leaf;
        }

        Add(diagnostics, "DD0102", Location(issueNode ?? metadata),
            "Guidance provided by regulatory agencies states that the Annotated CRF should be provided as a PDF with the file name 'acrf.pdf'.");
    }

    private static void ValidateMeddraDictionary(
        XElement metadata,
        IReadOnlyList<XElement> itemGroups,
        IReadOnlyList<XElement> items,
        IReadOnlyList<XElement> codeLists,
        ICollection<DefineDiagnostic> diagnostics)
    {
        if (!IsSdtmDefine(metadata))
            return;

        var meddra = codeLists
            .Select(list => (List: list, External: list.Element(Odm + "ExternalCodeList") ?? list.Element(Def + "ExternalCodeList")))
            .FirstOrDefault(x => x.External != null && EqualsValue(x.External.Attribute("Dictionary")?.Value, "MedDRA"));
        if (meddra.List == null)
        {
            Add(diagnostics, "DD0112", Location(metadata), "MedDRA dictionary is not referenced.");
            return;
        }

        var meddraVersion = meddra.External?.Attribute("Version")?.Value;
        if (!string.IsNullOrWhiteSpace(meddraVersion) && !MeddraVersionPattern.IsMatch(meddraVersion))
            Add(diagnostics, "DD0025", Location(meddra.External!), $"Invalid MedDRA Version '{meddraVersion}'.");

        var meddraOid = meddra.List.Attribute("OID")?.Value;
        if (string.IsNullOrWhiteSpace(meddraOid))
            return;

        var itemsByOid = items
            .Select(x => (Oid: x.Attribute("OID")?.Value, Element: x))
            .Where(x => !string.IsNullOrWhiteSpace(x.Oid))
            .GroupBy(x => x.Oid!, StringComparer.Ordinal)
            .ToDictionary(x => x.Key, x => x.First().Element, StringComparer.Ordinal);

        foreach (var group in itemGroups)
        {
            var datasetName = group.Attribute("Name")?.Value;
            if (!EqualsValue(datasetName, "AE") && !EqualsValue(datasetName, "MH"))
                continue;

            foreach (var itemRef in group.Elements(Odm + "ItemRef"))
            {
                var itemOid = itemRef.Attribute("ItemOID")?.Value;
                if (itemOid == null || !itemsByOid.TryGetValue(itemOid, out var item))
                    continue;

                var variableName = item.Attribute("Name")?.Value ?? "";
                if (!MeddraCodingVariable.IsMatch(variableName))
                    continue;

                var codeListOid = item.Element(Odm + "CodeListRef")?.Attribute("CodeListOID")?.Value;
                if (string.IsNullOrWhiteSpace(codeListOid) || string.Equals(codeListOid, meddraOid, StringComparison.Ordinal))
                    continue;

                Add(diagnostics, "DD0113", Location(item),
                    $"Variable '{variableName}' does not reference the MedDRA dictionary.");
            }
        }
    }

    private static string? LeafHref(XElement? leaf) =>
        leaf?.Attribute(XLink + "href")?.Value ?? leaf?.Attribute("href")?.Value;

    private static string? LeafFileStem(string? href)
    {
        if (string.IsNullOrWhiteSpace(href))
            return null;
        var fileName = Path.GetFileName(href.Replace('\\', '/').Trim());
        return Path.GetFileNameWithoutExtension(fileName);
    }

    private static void ValidateDuplicateSasDatasetNames(IReadOnlyList<XElement> itemGroups, ICollection<DefineDiagnostic> diagnostics)
    {
        foreach (var duplicate in itemGroups
                     .Where(x => !string.IsNullOrWhiteSpace(x.Attribute("SASDatasetName")?.Value))
                     .GroupBy(x => x.Attribute("SASDatasetName")!.Value, StringComparer.OrdinalIgnoreCase)
                     .Where(x => x.Count() > 1))
        {
            foreach (var group in duplicate.Skip(1))
                Add(diagnostics, "DD0051", Location(group), $"Duplicate SASDatasetName '{duplicate.Key}'.");
        }
    }

    private static void ValidateDuplicateCodeListNames(IReadOnlyList<XElement> codeLists, ICollection<DefineDiagnostic> diagnostics)
    {
        foreach (var duplicate in codeLists
                     .Where(x => !string.IsNullOrWhiteSpace(x.Attribute("Name")?.Value))
                     .GroupBy(x => x.Attribute("Name")!.Value, StringComparer.Ordinal)
                     .Where(x => x.Count() > 1))
        {
            foreach (var codeList in duplicate.Skip(1))
                Add(diagnostics, "DD0131", Location(codeList), $"Duplicate Codelist Name '{duplicate.Key}'.");
        }
    }

    private static void ValidateValueLevelOriginConsistency(IReadOnlyList<XElement> items, XElement metadata, ICollection<DefineDiagnostic> diagnostics)
    {
        var itemsByOid = items
            .Select(x => (Oid: x.Attribute("OID")?.Value, Element: x))
            .Where(x => !string.IsNullOrWhiteSpace(x.Oid))
            .GroupBy(x => x.Oid!, StringComparer.Ordinal)
            .ToDictionary(x => x.Key, x => x.First().Element, StringComparer.Ordinal);

        foreach (var item in items)
        {
            var variableOrigin = item.Element(Def + "Origin")?.Attribute("Type")?.Value;
            if (string.IsNullOrWhiteSpace(variableOrigin))
                continue;
            var valueListOid = item.Element(Def + "ValueListRef")?.Attribute("ValueListOID")?.Value;
            if (string.IsNullOrWhiteSpace(valueListOid))
                continue;
            var valueList = metadata.Elements(Def + "ValueListDef")
                .FirstOrDefault(x => string.Equals(x.Attribute("OID")?.Value, valueListOid, StringComparison.Ordinal));
            if (valueList == null)
                continue;

            foreach (var itemRef in valueList.Elements(Odm + "ItemRef"))
            {
                var oid = itemRef.Attribute("ItemOID")?.Value;
                if (oid == null || !itemsByOid.TryGetValue(oid, out var valueItem))
                    continue;
                var valueOrigin = valueItem.Element(Def + "Origin")?.Attribute("Type")?.Value;
                if (string.IsNullOrWhiteSpace(valueOrigin) || EqualsValue(variableOrigin, valueOrigin))
                    continue;
                Add(diagnostics, "DD0074", Location(valueItem),
                    $"Value Level Origin '{valueOrigin}' does not match variable Origin '{variableOrigin}'.");
            }
        }
    }

    private static void ValidateCollectedOriginDocument(XElement item, XElement origin, string type, string? source, XElement metadata, ICollection<DefineDiagnostic> diagnostics)
    {
        if (!EqualsValue(type, "Collected") || (!EqualsValue(source, "Investigator") && !EqualsValue(source, "Subject")))
            return;
        var annotatedId = metadata.Element(Def + "AnnotatedCRF")?.Element(Def + "DocumentRef")?.Attribute("leafID")?.Value;
        if (string.IsNullOrWhiteSpace(annotatedId))
            return;
        foreach (var documentRef in origin.Elements(Def + "DocumentRef"))
        {
            var leafId = documentRef.Attribute("leafID")?.Value;
            if (!string.IsNullOrWhiteSpace(leafId) && !string.Equals(leafId, annotatedId, StringComparison.Ordinal))
                Add(diagnostics, "DD0075", Location(documentRef), $"Variable '{item.Attribute("OID")?.Value}' references a CRF document other than the Annotated CRF.");
        }
    }

    private static void ValidateComments(XElement metadata, ICollection<DefineDiagnostic> diagnostics)
    {
        var comments = metadata.Elements(Def + "CommentDef").ToList();
        DuplicateAttribute(comments, "OID", "DD0083", "CommentDef", diagnostics);
        var commentOids = Oids(comments);
        var references = metadata.Descendants().Select(x => x.Attribute(Def + "CommentOID")?.Value)
            .Where(x => !string.IsNullOrWhiteSpace(x)).ToHashSet(StringComparer.Ordinal);
        foreach (var comment in comments)
        {
            if (string.IsNullOrWhiteSpace(comment.Element(Odm + "Description")?.Element(Odm + "TranslatedText")?.Value))
                Add(diagnostics, "DD0057", Location(comment), $"Comment '{comment.Attribute("OID")?.Value}' is missing Description.");
            if (!references.Contains(comment.Attribute("OID")?.Value ?? string.Empty))
                Add(diagnostics, "DD0079", Location(comment), $"Comment '{comment.Attribute("OID")?.Value}' is not referenced.");
        }

        foreach (var reference in metadata.Descendants().Where(x => x.Attribute(Def + "CommentOID") != null))
        {
            var oid = reference.Attribute(Def + "CommentOID")?.Value;
            if (string.IsNullOrWhiteSpace(oid) || !commentOids.Contains(oid))
                Add(diagnostics, "DD0071", Location(reference), "Referenced Comment is missing.");
        }
    }

    private static void ValidateMethods(IReadOnlyList<XElement> methods, ICollection<DefineDiagnostic> diagnostics)
    {
        foreach (var method in methods)
        {
            if (string.IsNullOrWhiteSpace(method.Element(Odm + "Description")?.Element(Odm + "TranslatedText")?.Value))
                Add(diagnostics, "DD0057", Location(method), $"Method '{method.Attribute("OID")?.Value}' is missing Description.");
            var type = method.Attribute("Type")?.Value;
            if (!string.IsNullOrWhiteSpace(type) && !EqualsValue(type, "Computation") && !EqualsValue(type, "Imputation"))
                Add(diagnostics, "DD0104", Location(method), $"Invalid Type value '{type}' for Method.");
        }
    }

    private static void ValidateStandards(XElement metadata, IReadOnlyCollection<XElement> standards, ICollection<DefineDiagnostic> diagnostics)
    {
        foreach (var standard in standards)
        {
            var name = standard.Attribute("Name")?.Value;
            var version = standard.Attribute("Version")?.Value;
            var type = standard.Attribute("Type")?.Value;
            var status = standard.Attribute("Status")?.Value;
            if (string.IsNullOrWhiteSpace(name))
                Add(diagnostics, "DD0021", Location(standard), "Invalid Standard Name value.");
            if (string.IsNullOrWhiteSpace(version))
                Add(diagnostics, "DD0022", Location(standard), "Invalid Standard Version value.");
            if (EqualsValue(type, "CT") && string.IsNullOrWhiteSpace(standard.Attribute("PublishingSet")?.Value))
                Add(diagnostics, "DD0119", Location(standard), $"Missing PublishingSet value for Standard '{standard.Attribute("OID")?.Value}'.");
            if (!string.IsNullOrWhiteSpace(status) && !StandardStatuses.Contains(status))
                Add(diagnostics, "DD0141", Location(standard), $"Invalid Status value '{status}'.");
        }

        var hasIg = standards.Any(x => EqualsValue(x.Attribute("Type")?.Value, "IG") &&
            (StartsWith(x.Attribute("Name")?.Value, "SDTMIG") || StartsWith(x.Attribute("Name")?.Value, "ADaMIG") || StartsWith(x.Attribute("Name")?.Value, "SENDIG")));
        var hasCt = standards.Any(x => EqualsValue(x.Attribute("Type")?.Value, "CT"));
        if (!hasIg || !hasCt)
            Add(diagnostics, "DD0150", Location(metadata), "Missing expected Standard; Define-XML 2.1 requires both IG and CT standards.");
    }

    private static void ValidateItemGroup(XElement group, IReadOnlySet<string> itemOids, IReadOnlySet<string> methodOids, IReadOnlySet<string> leafIds, ICollection<DefineDiagnostic> diagnostics)
    {
        YesNo(group, "Repeating", "OD0072", diagnostics);
        YesNo(group, "IsReferenceData", "OD0073", diagnostics);
        Required(group, Def + "Structure", "DD0003", diagnostics);
        if (string.IsNullOrWhiteSpace(group.Attribute("SASDatasetName")?.Value))
            Add(diagnostics, "DD0047", Location(group), $"Dataset '{group.Attribute("Name")?.Value}' is missing SASDatasetName.");

        var name = group.Attribute("Name")?.Value;
        var domain = group.Attribute("Domain")?.Value;
        var sasDatasetName = group.Attribute("SASDatasetName")?.Value;
        if (!string.IsNullOrWhiteSpace(sasDatasetName) && !SasNamePattern.IsMatch(sasDatasetName))
            Add(diagnostics, "DD0048", Location(group), $"Invalid SASDatasetName value '{sasDatasetName}'.");
        if (IsSdtmOrSend(group) && string.IsNullOrWhiteSpace(domain))
            Add(diagnostics, "DD0045", Location(group), $"Dataset '{name}' is missing Domain.");
        if (string.IsNullOrWhiteSpace(group.Element(Odm + "Description")?.Element(Odm + "TranslatedText")?.Value))
            Add(diagnostics, "DD0057", Location(group), $"Dataset '{name}' is missing Description.");
        if (string.IsNullOrWhiteSpace(group.Attribute(Def + "ArchiveLocationID")?.Value) && !EqualsValue(group.Attribute(Def + "HasNoData")?.Value, "Yes"))
            Add(diagnostics, "DD0056", Location(group), $"Dataset '{name}' is missing def:ArchiveLocationID.");
        if (string.IsNullOrWhiteSpace(group.Element(Def + "Class")?.Attribute("Name")?.Value) && IsCdiscGroup(group))
            Add(diagnostics, "DD0054", Location(group), $"Dataset '{name}' is missing Class.");
        if (EqualsValue(group.Attribute(Def + "HasNoData")?.Value, "Yes") && string.IsNullOrWhiteSpace(group.Attribute(Def + "CommentOID")?.Value))
            Add(diagnostics, "DD0133", Location(group), $"Dataset '{name}' has no data and is missing a Comment.");
        if (EqualsValue(group.Attribute("IsReferenceData")?.Value, "Yes") && EqualsValue(group.Attribute("Repeating")?.Value, "Yes"))
            Add(diagnostics, "DD0135", Location(group), $"Dataset '{name}' is Reference Data and must not be Repeating.");

        var datasetLeaves = group.Elements(Def + "leaf").ToList();
        if (datasetLeaves.Count > 1)
        {
            foreach (var extra in datasetLeaves.Skip(1))
                Add(diagnostics, "DD0009", Location(extra), $"Dataset '{name}' has more than one def:leaf.");
        }
        var datasetLeaf = datasetLeaves.FirstOrDefault();
        var archiveHref = LeafFileStem(LeafHref(datasetLeaf));
        if (!string.IsNullOrWhiteSpace(sasDatasetName) && !string.IsNullOrWhiteSpace(archiveHref) &&
            !string.Equals(sasDatasetName, archiveHref, StringComparison.OrdinalIgnoreCase))
        {
            Add(diagnostics, "DD0052", Location(datasetLeaf!), $"SASDatasetName '{sasDatasetName}' does not match archive location '{archiveHref}'.");
        }

        var itemRefs = group.Elements(Odm + "ItemRef").ToList();
        DuplicateAttribute(itemRefs, "ItemOID", "OD0041", "ItemRef", diagnostics);
        DuplicateAttribute(itemRefs, "OrderNumber", "OD0042", "ItemRef order number", diagnostics);
        DuplicateAttribute(itemRefs.Where(x => !string.IsNullOrWhiteSpace(x.Attribute("KeySequence")?.Value)), "KeySequence", "DD0041", "ItemRef KeySequence", diagnostics);
        if (!itemRefs.Any(x => !string.IsNullOrWhiteSpace(x.Attribute("KeySequence")?.Value)))
            Add(diagnostics, "DD0040", Location(group), $"Dataset '{name}' is missing Key Variables.");
        foreach (var itemRef in itemRefs)
        {
            var oid = itemRef.Attribute("ItemOID")?.Value;
            if (string.IsNullOrWhiteSpace(oid) || !itemOids.Contains(oid))
                Add(diagnostics, "OD0046", Location(itemRef), "Referenced ItemDef is missing.");
            var methodOid = itemRef.Attribute("MethodOID")?.Value;
            if (!string.IsNullOrWhiteSpace(methodOid) && !methodOids.Contains(methodOid))
                Add(diagnostics, "DD0016", Location(itemRef), "Referenced Method is missing.");
            if (EqualsValue(itemRef.Attribute(Def + "HasNoData")?.Value, "Yes") &&
                string.IsNullOrWhiteSpace(itemRef.Attribute(Def + "CommentOID")?.Value))
            {
                Add(diagnostics, "DD0134", Location(itemRef), $"Variable '{oid}' has no data and is missing a Comment.");
            }
        }

        var archiveId = group.Attribute(Def + "ArchiveLocationID")?.Value;
        if (!string.IsNullOrWhiteSpace(archiveId) && !leafIds.Contains(archiveId))
            Add(diagnostics, "DD0018", Location(group), "def:ArchiveLocationID does not reference a defined def:leaf.");
    }

    private static void ValidateItem(XElement item, XElement metadata, IReadOnlySet<string> codeListOids, IReadOnlySet<string> valueListOids, IReadOnlySet<string> leafIds, IReadOnlyDictionary<string, IReadOnlyList<XElement>> methodReferencesByItemOid, ICollection<DefineDiagnostic> diagnostics)
    {
        var type = item.Attribute("DataType")?.Value;
        if (string.IsNullOrWhiteSpace(type) || !ItemDataTypes.Contains(type))
            Add(diagnostics, "OD0075", Location(item), "Invalid Data Type value for variable.");
        var requiresLength = EqualsValue(type, "integer") || EqualsValue(type, "float") || EqualsValue(type, "text");
        if (requiresLength && string.IsNullOrWhiteSpace(item.Attribute("Length")?.Value))
            Add(diagnostics, "OD0070", Location(item), "Missing Length value.");
        if (!requiresLength && !string.IsNullOrWhiteSpace(item.Attribute("Length")?.Value))
            Add(diagnostics, "DD0068", Location(item), $"Length is not allowed for DataType '{type}'.");
        if (EqualsValue(type, "float") && string.IsNullOrWhiteSpace(item.Attribute("SignificantDigits")?.Value))
            Add(diagnostics, "OD0071", Location(item), "Missing Significant Digits value.");
        if (!EqualsValue(type, "float") && !string.IsNullOrWhiteSpace(item.Attribute("SignificantDigits")?.Value))
            Add(diagnostics, "DD0069", Location(item), $"SignificantDigits is not allowed for DataType '{type}'.");
        if (string.IsNullOrWhiteSpace(item.Attribute("SASFieldName")?.Value))
            Add(diagnostics, "DD0070", Location(item), "Missing SASFieldName value.");
        if (string.IsNullOrWhiteSpace(item.Element(Odm + "Description")?.Element(Odm + "TranslatedText")?.Value))
            Add(diagnostics, "DD0058", Location(item), $"Variable '{item.Attribute("OID")?.Value}' is missing Label.");

        YesNo(item, "Mandatory", "OD0074", diagnostics);
        foreach (var reference in item.Elements(Odm + "CodeListRef"))
        {
            var oid = reference.Attribute("CodeListOID")?.Value;
            if (string.IsNullOrWhiteSpace(oid) || !codeListOids.Contains(oid))
                Add(diagnostics, "OD0048", Location(reference), "Referenced Codelist is missing.");
        }
        var valueListRefs = item.Elements(Def + "ValueListRef").ToList();
        if (valueListRefs.Count > 1)
        {
            foreach (var extra in valueListRefs.Skip(1))
                Add(diagnostics, "DD0009", Location(extra), $"Variable '{item.Attribute("OID")?.Value}' has more than one ValueListRef.");
        }
        foreach (var reference in valueListRefs)
        {
            var oid = reference.Attribute("ValueListOID")?.Value;
            if (string.IsNullOrWhiteSpace(oid) || !valueListOids.Contains(oid))
                Add(diagnostics, "DD0017", Location(reference), "Referenced Value Level metadata is missing.");
        }
        ValidateOrigin(item, metadata, leafIds, methodReferencesByItemOid, diagnostics);
        ValidateDocumentReferences(item, leafIds, diagnostics);
    }

    private static void ValidateOrigin(XElement item, XElement metadata, IReadOnlySet<string> leafIds, IReadOnlyDictionary<string, IReadOnlyList<XElement>> methodReferencesByItemOid, ICollection<DefineDiagnostic> diagnostics)
    {
        var origin = item.Element(Def + "Origin");
        if (origin == null)
        {
            if (!HasOriginOnAllValueLevelItems(item, metadata))
                Add(diagnostics, "DD0072", Location(item), "Missing Origin");
            return;
        }

        var type = origin.Attribute("Type")?.Value;
        var source = origin.Attribute("Source")?.Value;
        if (string.IsNullOrWhiteSpace(type))
        {
            Add(diagnostics, "DD0072", Location(origin), "Missing Origin Type value.");
            return;
        }
        if (!OriginTypes.Contains(type))
            Add(diagnostics, "DD0073", Location(origin), $"Invalid Origin Type value '{type}'.");

        var predecessor = origin.Element(Odm + "Description")?.Element(Odm + "TranslatedText")?.Value?.Trim();
        if (EqualsValue(type, "Predecessor"))
        {
            if (string.IsNullOrWhiteSpace(predecessor))
                Add(diagnostics, "DD0061", Location(origin), "Missing Predecessor value.");
            else if (!PredecessorPattern.IsMatch(predecessor))
                Add(diagnostics, "DD0148", Location(origin), $"Invalid syntax for Predecessor '{predecessor}'.");
        }

        var documentRefs = origin.Elements(Def + "DocumentRef").ToList();
        if (EqualsValue(type, "Collected") && (EqualsValue(source, "Investigator") || EqualsValue(source, "Subject")))
        {
            if (documentRefs.Count == 0)
                Add(diagnostics, "DD0035", Location(origin), "Missing Pages value for Collected origin.");
            foreach (var documentRef in documentRefs)
            {
                var id = documentRef.Attribute("leafID")?.Value;
                if (string.IsNullOrWhiteSpace(id) || !leafIds.Contains(id))
                    Add(diagnostics, "DD0015", Location(documentRef), "Referenced Document is missing.");
                if (!documentRef.Elements(Def + "PDFPageRef").Any())
                    Add(diagnostics, "DD0035", Location(documentRef), "Missing Pages value for Collected origin.");
            }
        }

        if (EqualsValue(type, "Derived"))
        {
            var itemOid = item.Attribute("OID")?.Value;
            if (string.IsNullOrWhiteSpace(itemOid) || !methodReferencesByItemOid.TryGetValue(itemOid, out var itemRefs) ||
                !itemRefs.Any(x => !string.IsNullOrWhiteSpace(x.Attribute("MethodOID")?.Value)))
            {
                Add(diagnostics, "DD0042", Location(item), "Missing Method reference for Derived variable.");
            }
        }

        ValidateCollectedOriginDocument(item, origin, type, source, metadata, diagnostics);
    }

    private static bool HasOriginOnAllValueLevelItems(XElement item, XElement metadata)
    {
        var valueListOid = item.Element(Def + "ValueListRef")?.Attribute("ValueListOID")?.Value;
        if (string.IsNullOrWhiteSpace(valueListOid))
            return false;

        var valueList = metadata.Elements(Def + "ValueListDef")
            .FirstOrDefault(x => string.Equals(x.Attribute("OID")?.Value, valueListOid, StringComparison.Ordinal));
        if (valueList == null)
            return false;

        var valueItemOids = valueList.Elements(Odm + "ItemRef")
            .Select(x => x.Attribute("ItemOID")?.Value)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .ToList();
        if (valueItemOids.Count == 0)
            return false;

        var itemsByOid = metadata.Elements(Odm + "ItemDef")
            .Select(x => (Oid: x.Attribute("OID")?.Value, Element: x))
            .Where(x => !string.IsNullOrWhiteSpace(x.Oid))
            .GroupBy(x => x.Oid!, StringComparer.Ordinal)
            .ToDictionary(x => x.Key, x => x.First().Element, StringComparer.Ordinal);

        foreach (var oid in valueItemOids)
        {
            if (!itemsByOid.TryGetValue(oid!, out var valueItem))
                return false;
            var origin = valueItem.Element(Def + "Origin");
            if (origin == null || string.IsNullOrWhiteSpace(origin.Attribute("Type")?.Value))
                return false;
        }

        return true;
    }

    private static void ValidateValueList(XElement valueList, IReadOnlySet<string> itemOids, IReadOnlySet<string> methodOids, ICollection<DefineDiagnostic> diagnostics)
    {
        foreach (var itemRef in valueList.Elements(Odm + "ItemRef"))
        {
            var oid = itemRef.Attribute("ItemOID")?.Value;
            if (string.IsNullOrWhiteSpace(oid) || !itemOids.Contains(oid))
                Add(diagnostics, "OD0046", Location(itemRef), "Referenced ItemDef is missing.");
            var methodOid = itemRef.Attribute("MethodOID")?.Value;
            if (!string.IsNullOrWhiteSpace(methodOid) && !methodOids.Contains(methodOid))
                Add(diagnostics, "DD0016", Location(itemRef), "Referenced Method is missing.");
        }
    }

    private static void ValidateCodeList(XElement codeList, DefineValidationOptions options, ICollection<DefineDiagnostic> diagnostics)
    {
        if (string.IsNullOrWhiteSpace(codeList.Attribute("Name")?.Value))
            Add(diagnostics, "DD0003", Location(codeList), "Missing required 'Name' value for 'CodeList'.");

        var type = codeList.Attribute("DataType")?.Value;
        if (string.IsNullOrWhiteSpace(type) || !CodeListDataTypes.Contains(type))
            Add(diagnostics, "OD0076", Location(codeList), "Invalid Data Type value for codelist.");

        var terms = codeList.Elements().Where(x => x.Name == Odm + "EnumeratedItem" || x.Name == Odm + "CodeListItem").ToList();
        var external = codeList.Elements(Def + "ExternalCodeList").Any();
        if (terms.Count == 0 && !external)
            Add(diagnostics, "OD0081", Location(codeList), $"Codelist '{codeList.Attribute("OID")?.Value}' is empty.");

        DuplicateAttribute(terms, "CodedValue", "OD0079", "Codelist term", diagnostics);
        var ranked = terms.Count(x => !string.IsNullOrWhiteSpace(x.Attribute("Rank")?.Value));
        if (ranked > 0 && ranked != terms.Count)
            Add(diagnostics, "DD0076", Location(codeList), $"Codelist '{codeList.Attribute("Name")?.Value}' has Rank on some but not all terms.");
        var hasDecodedValues = terms.Any(x => !string.IsNullOrWhiteSpace(x.Element(Odm + "Decode")?.Element(Odm + "TranslatedText")?.Value));
        var hasEnumeratedValues = terms.Any(x => string.IsNullOrWhiteSpace(x.Element(Odm + "Decode")?.Element(Odm + "TranslatedText")?.Value));
        if (hasDecodedValues && hasEnumeratedValues)
        {
            Add(diagnostics, "OD0082", Location(codeList), $"Codelist '{codeList.Attribute("OID")?.Value}' is missing Decoded Values.");
            foreach (var term in terms.Where(x => string.IsNullOrWhiteSpace(x.Element(Odm + "Decode")?.Element(Odm + "TranslatedText")?.Value)))
                Add(diagnostics, "DD0006", Location(term), "Missing required 'TranslatedText' value.");
        }

        var ordered = terms.Count(x => !string.IsNullOrWhiteSpace(x.Attribute("OrderNumber")?.Value));
        if (ordered > 0 && ordered != terms.Count)
            Add(diagnostics, "DD0077", Location(codeList), $"Missing Order number in Codelist '{codeList.Attribute("Name")?.Value}'.");

        foreach (var term in terms)
        {
            var value = term.Attribute("CodedValue")?.Value;
            if (string.IsNullOrWhiteSpace(value))
            {
                Add(diagnostics, "DD0003", Location(term), $"Missing required 'CodedValue' value for '{term.Name.LocalName}'.");
                continue;
            }
            if (!MatchesDataType(value, type))
                Add(diagnostics, "OD0077", Location(term), "Codelist Term Data Type mismatch.");
        }

        var format = codeList.Attribute("SASFormatName")?.Value;
        if (!string.IsNullOrWhiteSpace(format) && !SasFormatPattern.IsMatch(format))
            Add(diagnostics, "OD0019", Location(codeList), $"Invalid SASFormatName value '{format}'.");
        if (EqualsValue(type, "text") && !string.IsNullOrWhiteSpace(format) && !format.StartsWith('$'))
            Add(diagnostics, "OD0078", Location(codeList), "Invalid SASFormatName value for text Codelist.");

        ValidateNonExtensibleExtendedValues(codeList, terms, options, diagnostics);
    }

    private static void ValidateNonExtensibleExtendedValues(
        XElement codeList,
        IReadOnlyList<XElement> terms,
        DefineValidationOptions options,
        ICollection<DefineDiagnostic> diagnostics)
    {
        if (options.CodeListExtensible == null || options.CodeListExtensible.Count == 0)
            return;
        if (!IsNonExtensibleCodeList(codeList, options.CodeListExtensible))
            return;

        foreach (var term in terms)
        {
            if (string.IsNullOrWhiteSpace(term.Attribute(Def + "ExtendedValue")?.Value))
                continue;
            Add(diagnostics, "DD0132", Location(term),
                $"Codelist '{codeList.Attribute("OID")?.Value}' is not extensible; term '{term.Attribute("CodedValue")?.Value}' must not have def:ExtendedValue.");
        }
    }

    private static bool IsNonExtensibleCodeList(XElement codeList, IReadOnlyDictionary<string, string> extensible)
    {
        var oid = codeList.Attribute("OID")?.Value;
        if (TryGetCodeListExtensible(extensible, oid, out var value))
            return EqualsValue(value, "No");

        var nciCode = codeList.Elements(Odm + "Alias")
            .FirstOrDefault(x => EqualsValue(x.Attribute("Context")?.Value, "nci:ExtCodeID"))
            ?.Attribute("Name")?.Value;
        return TryGetCodeListExtensible(extensible, nciCode, out value) && EqualsValue(value, "No");
    }

    private static bool TryGetCodeListExtensible(IReadOnlyDictionary<string, string> extensible, string? key, out string? value)
    {
        value = null;
        if (string.IsNullOrWhiteSpace(key))
            return false;
        if (extensible.TryGetValue(key, out value))
            return true;
        if (key.StartsWith("CL.", StringComparison.OrdinalIgnoreCase))
            return extensible.TryGetValue(key[3..], out value);
        return extensible.TryGetValue("CL." + key, out value);
    }

    private static void ValidateDocumentReferences(XElement element, IReadOnlySet<string> leafIds, ICollection<DefineDiagnostic> diagnostics)
    {
        foreach (var reference in element.Descendants(Def + "DocumentRef"))
        {
            var id = reference.Attribute("leafID")?.Value;
            if (string.IsNullOrWhiteSpace(id) || !leafIds.Contains(id))
                Add(diagnostics, "DD0015", Location(reference), "Referenced Document is missing.");
            foreach (var page in reference.Elements(Def + "PDFPageRef"))
            {
                if (string.IsNullOrWhiteSpace(page.Attribute("PageRefs")?.Value) &&
                    (string.IsNullOrWhiteSpace(page.Attribute("FirstPage")?.Value) || string.IsNullOrWhiteSpace(page.Attribute("LastPage")?.Value)))
                {
                    Add(diagnostics, "DD0037", Location(page), "Missing or invalid page range.");
                }
            }
        }
    }

    private static bool MatchesDataType(string? value, string? dataType) => dataType?.ToLowerInvariant() switch
    {
        "integer" => int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out _),
        "float" => decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out _),
        _ => true
    };

    private static HashSet<string> Oids(IEnumerable<XElement> elements) => elements
        .Select(x => x.Attribute("OID")?.Value)
        .OfType<string>()
        .Where(x => !string.IsNullOrWhiteSpace(x))
        .ToHashSet(StringComparer.Ordinal);

    private static void Required(XElement element, XName name, string ruleId, ICollection<DefineDiagnostic> diagnostics)
    {
        if (string.IsNullOrWhiteSpace(element.Attribute(name)?.Value))
            Add(diagnostics, ruleId, Location(element), $"Missing required '{name.LocalName}' value for '{element.Name.LocalName}'.");
    }

    private static void RequiredText(XElement parent, XName name, string ruleId, ICollection<DefineDiagnostic> diagnostics)
    {
        if (string.IsNullOrWhiteSpace(parent.Element(name)?.Value))
            Add(diagnostics, ruleId, Location(parent), $"Missing required '{name.LocalName}' value.");
    }

    private static void ValidateStandardLabels(
        XElement metadata,
        IReadOnlyList<XElement> itemGroups,
        IReadOnlyList<XElement> items,
        DefineValidationOptions options,
        ICollection<DefineDiagnostic> diagnostics)
    {
        var datasetLabels = options.StandardDatasetLabels;
        var variableLabels = options.StandardVariableLabels;
        if ((datasetLabels == null || datasetLabels.Count == 0) &&
            (variableLabels == null || variableLabels.Count == 0))
            return;

        var itemsByOid = items
            .Select(x => (Oid: x.Attribute("OID")?.Value, Element: x))
            .Where(x => !string.IsNullOrWhiteSpace(x.Oid))
            .GroupBy(x => x.Oid!, StringComparer.Ordinal)
            .ToDictionary(x => x.Key, x => x.First().Element, StringComparer.Ordinal);

        foreach (var group in itemGroups)
        {
            if (EqualsValue(group.Attribute(Def + "IsNonStandard")?.Value, "Yes"))
                continue;
            if (!IsSdtmOrSendGroup(metadata, group))
                continue;

            var datasetName = group.Attribute("Name")?.Value;
            if (string.IsNullOrWhiteSpace(datasetName) ||
                datasetName.StartsWith("SUPP", StringComparison.OrdinalIgnoreCase) ||
                IsSplitDataset(datasetName, group.Attribute("Domain")?.Value))
                continue;

            var datasetKey = datasetName.ToUpperInvariant();
            var datasetDescription = group.Element(Odm + "Description")?.Element(Odm + "TranslatedText")?.Value;
            if (datasetLabels != null &&
                !string.IsNullOrWhiteSpace(datasetDescription) &&
                datasetLabels.TryGetValue(datasetKey, out var standardDatasetLabel) &&
                !string.Equals(datasetDescription.Trim(), standardDatasetLabel.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                Add(diagnostics, "DD0136", Location(group),
                    $"Dataset '{datasetName}' description does not match the standard '{standardDatasetLabel}'.");
            }

            if (variableLabels == null || variableLabels.Count == 0)
                continue;

            foreach (var itemRef in group.Elements(Odm + "ItemRef"))
            {
                var itemOid = itemRef.Attribute("ItemOID")?.Value;
                if (itemOid == null || !itemsByOid.TryGetValue(itemOid, out var item))
                    continue;

                var variableName = item.Attribute("Name")?.Value;
                var label = item.Element(Odm + "Description")?.Element(Odm + "TranslatedText")?.Value;
                if (string.IsNullOrWhiteSpace(variableName) || string.IsNullOrWhiteSpace(label))
                    continue;

                var variableKey = datasetKey + "." + variableName.ToUpperInvariant();
                if (!variableLabels.TryGetValue(variableKey, out var standardVariableLabel) ||
                    string.IsNullOrWhiteSpace(standardVariableLabel))
                    continue;

                if (!string.Equals(label.Trim(), standardVariableLabel.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    Add(diagnostics, "DD0137", Location(item),
                        $"Variable '{variableName}' label does not match the standard '{standardVariableLabel}'.");
                }
            }
        }
    }

    private static bool IsSdtmOrSendGroup(XElement metadata, XElement group)
    {
        if (IsSdtmOrSend(group))
            return true;
        if (!string.IsNullOrWhiteSpace(group.Attribute(Def + "StandardOID")?.Value))
            return false;
        return !IsAdamDefine(metadata) &&
               (HasStandardToken(metadata, "SDTM") || HasStandardToken(metadata, "SEND"));
    }

    private static bool IsSdtmOrSend(XElement group)
    {
        var standardOid = group.Attribute(Def + "StandardOID")?.Value;
        return standardOid?.Contains("SDTM", StringComparison.OrdinalIgnoreCase) == true ||
               standardOid?.Contains("SEND", StringComparison.OrdinalIgnoreCase) == true;
    }

    private static bool IsCdiscGroup(XElement? group)
    {
        if (group == null)
            return false;
        var standardOid = group.Attribute(Def + "StandardOID")?.Value;
        if (string.IsNullOrWhiteSpace(standardOid))
            return true;
        return standardOid.Contains("SDTM", StringComparison.OrdinalIgnoreCase) ||
               standardOid.Contains("ADAM", StringComparison.OrdinalIgnoreCase) ||
               standardOid.Contains("SEND", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsAdamDefine(XElement metadata) => HasStandardToken(metadata, "ADAM");

    private static bool IsSdtmDefine(XElement metadata) => !IsAdamDefine(metadata) && HasStandardToken(metadata, "SDTM");

    private static bool HasStandardToken(XElement metadata, string token) =>
        metadata.Elements(Def + "Standards").Elements(Def + "Standard")
            .Select(x => x.Attribute("Name")?.Value)
            .Any(name => name != null && name.Contains(token, StringComparison.OrdinalIgnoreCase));

    private static bool IsSplitDataset(string name, string? domain) =>
        !string.IsNullOrWhiteSpace(domain) && name.Length > domain.Length && name.Length <= domain.Length + 2 &&
        name.StartsWith(domain, StringComparison.OrdinalIgnoreCase);

    private static string? GetSasDomain(string? sasDatasetName)
    {
        if (string.IsNullOrWhiteSpace(sasDatasetName))
            return null;

        var match = Regex.Match(sasDatasetName.Trim(), @"^([A-Za-z][A-Za-z0-9_]*)", RegexOptions.CultureInvariant);
        return match.Success ? match.Groups[1].Value : null;
    }

    private static void YesNo(XElement element, XName name, string ruleId, ICollection<DefineDiagnostic> diagnostics)
    {
        var value = element.Attribute(name)?.Value;
        if (!string.IsNullOrWhiteSpace(value) && !EqualsValue(value, "Yes") && !EqualsValue(value, "No"))
            Add(diagnostics, ruleId, Location(element), $"Invalid {name.LocalName} value; it must be Yes or No.");
    }

    private static void DuplicateAttribute(IEnumerable<XElement> elements, XName attribute, string ruleId, string objectName, ICollection<DefineDiagnostic> diagnostics)
    {
        foreach (var duplicate in elements.Where(x => !string.IsNullOrWhiteSpace(x.Attribute(attribute)?.Value))
                     .GroupBy(x => x.Attribute(attribute)!.Value, StringComparer.Ordinal)
                     .Where(x => x.Count() > 1))
        {
            foreach (var element in duplicate)
                Add(diagnostics, ruleId, Location(element), $"Duplicate {objectName} {attribute.LocalName} '{duplicate.Key}'.");
        }
    }

    private static IReadOnlyList<DefineDiagnostic> Distinct(IEnumerable<DefineDiagnostic> diagnostics) => diagnostics
        .DistinctBy(x => (x.RuleId, x.Severity, x.Location, x.Message), StringTupleComparer.Instance)
        .ToList();

    private static void Add(ICollection<DefineDiagnostic> diagnostics, string ruleId, string location, string message, DefineDiagnosticSeverity severity = DefineDiagnosticSeverity.Error) =>
        diagnostics.Add(new DefineDiagnostic(ruleId, severity, location, message));

    private static string Location(XObject node) => node is IXmlLineInfo info && info.HasLineInfo()
        ? $"Line {info.LineNumber}, Position {info.LinePosition}"
        : node is XElement element ? element.Name.LocalName : "XML";

    private static bool EqualsValue(string? left, string? right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
    private static bool StartsWith(string? value, string prefix) => value?.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) == true;

    private sealed class StringTupleComparer : IEqualityComparer<(string RuleId, DefineDiagnosticSeverity Severity, string Location, string Message)>
    {
        public static readonly StringTupleComparer Instance = new();
        public bool Equals((string RuleId, DefineDiagnosticSeverity Severity, string Location, string Message) x, (string RuleId, DefineDiagnosticSeverity Severity, string Location, string Message) y) =>
            x.Severity == y.Severity && string.Equals(x.RuleId, y.RuleId, StringComparison.Ordinal) &&
            string.Equals(x.Location, y.Location, StringComparison.Ordinal) && string.Equals(x.Message, y.Message, StringComparison.Ordinal);
        public int GetHashCode((string RuleId, DefineDiagnosticSeverity Severity, string Location, string Message) value) =>
            HashCode.Combine(value.RuleId, value.Severity, value.Location, value.Message);
    }
}
