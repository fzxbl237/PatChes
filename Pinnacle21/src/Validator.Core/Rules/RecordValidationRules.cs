using System.Text.RegularExpressions;
using Pinnacle21.Validator.Api.Model;
using Pinnacle21.Validator.Data;
using Pinnacle21.Validator.Rules.Expressions;
using Pinnacle21.Validator.Settings;

namespace Pinnacle21.Validator.Rules;

public sealed class ConditionalValidationRule : AbstractScriptableValidationRule
{
    private readonly Func<IDataRecord, bool> test;
    public ConditionalValidationRule(RuleDefinition definition, ValidationSession session, string domain)
        : base(definition, session, domain, RuleTarget.Record, "Test") => test = PrepareExpression(definition.GetProperty("Test")!);
    protected override bool? PerformValidation(IDataRecord record) => CheckWhen(record) ? test(record) : null;
}

public sealed class ConditionalRequiredValidationRule : AbstractScriptableValidationRule
{
    private readonly string variable;
    public ConditionalRequiredValidationRule(RuleDefinition definition, ValidationSession session, string domain)
        : base(definition, session, domain, RuleTarget.Record, "Variable") { variable = definition.GetProperty("Variable")!; Variables.Add(variable); }
    protected override bool? PerformValidation(IDataRecord record) => CheckWhen(record) ? record.GetValue(variable).HasValue : null;
}

public sealed class RegularExpressionValidationRule : AbstractScriptableValidationRule
{
    private readonly string variable;
    private readonly Regex regex;
    public RegularExpressionValidationRule(RuleDefinition definition, ValidationSession session, string domain)
        : base(definition, session, domain, RuleTarget.Record, "Variable", "Test")
    {
        variable = definition.GetProperty("Variable")!;
        Variables.Add(variable);
        regex = new Regex(@"\A(?:" + definition.GetProperty("Test") + @")\z", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
    }
    protected override bool? PerformValidation(IDataRecord record) => !CheckWhen(record) ? null : !record.GetValue(variable).HasValue || regex.IsMatch(record.GetValue(variable).ToString());
}

public sealed class MatchValidationRule : AbstractScriptableValidationRule
{
    private readonly string variable;
    private readonly string? paired;
    private readonly Dictionary<string, string> acceptable;
    private readonly StringComparison comparison;
    public MatchValidationRule(RuleDefinition definition, ValidationSession session, string domain)
        : base(definition, session, domain, RuleTarget.Record, "Variable", "Terms")
    {
        variable = definition.GetProperty("Variable")!;
        paired = definition.GetProperty("PairedVariable");
        Variables.Add(variable);
        if (paired is not null) Variables.Add(paired);
        var ignoreCase = definition.HasProperty("CaseSensitive", "No");
        comparison = ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        acceptable = new Dictionary<string, string>(ignoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var term in definition.GetProperty("Terms")!.Split(definition.GetProperty("Delimiter", ","), StringSplitOptions.None))
        {
            var pair = term.Split(definition.GetProperty("PairDelimiter", ":"), StringSplitOptions.None);
            if (paired is null) acceptable[term.Trim()] = term.Trim();
            else if (pair.Length == 2) acceptable[pair[0].Trim()] = pair[1].Trim();
        }
    }
    protected override bool? PerformValidation(IDataRecord record)
    {
        if (!CheckWhen(record)) return null;
        var entry = record.GetValue(variable);
        if (!entry.HasValue) return true;
        var found = acceptable.TryGetValue(entry.ToString(), out var expected);
        if (paired is null) return found;
        var value = record.GetValue(paired);
        if (!value.HasValue) return true;
        if (!found && !acceptable.Values.Any(v => string.Equals(v, value.ToString(), comparison))) return true;
        return string.Equals(expected, value.ToString(), comparison);
    }
}

internal sealed class EntryKey(IEnumerable<DataEntry> entries) : IEquatable<EntryKey>
{
    private readonly DataEntry[] entries = entries.ToArray();
    public bool Equals(EntryKey? other) => other is not null && entries.SequenceEqual(other.entries);
    public override bool Equals(object? obj) => obj is EntryKey key && Equals(key);
    public override int GetHashCode() { var hash = new HashCode(); foreach (var entry in entries) hash.Add(entry); return hash.ToHashCode(); }
}

public sealed class UniqueValueValidationRule : AbstractScriptableValidationRule
{
    private readonly string variable;
    private readonly string[] groups;
    private readonly bool matching;
    private readonly bool ignoreCase;
    private readonly bool useApproximateFilter;
    private readonly Dictionary<EntryKey, HashSet<DataEntry>> values = [];
    private readonly Dictionary<EntryKey, DataEntry> first = [];
    private readonly ApproximateHashFilter? approximateFilter;
    private readonly Dictionary<EntryKey, DuplicateGrouping> duplicateGroups = [];

