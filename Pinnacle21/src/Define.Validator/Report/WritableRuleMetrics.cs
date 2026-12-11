using Pinnacle21.Define;
using Pinnacle21.Validator.Api.Model;

namespace Pinnacle21.Define.Validator.Report;

public interface IWritableRuleMetrics
{
    void RecordFailure(Diagnostic diagnostic);
    IReadOnlyList<RuleMetrics> ToMetrics();
    IReadOnlySet<string> GetDomains();
    IReadOnlySet<string> GetDomainRules(string? domain);
    IReadOnlyDictionary<string, IReadOnlySet<string>> GetDomainContexts(string? domain);
    long GetFailureCount();
    long GetExecutionCount();
    long GetInvocationCount();
    long GetDomainFailureCount(string? domain, DiagnosticType? type = null);
    long GetDomainExecutionCount(string? domain, DiagnosticType? type = null);
    long GetDomainInvocationCount(string? domain, DiagnosticType? type = null);
    long GetRuleFailureCount(string? domain, string id, string context);
    long GetRuleExecutionCount(string? domain, string id, string context);
    long GetRuleInvocationCount(string? domain, string id, string context);
    long GetRuleElapsedCount(string? domain, string id, string context);
    SourceReference? GetRuleReference(string? domain, string id, string context);
    string? GetRuleMessage(string? domain, string id, string context);
    DiagnosticType? GetRuleType(string? domain, string id, string context);
}

public sealed class WritableRuleMetricsImpl : IWritableRuleMetrics
{
    private readonly Dictionary<(string Id, string Context), (string Message, DiagnosticType Type, long Failures)> rules = [];
    public void RecordFailure(Diagnostic diagnostic)
    {
        var key = (diagnostic.Rule.Id, diagnostic.Rule.Context);
        if (rules.TryGetValue(key, out var previous)) rules[key] = (previous.Message, previous.Type, previous.Failures + 1);
        else rules[key] = (diagnostic.Rule.Message, diagnostic.Rule.Type, 1);
    }
    public IReadOnlyList<RuleMetrics> ToMetrics() => rules.Select(pair => new RuleMetrics(pair.Key.Id, "DEFINE", pair.Key.Context, pair.Value.Failures, pair.Value.Failures, pair.Value.Failures)).ToArray();
    public IReadOnlySet<string> GetDomains() => new HashSet<string> { "DEFINE" };
    public IReadOnlySet<string> GetDomainRules(string? domain) => IsDefine(domain) ? rules.Keys.Select(key => key.Id).ToHashSet() : new HashSet<string>();
    public IReadOnlyDictionary<string, IReadOnlySet<string>> GetDomainContexts(string? domain) => IsDefine(domain)
        ? rules.Keys.GroupBy(key => key.Id).ToDictionary(group => group.Key, group => (IReadOnlySet<string>)group.Select(key => key.Context).ToHashSet())
        : new Dictionary<string, IReadOnlySet<string>>();
    public long GetFailureCount() => GetDomainFailureCount("DEFINE");
    public long GetExecutionCount() => GetFailureCount();
    public long GetInvocationCount() => GetFailureCount();
    public long GetDomainFailureCount(string? domain, DiagnosticType? type = null) => IsDefine(domain) ? rules.Values.Where(rule => type is null || rule.Type == type).Sum(rule => rule.Failures) : 0;
    public long GetDomainExecutionCount(string? domain, DiagnosticType? type = null) => GetDomainFailureCount(domain, type);
    public long GetDomainInvocationCount(string? domain, DiagnosticType? type = null) => GetDomainFailureCount(domain, type);
    public long GetRuleFailureCount(string? domain, string id, string context) => IsDefine(domain) ? rules.GetValueOrDefault((id, context)).Failures : 0;
    public long GetRuleExecutionCount(string? domain, string id, string context) => GetRuleFailureCount(domain, id, context);
    public long GetRuleInvocationCount(string? domain, string id, string context) => GetRuleFailureCount(domain, id, context);
    public long GetRuleElapsedCount(string? domain, string id, string context) => IsDefine(domain) ? 1 : 0;
    public SourceReference? GetRuleReference(string? domain, string id, string context) => IsDefine(domain) ? SourceReference.Data : null;
    public string? GetRuleMessage(string? domain, string id, string context) => IsDefine(domain) && rules.TryGetValue((id, context), out var rule) ? rule.Message : null;
    public DiagnosticType? GetRuleType(string? domain, string id, string context) => IsDefine(domain) && rules.TryGetValue((id, context), out var rule) ? rule.Type : null;
    private static bool IsDefine(string? domain) => JavaText.EqualsIgnoreCase(domain, "DEFINE");
}
