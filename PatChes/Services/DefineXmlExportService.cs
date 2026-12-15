using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Xml;
using PatChes.Models;
using PatChes.Models.Enums;
using PatChes.Services.Interface;
using PatChes.Utils;
using SqlSugar;
using static PatChes.Services.VariableService;

namespace PatChes.Services;

public sealed class DefineXmlExportService(
    ISqlSugarClient sqlSugar,
    ICurrentProjectService currentProjectService) : IDefineXmlExportService
{
    private const string Odm = "http://www.cdisc.org/ns/odm/v1.3";
    private const string Def = "http://www.cdisc.org/ns/def/v2.1";
    private const string XLink = "http://www.w3.org/1999/xlink";
    private const string Xml = "http://www.w3.org/XML/1998/namespace";

    public Task ExportAsync(Stream outputStream) =>
        WriteAsync(outputStream, GetCurrentProject(), currentProjectService.CdiscDataType);

    public Task ExportAsync(Stream outputStream, Project project, CdiscDataType dataType) =>
        WriteAsync(outputStream, project, dataType, isolateClient: true);

    public async Task<string> GenerateXmlAsync() =>
        await GenerateXmlAsync(GetCurrentProject(), currentProjectService.CdiscDataType);

    public async Task<string> GenerateXmlAsync(Project project, CdiscDataType dataType)
    {
        await using var outputStream = new MemoryStream();
        await WriteAsync(outputStream, project, dataType);
        return Encoding.UTF8.GetString(outputStream.ToArray());
    }

    private Project GetCurrentProject() => currentProjectService.CurrentProject
        ?? throw new InvalidOperationException("Please select a project before exporting.");

    private async Task WriteAsync(Stream outputStream, Project project, CdiscDataType type, bool isolateClient = false)
    {
        var bytes = await Task.Run(async () =>
        {
            if (!isolateClient)
                return await GenerateXmlBytesAsync(sqlSugar, project, type);

            using var client = sqlSugar.CreateIsolatedClient();
            return await GenerateXmlBytesAsync(client, project, type);
        }).ConfigureAwait(false);
        await outputStream.WriteAsync(bytes).ConfigureAwait(false);
    }

    private static async Task<byte[]> GenerateXmlBytesAsync(ISqlSugarClient sqlSugar, Project project, CdiscDataType type)
    {
        var projectId = project.Id;
        var projectConfig = await sqlSugar.Queryable<ProjectConfig>()
            .FirstAsync(x => x.ProjectId == projectId)
            ?? new ProjectConfig { ProjectId = projectId };

        var datasets = await sqlSugar.Queryable<Dataset>()
            .Where(x => x.ProjectId == projectId && x.CdiscDataType == type)
            .OrderBy(x => x.Name).ToListAsync();
        var variables = await ReadVariablesForExportAsync(sqlSugar, projectId, type);
        var valueLevels = await sqlSugar.Queryable<ValueLevel>()
            .Where(x => x.ProjectId == projectId && x.CdiscDataType == type)
            .OrderBy(x => x.Dataset).OrderBy(x => x.Variable).OrderBy(x => x.Order).ToListAsync();
        var valueLevelIds = valueLevels.Select(x => x.Id).ToList();
        var whereClauses = valueLevelIds.Count == 0
            ? []
            : await sqlSugar.Queryable<WhereClause>().Where(x => valueLevelIds.Contains(x.ValueLevelId)).ToListAsync();
        var codeLists = await sqlSugar.Queryable<CodeList>()
            .Where(x => x.ProjectId == projectId && x.CdiscDataType == type)
            .OrderBy(x => x.UniqueId).ToListAsync();
        var terms = codeLists.Count == 0 ? [] : await ReadTermsForExportAsync(sqlSugar, projectId, type);
        var dictionaries = await sqlSugar.Queryable<Models.Dictionary>()
            .Where(x => x.ProjectId == projectId && x.CdiscDataType == type)
            .OrderBy(x => x.UniqueId).ToListAsync();
        var methods = await sqlSugar.Queryable<Method>()
            .Where(x => x.ProjectId == projectId && x.CdiscDataType == type)
            .OrderBy(x => x.UniqueId).ToListAsync();
        var comments = await sqlSugar.Queryable<Comment>()
            .Where(x => x.ProjectId == projectId && x.CdiscDataType == type)
            .OrderBy(x => x.UniqueId).ToListAsync();
        var documents = await sqlSugar.Queryable<Document>()
            .Where(x => x.ProjectId == projectId && x.CdiscDataType == type)
            .OrderBy(x => x.UniqueId).ToListAsync();

        FillMissingValueLevelCodeListUniqueIds(valueLevels, codeLists, dictionaries);

        var whereByValueLevel = whereClauses.GroupBy(x => x.ValueLevelId)
            .ToDictionary(x => x.Key, x => x.ToList());
        await using var generatedStream = new MemoryStream();
        WriteXml(generatedStream, project, projectConfig, type, datasets, variables, valueLevels,
            whereByValueLevel, codeLists, terms, dictionaries, methods, comments, documents);

        var xml = Encoding.UTF8.GetString(generatedStream.ToArray());
        xml = NormalizeXmlFormatting(xml);
        return new UTF8Encoding(false).GetBytes(xml);
    }

    // The largest export tables use static readers instead of SqlSugar's per-row AOT materializer.
    private static async Task<List<Variable>> ReadVariablesForExportAsync(ISqlSugarClient sqlSugar, int projectId, CdiscDataType type)
    {
        const string sql = """
            SELECT [Order], DatasetName, VariableName, Label, DataType, Length, SignificantDigits, Format,
                   Mandatory, CodeListUniqueId, MethodUniqueId, DictionaryUniqueId, Origin, Source,
                   Pages, Predecessor, Role, HasNoData, CommentUniqueId
            FROM [Variable]
            WHERE ProjectId = @projectId AND CdiscDataType = @dataType
            ORDER BY DatasetName, [Order]
            """;
        var variables = new List<Variable>();
        using var reader = await OpenProjectMetadataReaderAsync(sqlSugar, sql, projectId, type);
        while (reader.Read())
        {
            variables.Add(new Variable
            {
                Order = reader.GetInt32(0),
                DatasetName = GetStringOrNull(reader, 1),
                VariableName = GetStringOrNull(reader, 2),
                Label = GetStringOrNull(reader, 3),
                DataType = GetStringOrNull(reader, 4),
                Length = GetInt32OrNull(reader, 5),
                SignificantDigits = GetInt32OrNull(reader, 6),
                Format = GetStringOrNull(reader, 7),
                Mandatory = GetStringOrNull(reader, 8),
                CodeListUniqueId = GetStringOrNull(reader, 9),
                MethodUniqueId = GetStringOrNull(reader, 10),
                DictionaryUniqueId = GetStringOrNull(reader, 11),
                Origin = GetStringOrNull(reader, 12),
                Source = GetStringOrNull(reader, 13),
                Pages = GetStringOrNull(reader, 14),
                Predecessor = GetStringOrNull(reader, 15),
                Role = GetStringOrNull(reader, 16),
                HasNoData = GetStringOrNull(reader, 17),
                CommentUniqueId = GetStringOrNull(reader, 18)
            });
        }
        return variables;
    }

    private static async Task<List<Term>> ReadTermsForExportAsync(ISqlSugarClient sqlSugar, int projectId, CdiscDataType type)
    {
        // Export membership follows the selected code lists, not the term's duplicated scope fields.
        const string sql = $"""
            SELECT {TermService.TermColumns}
            FROM [Term] AS t
            INNER JOIN [CodeList] AS l ON l.Id = t.CodeListId
            WHERE l.ProjectId = @projectId AND l.CdiscDataType = @dataType
            ORDER BY t.CodeListId, t.[Order]
            """;
        var terms = new List<Term>();
        using var reader = await OpenProjectMetadataReaderAsync(sqlSugar, sql, projectId, type);
        while (reader.Read())
            terms.Add(TermService.ReadTerm(reader));
        return terms;
    }

    internal static void WriteXml(Stream output, Project project, ProjectConfig projectConfig, CdiscDataType type,
        IReadOnlyList<Dataset> datasets, IReadOnlyList<Variable> variables,
        IReadOnlyList<ValueLevel> valueLevels, IReadOnlyDictionary<int, List<WhereClause>> whereByValueLevel,
        IReadOnlyList<CodeList> codeLists, IReadOnlyList<Term> terms,
        IReadOnlyList<Models.Dictionary> dictionaries, IReadOnlyList<Method> methods,
        IReadOnlyList<Comment> comments, IReadOnlyList<Document> documents)
    {
        var standard = type == CdiscDataType.Sdtm ? "SDTMIG" : "ADaMIG";
        var version = type == CdiscDataType.Sdtm ? Description(projectConfig.SdtmIgVersion) : Description(projectConfig.AdamIgVersion);
        var study = Part(project.ProtocolCode, "STUDY");
        var fileOid = $"{study}.{standard}.{version}";
        var lang = projectConfig.Language == Language.Zh ? "zh" : "en";
        var settings = new XmlWriterSettings
        {
            Encoding = new UTF8Encoding(false), Indent = true, IndentChars = "   ",
            NewLineChars = "\r\n", NewLineHandling = NewLineHandling.Replace, CloseOutput = false
        };

        using var w = XmlWriter.Create(output, settings);
        w.WriteStartDocument();
        w.WriteProcessingInstruction("xml-stylesheet", "type=\"text/xsl\" href=\"define2-1-0.xsl\"");
        w.WriteStartElement("ODM", Odm);
        w.WriteAttributeString("xmlns", "xlink", null, XLink);
        w.WriteAttributeString("xmlns", Odm);
        w.WriteAttributeString("xmlns", "def", null, Def);
        w.WriteAttributeString("ODMVersion", "1.3.2");
        w.WriteAttributeString("FileType", "Snapshot");
        w.WriteAttributeString("FileOID", fileOid);
        w.WriteAttributeString("CreationDateTime", DateTimeOffset.Now.ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture));
        w.WriteAttributeString("SourceSystem", "PatChes");
        w.WriteAttributeString("SourceSystemVersion", Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "Unknown");
        w.WriteAttributeString("def", "Context", Def, "Submission");

        w.WriteStartElement("Study", Odm); w.WriteAttributeString("OID", fileOid);
        w.WriteStartElement("GlobalVariables", Odm);
        Element(w, "StudyName", project.ProtocolCode); Element(w, "StudyDescription", project.ProtocolDescription); Element(w, "ProtocolName", project.ProtocolCode);
        w.WriteEndElement();
        w.WriteStartElement("MetaDataVersion", Odm);
        w.WriteAttributeString("OID", $"MDV.{fileOid}"); w.WriteAttributeString("Name", $"Study {study} Data Definitions");
        w.WriteAttributeString("def", "DefineVersion", Def, "2.1.0");
        WriteStandards(w, type, standard, version, codeLists);
        WriteDocuments(w, documents);
        var variablesByDataset = variables.ToLookup(x => x.DatasetName, StringComparer.OrdinalIgnoreCase);
        var levels = PrepareValueLevels(valueLevels, whereByValueLevel, variablesByDataset);
        WriteValueLists(w, levels);
        WriteWhereClauses(w, levels);
        WriteItemGroups(w, datasets, variablesByDataset, standard, version, lang);
        WriteItems(w, datasets, variables, levels, dictionaries,
            FindAnnotatedCrf(documents)?.UniqueId, lang);
        WriteCodeLists(w, type, codeLists, terms, dictionaries, lang);
        WriteMethods(w, methods, documents, lang);
        WriteComments(w, comments, documents, lang);
        WriteLeaves(w, documents);
        w.WriteEndElement(); w.WriteEndElement(); w.WriteEndElement(); w.WriteEndDocument();
    }

    private static void WriteStandards(XmlWriter w, CdiscDataType type, string standard, string version, IReadOnlyList<CodeList> lists)
    {
        w.WriteStartElement("def", "Standards", Def);
        // 每个 CodeList 由自己的 Terminology 决定引用哪个 CT 标准版本，这里为用到的每个版本
        // 各声明一个 def:Standard，避免 CodeList 的 StandardOID 指向不存在的标准。
        var ctVersions = lists
            .Select(list => list.Terminology)
            .Where(terminology => !string.IsNullOrWhiteSpace(terminology))
            .Select(terminology => TerminologyVersion(terminology!))
            .Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (var ctVersion in ctVersions)
        {
            w.WriteStartElement("def", "Standard", Def); Attr(w, "OID", ControlledTerminologyStandardOid(type, ctVersion));
            Attr(w, "Name", "CDISC/NCI"); Attr(w, "Type", "CT"); Attr(w, "Version", ctVersion); Attr(w, "PublishingSet", type == CdiscDataType.Sdtm ? "SDTM" : "ADaM"); Attr(w, "Status", "FINAL"); w.WriteEndElement();
        }
        w.WriteStartElement("def", "Standard", Def); Attr(w, "OID", ImplementationGuideStandardOid(standard, version)); Attr(w, "Name", standard); Attr(w, "Type", "IG"); Attr(w, "Version", version); Attr(w, "Status", "FINAL"); w.WriteEndElement();
        w.WriteEndElement();
    }

    private static void WriteDocuments(XmlWriter w, IReadOnlyList<Document> documents)
    {
        var acrf = FindAnnotatedCrf(documents);
        if (acrf != null) { w.WriteStartElement("def", "AnnotatedCRF", Def); DocumentRef(w, acrf.UniqueId); w.WriteEndElement(); }
        var rest = documents.Where(x => x != acrf).ToList();
        if (rest.Count == 0) return;
        w.WriteStartElement("def", "SupplementalDoc", Def); foreach (var d in rest) DocumentRef(w, d.UniqueId); w.WriteEndElement();
    }

    private static Document? FindAnnotatedCrf(IEnumerable<Document> documents) =>
        documents.FirstOrDefault(x => string.Equals(x.UniqueId, "acrf", StringComparison.OrdinalIgnoreCase) ||
                                      x.Title?.Contains("Annotated CRF", StringComparison.OrdinalIgnoreCase) == true);

    private static void DocumentRef(XmlWriter w, string? id, string? pages = null)
    {
        if (string.IsNullOrWhiteSpace(id))
            return;

        w.WriteStartElement("def", "DocumentRef", Def);
        Attr(w, "leafID", Leaf(id));
        if (!string.IsNullOrWhiteSpace(pages))
        {
            w.WriteStartElement("def", "PDFPageRef", Def);
            Attr(w, "Type", "PhysicalRef");
            Attr(w, "PageRefs", pages.Trim());
            w.WriteEndElement();
        }
        w.WriteEndElement();
    }

    private static void WriteValueLists(XmlWriter w, IReadOnlyList<ExportValueLevel> levels)
    {
        foreach (var group in levels
                     .Where(x => !string.IsNullOrWhiteSpace(x.Level.Dataset) && !string.IsNullOrWhiteSpace(x.Level.Variable))
                     .GroupBy(x => (x.Level.Dataset, x.Level.Variable)))
        {
            w.WriteStartElement("def", "ValueListDef", Def); Attr(w, "OID", $"VL.{Part(group.Key.Dataset, "DATASET")}.{Part(group.Key.Variable, "VARIABLE")}");
            foreach (var entry in group.OrderBy(x => x.Level.Order))
            {
                var level = entry.Level;
                w.WriteStartElement("ItemRef", Odm); Attr(w, "ItemOID", entry.ItemOid); Attr(w, "OrderNumber", level.Order.ToString(CultureInfo.InvariantCulture)); Attr(w, "Mandatory", YesNo(level.Mandatory)); Optional(w, null, "MethodOID", null, MethodOid(level.MethodUniqueId));
                w.WriteStartElement("def", "WhereClauseRef", Def); Attr(w, "WhereClauseOID", entry.WhereOid); w.WriteEndElement(); w.WriteEndElement();
            }
            w.WriteEndElement();
        }
    }

    private static void WriteWhereClauses(XmlWriter w, IReadOnlyList<ExportValueLevel> levels)
    {
        var written = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in levels)
        {
            if (!written.Add(entry.WhereOid))
                continue;
            var level = entry.Level;
            w.WriteStartElement("def", "WhereClauseDef", Def); Attr(w, "OID", entry.WhereOid);
            foreach (var clause in entry.Clauses)
            {
                w.WriteStartElement("RangeCheck", Odm); Attr(w, "SoftHard", "Soft"); Attr(w, "def", "ItemOID", Def, $"IT.{Part(level.Dataset, "DATASET")}.{Part(clause.Variable, "VARIABLE")}"); Attr(w, "Comparator", Comparator(clause.Comparator));
                foreach (var value in Values(clause.Values)) Element(w, "CheckValue", value);
                w.WriteEndElement();
            }
            w.WriteEndElement();
        }
    }

    private static void WriteItemGroups(XmlWriter w, IReadOnlyList<Dataset> datasets, ILookup<string?, Variable> variablesByDataset, string standard, string version, string lang)
    {
        foreach (var dataset in datasets
                     .OrderBy(x => DatasetClassOrder(x.Class))
                     .ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase))
        {
            var name = Part(dataset.Name, $"DATASET{dataset.Id}");
            w.WriteStartElement("ItemGroupDef", Odm); Attr(w, "OID", $"IG.{name}"); Attr(w, "Domain", DatasetDomain(name)); Attr(w, "Name", name); Attr(w, "Repeating", YesNo(dataset.Repeating)); Attr(w, "IsReferenceData", YesNo(dataset.ReferenceData)); Attr(w, "SASDatasetName", name); Attr(w, "Purpose", "Tabulation");
            Optional(w, "def", "Structure", Def, dataset.Structure);
            if (IsNoData(dataset.HasNoData))
                Attr(w, "def", "HasNoData", Def, "Yes");
            else if (HasArchiveLocation(name, dataset.HasNoData))
                Attr(w, "def", "ArchiveLocationID", Def, $"LF.{name}");
            Attr(w, "def", "StandardOID", Def, ImplementationGuideStandardOid(standard, version)); Optional(w, "def", "CommentOID", Def, Comment(dataset.CommentUniqueId)); Description(w, dataset.Label, lang);
            var variables = variablesByDataset[dataset.Name];
            var keySequences = BuildKeySequences(dataset.KeyVariables, variables);
            foreach (var variable in variables.OrderBy(x => x.Order))
            {
                var variableName = Part(variable.VariableName, "VARIABLE");
                w.WriteStartElement("ItemRef", Odm); Attr(w, "ItemOID", $"IT.{name}.{variableName}"); Attr(w, "Mandatory", variable.Mandatory ?? string.Empty); Attr(w, "OrderNumber", variable.Order.ToString(CultureInfo.InvariantCulture));
                if (keySequences != null && keySequences.TryGetValue(variableName, out var sequence))
                    Attr(w, "KeySequence", sequence.ToString(CultureInfo.InvariantCulture));
                Optional(w, null, "Role", null, variable.Role);
                Optional(w, null, "MethodOID", null, MethodOid(variable.MethodUniqueId));
                if (IsNoData(variable.HasNoData)) Attr(w, "def", "HasNoData", Def, "Yes");
                w.WriteEndElement();
            }
            if (!string.IsNullOrWhiteSpace(dataset.Class))
            {
                w.WriteStartElement("def", "Class", Def);
                Attr(w, "Name", dataset.Class.Trim());
                w.WriteEndElement();
            }
            if (HasArchiveLocation(name, dataset.HasNoData))
            {
                w.WriteStartElement("def", "leaf", Def);
                Attr(w, "ID", $"LF.{name}");
                Attr(w, "xlink", "href", XLink, $"{name.ToLowerInvariant()}.xpt");
                Element(w, "def:title", $"{name.ToLowerInvariant()}.xpt");
                w.WriteEndElement();
            }
            w.WriteEndElement();
        }
    }

    private static void WriteItems(XmlWriter w, IReadOnlyList<Dataset> datasets, IReadOnlyList<Variable> variables, IReadOnlyList<ExportValueLevel> levels, IReadOnlyList<Models.Dictionary> dictionaries, string? annotatedCrfId, string lang)
    {
        var valueLists = levels.Select(x => (new MetadataName(x.Level.Dataset), new MetadataName(x.Level.Variable))).ToHashSet();
        var datasetOrder = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var orderedDatasetIndex = 0;
        foreach (var dataset in datasets
                     .OrderBy(x => DatasetClassOrder(x.Class))
                     .ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase))
        {
            datasetOrder.TryAdd(dataset.Name ?? string.Empty, orderedDatasetIndex++);
        }
        foreach (var v in variables
                     .OrderBy(x => datasetOrder.TryGetValue(x.DatasetName ?? string.Empty, out var order) ? order : int.MaxValue)
                     .ThenBy(x => x.Order))
        {
            var dataset = Part(v.DatasetName, "DATASET"); var name = Part(v.VariableName, "VARIABLE");
            var hasValueList = valueLists.Contains((new MetadataName(v.DatasetName), new MetadataName(v.VariableName)));
            Item(w, $"IT.{dataset}.{name}", name, name, v.DataType, v.Length, v.SignificantDigits, v.Format, v.Label, v.CodeListUniqueId, v.DictionaryUniqueId, v.Origin, v.Source, v.Pages, v.Predecessor, v.CommentUniqueId, hasValueList ? $"VL.{dataset}.{name}" : null, dictionaries, annotatedCrfId, lang);
        }
        foreach (var entry in levels)
        {
            var v = entry.Level;
            var dataset = Part(v.Dataset, "DATASET");
            var itemOid = entry.ItemOid;
            var name = itemOid[("IT." + dataset + ".").Length..];
            var sasFieldName = Part(v.Variable, "VARIABLE");
            Item(w, itemOid, name, sasFieldName, v.Type, v.Length, v.Digits, v.Format, v.Label, v.CodeListUniqueId, v.DictionaryUniqueId, v.Origin, v.Source, v.Pages, v.Predecessor, v.CommentUniqueId, null, dictionaries, annotatedCrfId, lang);
        }
    }

    private static void Item(XmlWriter w, string oid, string name, string sasFieldName, string? dataType, int? length, int? digits, string? format, string? label, string? codeList, string? dictionaryId, string? origin, string? source, string? pages, string? predecessor, string? comment, string? valueList, IReadOnlyList<Models.Dictionary> dictionaries, string? annotatedCrfId, string lang)
    {
        w.WriteStartElement("ItemDef", Odm); Attr(w, "OID", oid); Attr(w, "Name", name); Attr(w, "DataType", DataType(dataType)); Optional(w, null, "Length", null, length?.ToString(CultureInfo.InvariantCulture)); Optional(w, null, "SignificantDigits", null, digits?.ToString(CultureInfo.InvariantCulture)); Attr(w, "SASFieldName", sasFieldName); Optional(w, "def", "DisplayFormat", Def, format); Optional(w, "def", "CommentOID", Def, Comment(comment)); Description(w, label, lang);
        if (!string.IsNullOrWhiteSpace(codeList))
        {
            w.WriteStartElement("CodeListRef", Odm);
            Attr(w, "CodeListOID", $"CL.{Part(codeList, "CODELIST")}");
            w.WriteEndElement();
        }
        else if (!string.IsNullOrWhiteSpace(dictionaryId) && dictionaries.Any(x => string.Equals(x.UniqueId, dictionaryId, StringComparison.OrdinalIgnoreCase)))
        {
            w.WriteStartElement("CodeListRef", Odm);
            Attr(w, "CodeListOID", $"CL.{Part(dictionaryId, "DICTIONARY")}");
            w.WriteEndElement();
        }
        if (!string.IsNullOrWhiteSpace(origin) || !string.IsNullOrWhiteSpace(source) ||
            !string.IsNullOrWhiteSpace(predecessor) || !string.IsNullOrWhiteSpace(pages))
        {
            w.WriteStartElement("def", "Origin", Def);
            Attr(w, "Type", string.IsNullOrWhiteSpace(origin) ? "Other" : origin);
            Optional(w, null, "Source", null, source);
            if (string.Equals(origin, "Predecessor", StringComparison.OrdinalIgnoreCase))
                Description(w, predecessor, lang);
            if (!string.IsNullOrWhiteSpace(pages))
            {
                // Page references apply regardless of the origin type.


                DocumentRef(w, annotatedCrfId, pages);
            }
            w.WriteEndElement();
        }
        if (!string.IsNullOrWhiteSpace(valueList)) { w.WriteStartElement("def", "ValueListRef", Def); Attr(w, "ValueListOID", valueList); w.WriteEndElement(); }
        w.WriteEndElement();
    }

    private static void WriteCodeLists(XmlWriter w, CdiscDataType type, IReadOnlyList<CodeList> lists, IReadOnlyList<Term> terms, IReadOnlyList<Models.Dictionary> dictionaries, string lang)
    {
        foreach (var dictionary in dictionaries)
        {
            w.WriteStartElement("CodeList", Odm);
            Attr(w, "OID", $"CL.{Part(dictionary.UniqueId, "DICTIONARY")}");
            Attr(w, "Name", dictionary.Name ?? Part(dictionary.UniqueId, "DICTIONARY"));
            Attr(w, "DataType", DataType(dictionary.DataType));
            w.WriteStartElement("ExternalCodeList", Odm);
            Attr(w, "Dictionary", dictionary.DictionaryName ?? dictionary.Name ?? Part(dictionary.UniqueId, "DICTIONARY"));
            Attr(w, "Version", dictionary.Version ?? string.Empty);
            w.WriteEndElement();
            w.WriteEndElement();
        }

        var termsByList = terms.ToLookup(x => x.CodeListId);
        foreach (var list in lists)
        {
            w.WriteStartElement("CodeList", Odm); Attr(w, "OID", $"CL.{Part(list.UniqueId, "CODELIST")}"); Attr(w, "Name", list.Name ?? Part(list.UniqueId, "CODELIST")); Attr(w, "DataType", DataType(list.Type)); Optional(w, "def", "CommentOID", Def, Comment(list.CommentUniqueId));
            // 是否引用 CT 标准由该 CodeList 自己的 Terminology 决定：为空即非标准术语表，
            // 标成 def:IsNonStandard，预览时显示 [Non Standard]。
            var terminologyVersion = string.IsNullOrWhiteSpace(list.Terminology)
                ? null
                : TerminologyVersion(list.Terminology);
            if (terminologyVersion != null)
                Attr(w, "def", "StandardOID", Def, ControlledTerminologyStandardOid(type, terminologyVersion));
            else
                Attr(w, "def", "IsNonStandard", Def, "Yes");
            var listTerms = termsByList[list.Id].OrderBy(x => x.Order).ToList();
            var isEnumeratedList = listTerms.All(x => string.IsNullOrWhiteSpace(x.DecodedValue));
            if (listTerms.Count == 0)
            {
                w.WriteStartElement("EnumeratedItem", Odm);
                Attr(w, "CodedValue", string.Empty);
                if (terminologyVersion != null)
                    Attr(w, "def", "ExtendedValue", Def, "Yes");
                w.WriteEndElement();
            }
            foreach (var term in listTerms)
            {
                w.WriteStartElement(isEnumeratedList ? "EnumeratedItem" : "CodeListItem", Odm); Attr(w, "CodedValue", term.Name); Attr(w, "OrderNumber", term.Order.ToString(CultureInfo.InvariantCulture));
                // 只有引用了 CT 标准的 CodeList 才谈得上"扩展值"：非标准术语表中的值不打 [*]。
                if (terminologyVersion != null && string.IsNullOrWhiteSpace(term.Code) && !string.IsNullOrWhiteSpace(term.Name))
                    Attr(w, "def", "ExtendedValue", Def, "Yes");
                if (!isEnumeratedList && !string.IsNullOrWhiteSpace(term.DecodedValue)) { w.WriteStartElement("Decode", Odm); Translated(w, term.DecodedValue, lang); w.WriteEndElement(); }
                if (!string.IsNullOrWhiteSpace(term.Code))
                {
                    w.WriteStartElement("Alias", Odm); Attr(w, "Name", term.Code); Attr(w, "Context", "nci:ExtCodeID"); w.WriteEndElement();
                }
                w.WriteEndElement();
            }
            if (!string.IsNullOrWhiteSpace(list.Code))
            {
                w.WriteStartElement("Alias", Odm); Attr(w, "Name", list.Code); Attr(w, "Context", "nci:ExtCodeID"); w.WriteEndElement();
            }
            w.WriteEndElement();
        }
    }

    private static void WriteMethods(XmlWriter w, IReadOnlyList<Method> methods, IReadOnlyList<Document> documents, string lang)
    {
        foreach (var method in methods)
        {
            w.WriteStartElement("MethodDef", Odm);
            Attr(w, "OID", $"MT.{Part(method.UniqueId, "METHOD")}");
            Attr(w, "Name", method.Name ?? Part(method.UniqueId, "METHOD"));
            Attr(w, "Type", method.Type ?? "Computation");
            Description(w, method.Description, lang);
            if (!string.IsNullOrWhiteSpace(method.ExpressionCode))
            {
                w.WriteStartElement("FormalExpression", Odm);
                Optional(w, null, "Context", null, method.ExpressionContext);
                w.WriteString(method.ExpressionCode);
                w.WriteEndElement();
            }
            if (DocumentExists(documents, method.DocumentUniqueId))
                DocumentRef(w, method.DocumentUniqueId, method.Pages);
            w.WriteEndElement();
        }
    }

    private static void WriteComments(XmlWriter w, IReadOnlyList<Comment> comments, IReadOnlyList<Document> documents, string lang)
    {
        foreach (var comment in comments)
        {
            w.WriteStartElement("def", "CommentDef", Def);
            Attr(w, "OID", $"COM.{Part(comment.UniqueId, "COMMENT")}");
            Description(w, comment.Description, lang);
            if (DocumentExists(documents, comment.DocumentUniqueId))
                DocumentRef(w, comment.DocumentUniqueId, comment.Pages);
            w.WriteEndElement();
        }
    }

    private static void WriteLeaves(XmlWriter w, IReadOnlyList<Document> documents)
    {
        foreach (var d in documents) { w.WriteStartElement("def", "leaf", Def); Attr(w, "ID", Leaf(d.UniqueId)); Attr(w, "xlink", "href", XLink, d.Href ?? string.Empty); Element(w, "def:title", d.Title ?? d.Href ?? d.UniqueId); w.WriteEndElement(); }
    }

    private static void Description(XmlWriter w, string? value, string lang) { if (string.IsNullOrWhiteSpace(value)) return; w.WriteStartElement("Description", Odm); Translated(w, value, lang); w.WriteEndElement(); }
    private static void Translated(XmlWriter w, string? value, string lang) { w.WriteStartElement("TranslatedText", Odm); w.WriteString(value ?? string.Empty); w.WriteEndElement(); }
    private static void Element(XmlWriter w, string name, string? value) { if (name.StartsWith("def:", StringComparison.Ordinal)) w.WriteElementString("def", name[4..], Def, value ?? string.Empty); else w.WriteElementString(name, Odm, value ?? string.Empty); }
    private static void Attr(XmlWriter w, string name, string value) => w.WriteAttributeString(name, value);
    private static void Attr(XmlWriter w, string prefix, string name, string ns, string value) => w.WriteAttributeString(prefix, name, ns, value);
    private static void Optional(XmlWriter w, string? prefix, string name, string? ns, string? value) { if (!string.IsNullOrWhiteSpace(value)) w.WriteAttributeString(prefix, name, ns, value.Trim()); }

    private static Dictionary<string, int>? BuildKeySequences(string? keyVariables, IEnumerable<Variable> variables)
    {
        if (string.IsNullOrWhiteSpace(keyVariables))
            return null;

        var existing = variables.Select(x => x.VariableName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var sequences = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var position = 0;
        foreach (var key in keyVariables.Split([',', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            // A valid duplicate consumes a position, but only its first occurrence is emitted.
            if (existing.Contains(key))
                sequences.TryAdd(key, ++position);
        }
        return sequences;
    }

    private static bool DocumentExists(IEnumerable<Document> documents, string? uniqueId) =>
        !string.IsNullOrWhiteSpace(uniqueId) &&
        documents.Any(x => string.Equals(x.UniqueId, uniqueId, StringComparison.OrdinalIgnoreCase));

    private static string ImplementationGuideStandardOid(string standard, string version) =>
        $"STD.{OidPart(standard, "STANDARD")} {OidPart(version, "VERSION")}";

    private static string ControlledTerminologyStandardOid(CdiscDataType type, string version) =>
        $"STD.{(type == CdiscDataType.Sdtm ? "SDTM" : "ADaM")} {OidPart(version, "VERSION")}";

    private static string OidPart(string? value, string fallback) =>
        Regex.Replace(Part(value, fallback), @"\s+", " ");

    private static string Part(string? value, string fallback) => string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
    private static string? MethodOid(string? value) => string.IsNullOrWhiteSpace(value) ? null : $"MT.{Part(value, "METHOD")}";
    private static int DatasetClassOrder(string? value) => value?.Trim().ToUpperInvariant() switch
    {
        "TRIAL DESIGN" => 0,
        "SPECIAL PURPOSE" => 1,
        "INTERVENTIONS" => 2,
        "EVENTS" => 3,
        "FINDINGS" => 4,
        "FINDINGS ABOUT" => 5,
        "RELATIONSHIP" => 6,
        _ => 7
    };
    private static string DatasetDomain(string name) => name.StartsWith("SUPP", StringComparison.OrdinalIgnoreCase) && name.Length == 6 ? name[4..] : name;
    private static bool HasTransportLeaf(string name) => string.Equals(name, "SU", StringComparison.OrdinalIgnoreCase) || string.Equals(name, "SR", StringComparison.OrdinalIgnoreCase);
    private static bool HasArchiveLocation(string name, string? hasNoData) => !IsNoData(hasNoData) || HasTransportLeaf(name);
    private static bool IsNoData(string? value) => string.Equals(YesNo(value), "Yes", StringComparison.Ordinal);
    private static string Comment(string? value) => string.IsNullOrWhiteSpace(value) ? string.Empty : $"COM.{Part(value, "COMMENT")}";
    private static string Leaf(string? value) => $"LF.{Part(value, "DOCUMENT")}";
    private static string YesNo(string? value) => string.Equals(value, "Yes", StringComparison.OrdinalIgnoreCase) || string.Equals(value, "true", StringComparison.OrdinalIgnoreCase) || value == "1" ? "Yes" : "No";
    private static string DataType(string? value) => value?.Trim().ToLowerInvariant() switch { "char" or "character" or "string" => "text", "num" or "numeric" or "decimal" => "float", "integer" => "integer", "date" => "date", "datetime" => "datetime", "durationdatetime" => "durationDatetime", "time" => "time", var x when !string.IsNullOrWhiteSpace(x) => x, _ => "text" };
    private static string Comparator(string? value) => value?.Trim().ToUpperInvariant() switch { "=" or "==" => "EQ", "!=" or "<>" => "NE", ">" => "GT", ">=" => "GE", "<" => "LT", "<=" => "LE", var x when !string.IsNullOrWhiteSpace(x) => x, _ => "EQ" };
    private static IEnumerable<string> Values(string? value) => string.IsNullOrWhiteSpace(value) ? [string.Empty] : value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    // Match raw nullable names case-insensitively without merging null, empty and fallback names.
    private readonly record struct MetadataName(string? Value)
    {
        public bool Equals(MetadataName other) => StringComparer.OrdinalIgnoreCase.Equals(Value, other.Value);
        public override int GetHashCode() => Value?.GetHashCode(StringComparison.OrdinalIgnoreCase) ?? 0;
    }

    private sealed record ExportValueLevel(ValueLevel Level, IReadOnlyList<WhereClause> Clauses, string ItemOid, string WhereOid);

    private static List<ExportValueLevel> PrepareValueLevels(IReadOnlyList<ValueLevel> levels,
        IReadOnlyDictionary<int, List<WhereClause>> whereById, ILookup<string?, Variable> variablesByDataset)
    {
        var result = new List<ExportValueLevel>(levels.Count);
        var orders = new Dictionary<MetadataName, Dictionary<string, int>>();
        foreach (var level in levels)
        {
            var clauses = whereById.TryGetValue(level.Id, out var stored) && stored.Count > 0
                ? stored : ParseWhereClause(level.WhereClause);
            if (clauses.Count == 0)
                continue;

            var key = new MetadataName(level.Dataset);
            if (!orders.TryGetValue(key, out var orderByVariable))
            {
                orderByVariable = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                foreach (var variable in variablesByDataset[level.Dataset])
                    orderByVariable.TryAdd(variable.VariableName ?? string.Empty, variable.Order);
                orders.Add(key, orderByVariable);
            }

            // Only OIDs follow variable order; RangeCheck uses the original clauses of the first matching level.
            var dataset = Part(level.Dataset, "DATASET");
            var ordered = clauses.OrderBy(x => orderByVariable.GetValueOrDefault(x.Variable ?? string.Empty, int.MaxValue)).ToArray();
            var descriptors = ordered.Select(x => $"{dataset}.{Part(x.Variable, "VARIABLE")}.{Comparator(x.Comparator)}");
            var suffix = string.Join('.', descriptors.Append(string.Concat(ordered.Select(OidValues))));
            result.Add(new ExportValueLevel(level, clauses,
                $"IT.{dataset}.{Part(level.Variable, "VARIABLE")}.{suffix}", $"WC.{suffix}"));
        }
        return result;
    }

    private static string OidValues(WhereClause clause) =>
        IsInOperator(clause.Comparator) ? string.Concat(Values(clause.Values)) : Part(clause.Values, "VALUE");

    private static bool IsInOperator(string? comparator) =>
        Regex.IsMatch(comparator?.Trim() ?? string.Empty, @"^(?:NOT\s+)?IN$", RegexOptions.IgnoreCase);

    private static List<WhereClause> ParseWhereClause(string? expression)
    {
        if (string.IsNullOrWhiteSpace(expression))
            return [];

        var clauses = new List<WhereClause>();
        foreach (var part in Regex.Split(expression.Trim(), @"\s+AND\s+", RegexOptions.IgnoreCase))
        {
            var match = Regex.Match(part.Trim(),
                @"^(?<variable>(?:[A-Za-z_][A-Za-z0-9_]*\.)?[A-Za-z_][A-Za-z0-9_]*)\s+(?<comparator>EQ|NE|LT|LE|GT|GE|IN|NOT\s*IN|IS\s+NULL|IS\s+NOT\s+NULL|=|!=|<=|<|>=|>)\s*(?<values>.*)$",
                RegexOptions.IgnoreCase);
            if (!match.Success)
                continue;

            clauses.Add(new WhereClause
            {
                Variable = match.Groups["variable"].Value.Split('.').Last(),
                Comparator = match.Groups["comparator"].Value,
                Values = UnwrapOuterParentheses(match.Groups["values"].Value.Trim())
            });
        }
        return clauses;
    }

    private static string UnwrapOuterParentheses(string value) =>
        value.Length >= 2 && value[0] == '(' && value[^1] == ')' ? value[1..^1].Trim() : value;

    private static string TerminologyVersion(string value)
    {
        var match = Regex.Match(value.Trim(), @"(?<version>\d{4}-\d{2}-\d{2})$");
        return match.Success ? match.Groups["version"].Value : value.Trim();
    }

    private static string NormalizeXmlFormatting(string xml)
    {
        xml = xml.Replace("<?xml version=\"1.0\" encoding=\"utf-8\"?>", "<?xml version=\"1.0\" encoding=\"UTF-8\"?>", StringComparison.Ordinal);
        return xml.Replace(" />", "/>", StringComparison.Ordinal);
    }

    private static string Description<T>(T value) where T : struct, Enum => typeof(T).GetField(value.ToString())?.GetCustomAttribute<DescriptionAttribute>()?.Description ?? value.ToString();

    private static void FillMissingValueLevelCodeListUniqueIds(
        IEnumerable<ValueLevel> valueLevels,
        IReadOnlyList<CodeList> codeLists,
        IReadOnlyList<Models.Dictionary> dictionaries)
    {
        var uniqueIdById = codeLists
            .Where(codeList => codeList.Id > 0 && !string.IsNullOrWhiteSpace(codeList.UniqueId))
            .GroupBy(codeList => codeList.Id)
            .ToDictionary(group => group.Key, group => group.First().UniqueId);
        var dictionaryUniqueIdById = dictionaries
            .Where(dictionary => dictionary.Id > 0 && !string.IsNullOrWhiteSpace(dictionary.UniqueId))
            .GroupBy(dictionary => dictionary.Id)
            .ToDictionary(group => group.Key, group => group.First().UniqueId);

        foreach (var valueLevel in valueLevels)
        {
            // 引用的可能是 codelist，也可能是 dictionary（两者都存在 CodeListUniqueId 里）。
            if (valueLevel.DictionaryId > 0 && dictionaryUniqueIdById.TryGetValue(valueLevel.DictionaryId, out var dictionaryUniqueId))
            {
                valueLevel.DictionaryUniqueId = dictionaryUniqueId;
                valueLevel.CodeListUniqueId = dictionaryUniqueId;
                continue;
            }

            if (!string.IsNullOrWhiteSpace(valueLevel.CodeListUniqueId))
                continue;

            if (valueLevel.CodeListId > 0 && uniqueIdById.TryGetValue(valueLevel.CodeListId, out var uniqueId))
                valueLevel.CodeListUniqueId = uniqueId;
            else if (valueLevel.CodeList != null)
                valueLevel.CodeListUniqueId = valueLevel.CodeList.UniqueId;
        }
    }
}
