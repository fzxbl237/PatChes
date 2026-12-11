using System.Text.RegularExpressions;
using Pinnacle21.Validator.Api.Model;
using Pinnacle21.Validator.Data;
using Pinnacle21.Validator.Rules.Expressions;
using Pinnacle21.Validator.Settings;

namespace Pinnacle21.Validator.Rules;

public enum RuleTarget { Record, Dataset }

public enum CorruptRuleState { Unrecoverable, Temporary }

public sealed class CorruptRuleException : Exception
{
    public CorruptRuleException(
        CorruptRuleState state,
        string ruleId,
        string message,
        string? description = null,
        Exception? inner = null)
        : base(message, inner)
    {
        State = state;
        RuleId = ruleId;
        Description = description;
    }

    public CorruptRuleException(string message, Exception? inner = null)
        : this(CorruptRuleState.Temporary, string.Empty, message, message, inner)
    {
    }

    public CorruptRuleState State { get; }
    public string RuleId { get; }
    public string Id => RuleId;
    public string? Description { get; }
}

public sealed record RuleOutcome(bool? Passed, IReadOnlyDictionary<string, string?>? Values = null, SourceDetails? Source = null);

public interface IValidationRule
{
    RuleInstance Metadata { get; }
    RuleTarget Target { get; }
    RuleMetrics Metrics { get; }
    bool IsFilter { get; }
    bool RequiresRecordScan { get; }
    void Setup(IDataSource source);
    bool? Validate(IDataRecord record, Action<Diagnostic>? reporter = null);
    bool? Revalidate(IDataRecord record, Action<Diagnostic>? reporter = null);
    bool IsRevalidationNeeded();
    bool ValidateDataset(SourceDetails source, Action<Diagnostic>? reporter = null);
}

public abstract class AbstractValidationRule : IValidationRule
{
    private long invoked;
    private long executed;
    private long failed;

    protected AbstractValidationRule(
        RuleDefinition definition,
        ValidationSession session,
        string domain,
        RuleTarget target,
        params string[] required)
    {
        Definition = definition;
        Session = session;
        Target = target;
        Metadata = new RuleInstance(
            definition.Id,
            domain,
            definition.GetProperty("Context", ""),
            definition.GetProperty("Message", definition.Id),
            definition.Severity);

        foreach (var property in required)
        {
            if (!definition.HasProperty(property))
                throw new ConfigurationException(
                    $"{definition.RuleType} {definition.Id} requires {property}.");
        }
    }

    protected RuleDefinition Definition { get; }
    protected ValidationSession Session { get; }
    protected HashSet<string> Variables { get; } = new(StringComparer.OrdinalIgnoreCase);
    public RuleInstance Metadata { get; }
    public RuleTarget Target { get; }
    public bool IsFilter =>
        Definition.GetProperty("Filter", "") is var filter &&
        (filter.Equals("true", StringComparison.OrdinalIgnoreCase) ||
         filter.Equals("yes", StringComparison.OrdinalIgnoreCase) ||
         filter.Equals("1", StringComparison.OrdinalIgnoreCase)) ||
        Definition.HasProperty("Target", "Filter");
    public bool RequiresRecordScan => Target == RuleTarget.Record ||
                                      IsRevalidationNeeded();
    public RuleMetrics Metrics => new(Metadata.Id, Metadata.Domain, Metadata.Context, invoked, executed, failed);

    public virtual void Setup(IDataSource source)
    {
    }

    protected bool? ApplyExpectation(bool? passed) =>
        passed is null
            ? null
            : Definition.HasProperty("Expect", "false")
                ? !passed.Value
                : passed;

    public virtual bool? Validate(IDataRecord record, Action<Diagnostic>? reporter = null) =>
        ExecuteRecord(record, false, reporter);

    public virtual bool? Revalidate(IDataRecord record, Action<Diagnostic>? reporter = null) =>
        ExecuteRecord(record, true, reporter);

    public virtual bool IsRevalidationNeeded() => false;

