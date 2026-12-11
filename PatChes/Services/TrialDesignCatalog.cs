using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;
using AtomUI.Controls.Utils;
using AtomUI.Desktop.Controls;
using PatChes.Models;
using PatChes.Models.AutoCompleteOption;
using PatChes.Models.Enums;
using PatChes.Models.Settings;
using PatChes.Utils;
using SqlSugar;

namespace PatChes.Services;

public sealed record TrialDesignTerm(string Value, string Code, string Reference, string Version, string Description = "")
{
    public string Label => Code.Length == 0 && Reference.Length == 0 && Version.Length == 0
        ? Value : $"{Value} ({string.Join(" · ", new[] { Code, Reference, Version }.Where(x => x.Length > 0))})";

    public string Detail => string.Join(" · ",
        new[] { Description, Code, Reference, Version }.Where(x => !string.IsNullOrWhiteSpace(x)));

    public bool Equals(TrialDesignTerm? other) =>
        other is not null &&
        Value == other.Value &&
        Code == other.Code &&
        Reference == other.Reference &&
        Version == other.Version;

    public override int GetHashCode() => HashCode.Combine(Value, Code, Reference, Version);
}

internal sealed record TrialDesignCondition(string Field, string Comparator, string Values)
{
    internal string[] Members => Comparator == "IN"
        ? Values.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(Unquote).ToArray()
        : [Unquote(Values)];

    internal bool Matches(IReadOnlyDictionary<string, string> row)
    {
        var value = TrialDesignCatalog.Cell(row, Field);
        return Comparator switch
        {
            "EQ" or "IN" => Members.Contains(value, TrialDesignCatalog.IgnoreCase),
            "NE" => !Members.Contains(value, TrialDesignCatalog.IgnoreCase),
            "NOTIN" => !Values.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(Unquote).Contains(value, TrialDesignCatalog.IgnoreCase),
            _ => false
        };
    }

    internal static string Unquote(string value) => value.Trim().Trim('\'', '"');
}

internal sealed record TrialDesignRule(IReadOnlyList<TrialDesignCondition> Conditions, TrialDesignTerm[] Terms,
    string[]? DictionaryNames = null, string? DictionaryVersion = null, string[]? CodeListRefs = null, bool? IsExtensible = null);

internal sealed record TrialDesignConfigVersions(string[] SdtmCt, string[] Unii, string[] NdfRt, string[] Loinc);

internal enum TrialDesignValueKind { Text, Integer, Decimal, Duration, Date }

public sealed record TrialDesignParameter(string Code, string Name, bool IsRequired)
{
    internal TrialDesignValueKind ValueKind { get; init; }
}

public sealed class TrialDesignCatalog
{
    internal static readonly StringComparer IgnoreCase = StringComparer.OrdinalIgnoreCase;
    private readonly IReadOnlyDictionary<string, string> _parameters;
    private readonly IReadOnlyList<TrialDesignRule> _rules;
    private readonly IReadOnlyDictionary<string, TrialDesignTerm[]> _standard;
    private readonly IReadOnlyDictionary<string, string[]> _standardCodeListRefs;
    private readonly IReadOnlyDictionary<string, TrialDesignTerm[]> _observed;
    private readonly HashSet<string> _required;
    private readonly IReadOnlyDictionary<string, TrialDesignValueKind> _valueKinds;
    private readonly TrialDesignConfigVersions _configVersions;
    private readonly Func<string, string[], TrialDesignTerm[]>? _loadVersionedTerms;
    private readonly IReadOnlyDictionary<string, bool> _codeListExtensible;
    private readonly Func<string, string[], bool?>? _loadVersionedExtensible;
    private readonly string[] _parameterCodeListRefs;
    private readonly string _defaultSdtmCtVersion;
    private readonly Func<string, string, string?, bool, CancellationToken, Task<TrialDesignTerm[]>>? _searchUniiTerms;
    private readonly string _defaultUniiVersion;
    private readonly ConcurrentDictionary<string, TrialDesignTerm[]> _defaultOptionsCache = new(IgnoreCase);

    internal TrialDesignCatalog(IReadOnlyDictionary<string, string> parameters, IReadOnlyList<TrialDesignRule> rules,
        IReadOnlyDictionary<string, TrialDesignTerm[]> standard, IReadOnlyDictionary<string, TrialDesignTerm[]> observed,
        IReadOnlyList<TrialDesignParameter> presets, TrialDesignConfigVersions? configVersions = null,
        IReadOnlyDictionary<string, string[]>? standardCodeListRefs = null,
        Func<string, string[], TrialDesignTerm[]>? loadVersionedTerms = null,
        string? defaultSdtmCtVersion = null,
        IReadOnlyDictionary<string, bool>? codeListExtensible = null,
        Func<string, string[], bool?>? loadVersionedExtensible = null,
        string[]? parameterCodeListRefs = null,
        Func<string, string, string?, bool, CancellationToken, Task<TrialDesignTerm[]>>? searchUniiTerms = null,
        string? defaultUniiVersion = null)
    {
        _parameters = parameters;
        _rules = rules;
        _standard = standard;
        _standardCodeListRefs = standardCodeListRefs ?? new Dictionary<string, string[]>(IgnoreCase);
        _observed = observed;
        _configVersions = configVersions ?? TrialDesignCatalogService.ConfigVersions.Value;
        _loadVersionedTerms = loadVersionedTerms;
        _codeListExtensible = codeListExtensible ?? new Dictionary<string, bool>(IgnoreCase);
        _loadVersionedExtensible = loadVersionedExtensible;
        _parameterCodeListRefs = parameterCodeListRefs ?? [];
        _defaultSdtmCtVersion = defaultSdtmCtVersion?.Trim() ?? "";
        _searchUniiTerms = searchUniiTerms;
        _defaultUniiVersion = defaultUniiVersion?.Trim() ?? "";
        Presets = presets.Select(parameter => parameter with { Name = ParameterName(parameter.Code) ?? parameter.Name }).ToArray();
        _required = Presets.Where(parameter => parameter.IsRequired).Select(parameter => parameter.Code).ToHashSet(IgnoreCase);
        _valueKinds = Presets.ToDictionary(parameter => parameter.Code, parameter => parameter.ValueKind, IgnoreCase);
        ParameterCodes = parameters.Keys.Order(IgnoreCase).ToArray();
        OptionalParameterCodes = ParameterCodes.Where(code => !IsRequired(code)).ToArray();
    }

    public IReadOnlyList<TrialDesignParameter> Presets { get; }
    public IReadOnlyList<string> ParameterCodes { get; }
    internal IReadOnlyList<string> OptionalParameterCodes { get; }
    internal bool IsParameterCodeExtensible =>
        _parameterCodeListRefs.Length == 0 || (ResolveExtensible(_defaultSdtmCtVersion, _parameterCodeListRefs) ?? true);
    internal bool IsRequired(string code) => _required.Contains(code.TrimEnd(' '));
    internal TrialDesignValueKind ValueKind(string code) => _valueKinds.GetValueOrDefault(code.Trim());

    internal bool TryGetDefaultTerminology(string? parameterCode, out string reference, out string version)
    {
        var code = parameterCode?.Trim() ?? string.Empty;
        if (code.Length > 0 && _standardCodeListRefs.TryGetValue(code, out var stdRefs) && stdRefs.Length > 0)
        {
            reference = "CDISC CT";
            version = _loadVersionedTerms != null ? _defaultSdtmCtVersion : string.Empty;
            return true;
        }

        reference = string.Empty;
        version = string.Empty;
        return false;
    }

