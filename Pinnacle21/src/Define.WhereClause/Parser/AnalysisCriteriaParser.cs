using System.Text.RegularExpressions;

namespace Pinnacle21.Define.Parser;

public sealed class AnalysisCriteriaParser
{
    private static readonly Regex IdentifierPattern = new(@"^[\w.]+", RegexOptions.CultureInvariant | RegexOptions.ECMAScript | RegexOptions.Compiled, TimeSpan.FromSeconds(2));
    private readonly WhereClauseParser whereParser;

    public AnalysisCriteriaParser() : this(null) { }
    public AnalysisCriteriaParser(AnalysisCriteriaParserOptions? options)
    {
        options ??= AnalysisCriteriaParserOptions.CreateBuilder().Build();
        var whereOptions = WhereClauseParserOptions.CreateBuilder()
            .SetOrAllowed(false)
            .SetWhereAllowed(false)
            .SetBracketsAllowed(false)
            .SetOperatorSymbolsAllowed(options.AllowOperatorSymbols)
            .SetNullChecksAllowed(false)
            .Build();
        whereParser = new WhereClauseParser(whereOptions);
    }

    public IReadOnlyCollection<IDatasetCriteria> Parse(string? expression) => Parse(new Position(JavaText.DefaultString(expression), 0));
    public IReadOnlyCollection<IDatasetCriteria> TryParse(string? expression)
    {
        if (JavaText.IsBlank(expression)) return [];
        try { return Parse(expression); }
        catch (SyntaxException) { return []; }
    }

    private IReadOnlyCollection<IDatasetCriteria> Parse(Position expression)
    {
        expression = expression.TrimStart();
        var criteria = new List<IDatasetCriteria>();
        while (!expression.IsEmpty)
        {
            var dataset = ParseDataset(expression);
            expression = dataset.SubExpression.TrimStart();
            if (!expression.StartsWith("[")) throw new SyntaxException("Syntax error: Expected opening [ for dataset criteria.", expression);
            expression = expression.At(1);
            var conjunction = whereParser.ParseConjunction(expression, true);
            expression = conjunction.SubExpression;
            if (!expression.StartsWith("]")) throw new SyntaxException("Syntax error: Expected closing ] for dataset criteria.", expression);
            expression = expression.At(1).TrimStart();
            criteria.Add(new DatasetCriteriaImpl(dataset.Name, conjunction.Conjunction.Comparisons));
        }
        return criteria;
    }

    private static DatasetResult ParseDataset(Position expression)
    {
        var matcher = IdentifierPattern.Match(expression.Value);
        if (!matcher.Success) throw new SyntaxException("Syntax error: Expected dataset name.", expression);
        return new DatasetResult(matcher.Value, expression.At(matcher.Length).TrimStart());
    }

    private sealed class DatasetCriteriaImpl(string dataset, IReadOnlyCollection<IComparison> criteria) : IDatasetCriteria
    {
        public string Dataset { get; } = dataset;
        public IReadOnlyCollection<IComparison> Comparisons { get; } = criteria;
        public override string ToString() => Dataset + "[" + string.Join(" AND ", Comparisons) + "]";
    }

    private sealed record DatasetResult(string Name, Position SubExpression);
}