    private bool? ExecuteRecord(
        IDataRecord record,
        bool revalidation,
        Action<Diagnostic>? reporter)
    {
        Session.CancellationToken.ThrowIfCancellationRequested();

        foreach (var variable in Variables)
        {
            if (!IsVariableRequired(variable) || record.DefinesVariable(variable)) continue;

            throw new CorruptRuleException(
                CorruptRuleState.Unrecoverable,
                Metadata.Id,
                $"Rule {Metadata.Id} requires missing variable {variable} in {record.SourceDetails.Name}.",
                $"Missing variable: '{variable}'.");
        }

        var generatesDiagnostics = !Definition.HasProperty("DisableMessaging", "true");
        Action<IDataRecord>? recordReporter =
            generatesDiagnostics && reporter is not null
                ? first => reporter(new Diagnostic(
                    Metadata,
                    first.SourceDetails,
                    first.DataDetails,
                    PullValues(first)))
                : null;

        bool? result;
        try
        {
            result = ApplyExpectation(
                revalidation
                    ? PerformRevalidation(record, recordReporter)
                    : PerformValidation(record));
        }
        catch (CorruptRuleException)
        {
            throw;
        }
        catch (EvaluationException ex)
        {
            throw new CorruptRuleException(
                CorruptRuleState.Temporary,
                Metadata.Id,
                $"Rule {Metadata.Id} cannot be evaluated: {ex.Message}",
                ex.Message,
                ex);
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException or TimeoutException)
        {
            throw new CorruptRuleException(
                CorruptRuleState.Temporary,
                Metadata.Id,
                $"Rule {Metadata.Id} cannot be evaluated: {ex.Message}",
                ex.Message,
                ex);
        }

        if (Target == RuleTarget.Record)
        {
            if (!revalidation)
            {
                invoked++;
                if (result is not null) executed++;
            }
            if (result == false) failed++;
        }

        if (result == false && generatesDiagnostics && reporter is not null)
        {
            reporter(new Diagnostic(
                Metadata,
                record.SourceDetails,
                record.DataDetails,
                PullValues(record)));
        }

        return result;
    }

    protected virtual bool IsVariableRequired(string variable) => true;
    protected virtual bool? PerformValidation(IDataRecord record) => null;
    protected virtual bool? PerformRevalidation(IDataRecord record, Action<IDataRecord>? reporter) => null;

    public bool ValidateDataset(SourceDetails source, Action<Diagnostic>? reporter = null)
    {
        var valid = true;
        foreach (var outcome in PerformDatasetValidation(source))
        {
            var result = ApplyExpectation(outcome.Passed);
            if (Target == RuleTarget.Dataset)
            {
                invoked++;
                if (result is not null) executed++;
                if (result == false) failed++;
            }

            if (result != false) continue;
            valid = false;
            if (!Definition.HasProperty("DisableMessaging", "true") && reporter is not null)
            {
                reporter(new Diagnostic(
                    Metadata,
                    outcome.Source ?? source,
                    null,
                    outcome.Values ?? new Dictionary<string, string?>()));
            }
        }

        return valid;
    }

    protected virtual IEnumerable<RuleOutcome> PerformDatasetValidation(SourceDetails source) => [];

    protected virtual IReadOnlyDictionary<string, string?> PullValues(IDataRecord record)
    {
        var selection = new HashSet<string>(Variables, StringComparer.OrdinalIgnoreCase);
        var exclusions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in Definition.GetProperty("Display", "")
                     .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (name.StartsWith("-", StringComparison.Ordinal)) exclusions.Add(name[1..]);
            else selection.Add(name.TrimStart('+'));
        }

        return record.Variables
            .Where(variable => selection.Contains(variable) &&
                               !exclusions.Contains(variable) &&
                               !record.IsTransient(variable))
            .ToDictionary(
                variable => variable,
                variable => record.GetValue(variable).HasValue
                    ? record.GetValue(variable).ToString()
                    : null,
                StringComparer.OrdinalIgnoreCase);
    }

    protected void UpdateMetrics(bool wasInvoked, bool wasExecuted, bool wasFailed)
    {
        if (wasInvoked) invoked++;
        if (wasExecuted) executed++;
        if (wasFailed) failed++;
    }
}