    internal IReadOnlyDictionary<string, string> CreatePresetRow(string study, long seq, TrialDesignParameter parameter)
    {
        var row = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["STUDYID"] = study,
            ["DOMAIN"] = "TS",
            ["TSSEQ"] = seq.ToString(CultureInfo.InvariantCulture),
            ["TSPARMCD"] = parameter.Code,
            ["TSPARM"] = parameter.Name
        };
        if (TryGetDefaultTerminology(parameter.Code, out var reference, out var version))
        {
            if (reference.Length > 0) row["TSVCDREF"] = reference;
            if (version.Length > 0) row["TSVCDVER"] = version;
        }
        return row;
    }

    public IEnumerable<IReadOnlyDictionary<string, string>> MissingPresetRows(
        IReadOnlyList<IReadOnlyDictionary<string, string>> rows, string defaultStudyId, bool includeOptional)
    {
        var studies = rows.Where(row => !string.IsNullOrWhiteSpace(Cell(row, "STUDYID")))
            .GroupBy(row => Cell(row, "STUDYID").TrimEnd(' '), StringComparer.Ordinal)
            .Select(group => (Study: group.Key, Rows: group.ToArray())).ToArray();
        if (studies.Length == 0)
            studies = [(defaultStudyId.TrimEnd(' '), rows.ToArray())];

        foreach (var (study, studyRows) in studies)
        {
            var existing = studyRows.Select(row => Cell(row, "TSPARMCD").TrimEnd(' ')).ToHashSet(IgnoreCase);
            foreach (var parameter in Presets.Where(parameter => (includeOptional || parameter.IsRequired) && !existing.Contains(parameter.Code)))
                yield return CreatePresetRow(study, 1, parameter);
        }
    }

    internal static long NextSequence(IEnumerable<string> groupSequences)
    {
        const long maxSequence = 9_007_199_254_740_992L;
        var used = groupSequences.Select(value => long.TryParse(value, NumberStyles.Integer,
                CultureInfo.InvariantCulture, out var seq) ? seq : 0)
            .Where(seq => seq is > 0 and <= maxSequence).ToHashSet();
        var last = used.DefaultIfEmpty().Max();
        var next = last < maxSequence ? last + 1 : 1;
        while (used.Contains(next)) next = next == maxSequence ? 1 : next + 1;
        return next;
    }

    internal static IReadOnlyDictionary<string, string> NewRow(string study, long seq, TrialDesignParameter? parameter = null) =>
        new Dictionary<string, string>
        {
            ["STUDYID"] = study, ["DOMAIN"] = "TS", ["TSSEQ"] = seq.ToString(CultureInfo.InvariantCulture),
            ["TSPARMCD"] = parameter?.Code ?? "", ["TSPARM"] = parameter?.Name ?? ""
        };
    internal string? ParameterName(string code) => _parameters.GetValueOrDefault(code);
    internal static string Cell(IReadOnlyDictionary<string, string> row, string name) => row.GetValueOrDefault(name) ?? "";

    internal TrialDesignTerm[] Options(IReadOnlyDictionary<string, string> row)
    {
        var parameter = Cell(row, "TSPARMCD").Trim();
        if (string.IsNullOrWhiteSpace(parameter)) return [];
        var reference = Cell(row, "TSVCDREF").Trim();
        var version = Cell(row, "TSVCDVER").Trim();
        var observed = _observed.GetValueOrDefault(parameter) ?? [];
        var rules = _rules.Where(rule => rule.Conditions.All(condition => condition.Matches(row))).ToArray();

        if (rules.Length == 0 && observed.Length == 0 &&
            ((reference.Length == 0 && version.Length == 0) ||
             (_standardCodeListRefs.ContainsKey(parameter) &&
              (reference.Length == 0 || MatchesReference(reference, "CDISC CT")) &&
              (version.Length == 0 || IgnoreCase.Equals(version, _defaultSdtmCtVersion)))))
        {
            return _defaultOptionsCache.GetOrAdd(parameter, key =>
            {
                IEnumerable<TrialDesignTerm> defaultCandidates;
                if (_loadVersionedTerms != null && _standardCodeListRefs.TryGetValue(key, out var defaultStdRefs) && defaultStdRefs.Length > 0)
                {
                    defaultCandidates = _defaultSdtmCtVersion.Length > 0
                        ? _loadVersionedTerms(_defaultSdtmCtVersion, defaultStdRefs)
                        : _standard.GetValueOrDefault(key) ?? [];
                }
                else
                {
                    defaultCandidates = _standard.GetValueOrDefault(key) ?? [];
                }

                return defaultCandidates
                    .Distinct()
                    .OrderBy(x => x.Value, IgnoreCase)
                    .ThenBy(x => x.Code, IgnoreCase)
                    .ThenBy(x => x.Version, IgnoreCase)
                    .ToArray();
            });
        }

        IEnumerable<TrialDesignTerm> candidates;
        var effectiveVersion = version.Length > 0 ? version : _defaultSdtmCtVersion;
        if (rules.Length == 0)
        {
            if (_loadVersionedTerms != null && _standardCodeListRefs.TryGetValue(parameter, out var stdRefs) && stdRefs.Length > 0)
            {
                candidates = effectiveVersion.Length > 0
                    ? _loadVersionedTerms(effectiveVersion, stdRefs)
                    : _standard.GetValueOrDefault(parameter) ?? observed;
            }
            else
            {
                candidates = _standard.GetValueOrDefault(parameter) ?? observed;
            }
        }
        else
        {
            var ruleCandidates = new List<TrialDesignTerm>();
            foreach (var rule in rules)
            {
                if (rule.DictionaryNames is { } names)
                {
                    ruleCandidates.AddRange(observed.Where(term => names.Contains(term.Reference, IgnoreCase)));
                }
                else if (rule.Terms.Length > 0)
                {
                    ruleCandidates.AddRange(rule.Terms);
                }
                else if (_loadVersionedTerms != null && rule.CodeListRefs is { Length: > 0 } ruleRefs)
                {
                    if (effectiveVersion.Length > 0)
                        ruleCandidates.AddRange(_loadVersionedTerms(effectiveVersion, ruleRefs));
                }
            }
            candidates = ruleCandidates;
        }

        bool MatchesFilters(TrialDesignTerm term) =>
            (reference.Length == 0 || MatchesReference(reference, term.Reference)) &&
            (version.Length == 0 || IgnoreCase.Equals(version, term.Version));

        // A known observed tuple may establish a version for a matching term; it does not
        // establish that other values from the same terminology were valid in that version.
        var terms = candidates.Distinct().ToArray();
        return terms.Where(MatchesFilters)
            .Concat(observed.Where(term => MatchesFilters(term) && terms.Any(allowed =>
                allowed.Value == term.Value && IgnoreCase.Equals(allowed.Code, term.Code) &&
                MatchesReference(allowed.Reference, term.Reference))))
            .Distinct().OrderBy(x => x.Value, IgnoreCase).ThenBy(x => x.Code, IgnoreCase).ThenBy(x => x.Version, IgnoreCase).ToArray();
    }

    internal bool HasAsyncValueOptions(IReadOnlyDictionary<string, string> row) =>
        _searchUniiTerms != null && IsUniiReference(Cell(row, "TSVCDREF").Trim());

    internal Task<TrialDesignTerm[]> SearchAsyncValueOptionsAsync(
        IReadOnlyDictionary<string, string> row,
        string? query,
        bool prioritizeCode,
        CancellationToken cancellationToken)
    {
        if (_searchUniiTerms == null)
            return Task.FromResult(Array.Empty<TrialDesignTerm>());

        var reference = Cell(row, "TSVCDREF").Trim();
        if (!IsUniiReference(reference))
            return Task.FromResult(Array.Empty<TrialDesignTerm>());

        var version = Cell(row, "TSVCDVER").Trim();
        var effectiveVersion = version.Length > 0 ? version : _defaultUniiVersion;
        return _searchUniiTerms(reference, effectiveVersion, query, prioritizeCode, cancellationToken);
    }

    internal bool IsValueExtensible(IReadOnlyDictionary<string, string> row)
    {
        if (IsUniiReference(Cell(row, "TSVCDREF").Trim()))
            return true;

        var parameter = Cell(row, "TSPARMCD").Trim();
        if (string.IsNullOrWhiteSpace(parameter)) return true;

        var version = Cell(row, "TSVCDVER").Trim();
        var effectiveVersion = version.Length > 0 ? version : _defaultSdtmCtVersion;
        var rules = _rules.Where(rule => rule.Conditions.All(condition => condition.Matches(row))).ToArray();
        if (rules.Length > 0)
        {
            foreach (var rule in rules)
            {
                if (rule.DictionaryNames != null)
                    return true;
                if (rule.CodeListRefs is { Length: > 0 } ruleRefs &&
                    ResolveExtensible(effectiveVersion, ruleRefs) is { } ruleExtensible)
                {
                    if (ruleExtensible) return true;
                    continue;
                }
                if (rule.IsExtensible == true)
                    return true;
            }
            return false;
        }

        if (_standardCodeListRefs.TryGetValue(parameter, out var stdRefs) && stdRefs.Length > 0)
            return ResolveExtensible(effectiveVersion, stdRefs) ?? false;

        return true;
    }

    private bool? ResolveExtensible(string effectiveVersion, string[] codeListRefs)
    {
        if (codeListRefs.Length == 0)
            return null;

        if (_loadVersionedExtensible != null && effectiveVersion.Length > 0 &&
            _loadVersionedExtensible(effectiveVersion, codeListRefs) is { } versioned)
        {
            return versioned;
        }

        bool? resolved = null;
        foreach (var codeListRef in codeListRefs)
        {
            if (_codeListExtensible.TryGetValue(codeListRef, out var extensible))
            {
                if (extensible) return true;
                resolved = false;
            }
        }
        return resolved;
    }

    internal string[] VersionOptions(IReadOnlyDictionary<string, string> row)
    {
        var parameter = Cell(row, "TSPARMCD").Trim();
        if (string.IsNullOrWhiteSpace(parameter)) return [];

        var reference = Cell(row, "TSVCDREF").Trim();
        var observed = _observed.GetValueOrDefault(parameter) ?? [];
        var rules = _rules.Where(rule => rule.Conditions.All(condition => condition.Matches(row))).ToArray();

        var references = new List<string>();
        if (reference.Length > 0) references.Add(reference);
        if (rules.Length > 0)
        {
            foreach (var rule in rules)
            {
                if (rule.DictionaryNames != null) references.AddRange(rule.DictionaryNames);
                references.AddRange(rule.Terms.Select(t => t.Reference).Where(r => r.Length > 0));
                if (rule.CodeListRefs is { Length: > 0 }) references.Add("CDISC CT");
            }
        }
        else if (_standardCodeListRefs.TryGetValue(parameter, out var stdRefs) && stdRefs.Length > 0)
        {
            references.Add("CDISC CT");
        }
        else if (_standard.TryGetValue(parameter, out var standardTerms))
        {
            references.AddRange(standardTerms.Select(t => t.Reference).Where(r => r.Length > 0));
        }

        if (references.Count == 0)
            references.AddRange(observed.Select(t => t.Reference).Where(r => r.Length > 0));

        if (references.Any(IsSdtmCtReference))
            return _configVersions.SdtmCt;
        if (references.Any(IsUniiReference))
            return _configVersions.Unii;
        if (references.Any(IsNdfRtReference))
            return _configVersions.NdfRt;
        if (references.Any(IsLoincReference))
            return _configVersions.Loinc;

        if (references.Count == 0)
        {
            if (IgnoreCase.Equals(parameter, "PCLAS") || IgnoreCase.Equals(parameter, "PCLASS"))
                return _configVersions.NdfRt;
            if (IgnoreCase.Equals(parameter, "TRT") ||
                IgnoreCase.Equals(parameter, "COMPTRT") ||
                IgnoreCase.Equals(parameter, "CURTRT"))
                return _configVersions.Unii;
        }

        return rules.SelectMany(r => r.Terms.Select(t => t.Version).Append(r.DictionaryVersion ?? ""))
            .Concat(observed.Select(t => t.Version))
            .Where(v => !string.IsNullOrWhiteSpace(v))
            .Distinct(IgnoreCase)
            .OrderByDescending(v => v, IgnoreCase)
            .ToArray();
    }

    internal static bool MatchesReference(string filterReference, string termReference) =>
        IgnoreCase.Equals(filterReference, termReference) ||
        (IsSdtmCtReference(filterReference) && IsSdtmCtReference(termReference));

    private static bool IsSdtmCtReference(string reference) =>
        IgnoreCase.Equals(reference, "CDISC") ||
        IgnoreCase.Equals(reference, "CDISC CT") ||
        reference.StartsWith("CDISC SDTM", StringComparison.OrdinalIgnoreCase) ||
        IgnoreCase.Equals(reference, "SDTM") ||
        IgnoreCase.Equals(reference, "SDTM CT");

    private static bool IsUniiReference(string reference) =>
        IgnoreCase.Equals(reference, "UNII") ||
        IgnoreCase.Equals(reference, "FDA UNII");

    private static bool IsNdfRtReference(string reference) =>
        IgnoreCase.Equals(reference, "NDF-RT") ||
        IgnoreCase.Equals(reference, "MED-RT") ||
        IgnoreCase.Equals(reference, "NDF-RT/MED-RT");

    private static bool IsLoincReference(string reference) =>
        IgnoreCase.Equals(reference, "LOINC");
}

