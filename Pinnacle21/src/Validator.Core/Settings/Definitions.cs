using System.Text.RegularExpressions;
using Pinnacle21.Validator.Api.Model;
using Pinnacle21.Validator.Data;
using Pinnacle21.Validator.Rules;

namespace Pinnacle21.Validator.Settings;

public sealed class ConfigurationException(string message, Exception? inner = null) : Exception(message, inner);
public enum DefinitionTarget { Domain, Filter, Rule, Variable }
public enum StandardType
{
    Adam,
    Sdtm,
    Send,
    Bimo,
    Dx,
    Unknown
}

public static class StandardTypeExtensions
{
    public static bool IsCdisc(this StandardType type) => type is StandardType.Adam or StandardType.Sdtm or StandardType.Send;
    public static StandardType FromStandardName(string? name)
    {
        if (name?.Contains("ADaM", StringComparison.OrdinalIgnoreCase) == true) return StandardType.Adam;
        if (name?.Contains("SDTM", StringComparison.OrdinalIgnoreCase) == true) return StandardType.Sdtm;
        if (name?.Contains("SEND", StringComparison.OrdinalIgnoreCase) == true) return StandardType.Send;
        if (name?.Contains("BIMO", StringComparison.OrdinalIgnoreCase) == true) return StandardType.Bimo;
        if (name?.Contains("OTHER", StringComparison.OrdinalIgnoreCase) == true) return StandardType.Dx;
        return StandardType.Unknown;
    }

    public static int Priority(this StandardType type) => type switch
    {
        StandardType.Adam => 1,
        StandardType.Sdtm => 2,
        StandardType.Send => 3,
        StandardType.Bimo => 4,
        StandardType.Dx => 5,
        _ => 6
    };
}

public enum SupplementMergeStrategy { First, Last, Min, Max }

public sealed record SupplementVariableDefinition(string SourceVariable, string Alias, SupplementMergeStrategy Strategy);

public sealed class SupplementDefinition
{
    public SupplementDefinition(string sourceName, string prefix, IEnumerable<string> joinVariables, IEnumerable<SupplementVariableDefinition> variables)
    {
        SourceName = sourceName;
        Prefix = string.IsNullOrWhiteSpace(prefix) ? "SUB" : prefix;
        JoinVariables = joinVariables.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).ToArray();
        Variables = variables
            .Select(variable => string.IsNullOrWhiteSpace(variable.Alias)
                ? variable with { Alias = variable.SourceVariable }
                : variable)
            .ToArray();
    }

    public string SourceName { get; }
    public string Prefix { get; }
    public IReadOnlyList<string> JoinVariables { get; }
    public IReadOnlyList<SupplementVariableDefinition> Variables { get; }
    public bool Supplements(SourceDetails source) => source.Name.Equals(SourceName, StringComparison.OrdinalIgnoreCase);

    public IDataSupplement? Create(IDataSource originalSource)
    {
        using var source = originalSource.Replicate();
        var sourceVariables = source.GetVariables();
        var keyVariable = JoinVariables.FirstOrDefault(join => sourceVariables.Any(variable => variable.Equals(join, StringComparison.OrdinalIgnoreCase)));
        if (keyVariable is null) return null;
        var available = Variables.Where(variable => sourceVariables.Any(name => name.Equals(variable.SourceVariable, StringComparison.OrdinalIgnoreCase))).ToArray();
        if (available.Length == 0) return null;

        var grouped = new Dictionary<DataEntry, Dictionary<string, DataEntry>>();
        while (source.HasRecords)
        {
            foreach (var record in source.GetRecords())
            {
                var key = record.GetValue(keyVariable);
                if (!grouped.TryGetValue(key, out var values)) grouped[key] = values = new Dictionary<string, DataEntry>(StringComparer.OrdinalIgnoreCase);
                foreach (var variable in available)
                {
                    var target = Prefix + ":" + variable.Alias;
                    var value = record.GetValue(variable.SourceVariable);
                    if (!values.TryGetValue(target, out var existing) || ShouldUpdate(variable.Strategy, existing, value))
                        values[target] = value;
                }
            }
        }

        var targetVariables = available.Select(variable => Prefix + ":" + variable.Alias).ToArray();
        return new JoinedDataSupplement(keyVariable, targetVariables, grouped.ToDictionary(pair => pair.Key, pair => (IReadOnlyDictionary<string, DataEntry>)pair.Value));
    }

    private static bool ShouldUpdate(SupplementMergeStrategy strategy, DataEntry existing, DataEntry incoming) => strategy switch
    {
        SupplementMergeStrategy.First => false,
        SupplementMergeStrategy.Last => true,
        SupplementMergeStrategy.Min => CompareWithDateWidening(incoming, existing, -1) < 0,
        SupplementMergeStrategy.Max => CompareWithDateWidening(incoming, existing, 1) > 0,
        _ => true
    };

    private static int CompareWithDateWidening(DataEntry incoming, DataEntry existing, int widerResult)
    {
        var result = incoming.CompareToAny(existing);
        if (result == 0 && (incoming.IsDate || existing.IsDate) && incoming.ToString().Length < existing.ToString().Length) result = widerResult;
        return result;
    }
}

