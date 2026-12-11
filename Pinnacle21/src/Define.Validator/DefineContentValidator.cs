using Pinnacle21.Define.Models;
using Pinnacle21.Define.Validator.Content;
using Pinnacle21.Define.Validator.Report;
using Pinnacle21.Define.Validator.Resources;
using Pinnacle21.Validator.Api.Model;
using Rule = Pinnacle21.Define.Validator.Resources.Rule;

namespace Pinnacle21.Define.Validator;

public sealed class DefineContentValidator
{
    public IReadOnlyList<Diagnostic> Validate(Study study, IStandardLookup standardLookup, IReadOnlyDictionary<string, Rule> rules, IReadOnlyDictionary<string, string>? ruleOverrides = null)
    {
        var source = DefineStructureValidator.CreateSource("");
        using var reader = new NoopDefineLineReader();
        var transformer = new MessageTransformer(source, RuleSet.FromMap(rules), reader, ruleOverrides);
        new ContentValidator(standardLookup, transformer).ValidateStudy(study);
        return transformer.GetDiagnostics();
    }
}