public sealed class TrialDesignCatalogService(ISqlSugarClient database)
{
    private const string SettingValuePrefix = "TS.TSVAL.TSPARMCD.EQ.";
    private static readonly StringComparer IgnoreCase = TrialDesignCatalog.IgnoreCase;
    private static readonly Regex CtDate = new(@"^(?:CDISC\s+)?SDTM\s+(\d{4}-\d{2}-\d{2})$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Lazy<TrialDesignParameter[]> StandardParameters = new(ReadStandardParameters);
    internal static readonly Lazy<TrialDesignConfigVersions> ConfigVersions = new(ReadConfigVersions);

    private readonly object _settingCacheGate = new();
    private CachedSettingMetadata? _cachedSettingMetadata;

    internal bool CanLoadInBackground => !IsInMemoryDatabase(database);

    private static bool IsInMemoryDatabase(ISqlSugarClient client)
    {
        try
        {
            var projectConn = client.AsTenant().GetConnectionScope("project").CurrentConnectionConfig.ConnectionString ?? "";
            var settingConn = client.AsTenant().GetConnectionScope("setting").CurrentConnectionConfig.ConnectionString ?? "";
            return IsInMemoryConnectionString(projectConn) || IsInMemoryConnectionString(settingConn);
        }
        catch
        {
            return true;
        }
    }

    private static bool IsInMemoryConnectionString(string connectionString) =>
        connectionString.Contains(":memory:", StringComparison.OrdinalIgnoreCase) ||
        connectionString.Contains("Mode=Memory", StringComparison.OrdinalIgnoreCase);

    private static string? TryGetSqliteFilePath(string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
            return null;
        foreach (var part in connectionString.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var idx = part.IndexOf('=');
            if (idx <= 0) continue;
            var key = part[..idx].Trim();
            if (key.Equals("Data Source", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("DataSource", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("Filename", StringComparison.OrdinalIgnoreCase))
            {
                return part[(idx + 1)..].Trim().Trim('"');
            }
        }
        return null;
    }

    private static DateTime? GetFileWriteTimeUtc(string? connectionString)
    {
        var path = TryGetSqliteFilePath(connectionString);
        return !string.IsNullOrEmpty(path) && File.Exists(path) ? File.GetLastWriteTimeUtc(path) : null;
    }

    private sealed class CachedSettingMetadata
    {
        public required string ConnectionString { get; init; }
        public DateTime? FileLastWriteTimeUtc { get; init; }
        public required List<VariableCodeList> Mappings { get; init; }
        public required List<CodeListReference> References { get; init; }
        public required Dictionary<string, bool> BaseCodeListExtensible { get; init; }
        public required string[] ParameterCodeListRefs { get; init; }
        public required string[] MappingRefs { get; init; }
        public required Dictionary<string, string[]> StandardCodeListRefs { get; init; }
        public required string[] DbSdtmCtVersions { get; init; }
        public required Dictionary<string, int> SdtmCtVersionBits { get; init; }
        public required bool HasVersionedSdtmCt { get; init; }
        public required bool HasVersionedExtensibleTable { get; init; }
        public required string[] DbUniiVersions { get; init; }
        public required Dictionary<string, int> UniiVersionBits { get; init; }
        public required bool HasVersionedUnii { get; init; }
        public required string[] DbNdfRtVersions { get; init; }
        public required string[] DbLoincVersions { get; init; }
        public ConcurrentDictionary<(string Version, string CodeListRef), TrialDesignTerm[]> VersionedTerms { get; } = new();
        public ConcurrentDictionary<(string Version, string CodeListRef), bool?> VersionedExtensible { get; } = new();
        public ConcurrentDictionary<string, Dictionary<string, string>> CachedSettingParametersByVersion { get; } = new(IgnoreCase);
    }

    private static TrialDesignConfigVersions ReadConfigVersions()
    {
        var dataRoot = Path.Combine(AppContext.BaseDirectory, "configs", "data");
        var sdtmCt = ReadVersionDirectories(Path.Combine(dataRoot, "CDISC", "SDTM"));
        if (sdtmCt.Length == 0)
            sdtmCt = DefineValidationOptionsProvider.Load().SdtmCtVersions.ToArray();

        var unii = ReadVersionDirectories(Path.Combine(dataRoot, "UNII"));
        if (unii.Length == 0)
            unii = P21ConfigStore.GetDictionaryVersions("unii_version").ToArray();

        var ndfRt = ReadVersionDirectories(Path.Combine(dataRoot, "NDF-RT"));
        if (ndfRt.Length == 0)
            ndfRt = P21ConfigStore.GetDictionaryVersions("ndf_rt_version").ToArray();

        var loinc = ReadVersionDirectories(Path.Combine(dataRoot, "LOINC"));
        if (loinc.Length == 0)
            loinc = P21ConfigStore.GetDictionaryVersions("loinc_version").ToArray();

        return new TrialDesignConfigVersions(sdtmCt, unii, ndfRt, loinc);
    }

    private static string[] ReadVersionDirectories(string directory)
    {
        if (!Directory.Exists(directory)) return [];
        return Directory.EnumerateDirectories(directory)
            .Select(Path.GetFileName)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Select(name => name!)
            .Distinct(IgnoreCase)
            .OrderByDescending(name => name, IgnoreCase)
            .ToArray();
    }

    private static async Task<(string[] Versions, Dictionary<string, int> BitByVersion, bool HasTermTable)> ReadSdtmCtVersionMetadataAsync(ISqlSugarClient settings)
    {
        var hasVersionTable = await TableExistsAsync(settings, "sdtm_ct_version");
        if (!hasVersionTable)
            return ([], new Dictionary<string, int>(IgnoreCase), false);

        var hasTermTable = await TableExistsAsync(settings, "sdtm_ct_term");
        const string sql = "SELECT bit_index, version_date FROM sdtm_ct_version ORDER BY bit_index DESC";
        var versions = new List<string>();
        var bitByVersion = new Dictionary<string, int>(IgnoreCase);
        using (var reader = await settings.Ado.GetDataReaderAsync(sql))
        {
            while (reader.Read())
            {
                if (reader.IsDBNull(0) || reader.IsDBNull(1))
                    continue;
                var bitIndex = reader.GetInt32(0);
                var version = reader.GetString(1).Trim();
                if (version.Length == 0)
                    continue;
                versions.Add(version);
                bitByVersion.TryAdd(version, bitIndex);
            }
        }
        return (versions.ToArray(), bitByVersion, hasTermTable && bitByVersion.Count > 0);
    }

    private static async Task<(string[] Versions, Dictionary<string, int> BitByVersion, bool HasTermTable)> ReadExternalDictionaryMetadataAsync(
        ISqlSugarClient settings, string versionTableName, string termTableName)
    {
        if (!await TableExistsAsync(settings, versionTableName).ConfigureAwait(false))
            return ([], new Dictionary<string, int>(IgnoreCase), false);

        var hasTermTable = await TableExistsAsync(settings, termTableName).ConfigureAwait(false);
        var sql = $"SELECT bit_index, version FROM \"{versionTableName}\" ORDER BY bit_index DESC";
        var versions = new List<string>();
        var bitByVersion = new Dictionary<string, int>(IgnoreCase);
        using (var reader = await settings.Ado.GetDataReaderAsync(sql).ConfigureAwait(false))
        {
            while (reader.Read())
            {
                if (reader.IsDBNull(0) || reader.IsDBNull(1))
                    continue;
                var bitIndex = reader.GetInt32(0);
                var version = reader.GetString(1).Trim();
                if (version.Length == 0)
                    continue;
                versions.Add(version);
                bitByVersion.TryAdd(version, bitIndex);
            }
        }
        return (versions.ToArray(), bitByVersion, hasTermTable && bitByVersion.Count > 0);
    }

    private static string? GetPrefixUpperBound(string prefix)
    {
        if (string.IsNullOrEmpty(prefix))
            return null;
        var last = prefix[^1];
        if (last == char.MaxValue)
            return null;
        return prefix[..^1] + (char)(last + 1);
    }

    private static string EscapeLikePattern(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal)
             .Replace("%", "\\%", StringComparison.Ordinal)
             .Replace("_", "\\_", StringComparison.Ordinal);

    private static TrialDesignTerm[] QueryUniiTerms(
        ISqlSugarClient database,
        bool useIsolatedClient,
        string reference,
        string version,
        long maskLo,
        long maskHi,
        string? query,
        bool prioritizeCode,
        int limit,
        CancellationToken cancellationToken)
    {
        if (useIsolatedClient)
        {
            using var isolated = database.CreateIsolatedClient();
            return QueryUniiTermsOnScope(isolated.AsTenant().GetConnectionScope("setting"), reference, version, maskLo, maskHi, query, prioritizeCode, limit, cancellationToken);
        }
        return QueryUniiTermsOnScope(database.AsTenant().GetConnectionScope("setting"), reference, version, maskLo, maskHi, query, prioritizeCode, limit, cancellationToken);
    }

    private static TrialDesignTerm[] QueryUniiTermsOnScope(
        ISqlSugarClient settings,
        string reference,
        string version,
        long maskLo,
        long maskHi,
        string? query,
        bool prioritizeCode,
        int limit,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var trimmed = query?.Trim() ?? string.Empty;
        var results = new List<TrialDesignTerm>(Math.Min(limit, 64));
        var seen = new HashSet<string>(IgnoreCase);

        void AppendRows(string sql, params SugarParameter[] parameters)
        {
            using var reader = settings.Ado.GetDataReader(sql, parameters);
            while (reader.Read())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (reader.IsDBNull(0) || reader.IsDBNull(1))
                    continue;
                var code = reader.GetString(0).Trim();
                var name = reader.GetString(1).Trim();
                if (name.Length == 0 || !seen.Add($"{name}\0{code}"))
                    continue;
                results.Add(new TrialDesignTerm(name, code, reference, version));
                if (results.Count >= limit)
                    break;
            }
        }

        if (trimmed.Length == 0)
        {
            // Prioritize clean, human-readable substance names (A-Z, no nested IUPAC parentheses/digits)
            // before falling back to all terms in the version so small/custom datasets are never starved.
            var cleanEmptySql = prioritizeCode
                ? """
                  SELECT code, name
                  FROM unii_term
                  WHERE substr(name, 1, 1) >= 'A' AND substr(name, 1, 1) <= 'Z'
                    AND instr(name, '(') = 0 AND instr(name, '-') = 0 AND instr(name, '.') = 0
                    AND name NOT GLOB '*[0-9]*' AND length(name) <= 40
                    AND ((version_mask_lo & @maskLo) != 0 OR (version_mask_hi & @maskHi) != 0)
                  ORDER BY code
                  LIMIT @limit
                  """
                : """
                  SELECT code, name
                  FROM unii_term
                  WHERE name >= 'A' AND name < '['
                    AND instr(name, '(') = 0 AND instr(name, '-') = 0 AND instr(name, '.') = 0
                    AND name NOT GLOB '*[0-9]*' AND length(name) <= 40
                    AND ((version_mask_lo & @maskLo) != 0 OR (version_mask_hi & @maskHi) != 0)
                  ORDER BY name
                  LIMIT @limit
                  """;
            AppendRows(cleanEmptySql,
                new SugarParameter("@maskLo", maskLo),
                new SugarParameter("@maskHi", maskHi),
                new SugarParameter("@limit", limit));

            if (results.Count < limit)
            {
                var fallbackEmptySql = prioritizeCode
                    ? """
                      SELECT code, name
                      FROM unii_term
                      WHERE ((version_mask_lo & @maskLo) != 0 OR (version_mask_hi & @maskHi) != 0)
                      ORDER BY code
                      LIMIT @limit
                      """
                    : """
                      SELECT code, name
                      FROM unii_term
                      WHERE ((version_mask_lo & @maskLo) != 0 OR (version_mask_hi & @maskHi) != 0)
                      ORDER BY name
                      LIMIT @limit
                      """;
                AppendRows(fallbackEmptySql,
                    new SugarParameter("@maskLo", maskLo),
                    new SugarParameter("@maskHi", maskHi),
                    new SugarParameter("@limit", limit + seen.Count));
            }
            return results.ToArray();
        }

        var upper = trimmed.ToUpperInvariant();
        var upperBound = GetPrefixUpperBound(upper);
        var isAlphaQuery = IsAsciiLettersAndSpaces(upper);

        // Fast indexed range scan on name (idx_unii_term_name) and code (idx_unii_term_code).
        if (upperBound != null)
        {
            const string cleanNamePrefixSql = """
                SELECT code, name
                FROM unii_term
                WHERE name >= @start AND name < @end
                  AND instr(name, '(') = 0 AND instr(name, '-') = 0 AND instr(name, '.') = 0
                  AND name NOT GLOB '*[0-9]*' AND length(name) <= 60
                  AND ((version_mask_lo & @maskLo) != 0 OR (version_mask_hi & @maskHi) != 0)
                ORDER BY name
                LIMIT @limit
                """;
            const string namePrefixSql = """
                SELECT code, name
                FROM unii_term
                WHERE name >= @start AND name < @end
                  AND ((version_mask_lo & @maskLo) != 0 OR (version_mask_hi & @maskHi) != 0)
                ORDER BY name
                LIMIT @limit
                """;
            const string codePrefixSql = """
                SELECT code, name
                FROM unii_term
                WHERE code >= @start AND code < @end
                  AND ((version_mask_lo & @maskLo) != 0 OR (version_mask_hi & @maskHi) != 0)
                ORDER BY code
                LIMIT @limit
                """;

            if (prioritizeCode)
            {
                AppendRows(codePrefixSql,
                    new SugarParameter("@start", upper),
                    new SugarParameter("@end", upperBound),
                    new SugarParameter("@maskLo", maskLo),
                    new SugarParameter("@maskHi", maskHi),
                    new SugarParameter("@limit", limit));

                if (results.Count < limit && isAlphaQuery)
                {
                    AppendRows(cleanNamePrefixSql,
                        new SugarParameter("@start", upper),
                        new SugarParameter("@end", upperBound),
                        new SugarParameter("@maskLo", maskLo),
                        new SugarParameter("@maskHi", maskHi),
                        new SugarParameter("@limit", limit + seen.Count));
                }

                if (results.Count < limit)
                {
                    AppendRows(namePrefixSql,
                        new SugarParameter("@start", upper),
                        new SugarParameter("@end", upperBound),
                        new SugarParameter("@maskLo", maskLo),
                        new SugarParameter("@maskHi", maskHi),
                        new SugarParameter("@limit", limit + seen.Count));
                }
            }
            else
            {
                if (isAlphaQuery)
                {
                    AppendRows(cleanNamePrefixSql,
                        new SugarParameter("@start", upper),
                        new SugarParameter("@end", upperBound),
                        new SugarParameter("@maskLo", maskLo),
                        new SugarParameter("@maskHi", maskHi),
                        new SugarParameter("@limit", limit));
                }

                if (results.Count < limit)
                {
                    AppendRows(namePrefixSql,
                        new SugarParameter("@start", upper),
                        new SugarParameter("@end", upperBound),
                        new SugarParameter("@maskLo", maskLo),
                        new SugarParameter("@maskHi", maskHi),
                        new SugarParameter("@limit", limit + seen.Count));
                }

                if (results.Count < limit)
                {
                    AppendRows(codePrefixSql,
                        new SugarParameter("@start", upper),
                        new SugarParameter("@end", upperBound),
                        new SugarParameter("@maskLo", maskLo),
                        new SugarParameter("@maskHi", maskHi),
                        new SugarParameter("@limit", limit + seen.Count));
                }
            }
        }

        // Fall back to substring match only when prefix scans yield fewer than limit results and the query is specific enough.
        if (results.Count < limit && upper.Length >= 3)
        {
            var remaining = limit - results.Count;
            var pattern = $"%{EscapeLikePattern(upper)}%";
            const string containsSql = """
                SELECT code, name
                FROM unii_term
                WHERE name LIKE @pattern ESCAPE '\'
                  AND ((version_mask_lo & @maskLo) != 0 OR (version_mask_hi & @maskHi) != 0)
                ORDER BY
                  CASE WHEN name >= 'A' AND name < '[' AND instr(name, '(') = 0 AND instr(name, '-') = 0 AND name NOT GLOB '*[0-9]*' THEN 0
                       WHEN name >= 'A' AND name < '[' AND instr(name, '(') = 0 THEN 1
                       WHEN name >= 'A' AND name < '[' THEN 2
                       ELSE 3 END,
                  length(name),
                  name
                LIMIT @limit
                """;
            AppendRows(containsSql,
                new SugarParameter("@pattern", pattern),
                new SugarParameter("@maskLo", maskLo),
                new SugarParameter("@maskHi", maskHi),
                new SugarParameter("@limit", remaining + seen.Count));
        }

        return results.ToArray();
    }

    private static bool IsAsciiLettersAndSpaces(string value)
    {
        var hasLetter = false;
        foreach (var ch in value)
        {
            if (ch is >= 'A' and <= 'Z')
            {
                hasLetter = true;
                continue;
            }
            if (ch != ' ')
                return false;
        }
        return hasLetter;
    }

    private static async Task<string[]> ReadExternalDictionaryVersionsAsync(ISqlSugarClient settings, string versionTableName)
    {
        if (!await TableExistsAsync(settings, versionTableName))
            return [];

        var sql = $"SELECT version FROM \"{versionTableName}\" ORDER BY bit_index DESC";
        var versions = new List<string>();
        using var reader = await settings.Ado.GetDataReaderAsync(sql);
        while (reader.Read())
        {
            if (reader.IsDBNull(0))
                continue;
            var version = reader.GetString(0).Trim();
            if (version.Length > 0)
                versions.Add(version);
        }
        return versions.ToArray();
    }

    private static async Task<string?> ReadProjectSdtmCtVersionAsync(ISqlSugarClient project, int projectId)
    {
        if (!await TableExistsAsync(project, "ProjectConfig"))
            return null;
        const string sql = "SELECT SdtmCtVersion FROM ProjectConfig WHERE ProjectId = @projectId LIMIT 1";
        using var reader = await project.Ado.GetDataReaderAsync(sql, new SugarParameter("@projectId", projectId));
        if (!reader.Read() || reader.IsDBNull(0))
            return null;
        var value = reader.GetString(0).Trim();
        return value.Length > 0 ? value : null;
    }

    private static async Task<bool> TableExistsAsync(ISqlSugarClient scope, string tableName)
    {
        const string sql = "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = @name LIMIT 1";
        using var reader = await scope.Ado.GetDataReaderAsync(sql, new SugarParameter("@name", tableName));
        return reader.Read();
    }

    private static TrialDesignTerm[] QueryVersionedTerms(ISqlSugarClient database, bool useIsolatedClient, string codeListRef, string version, long maskLo, long maskHi)
    {
        if (useIsolatedClient)
        {
            using var isolated = database.CreateIsolatedClient();
            return QueryVersionedTermsOnScope(isolated.AsTenant().GetConnectionScope("setting"), codeListRef, version, maskLo, maskHi);
        }
        return QueryVersionedTermsOnScope(database.AsTenant().GetConnectionScope("setting"), codeListRef, version, maskLo, maskHi);
    }

    private static TrialDesignTerm[] QueryVersionedTermsOnScope(ISqlSugarClient settings, string codeListRef, string version, long maskLo, long maskHi)
    {
        const string sql = """
            SELECT code_value, code, decoded_value
            FROM sdtm_ct_term
            WHERE code_list_ref = @codeListRef
              AND ((version_mask_lo & @maskLo) != 0 OR (version_mask_hi & @maskHi) != 0)
            """;
        var terms = new List<TrialDesignTerm>();
        using var reader = settings.Ado.GetDataReader(sql,
            new SugarParameter("@codeListRef", codeListRef),
            new SugarParameter("@maskLo", maskLo),
            new SugarParameter("@maskHi", maskHi));
        while (reader.Read())
        {
            if (reader.IsDBNull(0))
                continue;
            var value = reader.GetString(0);
            if (string.IsNullOrWhiteSpace(value))
                continue;
            var code = reader.IsDBNull(1) ? "" : reader.GetString(1);
            var description = reader.IsDBNull(2) ? "" : reader.GetString(2);
            terms.Add(new TrialDesignTerm(value, code, string.IsNullOrWhiteSpace(code) ? "" : "CDISC CT", version, description));
        }
        return terms.ToArray();
    }

    private static async Task PrefetchVersionedTermsAsync(
        ISqlSugarClient settings,
        IReadOnlyList<string> codeListRefs,
        string version,
        long maskLo,
        long maskHi,
        ConcurrentDictionary<(string Version, string CodeListRef), TrialDesignTerm[]> cache)
    {
        var versionKey = version.ToUpperInvariant();
        var missing = codeListRefs
            .Where(r => !string.IsNullOrWhiteSpace(r))
            .Distinct(IgnoreCase)
            .Where(r => !cache.ContainsKey((versionKey, r.ToUpperInvariant())))
            .ToArray();
        if (missing.Length == 0)
            return;

        var grouped = new Dictionary<string, List<TrialDesignTerm>>(IgnoreCase);
        foreach (var r in missing)
            grouped[r] = [];

        const int batchSize = 200;
        for (var offset = 0; offset < missing.Length; offset += batchSize)
        {
            var batch = missing.Skip(offset).Take(batchSize).ToArray();
            var parameters = new List<SugarParameter>(batch.Length + 2)
            {
                new("@maskLo", maskLo),
                new("@maskHi", maskHi)
            };
            var placeholders = new string[batch.Length];
            for (var i = 0; i < batch.Length; i++)
            {
                var name = $"@r{i}";
                placeholders[i] = name;
                parameters.Add(new SugarParameter(name, batch[i]));
            }

            var sql = $"""
                SELECT code_list_ref, code_value, code, decoded_value
                FROM sdtm_ct_term
                WHERE code_list_ref IN ({string.Join(", ", placeholders)})
                  AND ((version_mask_lo & @maskLo) != 0 OR (version_mask_hi & @maskHi) != 0)
                """;
            using var reader = await settings.Ado.GetDataReaderAsync(sql, parameters).ConfigureAwait(false);
            while (reader.Read())
            {
                if (reader.IsDBNull(0) || reader.IsDBNull(1))
                    continue;
                var codeListRef = reader.GetString(0);
                var value = reader.GetString(1);
                if (string.IsNullOrWhiteSpace(value))
                    continue;
                var code = reader.IsDBNull(2) ? "" : reader.GetString(2);
                var description = reader.IsDBNull(3) ? "" : reader.GetString(3);
                if (grouped.TryGetValue(codeListRef, out var list))
                    list.Add(new TrialDesignTerm(value, code, string.IsNullOrWhiteSpace(code) ? "" : "CDISC CT", version, description));
            }
        }

        foreach (var (codeListRef, list) in grouped)
            cache[(versionKey, codeListRef.ToUpperInvariant())] = list.ToArray();
    }

    private static bool? QueryVersionedCodeListExtensible(ISqlSugarClient database, bool useIsolatedClient, string codeListRef, long maskLo, long maskHi)
    {
        if (useIsolatedClient)
        {
            using var isolated = database.CreateIsolatedClient();
            return QueryVersionedCodeListExtensibleOnScope(isolated.AsTenant().GetConnectionScope("setting"), codeListRef, maskLo, maskHi);
        }
        return QueryVersionedCodeListExtensibleOnScope(database.AsTenant().GetConnectionScope("setting"), codeListRef, maskLo, maskHi);
    }

    private static bool? QueryVersionedCodeListExtensibleOnScope(ISqlSugarClient settings, string codeListRef, long maskLo, long maskHi)
    {
        const string sql = """
            SELECT extensible
            FROM sdtm_ct_code_list
            WHERE code_list_ref = @codeListRef
              AND ((version_mask_lo & @maskLo) != 0 OR (version_mask_hi & @maskHi) != 0)
            """;
        bool? resolved = null;
        using var reader = settings.Ado.GetDataReader(sql,
            new SugarParameter("@codeListRef", codeListRef),
            new SugarParameter("@maskLo", maskLo),
            new SugarParameter("@maskHi", maskHi));
        while (reader.Read())
        {
            if (reader.IsDBNull(0))
                continue;
            var value = reader.GetString(0).Trim();
            if (IgnoreCase.Equals(value, "Yes"))
                return true;
            if (IgnoreCase.Equals(value, "No"))
                resolved = false;
        }
        return resolved;
    }

    private static async Task PrefetchVersionedExtensibleAsync(
        ISqlSugarClient settings,
        IReadOnlyList<string> codeListRefs,
        string version,
        long maskLo,
        long maskHi,
        ConcurrentDictionary<(string Version, string CodeListRef), bool?> cache)
    {
        var versionKey = version.ToUpperInvariant();
        var missing = codeListRefs
            .Where(r => !string.IsNullOrWhiteSpace(r))
            .Distinct(IgnoreCase)
            .Where(r => !cache.ContainsKey((versionKey, r.ToUpperInvariant())))
            .ToArray();
        if (missing.Length == 0)
            return;

        var resolvedByRef = new Dictionary<string, bool?>(IgnoreCase);
        foreach (var r in missing)
            resolvedByRef[r] = null;

        const int batchSize = 200;
        for (var offset = 0; offset < missing.Length; offset += batchSize)
        {
            var batch = missing.Skip(offset).Take(batchSize).ToArray();
            var parameters = new List<SugarParameter>(batch.Length + 2)
            {
                new("@maskLo", maskLo),
                new("@maskHi", maskHi)
            };
            var placeholders = new string[batch.Length];
            for (var i = 0; i < batch.Length; i++)
            {
                var name = $"@r{i}";
                placeholders[i] = name;
                parameters.Add(new SugarParameter(name, batch[i]));
            }

            var sql = $"""
                SELECT code_list_ref, extensible
                FROM sdtm_ct_code_list
                WHERE code_list_ref IN ({string.Join(", ", placeholders)})
                  AND ((version_mask_lo & @maskLo) != 0 OR (version_mask_hi & @maskHi) != 0)
                """;
            using var reader = await settings.Ado.GetDataReaderAsync(sql, parameters).ConfigureAwait(false);
            while (reader.Read())
            {
                if (reader.IsDBNull(0) || reader.IsDBNull(1))
                    continue;
                var codeListRef = reader.GetString(0);
                var value = reader.GetString(1).Trim();
                if (!resolvedByRef.TryGetValue(codeListRef, out var current) || current == true)
                    continue;
                if (IgnoreCase.Equals(value, "Yes"))
                    resolvedByRef[codeListRef] = true;
                else if (IgnoreCase.Equals(value, "No"))
                    resolvedByRef[codeListRef] = false;
            }
        }

        foreach (var (codeListRef, extensible) in resolvedByRef)
            cache[(versionKey, codeListRef.ToUpperInvariant())] = extensible;
    }

    private static TrialDesignParameter[] ReadStandardParameters()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "configs", "2508.1", "SDTM-IG 3.4 (FDA).xml");
        const string odmNs = "http://www.cdisc.org/ns/odm/v1.3";
        const string defineNs = "http://www.cdisc.org/ns/def/v2.0";
        XNamespace odm = odmNs;
        XNamespace define = defineNs;

        XElement? list = null;
        HashSet<string>? neededItemOids = null;
        HashSet<string>? neededClauseOids = null;
        var items = new Dictionary<string, XElement>(StringComparer.Ordinal);
        var clauses = new Dictionary<string, XElement>(StringComparer.Ordinal);

        if (P21ConfigStore.TryLoadDocument("2508.1", "SDTM-IG 3.4 (FDA).xml") is { } document)
        {
            list = document.Descendants(define + "ValueListDef")
                .FirstOrDefault(element => (string?)element.Attribute("OID") == "VL.TS.TSVAL");
            if (list != null)
            {
                neededItemOids = list.Elements(odm + "ItemRef")
                    .Select(element => (string?)element.Attribute("ItemOID"))
                    .Where(oid => !string.IsNullOrEmpty(oid))
                    .Select(oid => oid!)
                    .ToHashSet(StringComparer.Ordinal);
                neededClauseOids = list.Elements(odm + "ItemRef")
                    .Select(element => (string?)element.Element(define + "WhereClauseRef")?.Attribute("WhereClauseOID"))
                    .Where(oid => !string.IsNullOrEmpty(oid))
                    .Select(oid => oid!)
                    .ToHashSet(StringComparer.Ordinal);
                foreach (var clause in document.Descendants(define + "WhereClauseDef"))
                {
                    var oid = (string?)clause.Attribute("OID");
                    if (oid != null && neededClauseOids.Contains(oid))
                        clauses[oid] = clause;
                }
                foreach (var item in document.Descendants(odm + "ItemDef"))
                {
                    var oid = (string?)item.Attribute("OID");
                    if (oid != null && neededItemOids.Contains(oid))
                        items[oid] = item;
                }
            }
        }
        else
        using (var reader = XmlReader.Create(path, new XmlReaderSettings { IgnoreComments = true, IgnoreWhitespace = true }))
        {
            var hasNode = reader.Read();
            while (hasNode)
            {
                if (reader.NodeType != XmlNodeType.Element)
                {
                    hasNode = reader.Read();
                    continue;
                }

                if (reader.LocalName == "ValueListDef" && reader.NamespaceURI == defineNs)
                {
                    if (reader.GetAttribute("OID") == "VL.TS.TSVAL")
                    {
                        list = (XElement)XNode.ReadFrom(reader);
                        neededItemOids = list.Elements(odm + "ItemRef")
                            .Select(element => (string?)element.Attribute("ItemOID"))
                            .Where(oid => !string.IsNullOrEmpty(oid))
                            .Select(oid => oid!)
                            .ToHashSet(StringComparer.Ordinal);
                        neededClauseOids = list.Elements(odm + "ItemRef")
                            .Select(element => (string?)element.Element(define + "WhereClauseRef")?.Attribute("WhereClauseOID"))
                            .Where(oid => !string.IsNullOrEmpty(oid))
                            .Select(oid => oid!)
                            .ToHashSet(StringComparer.Ordinal);
                        if (neededItemOids.Count == 0 && neededClauseOids.Count == 0)
                            break;
                    }
                    else
                    {
                        reader.Skip();
                    }
                    hasNode = !reader.EOF;
                    continue;
                }

                if (reader.LocalName == "WhereClauseDef" && reader.NamespaceURI == defineNs)
                {
                    var oid = reader.GetAttribute("OID");
                    if (oid != null && (neededClauseOids == null || neededClauseOids.Contains(oid)))
                    {
                        clauses[oid] = (XElement)XNode.ReadFrom(reader);
                        if (neededClauseOids != null && neededItemOids != null &&
                            clauses.Count == neededClauseOids.Count && items.Count == neededItemOids.Count)
                        {
                            break;
                        }
                    }
                    else
                    {
                        reader.Skip();
                    }
                    hasNode = !reader.EOF;
                    continue;
                }

                if (reader.LocalName == "ItemDef" && reader.NamespaceURI == odmNs)
                {
                    var oid = reader.GetAttribute("OID");
                    if (oid != null && (neededItemOids == null || neededItemOids.Contains(oid)))
                    {
                        items[oid] = (XElement)XNode.ReadFrom(reader);
                        if (neededClauseOids != null && neededItemOids != null &&
                            clauses.Count == neededClauseOids.Count && items.Count == neededItemOids.Count)
                        {
                            break;
                        }
                    }
                    else
                    {
                        reader.Skip();
                    }
                    hasNode = !reader.EOF;
                    continue;
                }

                hasNode = reader.Read();
            }
        }

        if (list == null)
            throw new InvalidDataException("Missing VL.TS.TSVAL in the bundled SDTM-IG configuration.");

        var parameters = list.Elements(odm + "ItemRef")
            .OrderBy(element => (int?)element.Attribute("OrderNumber") ?? int.MaxValue)
            .Select(element =>
            {
                var clauseId = (string)element.Element(define + "WhereClauseRef")!.Attribute("WhereClauseOID")!;
                var condition = clauses[clauseId].Elements(odm + "RangeCheck").Single(check =>
                    (string?)check.Attribute(define + "ItemOID") == "IT.TS.TSPARMCD" && (string?)check.Attribute("Comparator") == "EQ");
                var code = condition.Elements(odm + "CheckValue").Single().Value;
                var item = items[(string)element.Attribute("ItemOID")!];
                var name = (string?)item.Element(odm + "Description")?.Element(odm + "TranslatedText") ?? code;
                var required = (string?)element.Attribute("Mandatory") switch
                {
                    "Yes" => true,
                    "No" => false,
                    _ => throw new InvalidDataException($"Missing or invalid Mandatory attribute for {code}.")
                };
                return new TrialDesignParameter(code, name, required)
                {
                    ValueKind = (string?)item.Attribute("DataType") switch
                    {
                        "integer" => TrialDesignValueKind.Integer,
                        "float" => TrialDesignValueKind.Decimal,
                        "durationDatetime" => TrialDesignValueKind.Duration,
                        "date" or "datetime" or "partialDate" or "partialDatetime" or "incompleteDatetime" => TrialDesignValueKind.Date,
                        _ => TrialDesignValueKind.Text
                    }
                };
            }).ToArray();
        if (parameters.Length == 0 || !parameters.Any(parameter => parameter.IsRequired) ||
            parameters.Select(parameter => parameter.Code).Distinct(IgnoreCase).Count() != parameters.Length)
            throw new InvalidDataException("Invalid TS parameter list in the bundled SDTM-IG configuration.");
        return parameters;
    }

