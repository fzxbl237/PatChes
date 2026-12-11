using System.Globalization;
using System.Text.RegularExpressions;
using Pinnacle21.Validator.Api.Model;
using Pinnacle21.Validator.Data;
using Pinnacle21.Validator.Rules.Expressions;
using Pinnacle21.Validator.Settings;

namespace Pinnacle21.Validator.Rules;

public sealed class FindValidationRule : AbstractScriptableValidationRule
{
    private sealed class Group(DataEntry[] key, StringComparer comparer, int conditionCount)
    {
        public DataEntry[] Key { get; } = key;
        public HashSet<string> Seen { get; } = new(comparer);
        public int Count { get; set; }
        public bool[] Activated { get; } = new bool[conditionCount];
    }
    private readonly string variable;
    private readonly string[] groupNames;
    private readonly HashSet<string>? terms;
    private readonly Regex? regex;
    private readonly int requiredCount;
    private readonly bool exact;
    private readonly StringComparer comparer;
    private readonly Func<IDataRecord, bool>[] conditions;
    private readonly Dictionary<EntryKey, Group> groups = [];
    public FindValidationRule(RuleDefinition definition, ValidationSession session, string domain)
        : base(definition, session, domain, RuleTarget.Dataset, "Variable")
    {
        variable = definition.GetProperty("Variable")!;
        groupNames = definition.GetProperty("GroupBy", "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        Variables.UnionWith(groupNames.Append(variable));
        if (definition.HasProperty("Terms") == definition.HasProperty("Test")) throw new ConfigurationException("Find requires exactly one of Terms or Test.");
        var ignoreCase = definition.HasProperty("CaseSensitive", "No");
        comparer = ignoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        if (definition.HasProperty("Terms")) terms = definition.GetProperty("Terms")!.Split(definition.GetProperty("Delimiter", ","), StringSplitOptions.TrimEntries).ToHashSet(comparer);
        else regex = new Regex(@"\A(?:" + definition.GetProperty("Test") + @")\z", RegexOptions.CultureInvariant | (ignoreCase ? RegexOptions.IgnoreCase : RegexOptions.None), TimeSpan.FromSeconds(2));
        var match = definition.GetProperty("Match");
        requiredCount = match is null ? terms?.Count ?? 1 : match.Equals("One", StringComparison.OrdinalIgnoreCase) ? 1 : int.TryParse(match, out var count) ? count : throw new ConfigurationException("Find Match must be a number or One.");
        exact = definition.HasProperty("MatchExact", "Yes");
        conditions = definition.HasProperty("If") ? definition.GetProperty("If")!.Split("@iand", StringSplitOptions.None).Select(PrepareExpression).ToArray() : [];
        if (groupNames.Length == 0) groups.Add(new EntryKey([]), new Group([], comparer, conditions.Length));
    }
    protected override bool? PerformValidation(IDataRecord record)
    {
        var key = groupNames.Select(record.GetValue).ToArray();
        var entryKey = new EntryKey(key);
        if (!groups.TryGetValue(entryKey, out var group)) groups.Add(entryKey, group = new Group(key, comparer, conditions.Length));
        for (var i = 0; i < conditions.Length; i++) group.Activated[i] |= conditions[i](record);
        var value = record.GetValue(variable);
        if (CheckWhen(record) && value.HasValue)
        {
            if (terms is not null && terms.Contains(value.ToString())) group.Seen.Add(value.ToString());
            else if (regex?.IsMatch(value.ToString()) == true) group.Count++;
        }
        return null;
    }
    protected override IEnumerable<RuleOutcome> PerformDatasetValidation(SourceDetails source)
    {
        foreach (var group in groups.Values)
        {
            if (!group.Activated.All(x => x)) continue;
            var count = terms is null ? group.Count : group.Seen.Count;
            var display = new Dictionary<string, string?> { [variable] = Definition.GetProperty("Terms", "") };
            for (var i = 0; i < groupNames.Length; i++) display[groupNames[i]] = group.Key[i].ToString();
            yield return new RuleOutcome(exact ? count == requiredCount : count >= requiredCount, display);
        }
    }
}

public sealed class DomainPropertyValidationRule : AbstractValidationRule
{
    private readonly string[] properties;
    private readonly Func<IDataRecord, bool> test;
    public DomainPropertyValidationRule(RuleDefinition definition, ValidationSession session, string domain)
        : base(definition, session, domain, RuleTarget.Dataset, "Properties", "Test")
    {
        properties = definition.GetProperty("Properties")!.Split(',', StringSplitOptions.TrimEntries);
        test = ASTExpressionParser.CreateFrom(definition.GetProperty("Test")!, session.Options, session.DataEntryFactory).GetPredicate();
    }
    protected override IEnumerable<RuleOutcome> PerformDatasetValidation(SourceDetails source)
    {
        var sources = source.SplitSources.Count > 0 ? source.SplitSources : new[] { source };
        foreach (var dataset in sources)
        {
            var values = new Dictionary<string, DataEntry>();
            var display = new Dictionary<string, string?>();
            for (var i = 0; i < properties.Length; i++)
            {
                var value = properties[i].ToUpperInvariant() switch
                {
                    "NAME" => dataset.Name, "LOCATION" => dataset.Location, "RECORDS" => dataset.Records.ToString(CultureInfo.InvariantCulture),
                    "VARIABLES" => dataset.Variables.Count.ToString(CultureInfo.InvariantCulture), _ => dataset.GetString(properties[i])
                };
                values[$"P{i + 1}"] = Session.DataEntryFactory.Create(value);
                display[properties[i]] = value;
            }
            yield return new RuleOutcome(test(new DataRecordImpl(new DataDetails(0), dataset, values)), display, dataset);
        }
    }
}

public sealed class VariableLengthValidationRule : AbstractValidationRule
{
    private readonly Dictionary<string, int> lengths = new(StringComparer.OrdinalIgnoreCase);
    private readonly int minimum;
    private readonly int maximum;
    private readonly bool excess;
    public VariableLengthValidationRule(RuleDefinition definition, ValidationSession session, string domain)
        : base(definition, session, domain, RuleTarget.Dataset, "Variable")
    {
        if (!definition.HasProperty("Minimum") && !definition.HasProperty("Maximum")) throw new ConfigurationException("Varlength requires Minimum or Maximum.");
        minimum = int.Parse(definition.GetProperty("Minimum", "0"), CultureInfo.InvariantCulture);
        maximum = int.Parse(definition.GetProperty("Maximum", "-1"), CultureInfo.InvariantCulture);
        excess = !definition.HasProperty("Count", "Length");
        foreach (var variable in definition.GetProperty("Variable")!.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)) lengths[variable] = 0;
    }
    protected override bool? PerformValidation(IDataRecord record)
    {
        foreach (var variable in lengths.Keys) if (record.DefinesVariable(variable)) lengths[variable] = Math.Max(lengths[variable], record.GetValue(variable).ToString().Length);
        return null;
    }
    protected override IEnumerable<RuleOutcome> PerformDatasetValidation(SourceDetails source)
    {
        foreach (var variable in lengths.Keys)
        {
            var length = lengths[variable];
            if (excess)
            {
                var declared = (source.SplitSources.Count > 0 ? source.SplitSources : new[] { source }).Select(s => s.GetVariable(variable)?.Length).Max();
                if (declared is null) { yield return new RuleOutcome(null); continue; }
                if (length == 0) { yield return new RuleOutcome(true); continue; }
                length = declared.Value - length;
            }
            var inRange = length >= minimum && (maximum == -1 || length <= maximum);
            yield return new RuleOutcome(excess ? !inRange : inRange, new Dictionary<string, string?> { ["Variable"] = variable, [excess ? "Excess" : "Length"] = length.ToString(CultureInfo.InvariantCulture) });
        }
    }
}