public sealed record ConfigurationMetadata(string? StandardName, string? StandardVersion, string? Prefix);

public class Definition(DefinitionTarget target, string targetName) : PropertyBag
{
    private readonly List<Definition> dependencies = [];
    public DefinitionTarget Target { get; } = target;
    public string TargetName { get; } = targetName;
    public string EscapedTargetName => Target != DefinitionTarget.Variable || Regex.IsMatch(TargetName, "^[A-Za-z][A-Za-z0-9_]*$")
        ? TargetName
        : "`" + TargetName.Replace("`", "\\`", StringComparison.Ordinal) + "`";
    public IReadOnlyList<Definition> Dependencies => dependencies.AsReadOnly();
    public Definition WithProperty(string name, string value) { SetProperty(name, value); return this; }
    public Definition AddDependency(Definition dependency)
    {
        ArgumentNullException.ThrowIfNull(dependency);
        dependencies.Add(dependency);
        return this;
    }
    public Definition Copy(string? targetName = null)
    {
        var copy = new Definition(Target, targetName ?? TargetName);
        foreach (var property in Properties) copy.SetProperty(property.Key, property.Value);
        copy.dependencies.AddRange(dependencies);
        return copy;
    }
    public static Definition CreateFrom(params Definition[] definitions)
    {
        if (definitions.Length == 0) throw new ArgumentException("At least one definition is required.", nameof(definitions));
        var result = new Definition(definitions[0].Target, definitions[0].TargetName);
        foreach (var definition in definitions)
        {
            if (definition.Target != result.Target) throw new ArgumentException("Definitions must have the same target.", nameof(definitions));
            foreach (var property in definition.Properties) if (!result.HasProperty(property.Key)) result.SetProperty(property.Key, property.Value);
            foreach (var dependency in definition.Dependencies) if (!result.dependencies.Contains(dependency)) result.dependencies.Add(dependency);
        }
        return result;
    }
}

public sealed class RuleDefinition(string id, string ruleType, DiagnosticType severity = DiagnosticType.Error) : PropertyBag
{
    public string Id { get; } = id;
    public string RuleType { get; } = ruleType;
    public DiagnosticType Severity { get; set; } = severity;
    public List<Definition> Contexts { get; } = [];
    public RuleDefinition WithProperty(string name, string value) { SetProperty(name, value); return this; }
    public RuleDefinition Copy()
    {
        var copy = new RuleDefinition(Id, RuleType, Severity);
        foreach (var pair in Properties) copy.SetProperty(pair.Key, pair.Value);
        copy.Contexts.AddRange(Contexts);
        return copy;
    }
}