    private async Task<CachedSettingMetadata> GetOrLoadSettingMetadataAsync(ISqlSugarClient settings, bool allowCache)
    {
        var connString = settings.CurrentConnectionConfig.ConnectionString ?? "";
        var writeTime = allowCache ? GetFileWriteTimeUtc(connString) : null;
        if (allowCache)
        {
            lock (_settingCacheGate)
            {
                if (_cachedSettingMetadata is { } existing &&
                    string.Equals(existing.ConnectionString, connString, StringComparison.Ordinal) &&
                    existing.FileLastWriteTimeUtc == writeTime)
                {
                    return existing;
                }
            }
        }

        var mappings = await settings.Queryable<VariableCodeList>().Where(v => v.VariableName == "TSPARMCD" ||
            v.VariableName == "TSPARM" || v.VariableName!.StartsWith(SettingValuePrefix)).ToListAsync().ConfigureAwait(false);
        var listCodes = mappings.Select(m => m.CodeListCode).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().ToArray();
        var references = listCodes.Length == 0 ? [] : await settings.Queryable<CodeListReference>()
            .Where(r => listCodes.Contains(r.CodeListCode)).ToListAsync().ConfigureAwait(false);

        string[] SettingRefs(VariableCodeList mapping) => !string.IsNullOrWhiteSpace(mapping.CodeListRef) ? [mapping.CodeListRef] : references
            .Where(r => IgnoreCase.Equals(r.CodeListCode, mapping.CodeListCode) && !string.IsNullOrWhiteSpace(r.CodeListRef))
            .Select(r => r.CodeListRef!).Distinct(IgnoreCase).ToArray();

        var mappingRefs = mappings.SelectMany(SettingRefs).Distinct(IgnoreCase).ToArray();
        var refMetadata = mappingRefs.Length == 0 ? [] : await settings.Queryable<CodeListReference>()
            .Where(r => mappingRefs.Contains(r.CodeListRef!)).ToListAsync().ConfigureAwait(false);
        var baseCodeListExtensible = new Dictionary<string, bool>(IgnoreCase);
        foreach (var reference in references.Concat(refMetadata))
        {
            if (string.IsNullOrWhiteSpace(reference.CodeListRef) || string.IsNullOrWhiteSpace(reference.Extensible))
                continue;
            var isExtensible = IgnoreCase.Equals(reference.Extensible.Trim(), "Yes");
            if (baseCodeListExtensible.TryGetValue(reference.CodeListRef, out var existingExt))
                baseCodeListExtensible[reference.CodeListRef] = existingExt || isExtensible;
            else
                baseCodeListExtensible[reference.CodeListRef] = isExtensible;
        }

        var parameterCodeListRefs = mappings
            .Where(m => IgnoreCase.Equals(m.VariableName, "TSPARMCD"))
            .SelectMany(SettingRefs)
            .Distinct(IgnoreCase)
            .ToArray();

        var standardCodeListRefs = new Dictionary<string, string[]>(IgnoreCase);
        foreach (var group in mappings.Where(m => m.VariableName?.StartsWith(SettingValuePrefix, StringComparison.OrdinalIgnoreCase) == true)
                     .GroupBy(m => m.VariableName![SettingValuePrefix.Length..], IgnoreCase))
        {
            var groupRefs = group.SelectMany(SettingRefs).Distinct(IgnoreCase).ToArray();
            if (groupRefs.Length > 0)
                standardCodeListRefs[group.Key] = groupRefs;
        }

        var (dbSdtmCtVersions, sdtmCtVersionBits, hasVersionedSdtmCt) = await ReadSdtmCtVersionMetadataAsync(settings).ConfigureAwait(false);
        var hasVersionedExtensibleTable = hasVersionedSdtmCt && await TableExistsAsync(settings, "sdtm_ct_code_list").ConfigureAwait(false);
        var (dbUniiVersions, uniiVersionBits, hasVersionedUnii) = await ReadExternalDictionaryMetadataAsync(settings, "unii_version", "unii_term").ConfigureAwait(false);
        var dbNdfRtVersions = await ReadExternalDictionaryVersionsAsync(settings, "ndf_rt_version").ConfigureAwait(false);
        var dbLoincVersions = await ReadExternalDictionaryVersionsAsync(settings, "loinc_version").ConfigureAwait(false);

        var loaded = new CachedSettingMetadata
        {
            ConnectionString = connString,
            FileLastWriteTimeUtc = writeTime,
            Mappings = mappings,
            References = references,
            BaseCodeListExtensible = baseCodeListExtensible,
            ParameterCodeListRefs = parameterCodeListRefs,
            MappingRefs = mappingRefs,
            StandardCodeListRefs = standardCodeListRefs,
            DbSdtmCtVersions = dbSdtmCtVersions,
            SdtmCtVersionBits = sdtmCtVersionBits,
            HasVersionedSdtmCt = hasVersionedSdtmCt,
            HasVersionedExtensibleTable = hasVersionedExtensibleTable,
            DbUniiVersions = dbUniiVersions,
            UniiVersionBits = uniiVersionBits,
            HasVersionedUnii = hasVersionedUnii,
            DbNdfRtVersions = dbNdfRtVersions,
            DbLoincVersions = dbLoincVersions
        };

        if (allowCache)
        {
            lock (_settingCacheGate)
            {
                _cachedSettingMetadata = loaded;
            }
        }

        return loaded;
    }