    public UniqueValueValidationRule(RuleDefinition definition, ValidationSession session, string domain)
        : base(definition, session, domain, RuleTarget.Record)
    {
        groups = definition.GetProperty("GroupBy", "")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        variable = definition.GetProperty("Variable") ??
                   groups.FirstOrDefault() ??
                   throw new ConfigurationException("Unique requires Variable and/or GroupBy.");
        Variables.UnionWith(groups.Append(variable));
        matching = definition.HasProperty("Matching", "Yes");
        ignoreCase = definition.HasProperty("IgnoreCase", "Yes");
        useApproximateFilter = !matching && session.Options.HasProperty("UseAMQFilter", "true");
        if (useApproximateFilter) approximateFilter = new ApproximateHashFilter();
    }

    protected override bool? PerformValidation(IDataRecord record)
    {
        if (!CheckWhen(record)) return null;
        if (useApproximateFilter)
        {
            approximateFilter!.Add(BuildHash(record));
            return true;
        }

        var entry = GetValue(record, variable);
        var key = GetGrouping(record, entry);
        if (matching)
        {
            if (first.TryGetValue(key, out var prior)) return prior.Equals(entry);
            first.Add(key, entry);
            return true;
        }

        if (!values.TryGetValue(key, out var seen)) values.Add(key, seen = []);
        return seen.Add(entry);
    }

    public override bool IsRevalidationNeeded() =>
        useApproximateFilter && approximateFilter!.HasDuplicate;

    protected override bool? PerformRevalidation(
        IDataRecord record,
        Action<IDataRecord>? reporter)
    {
        if (!useApproximateFilter) return null;

        var hash = BuildHash(record);
        if (!approximateFilter!.IsDuplicatePossible(hash) || !CheckWhen(record)) return null;

        var value = GetValue(record, variable);
        var key = GetGrouping(record, value);
        if (!duplicateGroups.TryGetValue(key, out var grouping))
        {
            grouping = new DuplicateGrouping();
            duplicateGroups.Add(key, grouping);
        }

        if (grouping.Accepts(value))
        {
            grouping.SetFirstRecordIfMissing(value, record);
            return null;
        }

        var firstRecord = grouping.GetFirstRecord(value);
        if (firstRecord is not null)
        {
            reporter?.Invoke(firstRecord);
            UpdateMetrics(false, false, true);
            grouping.ClearFirstRecord(value);
        }

        return false;
    }

    protected override IEnumerable<RuleOutcome> PerformDatasetValidation(SourceDetails source)
    {
        values.Clear();
        first.Clear();
        duplicateGroups.Clear();
        approximateFilter?.Clear();
        return [];
    }

    private DataEntry GetValue(IDataRecord record, string name)
    {
        var value = record.GetValue(name);
        return ignoreCase && value.DataType == DataType.Text
            ? value.CreateTextDataEntry(s => s.ToUpperInvariant())
            : value;
    }

    private EntryKey GetGrouping(IDataRecord record, DataEntry value) =>
        new(groups.Length == 0
            ? matching ? [] : [value]
            : groups.Select(group => GetValue(record, group)));

    private int BuildHash(IDataRecord record)
    {
        var hash = new HashCode();
        hash.Add(GetHashText(record, variable), StringComparer.Ordinal);
        foreach (var group in groups)
            hash.Add(GetHashText(record, group), StringComparer.Ordinal);
        var result = hash.ToHashCode();
        return result == 0 ? 1 : result;
    }

    private string GetHashText(IDataRecord record, string name)
    {
        var value = record.GetValue(name).ToString();
        return ignoreCase ? value.ToUpperInvariant() : value;
    }

    private sealed class DuplicateGrouping
    {
        private readonly Dictionary<DataEntry, IDataRecord?> firstRecords = [];

        public bool Accepts(DataEntry value) => !firstRecords.ContainsKey(value);

        public IDataRecord? GetFirstRecord(DataEntry value) => firstRecords.GetValueOrDefault(value);

        public void SetFirstRecordIfMissing(DataEntry value, IDataRecord record) =>
            firstRecords.TryAdd(value, record);