public sealed class PrototypeCriteria
{
    public PrototypeCriteria(string? datasetName, IEnumerable<string>? variables = null, IEnumerable<string>? subclasses = null)
    {
        DatasetName = string.IsNullOrWhiteSpace(datasetName) ? null : datasetName.Trim();
        Variables = (variables ?? []).Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).ToArray();
        Subclasses = (subclasses ?? []).Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).ToArray();
    }

    public string? DatasetName { get; }
    public IReadOnlyList<string> Variables { get; }
    public IReadOnlyList<string> Subclasses { get; }
    public bool IsFallback => string.IsNullOrWhiteSpace(DatasetName) && Subclasses.Count == 0 && Variables.Count == 1 && Variables[0] == "*";

    public int Match(string datasetName, IReadOnlyCollection<string> datasetVariables, IReadOnlyCollection<string> datasetSubclasses)
    {
        if (IsFallback) return -1;
        var matches = 0;
        if (!string.IsNullOrWhiteSpace(DatasetName))
        {
            var pattern = "\\A" + Regex.Escape(DatasetName).Replace("\\*", ".*", StringComparison.Ordinal) + "\\z";
            if (!Regex.IsMatch(datasetName, pattern, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2))) return 0;
            matches++;
        }

        if (Subclasses.Count > 0)
        {
            var actual = datasetSubclasses.ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (Subclasses.Where(x => x.StartsWith("-", StringComparison.Ordinal))
                .Select(x => x[1..]).Any(actual.Contains)) return 0;
            var inclusions = Subclasses.Where(x => !x.StartsWith("-", StringComparison.Ordinal)).ToArray();
            if (inclusions.Length > 0)
            {
                if (inclusions.Any(actual.Contains)) matches++;
                else return 0;
            }
        }

        if (Variables.Count > 0)
        {
            var actual = datasetVariables.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var hasVariableMatch = false;
            foreach (var rawVariable in Variables)
            {
                var exclusion = rawVariable.StartsWith("-", StringComparison.Ordinal);
                var required = rawVariable.StartsWith("+", StringComparison.Ordinal);
                var variable = exclusion || required ? rawVariable[1..] : rawVariable;
                variable = Template.ReplaceDomainPlaceholder(variable, datasetName);
                var found = variable.Contains('*', StringComparison.Ordinal)
                    ? actual.Any(name => Regex.IsMatch(name, "\\A" + Regex.Escape(variable).Replace("\\*", ".*", StringComparison.Ordinal) + "\\z", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2)))
                    : actual.Contains(variable);
                if (found)
                {
                    if (exclusion) return 0;
                    hasVariableMatch = true;
                    matches += 10;
                }
                else if (required) return 0;
            }
            if (!hasVariableMatch && !string.IsNullOrWhiteSpace(DatasetName)) return 0;
        }
        return matches;
    }
}

