using System.Globalization;

namespace Pinnacle21.Define.Parser;

public sealed class SyntaxException : Exception
{
    internal SyntaxException(string message, Position? position) : base(message)
    {
        Expression = position?.FullExpression;
        Position = position?.Offset ?? 0;
    }

    public string? Expression { get; }
    public int Position { get; }
}

internal sealed class Position
{
    public Position(string expression, int position)
    {
        FullExpression = expression;
        Offset = position;
    }

    public string FullExpression { get; }
    public int Offset { get; }
    public string Value => FullExpression[Offset..];
    public bool IsEmpty => Offset == FullExpression.Length;
    public Position TrimStart()
    {
        var index = Offset;
        while (index < FullExpression.Length && JavaText.IsWhitespace(FullExpression[index])) index++;
        return new Position(FullExpression, index);
    }
    public Position At(int length) => new(FullExpression, Offset + length);
    public bool StartsWith(string value) => Value.StartsWith(value, StringComparison.Ordinal);
}

public static class LiteralEnum
{
    public static string? GetLiteral(Comparator? value) => value?.GetLiteral();
}

public enum Comparator
{
    EqualTo,
    NotEqualTo,
    LessThan,
    LessThanEqualTo,
    GreaterThan,
    GreaterThanEqualTo,
    In,
    NotIn,
    IsNull,
    IsNotNull
}

public static class ComparatorLiteral
{
    public static string GetLiteral(this Comparator comparator) => comparator switch
    {
        Comparator.EqualTo => "EQ",
        Comparator.NotEqualTo => "NE",
        Comparator.LessThan => "LT",
        Comparator.LessThanEqualTo => "LE",
        Comparator.GreaterThan => "GT",
        Comparator.GreaterThanEqualTo => "GE",
        Comparator.In => "IN",
        Comparator.NotIn => "NOTIN",
        Comparator.IsNull => "IS NULL",
        Comparator.IsNotNull => "IS NOT NULL",
        _ => throw new ArgumentOutOfRangeException(nameof(comparator))
    };

    public static bool IsMultiValueCheck(this Comparator comparator) =>
        comparator is Comparator.In or Comparator.NotIn;

    public static bool IsNullCheck(this Comparator comparator) =>
        comparator is Comparator.IsNull or Comparator.IsNotNull;

    public static Comparator? Parse(string? literal)
    {
        if (literal is null) return null;
        // Java Comparator.parse switches on String.toUpperCase(), not Strings.CI.
        return literal.ToUpper(CultureInfo.CurrentCulture) switch
        {
            "EQ" => Comparator.EqualTo,
            "NE" => Comparator.NotEqualTo,
            "LT" => Comparator.LessThan,
            "LE" => Comparator.LessThanEqualTo,
            "GT" => Comparator.GreaterThan,
            "GE" => Comparator.GreaterThanEqualTo,
            "IN" => Comparator.In,
            "NOTIN" => Comparator.NotIn,
            "IS NULL" => Comparator.IsNull,
            "IS NOT NULL" => Comparator.IsNotNull,
            _ => null
        };
    }
}

public sealed class WhereClauseParserOptions
{
    private WhereClauseParserOptions(Builder builder)
    {
        WhereAllowed = builder.AllowWhere;
        OrAllowed = builder.AllowOr;
        OperatorSymbolsAllowed = builder.AllowOperatorSymbols;
        ConjunctionSymbolsAllowed = builder.AllowConjunctionSymbols;
        BracketsAllowed = builder.AllowBrackets;
        NullChecksAllowed = builder.AllowNullChecks;
        ComplexNamesAllowed = builder.AllowComplexNames;
    }

    public bool WhereAllowed { get; }
    public bool OrAllowed { get; }
    public bool OperatorSymbolsAllowed { get; }
    public bool ConjunctionSymbolsAllowed { get; }
    public bool BracketsAllowed { get; }
    public bool NullChecksAllowed { get; }
    public bool ComplexNamesAllowed { get; }
    public static Builder CreateBuilder() => new();

    public sealed class Builder
    {
        internal bool AllowWhere = true;
        internal bool AllowOr = true;
        internal bool AllowOperatorSymbols = true;
        internal bool AllowConjunctionSymbols = true;
        internal bool AllowBrackets = true;
        internal bool AllowNullChecks;
        internal bool AllowComplexNames;

        internal Builder() { }
        public Builder SetWhereAllowed(bool allow) { AllowWhere = allow; return this; }
        public Builder SetOrAllowed(bool allow) { AllowOr = allow; return this; }
        public Builder SetOperatorSymbolsAllowed(bool allow) { AllowOperatorSymbols = allow; return this; }
        public Builder SetConjunctionSymbolsAllowed(bool allow) { AllowConjunctionSymbols = allow; return this; }
        public Builder SetBracketsAllowed(bool allow) { AllowBrackets = allow; return this; }
        public Builder SetNullChecksAllowed(bool allow) { AllowNullChecks = allow; return this; }
        public Builder SetComplexNamesAllowed(bool allow) { AllowComplexNames = allow; return this; }
        public WhereClauseParserOptions Build() => new(this);
    }
}

public sealed class AnalysisCriteriaParserOptions
{
    private AnalysisCriteriaParserOptions(Builder builder) => AllowOperatorSymbols = builder.AllowOperatorSymbols;
    public bool AllowOperatorSymbols { get; }
    public static Builder CreateBuilder() => new();

    public sealed class Builder
    {
        internal bool AllowOperatorSymbols = true;
        internal Builder() { }
        public Builder SetAllowOperatorSymbols(bool allow) { AllowOperatorSymbols = allow; return this; }
        public AnalysisCriteriaParserOptions Build() => new(this);
    }
}
