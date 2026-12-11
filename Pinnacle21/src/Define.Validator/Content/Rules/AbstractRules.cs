using Pinnacle21.Define.Validator.Report;

namespace Pinnacle21.Define.Validator.Content.Rules;

public abstract class AbstractRules(MessageTransformer transformer)
{
    protected readonly MessageTransformer Transformer = transformer;
    protected static Dictionary<string, string?> MapOf(params string?[] values) => RuleUtils.MapOf(values);
}