public sealed class VariableOrderValidationRule : AbstractValidationRule
{
    private readonly Dictionary<string, int> orders = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> misplaced = new(StringComparer.OrdinalIgnoreCase);
    public VariableOrderValidationRule(RuleDefinition definition, ValidationSession session, string domain)
        : base(definition, session, domain, RuleTarget.Record, "Variable")
    {
        Variables.Add("VARIABLE");
        foreach (var context in definition.Contexts)
            orders[context.TargetName] = int.Parse(context.GetProperty("Config.OrderNumber", context.GetProperty("OrderNumber", "0")), CultureInfo.InvariantCulture);
    }
    public override void Setup(IDataSource source)
    {
        var metadata = source.GetRecords(int.MaxValue);
        var names = metadata.Select(r => r.GetValue("VARIABLE").ToString()).Where(orders.ContainsKey).ToArray();
        var best = new List<int>[names.Length];
        for (var i = 0; i < names.Length; i++)
        {
            best[i] = [i];
            for (var j = 0; j < i; j++) if (orders[names[j]] <= orders[names[i]] && best[j].Count + 1 > best[i].Count) best[i] = [.. best[j], i];
        }
        var kept = best.Length == 0 ? new HashSet<int>() : best.MaxBy(b => b.Count)!.ToHashSet();
        for (var i = 0; i < names.Length; i++) if (!kept.Contains(i)) misplaced.Add(names[i]);
    }
    protected override bool? PerformValidation(IDataRecord record) => !misplaced.Contains(record.GetValue("VARIABLE").ToString());
}

