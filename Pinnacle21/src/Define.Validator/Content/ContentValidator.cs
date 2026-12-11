using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Xml.Linq;
using Pinnacle21.Define.Models;
using Pinnacle21.Define.Parsers.Xml;
using Pinnacle21.Define.Validator.Content.Rules;
using Pinnacle21.Define.Validator.Report;
using Pinnacle21.Define.Validator.Resources;

namespace Pinnacle21.Define.Validator.Content;

public sealed class ContentValidator(IStandardLookup standardLookup, MessageTransformer transformer,
    Func<string, bool>? defineResourceExists = null)
{
    private readonly List<Exception> ruleErrors = [];
    public IReadOnlyList<Exception> RuleErrors => ruleErrors.AsReadOnly();

    public bool Validate(string defineFile, XDocument document, CancellationToken cancellationToken = default)
    {
        ruleErrors.Clear();
        var fatal = ValidateWithXPath(defineFile, document, cancellationToken);
        ThrowIfRuleErrors();
        if (!fatal)
        {
            var study = new XMLParser(document, true).Parse();
            ValidateStudy(study, cancellationToken);
        }
        return true;
    }

    private bool ValidateWithXPath(string defineFile, XDocument document, CancellationToken cancellationToken)
    {
        if (standardLookup.DefaultStandard?.StandardName == "BIMO") return false;
        var metadata = standardLookup.DefineMetadata;
        var type = metadata.Standards.GetStandardType(standardLookup.DefaultStandard?.StandardName);
        var rules = new XPathRules(defineFile, standardLookup, XPathEvaluator.NewInstance(document, metadata), transformer, defineResourceExists);
        InvokeChecks(rules, type, true, cancellationToken);
        if (rules.HasFatalError) return true;
        InvokeChecks(rules, type, false, cancellationToken);
        return rules.HasFatalError;
    }

    public void ValidateStudy(Study study, CancellationToken cancellationToken = default)
    {
        ruleErrors.Clear();
        var name = standardLookup.DefaultStandard?.StandardName ?? study.StandardName;
        var type = standardLookup.DefineMetadata.Standards.GetStandardType(name);
        InvokeChecks(new ModelRules(study, standardLookup, transformer), type, false, cancellationToken);
        ThrowIfRuleErrors();
    }

    private void ThrowIfRuleErrors()
    {
        if (ruleErrors.Count > 0)
            throw new InvalidOperationException("One or more Define validation rules failed.", new AggregateException(ruleErrors));
    }

    private void InvokeChecks<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicMethods | DynamicallyAccessedMemberTypes.NonPublicMethods)] TRules>(TRules rules, StandardType? type, bool preChecks, CancellationToken cancellationToken)
    {
        // Native AOT does not expose method metadata tokens. Preserve the original declaration order.
        var methods = typeof(TRules).GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
            .OrderBy(method => method.GetCustomAttribute<ValidationRuleAttribute>()?.DeclarationOrder ?? int.MaxValue)
            .ThenBy(method => method.Name, StringComparer.Ordinal);
        foreach (var method in methods)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!RuleUtils.IsMethodApplicableForStandard(method, type) || RuleUtils.IsPreCheck(method) != preChecks) continue;
            try { method.Invoke(rules, null); }
            catch (TargetInvocationException exception)
            {
                var cause = exception.InnerException ?? exception;
                ruleErrors.Add(cause);
                System.Diagnostics.Trace.TraceError("Exception invoking Define check {0}: {1}", method.Name, cause);
            }
            catch (MemberAccessException exception)
            {
                ruleErrors.Add(exception);
                System.Diagnostics.Trace.TraceError("Exception invoking Define check {0}: {1}", method.Name, exception);
            }
        }
    }
}