    public async Task<TrialDesignCatalog> LoadAsync(int projectId,
        IReadOnlyList<IReadOnlyDictionary<string, string>> referenceRows, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(projectId);
        var useIsolatedClient = CanLoadInBackground;
        SqlSugarClient? isolatedClient = null;
        try
        {
            var db = useIsolatedClient ? (isolatedClient = database.CreateIsolatedClient()) : database;
            return await LoadCoreAsync(db, useIsolatedClient, projectId, referenceRows, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            isolatedClient?.Dispose();
        }
    }

    private async Task<TrialDesignCatalog> LoadCoreAsync(ISqlSugarClient db, bool useIsolatedClient, int projectId,
        IReadOnlyList<IReadOnlyDictionary<string, string>> referenceRows, CancellationToken cancellationToken)
    {
        const CdiscDataType sdtm = CdiscDataType.Sdtm;
        var project = db.AsTenant().GetConnectionScope("project");
        var settings = db.AsTenant().GetConnectionScope("setting");
        const string levelsSql = """
            SELECT x.Id, x.CodeListId, x.CodeListUniqueId, x.DictionaryId, x.DictionaryUniqueId,
                   COALESCE(NULLIF(w.Variable,''), wv.VariableName), w.Comparator, w.[Values], x.WhereClause
            FROM [ValueLevel] x
            LEFT JOIN [Dataset] d ON x.DatasetId = d.Id AND x.ProjectId = d.ProjectId AND x.CdiscDataType = d.CdiscDataType
            LEFT JOIN [Variable] v ON x.VariableId = v.Id AND x.ProjectId = v.ProjectId AND x.CdiscDataType = v.CdiscDataType
            LEFT JOIN [WhereClause] w ON x.Id = w.ValueLevelId
            LEFT JOIN [Variable] wv ON w.VariableId = wv.Id AND x.ProjectId = wv.ProjectId AND x.CdiscDataType = wv.CdiscDataType
            WHERE x.ProjectId = @projectId AND x.CdiscDataType = @sdtm AND x.HasErrors = 0
              AND UPPER(COALESCE(NULLIF(x.Dataset,''), d.Name, v.DatasetName)) = 'TS'
              AND UPPER(COALESCE(NULLIF(x.Variable,''), v.VariableName)) = 'TSVAL'
            ORDER BY x.[Order], x.Id, w.Id
            """;
        var levels = new Dictionary<int, Level>();
        using (var reader = await project.Ado.GetDataReaderAsync(levelsSql,
                   new SugarParameter("@projectId", projectId), new SugarParameter("@sdtm", (int)sdtm)).ConfigureAwait(false))
        {
            string Text(int index) => reader.IsDBNull(index) ? "" : reader.GetString(index);
            int Id(int index) => reader.IsDBNull(index) ? 0 : reader.GetInt32(index);
            while (reader.Read())
            {
                var id = reader.GetInt32(0);
                if (!levels.TryGetValue(id, out var level))
                {
                    level = new Level(Id(1), Text(2), Id(3), Text(4), Text(8), []);
                    levels.Add(id, level);
                }
                if (!reader.IsDBNull(5) || !reader.IsDBNull(6))
                    level.Conditions.Add(new TrialDesignCondition(Text(5).Trim().ToUpperInvariant(), Text(6).Trim().ToUpperInvariant(), Text(7)));
            }
        }
        cancellationToken.ThrowIfCancellationRequested();

        var variables = await project.Queryable<Variable>().Where(v => v.ProjectId == projectId && v.CdiscDataType == sdtm &&
            v.DatasetName == "TS" && (v.VariableName == "TSPARMCD" || v.VariableName == "TSPARM") && !v.HasErrors).ToListAsync().ConfigureAwait(false);
        var lists = await project.Queryable<CodeList>().Where(l => l.ProjectId == projectId && l.CdiscDataType == sdtm && !l.HasErrors).ToListAsync().ConfigureAwait(false);
        var dictionaries = await project.Queryable<Models.Dictionary>().Where(d => d.ProjectId == projectId && d.CdiscDataType == sdtm && !d.HasErrors).ToListAsync().ConfigureAwait(false);
        var listIds = levels.Values.Select(l => FindList(l.CodeListId, l.CodeListUniqueId)?.Id ?? 0)
            .Concat(variables.Select(v => FindList(v.CodeListId, v.CodeListUniqueId)?.Id ?? 0)).Where(id => id > 0).Distinct().ToArray();
        var terms = listIds.Length == 0 ? [] : await project.Queryable<Term>()
            .Where(t => t.ProjectId == projectId && t.CdiscDataType == sdtm && !t.HasErrors && listIds.Contains(t.CodeListId)).ToListAsync().ConfigureAwait(false);
        var projectTerms = terms.Where(t => !string.IsNullOrWhiteSpace(t.Name)).ToLookup(t => t.CodeListId);
        cancellationToken.ThrowIfCancellationRequested();

        var settingMeta = await GetOrLoadSettingMetadataAsync(settings, allowCache: useIsolatedClient).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        var mappings = settingMeta.Mappings;
        var references = settingMeta.References;
        string[] SettingRefs(VariableCodeList mapping) => !string.IsNullOrWhiteSpace(mapping.CodeListRef) ? [mapping.CodeListRef] : references
            .Where(r => IgnoreCase.Equals(r.CodeListCode, mapping.CodeListCode) && !string.IsNullOrWhiteSpace(r.CodeListRef))
            .Select(r => r.CodeListRef!).Distinct(IgnoreCase).ToArray();

        var projectCodeListRefs = lists
            .Where(l => listIds.Contains(l.Id))
            .Select(l => l.CodeListRef)
            .OfType<string>()
            .Where(r => !string.IsNullOrWhiteSpace(r))
            .Distinct(IgnoreCase)
            .ToArray();
        var refs = settingMeta.MappingRefs.Concat(projectCodeListRefs).Distinct(IgnoreCase).ToArray();

        var codeListExtensible = new Dictionary<string, bool>(settingMeta.BaseCodeListExtensible, IgnoreCase);
        var extraProjectRefs = projectCodeListRefs
            .Where(r => !settingMeta.MappingRefs.Contains(r, IgnoreCase))
            .ToArray();
        if (extraProjectRefs.Length > 0)
        {
            var extraRefMetadata = await settings.Queryable<CodeListReference>()
                .Where(r => extraProjectRefs.Contains(r.CodeListRef!)).ToListAsync().ConfigureAwait(false);
            foreach (var reference in extraRefMetadata)
            {
                if (string.IsNullOrWhiteSpace(reference.CodeListRef) || string.IsNullOrWhiteSpace(reference.Extensible))
                    continue;
                var isExtensible = IgnoreCase.Equals(reference.Extensible.Trim(), "Yes");
                if (codeListExtensible.TryGetValue(reference.CodeListRef, out var existingExt))
                    codeListExtensible[reference.CodeListRef] = existingExt || isExtensible;
                else
                    codeListExtensible[reference.CodeListRef] = isExtensible;
            }
        }

        var parameterCodeListRefs = settingMeta.ParameterCodeListRefs;
        var dbSdtmCtVersions = settingMeta.DbSdtmCtVersions;
        var sdtmCtVersionBits = settingMeta.SdtmCtVersionBits;
        var hasVersionedSdtmCt = settingMeta.HasVersionedSdtmCt;
        var dbUniiVersions = settingMeta.DbUniiVersions;
        var dbNdfRtVersions = settingMeta.DbNdfRtVersions;
        var dbLoincVersions = settingMeta.DbLoincVersions;

        var defaultSdtmCtVersion = "";
        Func<string, string[], TrialDesignTerm[]>? loadVersionedTerms = null;
        Func<string, string[], bool?>? loadVersionedExtensible = null;
        var versionedTermCache = settingMeta.VersionedTerms;
        var versionedExtensibleCache = settingMeta.VersionedExtensible;

        if (hasVersionedSdtmCt)
        {
            var configuredVersion = await ReadProjectSdtmCtVersionAsync(project, projectId).ConfigureAwait(false);
            defaultSdtmCtVersion = !string.IsNullOrWhiteSpace(configuredVersion) && sdtmCtVersionBits.ContainsKey(configuredVersion)
                ? configuredVersion
                : dbSdtmCtVersions.FirstOrDefault() ?? "";

            if (defaultSdtmCtVersion.Length > 0 && sdtmCtVersionBits.TryGetValue(defaultSdtmCtVersion, out var defaultBit))
            {
                var (defaultMaskLo, defaultMaskHi) = SdtmCtVersion.GetVersionMask(defaultBit);
                await PrefetchVersionedTermsAsync(settings, refs, defaultSdtmCtVersion, defaultMaskLo, defaultMaskHi, versionedTermCache).ConfigureAwait(false);
                if (settingMeta.HasVersionedExtensibleTable)
                    await PrefetchVersionedExtensibleAsync(settings, refs, defaultSdtmCtVersion, defaultMaskLo, defaultMaskHi, versionedExtensibleCache).ConfigureAwait(false);
            }

            loadVersionedTerms = (version, codeListRefs) =>
            {
                if (!sdtmCtVersionBits.TryGetValue(version, out var bitIndex))
                    return [];
                var (maskLo, maskHi) = SdtmCtVersion.GetVersionMask(bitIndex);
                var versionKey = version.ToUpperInvariant();
                if (codeListRefs.Length == 1)
                {
                    var singleRef = codeListRefs[0];
                    return versionedTermCache.GetOrAdd((versionKey, singleRef.ToUpperInvariant()),
                        _ => QueryVersionedTerms(database, useIsolatedClient, singleRef, version, maskLo, maskHi));
                }

                var resolved = new List<TrialDesignTerm>();
                foreach (var codeListRef in codeListRefs)
                {
                    var listTerms = versionedTermCache.GetOrAdd((versionKey, codeListRef.ToUpperInvariant()),
                        _ => QueryVersionedTerms(database, useIsolatedClient, codeListRef, version, maskLo, maskHi));
                    resolved.AddRange(listTerms);
                }
                return resolved.ToArray();
            };

            if (settingMeta.HasVersionedExtensibleTable)
            {
                loadVersionedExtensible = (version, codeListRefs) =>
                {
                    if (!sdtmCtVersionBits.TryGetValue(version, out var bitIndex))
                        return null;
                    var (maskLo, maskHi) = SdtmCtVersion.GetVersionMask(bitIndex);
                    var versionKey = version.ToUpperInvariant();
                    bool? resolved = null;
                    foreach (var codeListRef in codeListRefs)
                    {
                        var extensible = versionedExtensibleCache.GetOrAdd((versionKey, codeListRef.ToUpperInvariant()),
                            _ => QueryVersionedCodeListExtensible(database, useIsolatedClient, codeListRef, maskLo, maskHi));
                        if (extensible == true)
                            return true;
                        if (extensible == false)
                            resolved = false;
                    }
                    return resolved;
                };
            }
        }
        cancellationToken.ThrowIfCancellationRequested();

        var parameters = new Dictionary<string, string>(IgnoreCase);
        var standard = new Dictionary<string, TrialDesignTerm[]>(IgnoreCase);
        var standardCodeListRefs = new Dictionary<string, string[]>(settingMeta.StandardCodeListRefs, IgnoreCase);
        ILookup<string, CodeListTerm> byRef = Enumerable.Empty<CodeListTerm>().ToLookup(_ => string.Empty, IgnoreCase);

        if (hasVersionedSdtmCt && defaultSdtmCtVersion.Length > 0)
        {
            if (settingMeta.CachedSettingParametersByVersion.TryGetValue(defaultSdtmCtVersion, out var cachedParams))
            {
                foreach (var (k, v) in cachedParams)
                    parameters.TryAdd(k, v);
            }
            else
            {
                var versionKey = defaultSdtmCtVersion.ToUpperInvariant();
                var parmRefs = mappings.Where(m => m.VariableName == "TSPARM").SelectMany(SettingRefs).Distinct(IgnoreCase).ToArray();
                var parmCdRefs = mappings.Where(m => m.VariableName == "TSPARMCD").SelectMany(SettingRefs).Distinct(IgnoreCase).ToArray();
                var settingNameTerms = parmRefs
                    .SelectMany(r => versionedTermCache.TryGetValue((versionKey, r.ToUpperInvariant()), out var list) ? list : [])
                    .ToLookup(t => t.Code, IgnoreCase);
                var settingCodeTerms = parmCdRefs
                    .SelectMany(r => versionedTermCache.TryGetValue((versionKey, r.ToUpperInvariant()), out var list) ? list : [])
                    .ToArray();

                if (settingCodeTerms.Length > 0)
                {
                    foreach (var term in settingCodeTerms)
                        parameters.TryAdd(term.Value, settingNameTerms[term.Code].FirstOrDefault()?.Value ?? "");
                }
                else
                {
                    var parmOnlyRefs = parmRefs.Concat(parmCdRefs).Distinct(IgnoreCase).ToArray();
                    if (parmOnlyRefs.Length > 0)
                    {
                        var parmSettingTerms = await settings.Queryable<CodeListTerm>()
                            .Where(t => parmOnlyRefs.Contains(t.CodeListRef!)).ToListAsync().ConfigureAwait(false);
                        var parmByRef = parmSettingTerms.Where(t => !string.IsNullOrWhiteSpace(t.CodeValue) && t.CodeListRef != null)
                            .ToLookup(t => t.CodeListRef!, IgnoreCase);
                        var fallbackNames = parmRefs.SelectMany(r => parmByRef[r]).ToLookup(t => t.Code ?? "", IgnoreCase);
                        foreach (var term in parmCdRefs.SelectMany(r => parmByRef[r]))
                            parameters.TryAdd(term.CodeValue!, fallbackNames[term.Code ?? ""].FirstOrDefault()?.CodeValue ?? "");
                    }
                }

                foreach (var key in standardCodeListRefs.Keys)
                    parameters.TryAdd(key, "");

                if (useIsolatedClient)
                    settingMeta.CachedSettingParametersByVersion[defaultSdtmCtVersion] = new Dictionary<string, string>(parameters, IgnoreCase);
            }
        }
        else
        {
            var settingTerms = refs.Length == 0 ? [] : await settings.Queryable<CodeListTerm>()
                .Where(t => refs.Contains(t.CodeListRef!)).ToListAsync().ConfigureAwait(false);
            byRef = settingTerms.Where(t => !string.IsNullOrWhiteSpace(t.CodeValue) && t.CodeListRef != null)
                .ToLookup(t => t.CodeListRef!, IgnoreCase);
            cancellationToken.ThrowIfCancellationRequested();

            var settingNames = SettingTerms("TSPARM").ToLookup(t => t.Code ?? "", IgnoreCase);
            foreach (var term in SettingTerms("TSPARMCD"))
                parameters.TryAdd(term.CodeValue!, settingNames[term.Code ?? ""].FirstOrDefault()?.CodeValue ?? "");

            foreach (var (key, groupRefs) in standardCodeListRefs)
            {
                parameters.TryAdd(key, "");
                var options = groupRefs.SelectMany(r => byRef[r]).Select(BuiltInTerm).Distinct().ToArray();
                if (options.Length > 0) standard[key] = options;
            }
        }

        var namesList = GetParameterList("TSPARM");
        var codesList = GetParameterList("TSPARMCD");
        if (codesList != null)
        {
            foreach (var term in projectTerms[codesList.Id])
            {
                var projectName = namesList == null || string.IsNullOrWhiteSpace(term.Code) ? null : projectTerms[namesList.Id]
                    .FirstOrDefault(t => IgnoreCase.Equals(t.Code, term.Code))?.Name;
                parameters[term.Name!] = projectName ?? parameters.GetValueOrDefault(term.Name!) ?? term.DecodedValue ?? "";
            }
        }

        var rules = new List<TrialDesignRule>();
        foreach (var level in levels.Values)
        {
            if (level.Conditions.Count == 0 && Regex.Match(level.Expression, @"^\s*TSPARMCD\s+(EQ|IN)\s+(.+?)\s*$", RegexOptions.IgnoreCase) is { Success: true } match)
                level.Conditions.Add(new TrialDesignCondition("TSPARMCD", match.Groups[1].Value.ToUpperInvariant(), match.Groups[2].Value));
            var parameterConditions = level.Conditions.Where(c => c.Field == "TSPARMCD" && c.Comparator is "EQ" or "IN").ToArray();
            if (parameterConditions.Length == 0) continue;
            foreach (var parameter in parameterConditions.SelectMany(c => c.Members).Where(s => s.Length > 0)) parameters.TryAdd(parameter, "");
            var dictionary = dictionaries.FirstOrDefault(d => d.Id == level.DictionaryId) ?? dictionaries
                .SingleOrDefaultIfUnique(d => IgnoreCase.Equals(d.UniqueId, level.DictionaryUniqueId));
            var list = FindList(level.CodeListId, level.CodeListUniqueId);
            var options = list == null ? [] : projectTerms[list.Id].Select(t => ProjectTerm(t, list)).ToArray();
            string[]? ruleCodeListRefs = !string.IsNullOrWhiteSpace(list?.CodeListRef) ? [list.CodeListRef] : null;
            if (options.Length == 0 && ruleCodeListRefs != null && !hasVersionedSdtmCt)
                options = byRef[ruleCodeListRefs[0]].Select(BuiltInTerm).ToArray();
            bool? ruleIsExtensible = list != null && ruleCodeListRefs == null ? true : null;
            var names = dictionary == null ? null : new[] { dictionary.UniqueId, dictionary.Name, dictionary.DictionaryName }
                .Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n!).Distinct(IgnoreCase).ToArray();
            rules.Add(new TrialDesignRule(level.Conditions, options, names, dictionary?.Version, ruleCodeListRefs, ruleIsExtensible));
        }

        var observed = new Dictionary<string, TrialDesignTerm[]>(IgnoreCase);
        foreach (var group in referenceRows.Where(row => !string.IsNullOrWhiteSpace(TrialDesignCatalog.Cell(row, "TSPARMCD")))
                     .GroupBy(row => TrialDesignCatalog.Cell(row, "TSPARMCD"), IgnoreCase))
        {
            var name = group.Select(r => TrialDesignCatalog.Cell(r, "TSPARM")).FirstOrDefault(x => !string.IsNullOrWhiteSpace(x));
            if (name != null) parameters[group.Key] = name;
            else parameters.TryAdd(group.Key, "");
            observed[group.Key] = group.Select(row => new TrialDesignTerm(TrialDesignCatalog.Cell(row, "TSVAL"),
                    TrialDesignCatalog.Cell(row, "TSVALCD"), TrialDesignCatalog.Cell(row, "TSVCDREF"), TrialDesignCatalog.Cell(row, "TSVCDVER")))
                .Where(t => t.Value.Length > 0 && t.Code.Length > 0 && t.Reference.Length > 0).Distinct().ToArray();
        }
        var presets = StandardParameters.Value;
        foreach (var preset in presets)
            if (string.IsNullOrWhiteSpace(parameters.GetValueOrDefault(preset.Code))) parameters[preset.Code] = preset.Name;
        var configVersions = ConfigVersions.Value;
        if (dbSdtmCtVersions.Length > 0)
            configVersions = configVersions with { SdtmCt = dbSdtmCtVersions };
        if (dbUniiVersions.Length > 0)
            configVersions = configVersions with { Unii = dbUniiVersions };
        if (dbNdfRtVersions.Length > 0)
            configVersions = configVersions with { NdfRt = dbNdfRtVersions };
        if (dbLoincVersions.Length > 0)
            configVersions = configVersions with { Loinc = dbLoincVersions };

        Func<string, string, string?, bool, CancellationToken, Task<TrialDesignTerm[]>>? searchUniiTerms = null;
        var defaultUniiVersion = "";
        if (settingMeta.HasVersionedUnii)
        {
            var uniiVersionBits = settingMeta.UniiVersionBits;
            defaultUniiVersion = dbUniiVersions.FirstOrDefault() ?? "";
            searchUniiTerms = (reference, version, query, prioritizeCode, token) =>
            {
                var effectiveVersion = !string.IsNullOrWhiteSpace(version) && uniiVersionBits.ContainsKey(version)
                    ? version
                    : defaultUniiVersion;
                if (effectiveVersion.Length == 0 || !uniiVersionBits.TryGetValue(effectiveVersion, out var bitIndex))
                    return Task.FromResult(Array.Empty<TrialDesignTerm>());

                var (maskLo, maskHi) = UniiVersion.GetVersionMask(bitIndex);
                const int maxSuggestions = 50;
                return useIsolatedClient
                    ? Task.Run(() => QueryUniiTerms(database, true, reference, effectiveVersion, maskLo, maskHi, query, prioritizeCode, maxSuggestions, token), token)
                    : Task.FromResult(QueryUniiTerms(database, false, reference, effectiveVersion, maskLo, maskHi, query, prioritizeCode, maxSuggestions, token));
            };
        }

        return new TrialDesignCatalog(parameters, rules, standard, observed, presets, configVersions,
            standardCodeListRefs, loadVersionedTerms, defaultSdtmCtVersion,
            codeListExtensible, loadVersionedExtensible, parameterCodeListRefs,
            searchUniiTerms, defaultUniiVersion);

        CodeList? FindList(int id, string? uniqueId) => lists.FirstOrDefault(l => l.Id == id) ??
            (string.IsNullOrWhiteSpace(uniqueId) ? null : lists.SingleOrDefaultIfUnique(l => IgnoreCase.Equals(l.UniqueId, uniqueId)));
        CodeList? GetParameterList(string name) => variables.FirstOrDefault(v => v.VariableName == name) is { } variable
            ? FindList(variable.CodeListId, variable.CodeListUniqueId) : null;
        IEnumerable<CodeListTerm> SettingTerms(string variable) => mappings.Where(m => m.VariableName == variable).SelectMany(SettingRefs).SelectMany(r => byRef[r]);
    }