        public void ClearFirstRecord(DataEntry value) => firstRecords[value] = null;
    }
}

internal sealed class ApproximateHashFilter
{
    private readonly Dictionary<int, bool> values = [];

    public bool HasDuplicate { get; private set; }

    public void Add(int hash)
    {
        if (values.TryGetValue(hash, out _))
        {
            values[hash] = true;
            HasDuplicate = true;
            return;
        }

        values.Add(hash, false);
    }

    public bool IsDuplicatePossible(int hash) =>
        values.TryGetValue(hash, out var duplicate) && duplicate;

    public void Clear()
    {
        values.Clear();
        HasDuplicate = false;
    }
}

public sealed class LookupValidationRule : AbstractScriptableValidationRule
{
    private readonly string target;
    private readonly ASTExpressionParser search;
    private readonly ASTExpressionParser? where;
    private readonly bool ignoreWhere;
    public LookupValidationRule(RuleDefinition definition, ValidationSession session, string domain)
        : base(definition, session, domain, RuleTarget.Record, "From")
    {
        target = definition.GetProperty("From")!;
        if (definition.HasProperty("Variable") == definition.HasProperty("Search")) throw new ConfigurationException("Lookup requires exactly one of Variable or Search.");
        var expression = definition.GetProperty("Search");
        if (expression is null)
        {
            expression = string.Join(" && ", definition.GetProperty("Variable")!.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(v =>
                v.Contains("==", StringComparison.Ordinal) ? Regex.Replace(v, @"==\s*([A-Za-z][A-Za-z0-9_:]*)", "== [$1]") : v + " == [" + v + "]"));
        }
        search = ASTExpressionParser.CreateLookupFrom(
            expression,
            definition.HasProperty("Variable"),
            session.Options,
            session.DataEntryFactory);
        Variables.UnionWith(search.GetVariables());
        if (definition.HasProperty("Where"))
        {
            where = ASTExpressionParser.CreateLookupFrom(
                definition.GetProperty("Where")!,
                false,
                session.Options,
                session.DataEntryFactory);
            Variables.UnionWith(where.GetVariables());
        }
        ignoreWhere = definition.HasProperty("WhereFailure", "Ignore");
    }
    protected override bool? PerformValidation(IDataRecord record)
    {
        if (!CheckWhen(record)) return null;
        var name = ResolveTarget(target, record);
        var reference = Session.GetReference(name);
        var remoteVariables = search.GetRemoteVariables().Concat(where?.GetRemoteVariables() ?? new HashSet<string>());
        if (remoteVariables.Any(v => reference.Count > 0 && !reference[0].DefinesVariable(v))) throw new CorruptRuleException($"Missing remote variable in {name}.");
        var matches = reference.Where(remote => search.Evaluate(record, remote)).ToArray();
        if (matches.Length == 0) return false;
        return where is null || ignoreWhere || matches.Any(remote => where.Evaluate(record, remote));
    }
    internal static string ResolveTarget(string target, IDataRecord record) => Regex.Replace(target, @"\[(?<var>[A-Za-z][A-Za-z0-9_:]*)(?::(?<width>[0-9])(?<side>[LR])(?<pad>[^\]]))?\]", m =>
    {
        var value = record.GetValue(m.Groups["var"].Value).ToString();
        if (!m.Groups["width"].Success) return value;
        var width = int.Parse(m.Groups["width"].Value, System.Globalization.CultureInfo.InvariantCulture);
        return m.Groups["side"].Value == "L" ? value.PadLeft(width, m.Groups["pad"].Value[0]) : value.PadRight(width, m.Groups["pad"].Value[0]);
    }, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
}

public sealed class MetadataValidationRule : AbstractScriptableValidationRule
{
    private readonly string target;
    private readonly string[] variables;
    public MetadataValidationRule(RuleDefinition definition, ValidationSession session, string domain)
        : base(definition, session, domain, RuleTarget.Record, "From")
    { target = definition.GetProperty("From")!; variables = definition.GetProperty("Variable", "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries); }
    protected override bool? PerformValidation(IDataRecord record)
    {
        if (!CheckWhen(record)) return null;
        var name = LookupValidationRule.ResolveTarget(target, record);
        if (!Session.SourceProvider.ContainsSource(name)) return variables.Length > 0;
        var sourceVariables = Session.SourceProvider.GetSource(name).GetVariables();
        return variables.All(v => sourceVariables.Contains(LookupValidationRule.ResolveTarget(v, record), StringComparer.OrdinalIgnoreCase));
    }
}
