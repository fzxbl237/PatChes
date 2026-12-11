using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;
using LiteDB;
using PatChes.Models;
using PatChes.Models.Enums;
using PatChes.Models.Settings;
using PatChes.Services.Interface;
using Pinnacle21.Validator.Api;
using Pinnacle21.Validator.Api.Model;
using SqlSugar;

namespace PatChes.Services;

public sealed class DefineXmlValidationService(
    IDefineXmlExportService defineXmlExportService,
    ICurrentProjectService currentProjectService,
    SqlSugarScope sqlSugar,
    ILiteDatabase liteDatabase,
    IDefineValidator defineValidator) : IDefineXmlValidationService
{
    private const string EntityType = "Define";
    private static readonly XNamespace XLink = "http://www.w3.org/1999/xlink";
    private static readonly Regex StylesheetHrefPattern = new(
        """href=["'](?<href>.*?)["']""",
        RegexOptions.CultureInvariant);
    private static readonly Regex EngineDisplayPattern = new(
        @"^(?<agency>[A-Za-z]+)(?:\s+Legacy)?\s*\((?<version>[^)]+)\)$",
        RegexOptions.CultureInvariant);

    public async Task<DefineXmlValidationResult> ValidateAsync()
    {
        var project = currentProjectService.CurrentProject
            ?? throw new InvalidOperationException("Please select a project before validating Define XML.");
        var cdiscDataType = currentProjectService.CdiscDataType;

        // SQLite and LiteDB do synchronous work, including waiting for locks. Keep the whole pipeline off the UI thread.
        return await Task.Run(() => ValidateProjectAsync(project, cdiscDataType)).ConfigureAwait(false);
    }

    private async Task<DefineXmlValidationResult> ValidateProjectAsync(Project project, CdiscDataType cdiscDataType)
    {
        var projectConfig = await sqlSugar.GetConnectionScope("project")
            .Queryable<ProjectConfig>()
            .FirstAsync(x => x.ProjectId == project.Id)
            ?? new ProjectConfig { ProjectId = project.Id };
        var xml = await defineXmlExportService.GenerateXmlAsync(project, cdiscDataType);
        var config = await CreateConfigurationAsync(xml, projectConfig);
        var validationRoot = Path.Combine(Path.GetTempPath(), $"patches-define-{Guid.NewGuid():N}");
        var sourceDirectory = Path.Combine(validationRoot, "source");
        var sourcePath = Path.Combine(sourceDirectory, "define.xml");
        ValidationResult validationResult;
        try
        {
            Directory.CreateDirectory(sourceDirectory);
            await File.WriteAllTextAsync(sourcePath, xml);
            await StageReferencedFilesAsync(validationRoot, sourceDirectory, project.Id, cdiscDataType, xml);
            using var validation = defineValidator.Prepare(new SourceOptions
            {
                Source = sourcePath,
                Name = "DEFINE"
            }, config);
            validationResult = await validation.RunAsync();
        }
        finally
        {
            if (Directory.Exists(validationRoot))
                Directory.Delete(validationRoot, recursive: true);
        }

        if (!validationResult.CompletedSuccessfully)
            throw new InvalidOperationException("Define XML validation could not be completed.", validationResult.Cause);
        var now = DateTime.UtcNow;
        var contextResolver = DefineIssueContextResolver.Create(xml);
        var issues = validationResult.Diagnostics.Select(diagnostic =>
        {
            var context = ResolveContext(diagnostic, contextResolver);
            return new DefineIssue
            {
                ProjectId = project.Id,
                CdiscDataType = cdiscDataType,
                Domain = EntityType.ToUpperInvariant(),
                Variables = context.Variables,
                Values = context.Values,
                Pinnacle21Id = diagnostic.Rule.Id,
                Message = diagnostic.Rule.Message,
                Severity = Severity(diagnostic),
                CreatedAt = now,
                UpdatedAt = now
            };
        }).ToList();

        // Keep the writes on the same concrete provider as the transaction, even across awaits.
        var projectDb = sqlSugar.GetConnectionScope("project").ScopedContext;
        var transaction = await projectDb.Ado.UseTranAsync(async () =>
        {
            await projectDb.Deleteable<DefineIssue>()
                .Where(x => x.ProjectId == project.Id &&
                            x.CdiscDataType == cdiscDataType)
                .ExecuteCommandAsync();

            if (issues.Count > 0)
                await projectDb.Insertable(issues).ExecuteCommandAsync();
        });

        if (!transaction.IsSuccess)
            throw new InvalidOperationException("Failed to save Define XML validation issues.", transaction.ErrorException);

        return new DefineXmlValidationResult(
            issues.Count(issue => issue.Severity == "Error"),
            issues.Count(issue => issue.Severity == "Warning"),
            validationResult.Diagnostics.Select(diagnostic => new DefineXmlValidationIssue(
                Location(diagnostic),
                diagnostic.Rule.Message,
                Severity(diagnostic),
                diagnostic.Rule.Id)).ToList());
    }

    private async Task<ConfigOptions> CreateConfigurationAsync(string xml, ProjectConfig projectConfig)
    {
        var (engineVersion, agency, engineDisplayName) = ParseEngine(projectConfig.ValidationEngine);
        var sdtmCtVersion = string.IsNullOrWhiteSpace(projectConfig.SdtmCtVersion)
            ? ProjectConfig.DefaultSdtmCtVersion
            : projectConfig.SdtmCtVersion.Trim();
        var configuredDataStandard = ResolveConfiguredDataStandard(engineVersion, projectConfig.DataStandardVersion);

        XNamespace def = "http://www.cdisc.org/ns/def/v2.1";
        var standards = XDocument.Parse(xml).Descendants(def + "Standard").ToList();
        var standardFiles = new Dictionary<string, string>(StringComparer.Ordinal);
        var terminologyFiles = new Dictionary<string, string>(StringComparer.Ordinal);
        var terminologies = new Dictionary<string, TerminologySet>(StringComparer.Ordinal);
        var terminologyCache = new Dictionary<(bool Adam, string Version), TerminologySet?>();
        foreach (var standard in standards)
        {
            var oid = (string?)standard.Attribute("OID")
                ?? throw new InvalidDataException("A Define XML standard is missing its OID.");
            var version = (string?)standard.Attribute("Version") ?? string.Empty;
            if ((string?)standard.Attribute("Type") == "IG")
            {
                var name = (string?)standard.Attribute("Name") switch
                {
                    "SDTMIG" => "SDTM-IG",
                    "ADaMIG" => "ADaM-IG",
                    var value => throw new InvalidDataException($"Unsupported implementation guide: {value}.")
                };
                var igFile = TryConfigurationFile(engineVersion, $"{name} {version} ({agency}).xml")
                    ?? TryConfigurationFile(engineVersion, $"{name} {version} (FDA).xml")
                    ?? configuredDataStandard
                    ?? ConfigurationFile(engineVersion, $"{name} {version} ({agency}).xml");
                standardFiles.Add(oid, igFile);
            }
            else if ((string?)standard.Attribute("Type") == "CT")
            {
                var publishingSet = (string?)standard.Attribute("PublishingSet");
                if (publishingSet is not ("SDTM" or "ADaM"))
                    throw new InvalidDataException($"Unsupported controlled terminology publishing set: {publishingSet}.");
                if (publishingSet == "SDTM")
                {
                    var ctVersion = string.IsNullOrWhiteSpace(version)
                        ? sdtmCtVersion
                        : version.Trim();
                    var sdtmTerminology = await TryLoadTerminologyAsync(ctVersion, adam: false, terminologyCache)
                        ?? throw new InvalidDataException($"SDTM controlled terminology version '{ctVersion}' was not found in cdisc_setting.db.");
                    terminologies.Add(oid, sdtmTerminology);
                }
                else
                {
                    var ctVersion = string.IsNullOrWhiteSpace(version) ? null : version.Trim();
                    var adamTerminology = await TryLoadTerminologyAsync(ctVersion, adam: true, terminologyCache);
                    if (adamTerminology is not null)
                    {
                        terminologies.Add(oid, adamTerminology);
                    }
                    else
                    {
                        terminologyFiles.Add(oid, ConfigurationFile("data", "CDISC", publishingSet, version,
                            $"{publishingSet} Terminology.odm.xml"));
                    }
                }
            }
        }

        var defaultTerminologies = new List<TerminologySet>();
        var defaultSdtmTerminology = await TryLoadTerminologyAsync(sdtmCtVersion, adam: false, terminologyCache);
        if (defaultSdtmTerminology is not null)
            defaultTerminologies.Add(defaultSdtmTerminology);

        var dataStandard = configuredDataStandard
            ?? standardFiles.Values.FirstOrDefault()
            ?? throw new InvalidDataException("Define XML does not declare an implementation guide.");
        var defineConfigFile = ResolveDefineConfigurationFile(engineVersion, agency);
        var config = new ConfigOptions
        {
            ConfigurationFiles = [defineConfigFile, dataStandard],
            StandardFiles = standardFiles,
            TerminologyFiles = terminologyFiles,
            Terminologies = terminologies,
            DefaultTerminologies = defaultTerminologies,
            ConfigurationDocumentLoader = path => P21ConfigStore.TryLoadByPath(path)
        };
        config.SetProperty("Engine", engineDisplayName);
        config.SetProperty("Standard", "Define-XML");
        config.SetProperty("DataStandard", Path.GetFileNameWithoutExtension(dataStandard));
        config.SetProperty("CDISC SDTM CT.Version", sdtmCtVersion);
        config.SetProperty("DefineXMLTerminology", ConfigurationFile("data", "CDISC", "Define-XML", "2.1.0",
            "Define-XML Terminology.odm.xml"));
        return config;
    }

    private async Task<TerminologySet?> TryLoadTerminologyAsync(
        string? version,
        bool adam,
        Dictionary<(bool Adam, string Version), TerminologySet?> cache)
    {
        var normalized = version?.Trim() ?? string.Empty;
        var cacheKey = (adam, normalized);
        if (cache.TryGetValue(cacheKey, out var cached))
            return cached;

        var requestedVersion = normalized.Length == 0 ? null : normalized;
        TerminologySet? loaded;
        if (sqlSugar.AsTenant().IsAnyConnection("setting"))
        {
            loaded = await ProjectTerminology.LoadAsync(
                sqlSugar.AsTenant().GetConnectionScope("setting"),
                requestedVersion,
                adam);
        }
        else
        {
            var dbPath = Path.Combine(AppContext.BaseDirectory, "Assets", "cdisc_setting.db");
            if (!File.Exists(dbPath))
                throw new FileNotFoundException("Bundled setting database cdisc_setting.db was not found.", dbPath);

            using var fallbackDb = new SqlSugarClient(new ConnectionConfig
            {
                DbType = DbType.Sqlite,
                ConnectionString = $"DataSource={dbPath};Mode=ReadOnly;Pooling=False",
                IsAutoCloseConnection = true
            });
            loaded = await ProjectTerminology.LoadAsync(fallbackDb, requestedVersion, adam);
        }

        cache[cacheKey] = loaded;
        return loaded;
    }

    private static (string Version, string Agency, string DisplayName) ParseEngine(string? configuredEngine)
    {
        var value = string.IsNullOrWhiteSpace(configuredEngine)
            ? ProjectConfig.DefaultValidationEngine
            : configuredEngine.Trim();
        var match = EngineDisplayPattern.Match(value);
        if (match.Success)
        {
            var agency = match.Groups["agency"].Value;
            var version = match.Groups["version"].Value.Trim();
            return (version, agency, value);
        }

        return (value, "FDA", $"FDA ({value})");
    }

    private static string? ResolveConfiguredDataStandard(string engineVersion, string? dataStandardVersion)
    {
        if (string.IsNullOrWhiteSpace(dataStandardVersion))
            return null;

        var fileName = dataStandardVersion.Trim();
        if (!fileName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
            fileName += ".xml";

        return ConfigurationFile(engineVersion, fileName);
    }

    private static string ResolveDefineConfigurationFile(string engineVersion, string agency) =>
        TryConfigurationFile(engineVersion, $"Define-XML 2.1 ({agency}).xml")
        ?? TryConfigurationFile(engineVersion, $"Define.xml ({agency}).xml")
        ?? TryConfigurationFile(engineVersion, "Define-XML 2.1 (FDA).xml")
        ?? TryConfigurationFile(engineVersion, "Define.xml (FDA).xml")
        ?? ConfigurationFile(engineVersion, $"Define-XML 2.1 ({agency}).xml");

    private static string? TryConfigurationFile(params string[] parts)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "configs", Path.Combine(parts));
        if (parts.Length == 2 && P21ConfigStore.HasConfig(parts[0], parts[1]))
            return path;
        if (parts.Length > 1 &&
            string.Equals(parts[^1], P21ConfigStore.DefineTerminologyFileName, StringComparison.OrdinalIgnoreCase) &&
            P21ConfigStore.HasDefineTerminology())
        {
            return path;
        }
        return File.Exists(path) ? path : null;
    }

    private async Task StageReferencedFilesAsync(
        string validationRoot,
        string sourceDirectory,
        int projectId,
        CdiscDataType dataType,
        string xml)
    {
        var stylesheet = Path.Combine(AppContext.BaseDirectory, "Assets", "define2-1-0.xsl");
        File.Copy(stylesheet, Path.Combine(sourceDirectory, "define2-1-0.xsl"), overwrite: true);

        var document = XDocument.Parse(xml);
        var hrefs = document.Descendants()
            .Attributes(XLink + "href")
            .Select(attribute => attribute.Value)
            .Concat(document.Nodes().OfType<XProcessingInstruction>()
                .Where(instruction => instruction.Target == "xml-stylesheet")
                .Select(instruction => StylesheetHrefPattern.Match(instruction.Data))
                .Where(match => match.Success)
                .Select(match => match.Groups["href"].Value))
            .Distinct(StringComparer.OrdinalIgnoreCase);
        var transportType = dataType == CdiscDataType.Sdtm ? ProjectFileType.Sdtm : ProjectFileType.Adam;
        var projectFiles = liteDatabase.GetCollection<ProjectFile>("project_files")
            .Find(file => file.ProjectId == projectId)
            .Where(file => file.FileType is ProjectFileType.Protocol or ProjectFileType.Acrf || file.FileType == transportType)
            .ToList();

        foreach (var href in hrefs)
        {
            if (!TryGetResourceDestination(validationRoot, sourceDirectory, href, out var destination))
                continue;

            var filename = ResourceFileName(href);
            var matches = projectFiles.Where(candidate =>
                string.Equals(ResourceFileName(candidate.FileName), filename, StringComparison.OrdinalIgnoreCase)).ToList();
            if (matches.Count == 0)
                continue;
            if (matches.Count > 1)
                throw new InvalidDataException($"Multiple uploaded files match the Define XML reference '{href}'. Use distinct filenames before validating.");
            var file = matches[0];

            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            using var input = liteDatabase.FileStorage.OpenRead(file.StorageId.ToString());
            await using var output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None);
            await input.CopyToAsync(output);
        }
    }

    private static string ResourceFileName(string path)
    {
        var normalized = path.Replace('\\', '/');
        return normalized[(normalized.LastIndexOf('/') + 1)..];
    }

    private static bool TryGetResourceDestination(
        string validationRoot,
        string sourceDirectory,
        string href,
        out string destination)
    {
        destination = string.Empty;
        if (string.IsNullOrWhiteSpace(href) || Uri.TryCreate(href, UriKind.Absolute, out _))
            return false;

        var normalized = href.Replace('\\', '/');
        if (normalized.StartsWith("//", StringComparison.Ordinal))
            return false;
        normalized = normalized.TrimStart('/');
        var candidate = Path.GetFullPath(Path.Combine(sourceDirectory, normalized.Replace('/', Path.DirectorySeparatorChar)));
        var root = Path.GetFullPath(validationRoot) + Path.DirectorySeparatorChar;
        if (!candidate.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            return false;

        destination = candidate;
        return true;
    }

    private static string ConfigurationFile(params string[] parts)
    {
        if (TryConfigurationFile(parts) is { } resolved)
            return resolved;
        var path = Path.Combine(AppContext.BaseDirectory, "configs", Path.Combine(parts));
        throw new FileNotFoundException("A required Define XML validation configuration file is unavailable.", path);
    }

    private static string Severity(Diagnostic diagnostic) =>
        diagnostic.Rule.Type is DiagnosticType.Reject or DiagnosticType.Error ? "Error" : "Warning";

    private static string Location(Diagnostic diagnostic) =>
        diagnostic.Values.TryGetValue("Line Number", out var line) && !string.IsNullOrWhiteSpace(line)
            ? $"Line {line}, Position 0"
            : diagnostic.Locator?.ColumnName ?? string.Empty;

    private static DefineIssueContext ResolveContext(Diagnostic diagnostic, DefineIssueContextResolver resolver)
    {
        var values = diagnostic.Values
            .Where(value => value.Key is not ("Line Number" or "XML") && !string.IsNullOrWhiteSpace(value.Value))
            .ToList();
        if (values.Count == 0)
        {
            var context = resolver.Resolve(Location(diagnostic));
            if (context != default)
                return context;
            values = diagnostic.Values.Where(value => !string.IsNullOrWhiteSpace(value.Value)).ToList();
        }
        return new DefineIssueContext(
            string.Join(", ", values.Select(value => value.Key)),
            string.Join(", ", values.Select(value => value.Value)));
    }

    private sealed class DefineIssueContextResolver
    {
        private static readonly XNamespace Odm = "http://www.cdisc.org/ns/odm/v1.3";
        private static readonly XNamespace Def = "http://www.cdisc.org/ns/def/v2.1";
        private static readonly Regex LocationPattern = new(
            @"^Line (?<line>\d+), Position \d+$",
            RegexOptions.CultureInvariant);

        private readonly IReadOnlyList<XElement> _elements;
        private readonly IReadOnlyDictionary<string, XElement> _itemsByOid;
        private readonly IReadOnlyDictionary<string, XElement> _groupsByItemOid;
        private readonly IReadOnlyDictionary<string, XElement> _codeListsByOid;
        private readonly IReadOnlyDictionary<string, XElement> _valueListOwnersByValueItemOid;

        private DefineIssueContextResolver(XDocument document)
        {
            _elements = document.Descendants().ToList();
            _itemsByOid = ByOid(Odm + "ItemDef");
            _codeListsByOid = ByOid(Odm + "CodeList");
            _groupsByItemOid = document.Descendants(Odm + "ItemGroupDef")
                .SelectMany(group => group.Elements(Odm + "ItemRef")
                    .Select(itemRef => new { ItemOid = itemRef.Attribute("ItemOID")?.Value, Group = group }))
                .Where(x => !string.IsNullOrWhiteSpace(x.ItemOid))
                .GroupBy(x => x.ItemOid!, StringComparer.Ordinal)
                .ToDictionary(x => x.Key, x => x.First().Group, StringComparer.Ordinal);
            _valueListOwnersByValueItemOid = document.Descendants(Odm + "ItemDef")
                .Select(item => new { Item = item, ValueListOid = item.Element(Def + "ValueListRef")?.Attribute("ValueListOID")?.Value })
                .Where(x => !string.IsNullOrWhiteSpace(x.ValueListOid))
                .SelectMany(x => document.Descendants(Def + "ValueListDef")
                    .Where(valueList => string.Equals(valueList.Attribute("OID")?.Value, x.ValueListOid, StringComparison.Ordinal))
                    .SelectMany(valueList => valueList.Elements(Odm + "ItemRef")
                        .Select(itemRef => new { ItemOid = itemRef.Attribute("ItemOID")?.Value, x.Item })))
                .Where(x => !string.IsNullOrWhiteSpace(x.ItemOid))
                .GroupBy(x => x.ItemOid!, StringComparer.Ordinal)
                .ToDictionary(x => x.Key, x => x.First().Item, StringComparer.Ordinal);

            IReadOnlyDictionary<string, XElement> ByOid(XName name) => document.Descendants(name)
                .Select(element => new { Oid = element.Attribute("OID")?.Value, Element = element })
                .Where(x => !string.IsNullOrWhiteSpace(x.Oid))
                .GroupBy(x => x.Oid!, StringComparer.Ordinal)
                .ToDictionary(x => x.Key, x => x.First().Element, StringComparer.Ordinal);
        }

        public static DefineIssueContextResolver Create(string xml) =>
            new(XDocument.Parse(xml, LoadOptions.SetLineInfo | LoadOptions.PreserveWhitespace));

        public DefineIssueContext Resolve(string location)
        {
            var match = LocationPattern.Match(location);
            if (!match.Success || !int.TryParse(match.Groups["line"].Value, out var line))
                return default;

            var element = _elements
                .Where(x => LineNumber(x) <= line)
                .OrderByDescending(LineNumber)
                .FirstOrDefault();
            if (element == null)
                return default;

            var item = ResolveItem(element);
            var group = ResolveGroup(element, item);
            var codeList = ResolveCodeList(element, item);
            var names = new List<string>();
            var values = new List<string>();

            Add("Dataset Name", group?.Attribute("Name")?.Value);
            Add("Variable", item?.Attribute("Name")?.Value);
            if (item == null && codeList != null)
                Add("CodeList OID", CodeListOidValue(codeList));
            else
                Add("CodeList", codeList?.Attribute("Name")?.Value);

            return names.Count == 0 ? default : new DefineIssueContext(
                string.Join(", ", names),
                string.Join(", ", values));

            void Add(string name, string? value)
            {
                if (string.IsNullOrWhiteSpace(value))
                    return;

                names.Add(name);
                values.Add(value);
            }
        }

        private XElement? ResolveItem(XElement element)
        {
            var item = element.AncestorsAndSelf(Odm + "ItemDef").FirstOrDefault();
            if (item != null)
                return item;

            var itemOid = element.AncestorsAndSelf()
                .Select(x => x.Attribute("ItemOID")?.Value ?? x.Attribute(Def + "ItemOID")?.Value)
                .FirstOrDefault(x => !string.IsNullOrWhiteSpace(x));
            return itemOid != null && _itemsByOid.TryGetValue(itemOid, out item) ? item : null;
        }

        private XElement? ResolveGroup(XElement element, XElement? item)
        {
            var group = element.AncestorsAndSelf(Odm + "ItemGroupDef").FirstOrDefault();
            if (group != null || item == null)
                return group;

            var itemOid = item.Attribute("OID")?.Value;
            if (itemOid != null && _groupsByItemOid.TryGetValue(itemOid, out group))
                return group;

            if (itemOid != null && _valueListOwnersByValueItemOid.TryGetValue(itemOid, out var owner))
            {
                var ownerOid = owner.Attribute("OID")?.Value;
                if (ownerOid != null && _groupsByItemOid.TryGetValue(ownerOid, out group))
                    return group;
            }

            return null;
        }

        private XElement? ResolveCodeList(XElement element, XElement? item)
        {
            var codeList = element.AncestorsAndSelf(Odm + "CodeList").FirstOrDefault();
            if (codeList != null)
                return codeList;

            var codeListOid = element.AncestorsAndSelf(Odm + "CodeListRef")
                .Select(x => x.Attribute("CodeListOID")?.Value)
                .FirstOrDefault(x => !string.IsNullOrWhiteSpace(x))
                ?? item?.Element(Odm + "CodeListRef")?.Attribute("CodeListOID")?.Value;
            return codeListOid != null && _codeListsByOid.TryGetValue(codeListOid, out codeList)
                ? codeList
                : null;
        }

        private static string? CodeListOidValue(XElement codeList) =>
            codeList.Attribute("OID")?.Value;

        private static int LineNumber(XElement element) => element is IXmlLineInfo lineInfo && lineInfo.HasLineInfo()
            ? lineInfo.LineNumber
            : 0;
    }

    private readonly record struct DefineIssueContext(string? Variables, string? Values);
}