    private static TrialDesignTerm BuiltInTerm(CodeListTerm term) => new(term.CodeValue!, term.Code ?? "",
        string.IsNullOrWhiteSpace(term.Code) ? "" : "CDISC CT", "", term.DecodedValue ?? ""); // The bundled tables do not identify a release.

    private static TrialDesignTerm ProjectTerm(Term term, CodeList list)
    {
        var code = term.Code ?? "";
        var isCdisc = code.Length > 1 && code[0] == 'C' && code.AsSpan(1).IndexOfAnyExceptInRange('0', '9') < 0;
        var match = CtDate.Match(list.Terminology?.Trim() ?? "");
        // Only an explicitly identified release is evidence of a term's version.
        var version = isCdisc && match.Success ? match.Groups[1].Value : "";
        return new TrialDesignTerm(term.Name!, code, isCdisc ? "CDISC CT" : "", version, term.DecodedValue ?? "");
    }

    public ICompleteOptionsAsyncLoader CreateReferenceOptionsLoader() => new DictionaryNameOptionsAsyncLoader(database);

    private sealed class DictionaryNameOptionsAsyncLoader(ISqlSugarClient database) : ICompleteOptionsAsyncLoader
    {
        private const string DictionaryNameCodeListRef = "CL.DICTNAM";
        private List<TermCompleteOption>? _cachedOptions;

