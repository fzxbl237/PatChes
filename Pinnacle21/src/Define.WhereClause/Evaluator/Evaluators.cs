using Pinnacle21.Define.Models;
using Pinnacle21.Define.Parser;

namespace Pinnacle21.Define.Evaluator;

public sealed class RangeCheckParseException : Exception
{
    public RangeCheckParseException(string message) : base(message) { }
    public RangeCheckParseException(string message, Exception cause) : base(message, cause) { }
}

public sealed class WhereClauseEvaluatorOptions
{
    public bool NullChecksAllowed { get; private set; }
    public bool ComplexNamesAllowed { get; private set; }
    public WhereClauseEvaluatorOptions SetNullChecksAllowed(bool allow) { NullChecksAllowed = allow; return this; }
    public WhereClauseEvaluatorOptions SetComplexNamesAllowed(bool allow) { ComplexNamesAllowed = allow; return this; }
}

public class WhereClauseEvaluator
{
    public EvaluatedWhereClause Parse(string? whereClauseText) => Parse(whereClauseText, null);

    public EvaluatedWhereClause Parse(string? whereClauseText, WhereClauseEvaluatorOptions? options)
    {
        options ??= new WhereClauseEvaluatorOptions();
        try
        {
            var checks = ParseImpl(whereClauseText, options);
            return new EvaluatedWhereClause(checks, checks.Count > 0);
        }
        catch (Exception ex) when (ex is RangeCheckParseException or SyntaxException)
        {
            return new EvaluatedWhereClause([], false);
        }
    }

    private static List<EvaluatedRangeCheck> ParseImpl(string? whereClause, WhereClauseEvaluatorOptions options)
    {
        var parser = new WhereClauseParser(WhereClauseParserOptions.CreateBuilder()
            .SetBracketsAllowed(false)
            .SetWhereAllowed(false)
            .SetOrAllowed(false)
            .SetOperatorSymbolsAllowed(false)
            .SetConjunctionSymbolsAllowed(false)
            .SetNullChecksAllowed(options.NullChecksAllowed)
            .SetComplexNamesAllowed(options.ComplexNamesAllowed)
            .Build());
        var rangeChecks = new List<EvaluatedRangeCheck>();
        foreach (var conjunction in parser.Parse(whereClause).Conjunctions)
        {
            foreach (var comparison in conjunction.Comparisons)
                rangeChecks.Add(GetEvaluatedRangeCheck(comparison));
        }
        return rangeChecks;
    }

    public static EvaluatedWhereClause GetEvaluatedWhereClause(IEnumerable<IComparison> comparisons) =>
        new(comparisons.Select(GetEvaluatedRangeCheck).ToList(), true);

    public static EvaluatedRangeCheck GetEvaluatedRangeCheck(IComparison comparison) =>
        new(comparison.Identifier, comparison.Comparator.GetLiteral(), comparison.Values.Select(JavaText.Trim).ToList());
}