public sealed class Template(string name) : Definition(DefinitionTarget.Domain, name)
{
    public Dictionary<string, Definition> Variables { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<RuleDefinition> Rules { get; } = [];
    public bool IsDefined { get; set; }
    public bool IsConfigured { get; set; }

    public string? StandardOid { get; set; }
    public PrototypeCriteria? PrototypeCriteria { get; private set; }
    public List<string> Subclasses { get; } = [];
    public void SetPrototypeCriteria(PrototypeCriteria criteria) => PrototypeCriteria = criteria;
    public void AddSubclass(string subclass)
    {
        if (!string.IsNullOrWhiteSpace(subclass) && !Subclasses.Contains(subclass, StringComparer.OrdinalIgnoreCase)) Subclasses.Add(subclass.Trim());
    }

    public void DefineVariable(Definition variable)
    {
        if (!Variables.TryGetValue(variable.TargetName, out var existing))
        {
            Variables[variable.TargetName] = variable;
            return;
        }

        foreach (var property in variable.Properties)
            existing.SetProperty(property.Key, property.Value);
        if (variable.HasProperty("Config") &&
            !variable.HasProperty("Define.WithCodeList"))
            existing.RemoveProperty("Define.WithCodeList");
        foreach (var dependency in variable.Dependencies)
        {
            if (existing.Dependencies.Any(current =>
                    current.TargetName.Equals(dependency.TargetName, StringComparison.OrdinalIgnoreCase) &&
                    current.GetProperty("Expression", "").Equals(dependency.GetProperty("Expression", ""), StringComparison.Ordinal)))
                continue;
            existing.AddDependency(dependency);
        }
    }
    public IReadOnlyList<Definition> GetVariableCandidates(IReadOnlyCollection<string>? actualNames)
    {
        if (actualNames is null || actualNames.Count == 0)
            return Variables.Values.ToArray();

        var candidates = new Dictionary<string, Definition>(StringComparer.OrdinalIgnoreCase);
        var wildcardCandidates = new Dictionary<string, (Definition Definition, int Groups, int CapturedLength)>(StringComparer.OrdinalIgnoreCase);
        foreach (var variable in Variables.Values)
        {
            if (!IsTemplateVariable(variable.TargetName))
            {
                var expanded = variable.Copy();
                expanded.SetProperty("Present", actualNames.Contains(variable.TargetName, StringComparer.OrdinalIgnoreCase) ? "Y" : "N");
                candidates[variable.TargetName] = expanded;
                continue;
            }

            var pattern = BuildTemplatePattern(variable.TargetName);
            foreach (var actualName in actualNames)
            {
                if (candidates.ContainsKey(actualName)) continue;
                var match = Regex.Match(actualName, pattern, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
                if (!match.Success) continue;
                var expanded = variable.Copy(actualName);
                expanded.SetProperty("Present", "Y");
                if (expanded.HasProperty("Name")) expanded.SetProperty("Name", actualName);
                var label = expanded.GetProperty("Label");
                if (label is not null)
                {
                    for (var index = 1; index < match.Groups.Count; index++)
                        label = label.Replace("$" + index, match.Groups[index].Value, StringComparison.Ordinal);
                    expanded.SetProperty("Label", label);
                }
                var capturedLength = 0;
                for (var index = 1; index < match.Groups.Count; index++) capturedLength += match.Groups[index].Length;
                var candidate = (Definition: expanded, Groups: match.Groups.Count - 1, CapturedLength: capturedLength);
                if (!wildcardCandidates.TryGetValue(actualName, out var current) ||
                    candidate.Groups > current.Groups ||
                    candidate.Groups == current.Groups && candidate.CapturedLength < current.CapturedLength)
                    wildcardCandidates[actualName] = candidate;
            }
        }
        foreach (var candidate in wildcardCandidates)
            candidates[candidate.Key] = candidate.Value.Definition;
        return candidates.Values.ToArray();
    }

    private static bool IsTemplateVariable(string name) => name.IndexOfAny(['*', '#', '@']) >= 0;

    private static string BuildTemplatePattern(string name)
    {
        var pattern = new System.Text.StringBuilder("\\A");
        foreach (var character in name)
        {
            pattern.Append(character switch
            {
                '*' => "(.+)",
                '#' => "([0-9]+)",
                '@' => "([A-Za-z]+)",
                '_' => Regex.Escape("_"),
                _ => Regex.Escape(character.ToString())
            });
        }
        return pattern.Append("\\z").ToString();
    }

    public string PrepareVariableName(string variableName, string domain)
    {
        var shortDomain = domain;
        var domainPrefix = GetProperty("DomainPrefix");
        if (!string.IsNullOrWhiteSpace(domainPrefix) && shortDomain.StartsWith(domainPrefix, StringComparison.OrdinalIgnoreCase))
            shortDomain = shortDomain[domainPrefix.Length..];
        return ReplaceDomainPlaceholder(variableName.Trim(), shortDomain);
    }

    public Template Materialize(string domain)
    {
        var materialized = new Template(domain)
        {
            IsDefined = IsDefined,
            IsConfigured = IsConfigured,
            StandardOid = StandardOid
        };
        foreach (var property in Properties) materialized.SetProperty(property.Key, property.Value);
        materialized.SetProperty("Name", domain);
        foreach (var subclass in Subclasses) materialized.AddSubclass(subclass);
        if (PrototypeCriteria is not null) materialized.SetPrototypeCriteria(PrototypeCriteria);
        foreach (var variable in Variables.Values)
        {
            var name = PrepareVariableName(variable.TargetName, domain);
            var copy = variable.Copy(name);
            if (copy.HasProperty("Name")) copy.SetProperty("Name", name);
            materialized.DefineVariable(copy);
        }
        foreach (var rule in Rules)
        {
            var copy = rule.Copy();
            copy.SetProperty("Domain", domain);
            materialized.Rules.Add(copy);
        }
        return materialized;
    }

    public void MergePrototype(Template prototype, string domain)
    {
        foreach (var property in prototype.Properties)
            if (!HasProperty(property.Key)) SetProperty(property.Key, property.Value);
        if (StandardOid is null) StandardOid = prototype.StandardOid;
        foreach (var subclass in prototype.Subclasses) AddSubclass(subclass);
        foreach (var variable in prototype.Variables.Values)
        {
            var name = prototype.PrepareVariableName(variable.TargetName, domain);
            var copy = variable.Copy(name);
            if (copy.HasProperty("Name")) copy.SetProperty("Name", name);
            if (!Variables.TryGetValue(name, out var existing))
            {
                Variables[name] = copy;
                continue;
            }
            foreach (var property in copy.Properties)
                if (!existing.HasProperty(property.Key)) existing.SetProperty(property.Key, property.Value);
            foreach (var dependency in copy.Dependencies)
                if (!existing.Dependencies.Contains(dependency)) existing.AddDependency(dependency);
        }
        foreach (var rule in prototype.Rules)
        {
            if (Rules.Any(existing => existing.Id.Equals(rule.Id, StringComparison.OrdinalIgnoreCase) &&
                                      existing.GetProperty("Target", "Data").Equals(rule.GetProperty("Target", "Data"), StringComparison.OrdinalIgnoreCase)))
                continue;
            var copy = rule.Copy();
            copy.SetProperty("Domain", domain);
            Rules.Add(copy);
        }
    }

    public static string ReplaceDomainPlaceholder(string value, string domain) => value.Replace("__", domain, StringComparison.Ordinal).Replace("--", domain, StringComparison.Ordinal);
}

public sealed class ConfigurationManager
{
    private readonly Dictionary<string, Template> templates = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<Template>> prototypes = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<ConfigurationMetadata> metadata = [];
    private readonly List<SupplementDefinition> supplementDefinitions = [];

    public IReadOnlyList<SupplementDefinition> SupplementDefinitions => supplementDefinitions;
    public void DefineSupplement(SupplementDefinition supplement) => supplementDefinitions.Add(supplement);
    public StandardType PrimaryStandardType => metadata
        .Where(item => !string.Equals(item.Prefix, "Sponsor", StringComparison.OrdinalIgnoreCase))
        .Select(item => StandardTypeExtensions.FromStandardName(item.StandardName))
        .OrderBy(type => type.Priority())
        .DefaultIfEmpty(StandardType.Unknown)
        .First();

    private readonly Dictionary<string, RuleDefinition> rules = new(StringComparer.OrdinalIgnoreCase);
    private readonly IReadOnlyDictionary<string, string> defaults;
    private readonly bool useDefaultPrototypesForDefinedDatasets;

    public ConfigurationManager(IReadOnlyDictionary<string, string>? defaults = null, bool useDefaultPrototypesForDefinedDatasets = false)
    {
        this.useDefaultPrototypesForDefinedDatasets = useDefaultPrototypesForDefinedDatasets;
        this.defaults = defaults is null
            ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, string>(defaults, StringComparer.OrdinalIgnoreCase);
    }
    public IReadOnlyDictionary<string, Template> Templates => templates;
    public IReadOnlyDictionary<string, RuleDefinition> Rules => rules;
    public void RegisterMetadata(ConfigurationMetadata value) => metadata.Add(value);
    public void Define(Template template) => templates[template.TargetName] = template;
    public void RegisterPrototype(string? standardOid, Template prototype)
    {
        var key = standardOid ?? "";
        if (!prototypes.TryGetValue(key, out var candidates)) prototypes[key] = candidates = [];
        candidates.RemoveAll(existing => existing.TargetName.Equals(prototype.TargetName, StringComparison.OrdinalIgnoreCase));
        candidates.Add(prototype);
    }
    public bool HasPrototype(string? standardOid, string name) => FindPrototype(standardOid, name, [], []) is not null;
    private Template? FindPrototype(string? standardOid, string name, IReadOnlyCollection<string> variables, IReadOnlyCollection<string> subclasses)
    {
        if (!prototypes.TryGetValue(standardOid ?? "", out var candidates)) return null;
        Template? selected = null;
        var best = 0;
        foreach (var candidate in candidates)
        {
            var score = candidate.PrototypeCriteria?.Match(name, variables, subclasses) ?? 0;
            if (score != 0 && (selected is null || score > best))
            {
                selected = candidate;
                best = score;
            }
        }
        return selected;
    }

    public Template GetOrCreateTemplate(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Template name is required.", nameof(name));
        if (!templates.TryGetValue(name, out var template))
        {
            template = new Template(name);
            templates.Add(name, template);
        }
        return template;
    }
    public void Store(RuleDefinition rule) => rules[rule.Id] = rule;
    public Template? GetConfiguration(string name) => templates.GetValueOrDefault(name);
    private Template? GetEffectiveTemplate(string dataset, IReadOnlyCollection<string> actualVariables)
    {
        var configured = GetConfiguration(dataset);
        var standardOid = configured?.StandardOid;
        var subclasses = configured?.Subclasses ?? [];
        var prototype = configured?.IsConfigured == true && standardOid is null
            ? null
            : FindPrototype(standardOid, dataset, actualVariables, subclasses);

        if (configured is null) return prototype?.Materialize(dataset);
        // In a single-IG run, a Define-only dataset (e.g. SUPPAE) can still use the configured IG's prototype.
        if (prototype is null && useDefaultPrototypesForDefinedDatasets && configured is { IsDefined: true, IsConfigured: false } && standardOid is not null)
            prototype = FindPrototype(null, dataset, actualVariables, subclasses);
        var effective = configured.Materialize(dataset);
        if (prototype is not null && !ReferenceEquals(prototype, configured)) effective.MergePrototype(prototype, dataset);
        return effective;
    }

    public RuleDefinition? GetRule(string id) => rules.GetValueOrDefault(id);

    public IReadOnlyList<IValidationRule> CreateRules(string dataset, IDataSource source, ValidationSession session, bool metadata, IReadOnlyCollection<string>? actualVariables = null)
    {

        actualVariables ??= source.GetVariables();
        var template = GetEffectiveTemplate(dataset, actualVariables);
        if (template is null) return [];
        var result = new List<IValidationRule>();

        foreach (var original in template.Rules)
        {
            foreach (var prepared in ExpandValueLevelMatch(original, dataset, session))
            {
                var domainPrepared = ReplaceDomainTokens(prepared, template, dataset);
                foreach (var definition in MagicVariableExpander.Expand(domainPrepared, template, templates, actualVariables, defaults))
                {
                    var resolved = ResolveContext(definition, dataset);
                    var definitionDomain = resolved.GetProperty("Domain");
                    var domain = definitionDomain ?? dataset;
                    if (definitionDomain is not null && !definitionDomain.Equals(dataset, StringComparison.OrdinalIgnoreCase)) continue;
                    var isMetadata = resolved.GetProperty("Target", "Data").Equals("Metadata", StringComparison.OrdinalIgnoreCase);
                    if (isMetadata != metadata) continue;
                    ApplyDisplayDefaults(resolved, template, session.Options);
                    var rule = ValidationRuleFactory.Create(resolved, session, domain);
                    using var setupSource = source.Replicate();
                    rule.Setup(setupSource);
                    result.Add(rule);
                }
            }
        }
        return result;
    }

    private static RuleDefinition ReplaceDomainTokens(RuleDefinition definition, Template template, string dataset)
    {
        var result = definition.Copy();
        var shortDomain = dataset;
        var domainPrefix = template.GetProperty("DomainPrefix");
        if (!string.IsNullOrWhiteSpace(domainPrefix) && shortDomain.StartsWith(domainPrefix, StringComparison.OrdinalIgnoreCase))
            shortDomain = shortDomain[domainPrefix.Length..];
        var replacements = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["%Domain%"] = shortDomain,
            ["%ShortDomain%"] = shortDomain,
            ["%LongDomain%"] = dataset,
            ["%Domain.Define%"] = template.GetProperty("Define", "N"),
            ["%Domain.Define.Label%"] = template.GetProperty("Define.Label", "")
        };
        foreach (var property in result.Properties.Keys.ToArray())
        {
            var value = result.GetProperty(property)!;
            foreach (var replacement in replacements) value = value.Replace(replacement.Key, replacement.Value, StringComparison.OrdinalIgnoreCase);
            result.SetProperty(property, value);
        }
        return result;
    }

    private static void ApplyDisplayDefaults(RuleDefinition definition, Template template, ValidationOptions options)
    {
        var autoDisplay = options.GetProperty("Parser.AutoDisplayDomainKeys");
        if (bool.TryParse(autoDisplay, out var enabled) && enabled && !definition.HasProperty("Display") &&
            !definition.GetProperty("Category", "").Equals("Terminology", StringComparison.OrdinalIgnoreCase))
            definition.SetProperty("Display", template.GetProperty("DomainKeys", ""));
        var alwaysIncluded = options.GetProperty("AlwaysIncludedDomainKeys");
        if (!string.IsNullOrWhiteSpace(alwaysIncluded))
        {
            var display = definition.GetProperty("Display", "");
            definition.SetProperty("Display", string.IsNullOrWhiteSpace(display) ? alwaysIncluded : display + "," + alwaysIncluded);
        }
    }

    private static IEnumerable<RuleDefinition> ExpandValueLevelMatch(RuleDefinition definition, string dataset, ValidationSession session)
    {
        if (!definition.RuleType.Equals("ValueLevelMatch", StringComparison.OrdinalIgnoreCase)) return [definition];
        var references = session.ReferenceProvider.SourceNames
            .Select(name => (Name: name, Details: Pinnacle21.Validator.Rules.ValueLevelMatchValidationRule.GetCombinationName(name, dataset)))
            .Where(x => x.Details is not null)
            .Select(x => (x.Name, Details: x.Details!));
        var matches = references.ToArray();
        if (matches.Length == 0) return [];
        return matches.Select(match =>
        {
            var copy = definition.Copy();
            copy.SetProperty("Reference", match.Name);
            copy.SetProperty("Context", match.Details.CombinationName);
            copy.SetProperty("Message", copy.GetProperty("Message", definition.Id).Replace("%Combination%", match.Details.CombinationName, StringComparison.OrdinalIgnoreCase));
            if (match.Details.Impact is not null)
            {
                copy.SetProperty("Impact", match.Details.Impact);
                copy.Severity = ParseSeverity(match.Details.Impact);
            }
            return copy;
        });
    }

    private static RuleDefinition ResolveContext(RuleDefinition definition, string dataset)
    {
        var selected = definition.Contexts
            .Select(context => (Context: context, Rank: ContextRank(context, definition, dataset)))
            .Where(item => item.Rank > 0)
            .OrderByDescending(item => item.Rank)
            .FirstOrDefault();
        if (selected.Context is null) return definition;

        var resolved = definition.Copy();
        var type = selected.Context.GetProperty("Type");
        if (type is not null) resolved.Severity = ParseSeverity(type);
        foreach (var property in selected.Context.Properties)
        {
            if (property.Key.Equals("Type", StringComparison.OrdinalIgnoreCase) || property.Key.Equals("Context", StringComparison.OrdinalIgnoreCase)) continue;
            resolved.SetProperty(property.Key, property.Value);
        }
        return resolved;
    }

    private static int ContextRank(Definition context, RuleDefinition definition, string dataset)
    {
        var domain = context.TargetName;
        var hasDomain = !string.IsNullOrWhiteSpace(domain) && !domain.Equals("*", StringComparison.OrdinalIgnoreCase);
        if (hasDomain && !domain.Equals(dataset, StringComparison.OrdinalIgnoreCase)) return 0;
        var expectedContext = context.GetProperty("Context");
        var actualContext = definition.GetProperty("Context", "");
        var hasContext = !string.IsNullOrWhiteSpace(expectedContext);
        if (hasContext && !Template.ReplaceDomainPlaceholder(expectedContext!, dataset).Equals(actualContext, StringComparison.OrdinalIgnoreCase)) return 0;
        return hasDomain && hasContext ? 4 : hasDomain ? 3 : hasContext ? 2 : 1;
    }

    private static DiagnosticType ParseSeverity(string value) => value.Trim().ToUpperInvariant() switch
    {
        "REJECT" => DiagnosticType.Reject,
        "WARNING" or "WARN" or "MEDIUM" => DiagnosticType.Warning,
        "NOTICE" or "LOW" => DiagnosticType.Notice,
        "INFO" or "INFORMATION" => DiagnosticType.Info,
        _ => DiagnosticType.Error
    };
}

public sealed class PropertyReplacer
{
    private readonly Regex pattern;
    private readonly string prefix;
    private readonly Func<string, string?> substitutions;
    public PropertyReplacer(string prefix, Func<string, string?> substitutions)
    {
        this.prefix = prefix + ".";
        this.substitutions = substitutions;
        pattern = new Regex("(?<quote>')?%" + Regex.Escape(this.prefix) + @"(?<key>[^?%|]+)(?:\|(?<fallback>[^?%]+))?(?<optional>\?)?%(?(quote)')", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
    }
    public string Replace(string value) => pattern.Replace(value, match =>
    {
        var replacement = substitutions(match.Groups["key"].Value);
        if (replacement is null && match.Groups["fallback"].Success)
        {
            var fallback = match.Groups["fallback"].Value;
            if (fallback.StartsWith(prefix, StringComparison.Ordinal)) fallback = fallback[prefix.Length..];
            replacement = substitutions(fallback);
        }
        if (replacement is null) return match.Groups["optional"].Success ? (match.Groups["quote"].Success ? "''" : "") : match.Value;
        return match.Groups["quote"].Success ? "'" + replacement.Replace("'", "\\'", StringComparison.Ordinal) + "'" : replacement;
    });
}