public abstract class AbstractScriptableValidationRule : AbstractValidationRule
{
    private readonly Func<IDataRecord, bool>? when;
    private readonly HashSet<string> nullableVariables;

    protected AbstractScriptableValidationRule(
        RuleDefinition definition,
        ValidationSession session,
        string domain,
        RuleTarget target,
        params string[] required)
        : base(definition, session, domain, target, required)
    {
        nullableVariables = definition
            .GetProperty("Optional", "")
            .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (definition.HasProperty("When"))
            when = PrepareExpression(definition.GetProperty("When")!);
    }

    public override bool? Validate(IDataRecord record, Action<Diagnostic>? reporter = null) =>
        base.Validate(AddOptionalVariables(record), reporter);

    public override bool? Revalidate(IDataRecord record, Action<Diagnostic>? reporter = null) =>
        base.Revalidate(AddOptionalVariables(record), reporter);

    protected override bool IsVariableRequired(string variable) =>
        !nullableVariables.Contains(variable);

    protected override IReadOnlyDictionary<string, string?> PullValues(IDataRecord record)
    {
        var selection = new HashSet<string>(Variables, StringComparer.OrdinalIgnoreCase);
        selection.UnionWith(nullableVariables);
        foreach (var name in Definition.GetProperty("Display", "")
                     .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                     .Where(name => !name.StartsWith("-", StringComparison.Ordinal)))
            selection.Add(name.TrimStart('+'));
        return PullValuesForSelection(record, selection);
    }

    private IReadOnlyDictionary<string, string?> PullValuesForSelection(
        IDataRecord record,
        IReadOnlySet<string> selection)
    {
        var exclusions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in Definition.GetProperty("Display", "")
                     .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (name.StartsWith("-", StringComparison.Ordinal)) exclusions.Add(name[1..]);
        }

        return record.Variables
            .Where(variable => selection.Contains(variable) &&
                               !exclusions.Contains(variable) &&
                               !record.IsTransient(variable))
            .ToDictionary(
                variable => variable,
                variable => record.GetValue(variable).HasValue
                    ? record.GetValue(variable).ToString()
                    : null,
                StringComparer.OrdinalIgnoreCase);
    }

    private IDataRecord AddOptionalVariables(IDataRecord record)
    {
        var missing = nullableVariables
            .Where(variable => !record.DefinesVariable(variable))
            .ToDictionary(variable => variable, _ => DataEntry.NullEntry, StringComparer.OrdinalIgnoreCase);
        return missing.Count == 0
            ? record
            : new SupplementalDataRecord(record, missing, true);
    }

    private static readonly Regex MagicPlaceholder = new(@"%(?:[A-Za-z_][A-Za-z0-9_.@]*|System\.[A-Za-z0-9_.@ ]+)(?:[:$\[|][^%\r\n]*)?\??%",
        RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));

    protected Func<IDataRecord, bool> PrepareExpression(string expression)
    {
        // A literal percent (for example, in an ADaM label) and the %= comparison are valid expression syntax.
        if (MagicPlaceholder.IsMatch(expression))
            throw new ConfigurationException(
                $"Unresolved magic variable in rule {Definition.Id} expression " +
                $"(Variable={Definition.GetProperty("Variable", "")}, " +
                $"Context={Definition.GetProperty("Context", "")}): {expression}");

        var parser = ASTExpressionParser.CreateFrom(expression, Session.Options, Session.DataEntryFactory);
        if (parser.GetRemoteVariables().Count > 0)
            throw new ConfigurationException("Remote variables are only allowed in lookup expressions.");
        Variables.UnionWith(parser.GetVariables());
        return parser.GetPredicate();
    }

    protected bool CheckWhen(IDataRecord record) => when?.Invoke(record) ?? true;
}