public sealed record ValueLevelCombinationDetails(string DatasetName, string CombinationName, string? Impact);
public sealed class ValueLevelMatchValidationRule : AbstractValidationRule
{
    private string[] variables = [];
    private HashSet<string>? combinations;
    public ValueLevelMatchValidationRule(RuleDefinition definition, ValidationSession session, string domain)
        : base(definition, session, domain, RuleTarget.Record, "Reference") { }
    public override void Setup(IDataSource source)
    {
        var reference = Definition.GetProperty("Reference")!;
        if (!Session.ReferenceProvider.ContainsSource(reference)) return;
        using var other = Session.ReferenceProvider.GetSource(reference, true);
        variables = source.GetVariables().Intersect(other.GetVariables(), StringComparer.OrdinalIgnoreCase).ToArray();
        if (variables.Length == 0) return;
        combinations = Session.GetReference(reference).Select(Key).ToHashSet(StringComparer.Ordinal);
        Variables.UnionWith(variables);
    }
    private string Key(IDataRecord record) => string.Concat(variables.Select(v => { var text = record.GetValue(v).ToString(); return text.Length.ToString(CultureInfo.InvariantCulture) + ":" + text; }));
    protected override bool? PerformValidation(IDataRecord record) => combinations?.Contains(Key(record));
    public static ValueLevelCombinationDetails? GetCombinationName(string? reference, string dataset)
    {
        var parts = reference?.Split('-', 3, StringSplitOptions.TrimEntries);
        if (parts is not { Length: 3 } || parts[0] != "Value Level Combination" || !parts[1].Equals(dataset, StringComparison.OrdinalIgnoreCase) || parts[2].Length == 0) return null;
        var match = Regex.Match(parts[2], @"^(?<name>.+?)\s*\[(?<impact>Reject|High|Medium|Low)\]$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
        return new ValueLevelCombinationDetails(dataset, match.Success ? match.Groups["name"].Value.Trim() : parts[2], match.Success ? match.Groups["impact"].Value : null);
    }
}

public static class ValidationRuleFactory
{
    public static IValidationRule Create(RuleDefinition definition, ValidationSession session, string domain) => definition.RuleType.ToUpperInvariant() switch
    {
        "CONDITION" => new ConditionalValidationRule(definition, session, domain),
        "REQUIRED" => new ConditionalRequiredValidationRule(definition, session, domain),
        "REGEX" => new RegularExpressionValidationRule(definition, session, domain),
        "MATCH" => new MatchValidationRule(definition, session, domain),
        "UNIQUE" => new UniqueValueValidationRule(definition, session, domain),
        "LOOKUP" => new LookupValidationRule(definition, session, domain),
        "METADATA" => new MetadataValidationRule(definition, session, domain),
        "FIND" => new FindValidationRule(definition, session, domain),
        "PROPERTY" => new DomainPropertyValidationRule(definition, session, domain),
        "VARLENGTH" => new VariableLengthValidationRule(definition, session, domain),
        "VARORDER" => new VariableOrderValidationRule(definition, session, domain),
        "VALUELEVELMATCH" => new ValueLevelMatchValidationRule(definition, session, domain),
        _ => throw new ConfigurationException($"Unknown rule type {definition.RuleType}.")
    };
}
