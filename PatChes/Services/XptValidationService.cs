using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using LiteDB;
using Microsoft.Data.Sqlite;
using PatChes.Models;
using PatChes.Models.Enums;
using PatChes.Services.Interface;
using Pinnacle21.Validator.Api;
using Pinnacle21.Validator.Api.Model;
using Pinnacle21.Validator.Data;
using SqlSugar;
using InvalidDataException = System.IO.InvalidDataException;
using JsonSerializer = System.Text.Json.JsonSerializer;

namespace PatChes.Services;

public sealed class XptValidationService(
    ILiteDatabase liteDatabase,
    ISqlSugarClient sqlSugar,
    IProjectConfigService projectConfigService,
    IDefineXmlExportService defineExporter,
    IDataValidator dataValidator,
    IDefineValidator defineValidator,
    ICustomXptRuleStore? customRuleStore = null) : IXptValidationService
{
    private static readonly XNamespace DefineNamespace = "http://www.cdisc.org/ns/def/v2.1";
    private static readonly XNamespace XLink = "http://www.w3.org/1999/xlink";
    private const string DefineFilename = "define.xml";
    private const string StylesheetFilename = "define2-1-0.xsl";

    private static string ConfigDirectory => Path.Combine(AppContext.BaseDirectory, "configs");

    public Task<XptValidationSetup> GetSetupAsync(Project project, CdiscDataType dataType, CancellationToken cancellationToken) =>
        Task.Run(async () =>
        {
            var projectConfig = await projectConfigService.GetByProjectIdAsync(project.Id).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            var engines = ReadEngines(ConfigDirectory)
                .Where(engine => engine.FindDefineStandard() is not null)
                .Select(engine => new XptValidationEngineOption(engine.Name, engine.Files
                    .Where(file => file.StartsWith(StandardPrefix(dataType), StringComparison.OrdinalIgnoreCase) &&
                                   engine.FindFile(file) is not null)
                    .Select(file => Path.GetFileNameWithoutExtension(file))
                    .OrderByDescending(GuideVersion).ToArray()))
                .Where(engine => engine.DataStandards.Count != 0).ToArray();
            if (engines.Length == 0 || !HasDefineTerminology(ConfigDirectory))
                throw new InvalidDataException("No usable XPT and Define.xml engine configuration was found for the selected data type.");

            using var settingsClient = sqlSugar.CreateIsolatedClient();
            using var reader = await settingsClient.GetConnection("setting").Ado.GetDataReaderAsync("""
                SELECT version_date FROM sdtm_ct_version WHERE bit_index IS NOT NULL ORDER BY version_date DESC
                """).ConfigureAwait(false);
            var versions = new List<string>();
            while (reader.Read())
            {
                cancellationToken.ThrowIfCancellationRequested();
                versions.Add(reader.GetString(0));
            }
            if (versions.Count == 0)
                throw new InvalidDataException("No usable SDTM CT releases were found in the setting database.");

            var requestedEngine = ValueOrDefault(projectConfig.ValidationEngine, ProjectConfig.DefaultValidationEngine);
            var engine = engines.FirstOrDefault(option => MatchesEngine(requestedEngine, option.Name))
                ?? engines.FirstOrDefault(option => option.Name == ProjectConfig.DefaultValidationEngine) ?? engines[0];
            var requestedGuide = RequestedGuide(projectConfig, dataType);
            var guide = engine.DataStandards.FirstOrDefault(option => GuideName(option).Equals(requestedGuide, StringComparison.OrdinalIgnoreCase))
                ?? engine.DataStandards.FirstOrDefault(option => GuideName(option).Equals(DefaultGuide(projectConfig, dataType), StringComparison.OrdinalIgnoreCase))
                ?? engine.DataStandards[0];
            var ct = ValueOrDefault(projectConfig.SdtmCtVersion, ProjectConfig.DefaultSdtmCtVersion);
            return new XptValidationSetup(dataType, new(engine.Name, guide, versions.Contains(ct) ? ct : versions[0]), engines, versions);
        }, cancellationToken);

    public Task<XptValidationRun?> ValidateAsync(Project project, CdiscDataType dataType,
        CancellationToken cancellationToken = default) =>
        Task.Run(() => ValidateProjectAsync(project, dataType, null, cancellationToken), cancellationToken);

    public Task<XptValidationRun?> ValidateAsync(Project project, CdiscDataType dataType, XptValidationConfig config,
        CancellationToken cancellationToken = default) =>
        Task.Run(() => ValidateProjectAsync(project, dataType, config, cancellationToken), cancellationToken);

    public Task<IReadOnlyList<XptValidationCell>?> ReadRecordAsync(XptValidationFinding finding,
        CancellationToken cancellationToken = default) =>
        Task.Run(() => ReadRecord(finding, cancellationToken), cancellationToken);

    public Task<CustomXptRuleDryRunResult?> TestCustomRuleAsync(Project project, CdiscDataType dataType,
        CustomXptValidationRule rule, CancellationToken cancellationToken = default) =>
        Task.Run(() => TestCustomRuleInternalAsync(project, dataType, rule, cancellationToken), cancellationToken);

    public Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> GetUploadedDatasetVariablesAsync(
        Project project, CdiscDataType dataType, CancellationToken cancellationToken = default) =>
        Task.Run(() => ReadUploadedDatasetVariables(project, dataType, cancellationToken), cancellationToken);

    private async Task<XptValidationRun?> ValidateProjectAsync(Project project, CdiscDataType dataType,
        XptValidationConfig? confirmed, CancellationToken cancellationToken)
    {
        var fileType = dataType switch
        {
            CdiscDataType.Sdtm => ProjectFileType.Sdtm,
            CdiscDataType.Adam => ProjectFileType.Adam,
            _ => throw new ArgumentOutOfRangeException(nameof(dataType))
        };
        var projectFiles = liteDatabase.GetCollection<ProjectFile>("project_files")
            .Find(file => file.ProjectId == project.Id)
            .Where(file => file.FileType == fileType || file.FileType is ProjectFileType.Protocol or ProjectFileType.Acrf)
            .ToArray();
        var transportFiles = projectFiles.Where(file => file.FileType == fileType)
            .OrderBy(file => file.FileName, StringComparer.OrdinalIgnoreCase).ToArray();
        if (transportFiles.Length == 0)
            return null;

        ValidationProfile profile;
        string sdtmCtVersion;
        if (confirmed is null)
        {
            var projectConfig = await projectConfigService.GetByProjectIdAsync(project.Id).ConfigureAwait(false);
            profile = ResolveProfile(projectConfig, dataType, ConfigDirectory);
            sdtmCtVersion = ValueOrDefault(projectConfig.SdtmCtVersion, ProjectConfig.DefaultSdtmCtVersion);
        }
        else
        {
            if (!confirmed.DataStandard.StartsWith(StandardPrefix(dataType), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The confirmed data standard does not match the selected data type.");
            profile = ResolveProfile(confirmed.Engine, ConfigDirectory, _ => confirmed.DataStandard + ".xml");
            sdtmCtVersion = confirmed.SdtmCtVersion;
        }
        cancellationToken.ThrowIfCancellationRequested();
        var validationRoot = Directory.CreateTempSubdirectory("patches-xpt-").FullName;
        try
        {
            var sourceDirectory = Directory.CreateDirectory(Path.Combine(validationRoot, "source")).FullName;
            var definePath = Path.Combine(sourceDirectory, DefineFilename);
            await using (var output = File.Create(definePath))
                await defineExporter.ExportAsync(output, project, dataType).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            var define = XDocument.Load(definePath);
            var staged = new Dictionary<string, ProjectFile>(StringComparer.Ordinal);
            var filenames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in transportFiles)
            {
                if (file.FileName.IndexOfAny(['/', '\\', ':']) >= 0 ||
                    file.FileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                    !string.Equals(Path.GetExtension(file.FileName), ".xpt", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"Invalid XPT filename: '{file.FileName}'.");
                if (!filenames.Add(file.FileName))
                    throw new InvalidDataException($"Multiple uploaded XPT files are named '{file.FileName}'.");
                var path = Path.Combine(sourceDirectory, file.FileName);
                await StageFileAsync(file, path, cancellationToken).ConfigureAwait(false);
                staged.Add(path, file);
            }
            var stagedResources = await StageDefineResourcesAsync(validationRoot, sourceDirectory, define, projectFiles, cancellationToken)
                .ConfigureAwait(false);
            var (dataConfig, defineConfig, sdtmCt, adamCt) = await ConfigureAsync(
                profile, sdtmCtVersion, dataType, definePath, define, stagedResources, cancellationToken).ConfigureAwait(false);

            using var dataValidation = dataValidator.Prepare(staged.Keys.Select(path => SourceOptions.FromFile(path)), dataConfig);
            var dataResult = dataValidation.Run(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            EnsureCompleted(dataResult, "XPT");
            // Core can stop a scan after a read error and mark the source corrupt without throwing.
            if (dataResult.Sources.Any(IsCorrupt))
                throw new InvalidDataException("One or more XPT files could not be read completely.");

            using var defineValidation = defineValidator.Prepare(new SourceOptions { Source = definePath, Name = "DEFINE" }, defineConfig);
            var defineResult = defineValidation.Run(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            EnsureCompleted(defineResult, "Define.xml");

            var customFindings = (confirmed?.IncludeCustomRules ?? true)
                ? CustomXptValidationRules.Evaluate(
                    staged,
                    dataType,
                    define,
                    dataType == CdiscDataType.Sdtm ? LoadStandardDocument(profile.DataStandard) : null,
                    cancellationToken,
                    customRuleStore?.GetRules())
                : [];

            var findings = dataResult.Diagnostics.Select(diagnostic => MapFinding(diagnostic, false, staged))
                .Concat(customFindings)
                .Concat(defineResult.Diagnostics.Select(diagnostic => MapFinding(diagnostic, true, staged))).ToArray();
            return new XptValidationRun(profile.Engine, Path.GetFileNameWithoutExtension(profile.DataStandard),
                Path.GetFileNameWithoutExtension(profile.DefineStandard), sdtmCt, adamCt, findings);
        }
        finally
        {
            Directory.Delete(validationRoot, recursive: true);
        }
    }

    private static XDocument? LoadStandardDocument(string path) =>
        P21ConfigStore.TryLoadByPath(path) ?? (File.Exists(path) ? XDocument.Load(path) : null);

    private async Task<CustomXptRuleDryRunResult?> TestCustomRuleInternalAsync(Project project, CdiscDataType dataType,
        CustomXptValidationRule rule, CancellationToken cancellationToken)
    {
        var fileType = dataType switch
        {
            CdiscDataType.Sdtm => ProjectFileType.Sdtm,
            CdiscDataType.Adam => ProjectFileType.Adam,
            _ => throw new ArgumentOutOfRangeException(nameof(dataType))
        };
        var transportFiles = liteDatabase.GetCollection<ProjectFile>("project_files")
            .Find(file => file.ProjectId == project.Id && file.FileType == fileType)
            .OrderBy(file => file.FileName, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (transportFiles.Length == 0)
            return null;

        var validationRoot = Directory.CreateTempSubdirectory("patches-xpt-dryrun-").FullName;
        try
        {
            var sourceDirectory = Directory.CreateDirectory(Path.Combine(validationRoot, "source")).FullName;
            XDocument? define = null;
            XDocument? standardDoc = null;

            if (dataType == CdiscDataType.Sdtm)
            {
                try
                {
                    var definePath = Path.Combine(sourceDirectory, DefineFilename);
                    await using (var output = File.Create(definePath))
                        await defineExporter.ExportAsync(output, project, dataType).ConfigureAwait(false);
                    define = XDocument.Load(definePath);
                }
                catch
                {
                    define = null;
                }

                try
                {
                    var projectConfig = await projectConfigService.GetByProjectIdAsync(project.Id).ConfigureAwait(false);
                    var profile = ResolveProfile(projectConfig, dataType, ConfigDirectory);
                    standardDoc = LoadStandardDocument(profile.DataStandard);
                }
                catch
                {
                    standardDoc = null;
                }
            }

            var staged = new Dictionary<string, ProjectFile>(StringComparer.Ordinal);
            foreach (var file in transportFiles)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (file.FileName.IndexOfAny(['/', '\\', ':']) >= 0 ||
                    file.FileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                    !string.Equals(Path.GetExtension(file.FileName), ".xpt", StringComparison.OrdinalIgnoreCase))
                    continue;
                var path = Path.Combine(sourceDirectory, file.FileName);
                await StageFileAsync(file, path, cancellationToken).ConfigureAwait(false);
                staged.TryAdd(path, file);
            }

            return CustomXptValidationRules.EvaluateDryRun(staged, dataType, define, standardDoc, rule, cancellationToken);
        }
        finally
        {
            Directory.Delete(validationRoot, recursive: true);
        }
    }

    private IReadOnlyDictionary<string, IReadOnlyList<string>> ReadUploadedDatasetVariables(
        Project project, CdiscDataType dataType, CancellationToken cancellationToken)
    {
        var fileType = dataType switch
        {
            CdiscDataType.Sdtm => ProjectFileType.Sdtm,
            CdiscDataType.Adam => ProjectFileType.Adam,
            _ => throw new ArgumentOutOfRangeException(nameof(dataType))
        };
        var transportFiles = liteDatabase.GetCollection<ProjectFile>("project_files")
            .Find(file => file.ProjectId == project.Id && file.FileType == fileType)
            .OrderBy(file => file.FileName, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var result = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        var entryFactory = new DataEntryFactory();
        foreach (var file in transportFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!string.Equals(Path.GetExtension(file.FileName), ".xpt", StringComparison.OrdinalIgnoreCase))
                continue;
            var storageKey = file.StorageId.ToString();
            try
            {
                var initialStream = LiteDbFileStorage.TryOpenRead(liteDatabase, storageKey, cancellationToken);
                if (initialStream is null)
                    continue;

                var consumedInitial = false;
                try
                {
                    var datasetName = Path.GetFileNameWithoutExtension(file.FileName).ToUpperInvariant();
                    result[datasetName] = ReadVariables(file.FileName, entryFactory, () =>
                    {
                        if (!consumedInitial)
                        {
                            consumedInitial = true;
                            return initialStream;
                        }
                        return LiteDbFileStorage.OpenRead(liteDatabase, storageKey, cancellationToken);
                    });
                }
                finally
                {
                    if (!consumedInitial)
                        initialStream.Dispose();
                }
            }
            catch (Exception) when (!cancellationToken.IsCancellationRequested)
            {
                // Ignore unreadable files when building UI suggestions.
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        return result;
    }

    internal static IReadOnlyList<string> ReadVariables(string fileName, DataEntryFactory factory, Func<Stream> openStream)
    {
        using var source = new SasTransportDataSource(SourceOptions.FromFile(fileName, type: SourceType.SasTransport),
            factory, openStream);
        return source.GetVariables();
    }

    private async Task<(ConfigOptions Data, ConfigOptions Define, string SdtmCt, string? AdamCt)> ConfigureAsync(
        ValidationProfile profile, string sdtmCtVersion, CdiscDataType dataType, string definePath,
        XDocument define, IReadOnlySet<string> stagedResources, CancellationToken cancellationToken)
    {
        using var settingsClient = sqlSugar.CreateIsolatedClient();
        var settingDb = settingsClient.GetConnection("setting");
        var cache = new Dictionary<(bool Adam, string Version), TerminologySet>();
        async Task<TerminologySet> LoadAsync(bool adam, string? version)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (version is not null && cache.TryGetValue((adam, version), out var entry))
                return entry;
            var loaded = await ProjectTerminology.LoadAsync(settingDb, version, adam, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidDataException($"{(adam ? "ADaM" : "SDTM")} CT release '{version ?? "latest"}' was not found in the setting database.");
            cache[(adam, loaded.Version)] = loaded;
            return loaded;
        }

        var sdtm = await LoadAsync(false, sdtmCtVersion);
        // There is no per-project ADaM CT setting. Use the latest bundled ADaM release,
        // with ADaM winning shared code lists in an ADaM run (both engines load in this order).
        var adam = dataType == CdiscDataType.Adam ? await LoadAsync(true, null) : null;
        IReadOnlyList<TerminologySet> defaults = adam is null ? [sdtm] : [sdtm, adam];
        var standardFiles = new Dictionary<string, string>(StringComparer.Ordinal);
        var declaredTerminologies = new Dictionary<string, TerminologySet>(StringComparer.Ordinal);
        foreach (var standard in define.Descendants(DefineNamespace + "Standard"))
        {
            var oid = (string?)standard.Attribute("OID");
            var version = ((string?)standard.Attribute("Version"))?.Trim();
            if (string.IsNullOrWhiteSpace(oid) || string.IsNullOrWhiteSpace(version))
                continue; // The Define validator reports invalid or incomplete declarations.
            if ((string?)standard.Attribute("Type") == "IG")
            {
                var prefix = (string?)standard.Attribute("Name") switch
                {
                    "SDTMIG" => "SDTM-IG",
                    "ADaMIG" => "ADaM-IG",
                    _ => null
                };
                var path = prefix is null ? null : profile.FindFile($"{prefix} {version} ({profile.Agency}).xml");
                if (path is not null)
                    standardFiles.TryAdd(oid, path);
            }
            else if ((string?)standard.Attribute("Type") == "CT" &&
                     (string?)standard.Attribute("PublishingSet") is "SDTM" or "ADaM")
            {
                // OID-specific lookups describe what the Define declares; they do not choose the XPT CT version.
                var isAdam = (string?)standard.Attribute("PublishingSet") == "ADaM";
                declaredTerminologies.TryAdd(oid, await LoadAsync(isAdam, version));
            }
        }

        var dataConfig = new ConfigOptions
        {
            DefineFile = definePath,
            ConfigurationFiles = [profile.DataStandard],
            DefaultTerminologies = defaults,
            UseDefaultPrototypesForDefinedDatasets = true,
            ConfigurationDocumentLoader = path => P21ConfigStore.TryLoadByPath(path)
        };
        var defineConfig = new ConfigOptions
        {
            ConfigurationFiles = [profile.DefineStandard, profile.DataStandard],
            DefineResourceExists = stagedResources.Contains,
            StandardFiles = standardFiles,
            Terminologies = declaredTerminologies,
            DefaultTerminologies = defaults,
            ConfigurationDocumentLoader = path => P21ConfigStore.TryLoadByPath(path)
        };
        defineConfig.SetProperty("DefineXMLTerminology", profile.DefineTerminology);
        foreach (var config in new[] { dataConfig, defineConfig })
        {
            config.SetProperty("Engine", profile.Engine);
            config.SetProperty("Standard", config == defineConfig ? "Define-XML" : adam is null ? "SDTM" : "ADaM");
            config.SetProperty("DataStandard", Path.GetFileNameWithoutExtension(profile.DataStandard));
            config.SetProperty("CDISC SDTM CT.Version", sdtm.Version);
            if (adam is not null)
                config.SetProperty("CDISC ADaM CT.Version", adam.Version);
            // CDISC CT is supplied from the settings DB; do not substitute the IG's on-disk CT references.
        }
        return (dataConfig, defineConfig, sdtm.Version, adam?.Version);
    }

    internal static ValidationProfile ResolveProfile(ProjectConfig config, CdiscDataType dataType, string configs) =>
        ResolveProfile(ValueOrDefault(config.ValidationEngine, ProjectConfig.DefaultValidationEngine), configs,
            engine => $"{RequestedGuide(config, dataType)} ({engine.Agency}).xml");

    private static ValidationProfile ResolveProfile(string engineName, string configs, Func<EngineFiles, string> guideName)
    {
        var engine = ReadEngines(configs).FirstOrDefault(entry => MatchesEngine(engineName, entry.Name))
            ?? throw new InvalidDataException($"Validation engine '{engineName}' is not configured.");
        var guide = guideName(engine);
        var dataStandard = engine.FindFile(guide) ?? throw new FileNotFoundException($"'{guide}' is not available for {engine.Name}.", guide);
        var defineStandard = engine.FindDefineStandard()
            ?? throw new FileNotFoundException($"Define.xml configuration is not available for {engine.Name}.");
        var defineTerminology = DefineTerminologyPath(configs);
        if (!HasDefineTerminology(configs))
            throw new FileNotFoundException("Define-XML CT is not available.", defineTerminology);
        return new ValidationProfile(engine.Name, engine.Agency, dataStandard, defineStandard, defineTerminology, engine.FindFile);
    }

    private static IEnumerable<EngineFiles> ReadEngines(string configs)
    {
        if (P21ConfigStore.IsAvailable())
        {
            foreach (var engine in P21ConfigStore.GetEngines())
            {
                yield return new EngineFiles(
                    engine.Name,
                    engine.Version,
                    engine.Agency,
                    Path.Combine(configs, engine.Version),
                    engine.Files.ToArray());
            }
            yield break;
        }

        using var manifest = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(configs, "config.json")));
        foreach (var entry in manifest.RootElement.GetProperty("engines").EnumerateArray())
        {
            var name = entry.GetProperty("name").GetString()!;
            var version = entry.GetProperty("version").GetString()!;
            var agency = entry.GetProperty("filter").GetString()!;
            var files = entry.GetProperty("configs").EnumerateArray().Select(value => value.GetString()!)
                .Where(file => file.EndsWith($"({agency}).xml", StringComparison.OrdinalIgnoreCase)).ToArray();
            yield return new EngineFiles(name, version, agency, Path.Combine(configs, version), files);
        }
    }

    private sealed record EngineFiles(string Name, string Version, string Agency, string Directory, string[] Files)
    {
        public string? FindFile(string name) => Files.FirstOrDefault(file => file.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } match &&
                                               (P21ConfigStore.HasConfig(Version, match) || File.Exists(Path.Combine(Directory, match)))
            ? Path.Combine(Directory, match) : null;

        public string? FindDefineStandard() => FindFile($"Define-XML 2.1 ({Agency}).xml") ?? FindFile($"Define.xml ({Agency}).xml");
    }

    private static bool HasDefineTerminology(string configs) =>
        P21ConfigStore.HasDefineTerminology() || File.Exists(DefineTerminologyPath(configs));

    private static bool MatchesEngine(string requested, string name) =>
        requested.Equals(name, StringComparison.OrdinalIgnoreCase) || name.Equals($"FDA ({requested})", StringComparison.Ordinal);

    private static string DefineTerminologyPath(string configs) =>
        Path.Combine(configs, "data", "CDISC", "Define-XML", "2.1.0", "Define-XML Terminology.odm.xml");

    private static string StandardPrefix(CdiscDataType dataType) => dataType switch
    {
        CdiscDataType.Adam => "ADaM-IG ",
        CdiscDataType.Sdtm => "SDTM-IG ",
        _ => throw new ArgumentOutOfRangeException(nameof(dataType))
    };

    private static string GuideName(string standard) => standard.Split('(', 2)[0].TrimEnd();

    private static Version? GuideVersion(string standard) =>
        Version.TryParse(GuideName(standard)[(standard.IndexOf(' ') + 1)..], out var version) ? version : null;

    private static string RequestedGuide(ProjectConfig config, CdiscDataType dataType)
    {
        var selected = config.DataStandardVersion?.Trim();
        if (selected?.StartsWith(StandardPrefix(dataType), StringComparison.OrdinalIgnoreCase) != true)
            return DefaultGuide(config, dataType);
        var guide = GuideName(selected);
        return guide.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) ? guide[..^4] : guide;
    }

    private static string DefaultGuide(ProjectConfig config, CdiscDataType dataType) => StandardPrefix(dataType) +
        (dataType == CdiscDataType.Adam
            ? config.AdamIgVersion switch { AdamIgVersion.ADAMIG1_1 => "1.1", AdamIgVersion.ADAMIG1_2 => "1.2", _ => "1.3" }
            : config.SdtmIgVersion switch { SdtmIgVersion.SDTMIG3_2 => "3.2", SdtmIgVersion.SDTMIG3_3 => "3.3", _ => "3.4" });

    private async Task<IReadOnlySet<string>> StageDefineResourcesAsync(string root, string sourceDirectory, XDocument define,
        IReadOnlyList<ProjectFile> projectFiles, CancellationToken cancellationToken)
    {
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Assets", StylesheetFilename),
            Path.Combine(sourceDirectory, StylesheetFilename));
        // The Define engine checks these exact references without probing the host filesystem.
        var available = new HashSet<string>(StringComparer.Ordinal) { StylesheetFilename };
        var hrefs = define.Descendants().Attributes(XLink + "href").Select(attribute => attribute.Value);
        foreach (var href in hrefs.Distinct(StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(href) || href[0] is '/' or '\\' || href.Contains(':'))
                continue;
            var relative = href.Replace('\\', '/');
            var destination = Path.GetFullPath(Path.Combine(sourceDirectory, relative));
            var fromRoot = Path.GetRelativePath(root, destination);
            if (fromRoot is "." or ".." || fromRoot.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
                Path.IsPathRooted(fromRoot))
                continue;
            if (File.Exists(destination))
            {
                available.Add(href);
                continue;
            }
            var name = relative[(relative.LastIndexOf('/') + 1)..];
            var matches = projectFiles.Where(file => file.FileName.Equals(name, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (matches.Length == 0)
                continue;
            if (matches.Length != 1)
                throw new InvalidDataException($"Multiple uploaded files match the Define.xml reference '{href}'.");
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            await StageFileAsync(matches[0], destination, cancellationToken).ConfigureAwait(false);
            available.Add(href);
        }
        return available;
    }

    private Task StageFileAsync(ProjectFile file, string destination, CancellationToken cancellationToken) =>
        LiteDbFileStorage.CopyToFileAsync(
            liteDatabase,
            file.StorageId.ToString(),
            destination,
            FileMode.CreateNew,
            cancellationToken);

    private IReadOnlyList<XptValidationCell>? ReadRecord(XptValidationFinding finding, CancellationToken cancellationToken)
    {
        if (finding.IsDefine || finding.Record is not { Number: > 0 } location)
            return null;
        var storageId = location.StorageId.ToString();
        var options = SourceOptions.FromFile(finding.Source, type: SourceType.SasTransport);
        var initialStream = LiteDbFileStorage.TryOpenRead(liteDatabase, storageId, cancellationToken);
        if (initialStream is null)
            return null;
        var consumedInitial = false;
        try
        {
            using var source = new SasTransportDataSource(options,
                new DataEntryFactory(), () =>
                {
                    if (!consumedInitial)
                    {
                        consumedInitial = true;
                        return initialStream;
                    }
                    return LiteDbFileStorage.OpenRead(liteDatabase, storageId, cancellationToken);
                });
            return ReadRecord(source, location.Number, finding.Variables, cancellationToken);
        }
        finally
        {
            if (!consumedInitial)
                initialStream.Dispose();
        }
    }

    internal static IReadOnlyList<XptValidationCell>? ReadRecord(SasTransportDataSource source, int physicalRecord,
        IEnumerable<string> relatedVariables, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var record = source.ReadRecordAt(physicalRecord - 1);
        cancellationToken.ThrowIfCancellationRequested();
        if (record is null)
            return null;

        var related = relatedVariables.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return source.Details.Variables.Select(variable =>
        {
            var name = variable.Name;
            var value = record.GetValue(name);
            return new XptValidationCell(name, value.HasValue ? value.ToString() : null, related.Contains(name));
        }).ToArray();
    }

    internal static XptValidationFinding MapFinding(Diagnostic diagnostic, bool isDefine,
        IReadOnlyDictionary<string, ProjectFile> staged)
    {
        var source = diagnostic.Source;
        var displaySource = isDefine ? DefineFilename : source.Subname ?? source.Name;
        XptPhysicalRecord? location = null;
        IReadOnlyList<string> variables = [];
        if (!isDefine && source.Reference == SourceReference.Data && source.SplitSources.Count == 0 &&
            diagnostic.Data is { Info: DataInfo.Data, PhysicalRecord: > 0 } data &&
            staged.TryGetValue(source.Location, out var file))
        {
            location = new XptPhysicalRecord(file.StorageId, data.PhysicalRecord.Value);
            displaySource = file.FileName;
            variables = diagnostic.Values.Keys.Append(diagnostic.Locator?.ColumnName)
                .Select(name => name is null ? null : source.GetVariable(name)?.Name)
                .OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }
        var context = diagnostic.Values.Select(pair => new XptValidationContext(pair.Key, pair.Value)).ToArray();
        return new XptValidationFinding(isDefine, displaySource, diagnostic.Rule.Id, diagnostic.Rule.Type,
            diagnostic.Rule.Message, diagnostic.Description ?? diagnostic.Rule.Description, variables.ToArray(), context, location);
    }

    private static void EnsureCompleted(ValidationResult result, string label)
    {
        if (!result.CompletedSuccessfully)
            throw new InvalidOperationException($"{label} validation could not be completed.", result.Cause);
    }

    private static bool IsCorrupt(SourceDetails source) => source.GetBoolean("Corrupted") || source.SplitSources.Any(IsCorrupt);

    private static string ValueOrDefault(string? value, string fallback) => string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();

    internal sealed record ValidationProfile(string Engine, string Agency, string DataStandard, string DefineStandard,
        string DefineTerminology, Func<string, string?> FindFile);
}

internal sealed class XptValidationStore(string connectionString) : IXptValidationStore, IXptValidationSummaryStore
{
    internal const string CreateSchemaSql = """
        CREATE TABLE IF NOT EXISTS "XptValidationSnapshot" (
            "ProjectId" INTEGER NOT NULL,
            "DataType" INTEGER NOT NULL,
            "Payload" BLOB NOT NULL,
            PRIMARY KEY ("ProjectId", "DataType")
        );
        CREATE TRIGGER IF NOT EXISTS "DeleteProjectXptValidationSnapshots"
        AFTER DELETE ON "Project"
        BEGIN
            DELETE FROM "XptValidationSnapshot" WHERE "ProjectId" = OLD."Id";
        END;
        """;

    internal const string CreateSummarySchemaSql = """
        ALTER TABLE "XptValidationSnapshot" ADD COLUMN "Revision" TEXT NOT NULL DEFAULT '';
        ALTER TABLE "XptValidationSnapshot" ADD COLUMN "Explanations" BLOB;
        """;

    // Reads that follow a context change wait for any in-flight write to settle.
    private readonly SemaphoreSlim _databaseGate = new(1);

    public Task<XptValidationSnapshot?> LoadAsync(int projectId, CdiscDataType dataType, CancellationToken cancellationToken) =>
        WithDatabaseAsync(projectId, dataType, cancellationToken, command =>
        {
            command.CommandText = """
                SELECT "Payload" FROM "XptValidationSnapshot"
                WHERE "ProjectId" = @projectId AND "DataType" = @dataType
                """;
            return command.ExecuteScalar() is byte[] payload ? ReadSnapshot(payload) : null;
        });

    public Task<XptValidationSummary?> LoadSummaryAsync(int projectId, CdiscDataType dataType,
        CancellationToken cancellationToken) => WithDatabaseAsync<XptValidationSummary?>(projectId, dataType, cancellationToken, command =>
    {
        command.CommandText = """
            SELECT "Payload", "Revision", "Explanations" FROM "XptValidationSnapshot"
            WHERE "ProjectId" = @projectId AND "DataType" = @dataType
            """;
        using var reader = command.ExecuteReader();
        if (!reader.Read())
            return null;

        var snapshot = ReadSnapshot((byte[])reader.GetValue(0));
        var explanations = ReadExplanations(reader, 2).ToDictionary(entry => entry.Key, entry => entry.Text);
        var legacyKeys = BuildLegacyIssueKeyMap(snapshot.Run.Findings);
        var issues = snapshot.Run.Findings.GroupBy(XptValidationIssueKey.From)
            .OrderByDescending(group => group.Key.IsDefine)
            .ThenBy(group => group.Key.Source, StringComparer.OrdinalIgnoreCase)
            .ThenBy(group => group.Key.RuleId, StringComparer.Ordinal)
            .ThenBy(group => group.Key.Message, StringComparer.Ordinal)
            .ThenBy(group => group.Key.Severity)
            .Select(group => new XptValidationIssueSummary(
                group.Key,
                group.Count(),
                ResolveExplanation(explanations, group.Key, legacyKeys)))
            .ToArray();
        cancellationToken.ThrowIfCancellationRequested();
        return new XptValidationSummary(snapshot.CompletedAt, reader.GetString(1), issues);
    });

    public Task<bool> TrySaveExplanationAsync(int projectId, CdiscDataType dataType, string revision,
        XptValidationIssueKey issue, string explanation, CancellationToken cancellationToken) =>
        WithDatabaseAsync(projectId, dataType, cancellationToken, command =>
        {
            // Lock the row's snapshot identity and merge only this explanation, not the diagnosis payload.
            using var transaction = command.Connection!.BeginTransaction();
            command.Transaction = transaction;
            command.Parameters.AddWithValue("@revision", revision);
            const string scope = """
                WHERE "ProjectId" = @projectId AND "DataType" = @dataType AND "Revision" = @revision
                """;
            command.CommandText = "SELECT \"Explanations\" FROM \"XptValidationSnapshot\" " + scope;
            XptValidationExplanationEntry[] previous;
            using (var reader = command.ExecuteReader())
            {
                if (!reader.Read())
                    return false;
                previous = ReadExplanations(reader, 0);
            }

            IReadOnlySet<XptValidationIssueKey>? obsoleteLegacyKeys = null;
            if (previous.Any(entry => entry.Key.Message.Contains("%Variable%", StringComparison.Ordinal)))
            {
                command.CommandText = "SELECT \"Payload\" FROM \"XptValidationSnapshot\" " + scope;
                if (command.ExecuteScalar() is byte[] payload)
                {
                    var legacyMap = BuildLegacyIssueKeyMap(ReadSnapshot(payload).Run.Findings);
                    legacyMap.TryGetValue(issue, out obsoleteLegacyKeys);
                }
            }

            var entries = previous.Where(entry => entry.Key != issue &&
                (obsoleteLegacyKeys is null || !obsoleteLegacyKeys.Contains(entry.Key))).ToList();
            if (!string.IsNullOrWhiteSpace(explanation))
                entries.Add(new XptValidationExplanationEntry(issue, explanation));
            command.CommandText = "UPDATE \"XptValidationSnapshot\" SET \"Explanations\" = @explanations " + scope;
            command.Parameters.Add("@explanations", SqliteType.Blob).Value = entries.Count == 0
                ? DBNull.Value
                : JsonSerializer.SerializeToUtf8Bytes(entries.ToArray(), XptValidationJsonContext.Default.XptValidationExplanationEntryArray);
            if (command.ExecuteNonQuery() != 1)
                return false;
            cancellationToken.ThrowIfCancellationRequested();
            transaction.Commit();
            return true;
        });

    private static Dictionary<XptValidationIssueKey, IReadOnlySet<XptValidationIssueKey>> BuildLegacyIssueKeyMap(
        IReadOnlyList<XptValidationFinding> findings)
    {
        var rawToResolved = new Dictionary<XptValidationIssueKey, HashSet<XptValidationIssueKey>>();
        foreach (var finding in findings)
        {
            if (string.Equals(finding.Message, finding.DisplayMessage, StringComparison.Ordinal))
                continue;
            var rawKey = XptValidationIssueKey.RawFrom(finding);
            var resolvedKey = XptValidationIssueKey.From(finding);
            if (!rawToResolved.TryGetValue(rawKey, out var targets))
            {
                targets = [];
                rawToResolved[rawKey] = targets;
            }
            targets.Add(resolvedKey);
        }

        var resolvedToLegacy = new Dictionary<XptValidationIssueKey, IReadOnlySet<XptValidationIssueKey>>();
        foreach (var (rawKey, targets) in rawToResolved)
        {
            if (targets.Count != 1)
                continue;
            var resolvedKey = targets.First();
            if (!resolvedToLegacy.TryGetValue(resolvedKey, out var legacy))
            {
                var set = new HashSet<XptValidationIssueKey>();
                resolvedToLegacy[resolvedKey] = set;
                legacy = set;
            }
            ((HashSet<XptValidationIssueKey>)legacy).Add(rawKey);
        }

        return resolvedToLegacy;
    }

    private static string ResolveExplanation(
        IReadOnlyDictionary<XptValidationIssueKey, string> explanations,
        XptValidationIssueKey resolvedKey,
        IReadOnlyDictionary<XptValidationIssueKey, IReadOnlySet<XptValidationIssueKey>> legacyKeys)
    {
        if (explanations.TryGetValue(resolvedKey, out var text))
            return text;
        if (legacyKeys.TryGetValue(resolvedKey, out var legacySet))
        {
            foreach (var legacyKey in legacySet)
            {
                if (explanations.TryGetValue(legacyKey, out text))
                    return text;
            }
        }
        return string.Empty;
    }

    private static XptValidationSnapshot ReadSnapshot(byte[] payload) =>
        JsonSerializer.Deserialize(payload, XptValidationJsonContext.Default.XptValidationSnapshot)
        ?? throw new InvalidDataException("The saved validation result is empty.");

    private static XptValidationExplanationEntry[] ReadExplanations(SqliteDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? [] : JsonSerializer.Deserialize((byte[])reader.GetValue(ordinal),
            XptValidationJsonContext.Default.XptValidationExplanationEntryArray)
            ?? throw new InvalidDataException("The saved validation explanations are empty.");

    public async Task SaveAsync(int projectId, CdiscDataType dataType, XptValidationSnapshot snapshot,
        CancellationToken cancellationToken)
    {
        await WithDatabaseAsync(projectId, dataType, cancellationToken, command =>
        {
            // Store diagnostics and physical pointers, not a second copy of the original records.
            var payload = JsonSerializer.SerializeToUtf8Bytes(snapshot, XptValidationJsonContext.Default.XptValidationSnapshot);
            cancellationToken.ThrowIfCancellationRequested();
            using var transaction = command.Connection!.BeginTransaction();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO "XptValidationSnapshot" ("ProjectId", "DataType", "Payload", "Revision")
                SELECT @projectId, @dataType, @payload, @revision FROM "Project" WHERE "Id" = @projectId
                ON CONFLICT ("ProjectId", "DataType") DO UPDATE SET
                    "Payload" = excluded."Payload", "Revision" = excluded."Revision", "Explanations" = NULL
                """;
            command.Parameters.Add("@payload", SqliteType.Blob).Value = payload;
            command.Parameters.AddWithValue("@revision", Guid.NewGuid().ToString("N"));
            if (command.ExecuteNonQuery() != 1)
                throw new InvalidOperationException("The project no longer exists.");
            cancellationToken.ThrowIfCancellationRequested();
            transaction.Commit();
            return true;
        }).ConfigureAwait(false);
    }

    private Task<T> WithDatabaseAsync<T>(int projectId, CdiscDataType dataType, CancellationToken cancellationToken,
        Func<SqliteCommand, T> execute) => Task.Run(async () =>
        {
            await _databaseGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                using var connection = new SqliteConnection(connectionString);
                connection.Open();
                cancellationToken.ThrowIfCancellationRequested();
                using var command = connection.CreateCommand();
                command.Parameters.AddWithValue("@projectId", projectId);
                command.Parameters.AddWithValue("@dataType", (int)dataType);
                return execute(command);
            }
            finally
            {
                _databaseGate.Release();
            }
        }, cancellationToken);
}

internal sealed record XptValidationExplanationEntry(XptValidationIssueKey Key, string Text);

[JsonSourceGenerationOptions(IgnoreReadOnlyProperties = true, RespectNullableAnnotations = true,
    RespectRequiredConstructorParameters = true, Converters = [typeof(XptValidationStorageIdConverter)])]
[JsonSerializable(typeof(XptValidationSnapshot))]
[JsonSerializable(typeof(XptValidationExplanationEntry[]))]
internal partial class XptValidationJsonContext : JsonSerializerContext;

internal sealed class XptValidationStorageIdConverter : JsonConverter<ObjectId>
{
    public override ObjectId Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        new(reader.GetString() ?? throw new JsonException("Missing XPT storage ID."));

    public override void Write(Utf8JsonWriter writer, ObjectId value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString());
}