        public async Task<CompleteOptionsLoadResult> LoadAsync(string? context, CancellationToken token)
        {
            var options = _cachedOptions;
            if (options == null)
            {
                var settings = database.AsTenant().GetConnectionScope("setting");
                var terms = await settings.Queryable<CodeListTerm>()
                    .Where(t => t.CodeListRef == DictionaryNameCodeListRef && !string.IsNullOrWhiteSpace(t.CodeValue))
                    .OrderBy(t => t.CodeValue)
                    .ToListAsync(token);

                if (terms.Count == 0 && await TableExistsAsync(settings, "sdtm_ct_term"))
                {
                    const string sql = """
                        SELECT DISTINCT code_value, code, decoded_value
                        FROM sdtm_ct_term
                        WHERE code_list_ref = @codeListRef AND TRIM(COALESCE(code_value, '')) <> ''
                        ORDER BY code_value
                        """;
                    using var reader = await settings.Ado.GetDataReaderAsync(sql,
                        new SugarParameter("@codeListRef", DictionaryNameCodeListRef));
                    while (reader.Read())
                    {
                        terms.Add(new CodeListTerm
                        {
                            CodeListRef = DictionaryNameCodeListRef,
                            CodeValue = reader.GetString(0),
                            Code = reader.IsDBNull(1) ? "" : reader.GetString(1),
                            DecodedValue = reader.IsDBNull(2) ? "" : reader.GetString(2)
                        });
                    }
                }

                options = terms.Select(term => new TermCompleteOption
                {
                    Header = $"{term.CodeValue} {term.DecodedValue}".Trim(),
                    Content = term.CodeValue,
                    Synonyms = term.DecodedValue,
                    SynonymsIsEmpty = string.IsNullOrWhiteSpace(term.DecodedValue),
                    CodeListTerm = term
                }).ToList();
                _cachedOptions = options;
            }

            var query = context?.Trim();
            var isExactExistingSelection = !string.IsNullOrEmpty(query) &&
                options.Any(o => IgnoreCase.Equals(o.CodeListTerm?.CodeValue, query));

            List<IAutoCompleteOption> data = [];
            foreach (var option in options)
            {
                var term = option.CodeListTerm;
                if (!string.IsNullOrEmpty(query) && !isExactExistingSelection &&
                    term?.CodeValue?.Contains(query, StringComparison.OrdinalIgnoreCase) != true &&
                    term?.DecodedValue?.Contains(query, StringComparison.OrdinalIgnoreCase) != true &&
                    term?.Code?.Contains(query, StringComparison.OrdinalIgnoreCase) != true)
                {
                    continue;
                }

                data.Add(option);
            }

            return new CompleteOptionsLoadResult { Data = data };
        }
    }

    private sealed record Level(int CodeListId, string CodeListUniqueId, int DictionaryId, string DictionaryUniqueId,
        string Expression, List<TrialDesignCondition> Conditions);
}

internal static class TrialDesignLookupExtensions
{
    internal static T? SingleOrDefaultIfUnique<T>(this IEnumerable<T> items, Func<T, bool> matches) where T : class
    {
        using var matching = items.Where(matches).GetEnumerator();
        if (!matching.MoveNext()) return null;
        var item = matching.Current;
        return matching.MoveNext() ? null : item;
    }
}
