using System.Text;
using System.Text.RegularExpressions;

namespace Pinnacle21.Define.Parser;

public sealed class WhereClauseParser
{
    private const string Ws = @"[ \t\n\u000B\f\r]";
    private const string NonWs = @"[^ \t\n\u000B\f\r]";
    private const string Quoted = """(?:"(?:""|[^"])*"|'(?:''|[^'])*')""";
    private static readonly string Boundary = JavaText.WordBoundary;
    private static readonly Regex WherePattern = Start(JavaText.AsciiIgnoreCase("WHERE") + Boundary);
    private static readonly Regex AndPattern = Start(JavaText.AsciiIgnoreCase("AND") + Boundary);
    private static readonly Regex AndSymbolPattern = Start("&{1,2}");
    private static readonly Regex OrPattern = Start(JavaText.AsciiIgnoreCase("OR") + Boundary);
    private static readonly Regex OrSymbolPattern = Start(@"\|{1,2}");
    private static readonly Regex EqPattern = Start(JavaText.AsciiIgnoreCase("EQ") + Boundary);
    private static readonly Regex NePattern = Start(JavaText.AsciiIgnoreCase("NE") + Boundary);
    private static readonly Regex LtPattern = Start(JavaText.AsciiIgnoreCase("LT") + Boundary);
    private static readonly Regex LePattern = Start(JavaText.AsciiIgnoreCase("LE") + Boundary);
    private static readonly Regex GtPattern = Start(JavaText.AsciiIgnoreCase("GT") + Boundary);
    private static readonly Regex GePattern = Start(JavaText.AsciiIgnoreCase("GE") + Boundary);
    private static readonly Regex EqSymbolPattern = Start("=");
    private static readonly Regex NeSymbolPattern = Start("!=");
    private static readonly Regex LeSymbolPattern = Start("<=");
    private static readonly Regex LtSymbolPattern = Start("<");
    private static readonly Regex GeSymbolPattern = Start(">=");
    private static readonly Regex GtSymbolPattern = Start(">");
    private static readonly Regex InPattern = Start(JavaText.AsciiIgnoreCase("IN") + Boundary);
    private static readonly Regex NotInPattern = Start(JavaText.AsciiIgnoreCase("NOT") + Ws + "*" + JavaText.AsciiIgnoreCase("IN") + Boundary);
    private static readonly Regex IsNullPattern = Start(JavaText.AsciiIgnoreCase("IS") + Ws + "*" + JavaText.AsciiIgnoreCase("NULL") + Boundary);
    private static readonly Regex IsNotNullPattern = Start(JavaText.AsciiIgnoreCase("IS") + Ws + "*" + JavaText.AsciiIgnoreCase("NOT") + Ws + "*" + JavaText.AsciiIgnoreCase("NULL") + Boundary);
    private static readonly Regex LeftParenPattern = Start(@"\(");
    private static readonly Regex RightParenPattern = Start(@"\)");
    private static readonly Regex LeftBracketPattern = Start(@"\[");
    private static readonly Regex RightBracketPattern = Start(@"\]");
    private static readonly Regex CommaPattern = Start(",");
    private static readonly Regex ParenthesisValuePattern = Start($"(?:{Quoted}|[^ \t\n\u000B\f\r(),]+)");
    private static readonly Regex BracketValuePattern = Start($"(?:{Quoted}|[^ \t\n\u000B\f\r\\[\\],]+)");
    private static readonly Regex UnwrappedValuePattern = Start($"(?:{Quoted}|{NonWs}+)");
    private static readonly Regex UnwrappedValueListPattern = Start($"(?:{Quoted}|[^ \t\n\u000B\f\r,]+)");
    private static readonly Regex WhitespacePattern = Start(Ws + "+");

    private readonly WhereClauseParserOptions options;
    private readonly TokenDefinition identifierDefinition;
    private readonly List<TokenDefinition> definitions;

    public WhereClauseParser() : this(null) { }

    public WhereClauseParser(WhereClauseParserOptions? options)
    {
        this.options = options ?? WhereClauseParserOptions.CreateBuilder().Build();
        identifierDefinition = new TokenDefinition(TokenType.Identifier, UnwrappedValuePattern);
        definitions = GetTokenDefinitions(this.options, identifierDefinition);
    }

    public IOrConjunction Parse(string? expression) => ParseStart(expression);
    public IOrConjunction? TryParse(string? expression)
    {
        try { return ParseStart(expression); }
        catch (SyntaxException) { return null; }
    }

    internal ConjunctionResult ParseConjunction(Position expression, bool isAnalysisCriteria)
    {
        var comparisons = new List<IComparison>();
        while (!expression.IsEmpty)
        {
            var result = ParseComparison(expression, isAnalysisCriteria);
            comparisons.Add(result.Comparison);
            expression = result.SubExpression;
            var subResult = GetNextToken(expression);
            var subToken = subResult.Token;
            var andExpression = subResult.SubExpression;
            if (subToken is null) continue;
            if (subToken.Type == TokenType.And)
            {
                if (andExpression.IsEmpty) throw new SyntaxException("Syntax error: Encountered end of string after 'AND'.", andExpression);
                expression = andExpression;
                continue;
            }
            if ((options.OrAllowed && subToken.Type == TokenType.Or) || isAnalysisCriteria) break;
            throw new SyntaxException("Syntax error: Expected 'AND' or 'OR'.", andExpression);
        }
        return new ConjunctionResult(DefaultAndConjunction.CreateBuilder(comparisons).Build(), expression);
    }

    private IOrConjunction ParseStart(string? expression)
    {
        var position = new Position(JavaText.DefaultString(expression), 0);
        return ParseStart(position);
    }

    private DefaultOrConjunction ParseStart(Position expression)
    {
        var result = GetNextToken(expression);
        var token = result.Token ?? throw new SyntaxException("Syntax error: The where clause was empty.", expression);
        if (options.WhereAllowed && token.Type == TokenType.Where)
        {
            if (string.IsNullOrEmpty(result.SubExpression.Value))
                throw new SyntaxException("Syntax error: Encountered end of string after 'WHERE'.", expression);
            expression = result.SubExpression;
        }
        return DefaultOrConjunction.CreateBuilder(ParseConjunctions(expression)).Build();
    }

    private IReadOnlyCollection<IAndConjunction> ParseConjunctions(Position expression)
    {
        var conjunctions = new List<IAndConjunction>();
        while (!expression.IsEmpty)
        {
            var result = ParseConjunction(expression, false);
            conjunctions.Add(result.Conjunction);
            expression = result.SubExpression;
            if (options.OrAllowed)
            {
                if (!expression.IsEmpty)
                {
                    var subResult = GetNextToken(expression);
                    if (subResult.Token is { } subToken && subToken.Type != TokenType.Or)
                        throw new SyntaxException("Syntax error: Expected 'OR'.", subResult.SubExpression);
                    expression = subResult.SubExpression;
                    if (expression.IsEmpty) throw new SyntaxException("Syntax error: Encountered end of string after 'OR'.", expression);
                }
            }
            else if (!expression.IsEmpty)
            {
                var subResult = GetNextToken(expression);
                if (subResult.Token is not null)
                    throw new SyntaxException("Syntax error: Encountered unexpected token.", subResult.SubExpression);
            }
        }
        return conjunctions;
    }

    private ComparisonResult ParseComparison(Position expression, bool isAnalysisCriteria)
    {
        var idResult = GetIdentifierToken(expression);
        var identifier = idResult.Token!.Value;
        expression = idResult.SubExpression;
        var opResult = GetNextToken(expression);
        var op = opResult.Token ?? throw new SyntaxException("Syntax error: Encountered end of string when searching for the comparison operator.", expression);
        var comparator = GetComparator(op, opResult.SubExpression);
        Position subExpression;
        IReadOnlyList<string> values;
        if (!comparator.IsNullCheck())
        {
            var isValueList = comparator is Comparator.In or Comparator.NotIn;
            var valuesResult = ParseValues(opResult.SubExpression, isValueList, isAnalysisCriteria);
            subExpression = valuesResult.SubExpression;
            values = valuesResult.Values;
        }
        else
        {
            subExpression = opResult.SubExpression;
            values = [];
        }
        var cleaned = TrimQuotes(identifier, subExpression);
        return new ComparisonResult(DefaultComparison.CreateBuilder(cleaned, comparator, values).Build(), subExpression);
    }

    private TokenResult GetIdentifierToken(Position expression) =>
        options.ComplexNamesAllowed ? GetComplexIdentifierToken(expression) : GetSimpleIdentifierToken(expression);

    private TokenResult GetComplexIdentifierToken(Position expression)
    {
        var start = GetNextToken(expression);
        if (start.Token is null) throw new SyntaxException("Syntax error: Encountered end of string when searching for an identifier.", expression);
        var current = start;
        var done = false;
        while (!done)
        {
            var next = GetNextToken(current.SubExpression);
            if (next.Token is null || IsComparator(next.Token.Type)) done = true;
            else current = next;
        }
        var identifier = ReferenceEquals(start, current)
            ? start.Token.Value
            : expression.FullExpression[expression.Offset..current.SubExpression.Offset];
        identifier = JavaText.Trim(identifier);
        return new TokenResult(new Token(TokenType.Identifier, identifier), current.SubExpression);
    }

    private TokenResult GetSimpleIdentifierToken(Position expression)
    {
        var idResult = GetNextToken(expression);
        if (idResult.Token is null) throw new SyntaxException("Syntax error: Encountered end of string when searching for an identifier.", expression);
        if (idResult.Token.Type == TokenType.Identifier) return idResult;
        expression = expression.TrimStart();
        return GetTokenResult(identifierDefinition, expression)
            ?? throw new SyntaxException("Syntax error: Expected an identifier.", expression);
    }

    private static Comparator GetComparator(Token op, Position expression) => op.Type switch
    {
        TokenType.EqualTo => Comparator.EqualTo,
        TokenType.NotEqualTo => Comparator.NotEqualTo,
        TokenType.LessThan => Comparator.LessThan,
        TokenType.LessThanEqualTo => Comparator.LessThanEqualTo,
        TokenType.GreaterThan => Comparator.GreaterThan,
        TokenType.GreaterThanEqualTo => Comparator.GreaterThanEqualTo,
        TokenType.In => Comparator.In,
        TokenType.NotIn => Comparator.NotIn,
        TokenType.IsNull => Comparator.IsNull,
        TokenType.IsNotNull => Comparator.IsNotNull,
        _ => throw new SyntaxException("Syntax error: Encountered unknown comparison operator.", expression)
    };

    private ValuesResult ParseValues(Position expression, bool isValueList, bool isAnalysisCriteria)
    {
        if (expression.IsEmpty)
            throw new SyntaxException(isValueList
                ? "Syntax error: Encountered end of string when searching for comparison value list."
                : "Syntax error: Encountered end of string when searching for comparison value.", expression);
        if (isValueList && expression.StartsWith("("))
            return GetValueListResult(expression.At(1), TokenType.RightParenthesis);
        if (isValueList && options.BracketsAllowed && expression.StartsWith("["))
            return GetValueListResult(expression.At(1), TokenType.RightBracket);
        if (isValueList)
        {
            var listed = ParseValueList(expression, null);
            CheckValueListLength(listed.Values, true, listed.SubExpression);
            return listed;
        }
        var result = ParseValue(expression, isAnalysisCriteria);
        return new ValuesResult([result.Value], result.SubExpression);
    }

    private ValuesResult GetValueListResult(Position expression, TokenType closing)
    {
        expression = expression.TrimStart();
        var result = ParseValueList(expression, closing);
        CheckValueListLength(result.Values, true, expression);
        return result;
    }

    private ValuesResult ParseValueList(Position expression, TokenType? closing)
    {
        if (expression.IsEmpty)
            throw new SyntaxException("Syntax error: Encountered end of string while searching for the next value or closing parenthesis.", expression);
        var values = new List<string>();
        var parentheses = 0;
        var done = false;
        while (!done && !expression.IsEmpty)
        {
            var valueResult = GetValue(expression, closing, parentheses, true, false);
            if (valueResult.Token is not null) values.Add(valueResult.Token.Value);
            expression = valueResult.SubExpression;
            parentheses = valueResult.ParenthesesCount;
            var nextResult = GetNextToken(expression);
            var nextToken = nextResult.Token;
            if (nextToken is null)
            {
                if (closing is null) { expression = nextResult.SubExpression; continue; }
                throw new SyntaxException("Syntax error: Encountered end of string while searching for the next value or closing parenthesis.", expression);
            }
            if (nextToken.Type == TokenType.Comma) { expression = nextResult.SubExpression; continue; }
            if (nextToken.Type == closing) { expression = nextResult.SubExpression; done = true; continue; }
            if (closing is null) { done = true; continue; }
            throw new SyntaxException("Syntax error: Expected a comma or a closing parenthesis.", nextResult.SubExpression);
        }
        return new ValuesResult(values, expression);
    }

    private static void CheckValueListLength(IReadOnlyCollection<string> values, bool isValueList, Position expression)
    {
        if (values.Count == 0) throw new SyntaxException("Syntax error: Encountered an empty value list.", expression);
        if (!isValueList && values.Count > 1)
            throw new SyntaxException("Syntax error: Encountered multiple values for a comparison other than IN or NOTIN.", expression);
    }

    private ValueResult ParseValue(Position expression, bool isAnalysisCriteria)
    {
        var result = GetValue(expression, null, 0, false, isAnalysisCriteria);
        return result.Token is null
            ? throw new SyntaxException("Syntax error: Encountered end of string while searching for a value.", expression)
            : new ValueResult(result.Token.Value, result.SubExpression);
    }

    private TokenResult GetValue(Position expression, TokenType? closing, int parenthesesCount, bool isValueList, bool isAnalysisCriteria)
    {
        if (expression.IsEmpty) return new TokenResult(null, expression, parenthesesCount);
        var valueBuilder = new StringBuilder();
        var open = Opening(closing);
        var close = Closing(closing);
        var valuePattern = ValuePattern(closing, isValueList, isAnalysisCriteria);
        while (!expression.IsEmpty)
        {
            var found = false;
            var matcher = valuePattern.Match(expression.Value);
            if (matcher.Success)
            {
                var text = matcher.Value;
                if (closing is null && IsJunction(text)) break;
                valueBuilder.Append(text);
                expression = expression.At(text.Length);
                found = true;
            }
            var whitespace = WhitespacePattern.Match(expression.Value);
            if (whitespace.Success)
            {
                valueBuilder.Append(whitespace.Value);
                expression = expression.At(whitespace.Length);
            }
            if (isAnalysisCriteria && expression.StartsWith("]")) break;
            if (expression.StartsWith(","))
            {
                if (isValueList) break;
                valueBuilder.Append(',');
                expression = expression.At(1);
            }
            else if (closing is not null && open.Length > 0 && expression.StartsWith(open))
            {
                parenthesesCount++;
                valueBuilder.Append(open);
                expression = expression.At(1);
            }
            else if (closing is not null && close.Length > 0 && expression.StartsWith(close))
            {
                if (parenthesesCount == 0) break;
                parenthesesCount--;
                valueBuilder.Append(close);
                expression = expression.At(1);
            }
            else if (!found)
            {
                throw new SyntaxException("Syntax error: Failed to find a value.", expression);
            }
            whitespace = WhitespacePattern.Match(expression.Value);
            if (whitespace.Success)
            {
                valueBuilder.Append(whitespace.Value);
                expression = expression.At(whitespace.Length);
            }
        }
        if (valueBuilder.Length == 0) return new TokenResult(null, expression, parenthesesCount);
        var value = TrimQuotes(JavaText.StripEnd(valueBuilder.ToString()), expression);
        return new TokenResult(new Token(TokenType.Value, value), expression, parenthesesCount);
    }

    private bool IsJunction(string value)
    {
        if (value.Equals("AND", StringComparison.OrdinalIgnoreCase)) return true;
        if (options.ConjunctionSymbolsAllowed && JavaText.EqualsAny(value, "&", "&&")) return true;
        if (!options.OrAllowed) return false;
        if (value.Equals("OR", StringComparison.OrdinalIgnoreCase)) return true;
        return options.ConjunctionSymbolsAllowed && JavaText.EqualsAny(value, "|", "||");
    }

    private static string Opening(TokenType? closing) => closing switch
    {
        TokenType.RightParenthesis => "(",
        TokenType.RightBracket => "[",
        _ => ""
    };

    private static string Closing(TokenType? closing) => closing switch
    {
        TokenType.RightParenthesis => ")",
        TokenType.RightBracket => "]",
        _ => ""
    };

    private static Regex ValuePattern(TokenType? closing, bool isValueList, bool isAnalysisCriteria)
    {
        if (isAnalysisCriteria) return BracketValuePattern;
        if (closing is null) return isValueList ? UnwrappedValueListPattern : UnwrappedValuePattern;
        return closing switch
        {
            TokenType.RightParenthesis => ParenthesisValuePattern,
            TokenType.RightBracket => BracketValuePattern,
            _ => UnwrappedValuePattern
        };
    }

    private static string TrimQuotes(string value, Position expression)
    {
        if (value.StartsWith('"')) return TrimQuotes(value, '"', expression);
        if (value.StartsWith('\'')) return TrimQuotes(value, '\'', expression);
        return value;
    }

    private static string TrimQuotes(string value, char quote, Position expression)
    {
        var standalone = false;
        var quoteCount = 0;
        for (var index = 0; index < value.Length; index++)
        {
            if (value[index] != quote) continue;
            quoteCount++;
            if (index > 0 && index + 1 < value.Length)
            {
                if (value[index + 1] == quote) { quoteCount++; index++; }
                else standalone = true;
            }
        }
        if ((quoteCount & 1) == 1) throw new SyntaxException("Syntax error: Unmatched quote for value.", expression);
        if (value[^1] != quote || standalone) return value;
        return value[1..^1].Replace("\"\"", "\"", StringComparison.Ordinal);
    }

    private TokenResult GetNextToken(Position expression)
    {
        expression = expression.TrimStart();
        if (expression.IsEmpty) return new TokenResult(null, expression);
        foreach (var definition in definitions)
        {
            var result = GetTokenResult(definition, expression);
            if (result is not null) return result;
        }
        return new TokenResult(null, expression);
    }

    private static TokenResult? GetTokenResult(TokenDefinition definition, Position expression)
    {
        var matcher = definition.Pattern.Match(expression.Value);
        if (!matcher.Success) return null;
        return new TokenResult(new Token(definition.Type, matcher.Value), expression.At(matcher.Length).TrimStart());
    }

    private static List<TokenDefinition> GetTokenDefinitions(WhereClauseParserOptions options, TokenDefinition identifier)
    {
        var definitions = new List<TokenDefinition>();
        if (options.WhereAllowed) definitions.Add(new(TokenType.Where, WherePattern));
        definitions.Add(new(TokenType.And, AndPattern));
        if (options.ConjunctionSymbolsAllowed) definitions.Add(new(TokenType.And, AndSymbolPattern));
        if (options.OrAllowed)
        {
            definitions.Add(new(TokenType.Or, OrPattern));
            if (options.ConjunctionSymbolsAllowed) definitions.Add(new(TokenType.Or, OrSymbolPattern));
        }
        definitions.Add(new(TokenType.EqualTo, EqPattern));
        definitions.Add(new(TokenType.NotEqualTo, NePattern));
        definitions.Add(new(TokenType.LessThanEqualTo, LePattern));
        definitions.Add(new(TokenType.LessThan, LtPattern));
        definitions.Add(new(TokenType.GreaterThanEqualTo, GePattern));
        definitions.Add(new(TokenType.GreaterThan, GtPattern));
        if (options.OperatorSymbolsAllowed)
        {
            definitions.Add(new(TokenType.EqualTo, EqSymbolPattern));
            definitions.Add(new(TokenType.NotEqualTo, NeSymbolPattern));
            definitions.Add(new(TokenType.LessThanEqualTo, LeSymbolPattern));
            definitions.Add(new(TokenType.LessThan, LtSymbolPattern));
            definitions.Add(new(TokenType.GreaterThanEqualTo, GeSymbolPattern));
            definitions.Add(new(TokenType.GreaterThan, GtSymbolPattern));
        }
        definitions.Add(new(TokenType.In, InPattern));
        definitions.Add(new(TokenType.NotIn, NotInPattern));
        if (options.NullChecksAllowed)
        {
            definitions.Add(new(TokenType.IsNull, IsNullPattern));
            definitions.Add(new(TokenType.IsNotNull, IsNotNullPattern));
        }
        definitions.Add(new(TokenType.LeftParenthesis, LeftParenPattern));
        definitions.Add(new(TokenType.RightParenthesis, RightParenPattern));
        definitions.Add(new(TokenType.LeftBracket, LeftBracketPattern));
        definitions.Add(new(TokenType.RightBracket, RightBracketPattern));
        definitions.Add(new(TokenType.Comma, CommaPattern));
        definitions.Add(identifier);
        return definitions;
    }

    private static Regex Start(string body) =>
        new("^" + body, RegexOptions.CultureInvariant | RegexOptions.Compiled, TimeSpan.FromSeconds(2));

    private enum TokenType
    {
        Where, And, Or, EqualTo, NotEqualTo, LessThan, LessThanEqualTo, GreaterThan, GreaterThanEqualTo,
        In, NotIn, IsNull, IsNotNull, LeftParenthesis, RightParenthesis, LeftBracket, RightBracket, Comma, Identifier, Value
    }

    private static bool IsComparator(TokenType type) => type is
        TokenType.EqualTo or TokenType.NotEqualTo or TokenType.LessThan or TokenType.LessThanEqualTo
        or TokenType.GreaterThan or TokenType.GreaterThanEqualTo or TokenType.In or TokenType.NotIn
        or TokenType.IsNull or TokenType.IsNotNull;

    private sealed record TokenDefinition(TokenType Type, Regex Pattern);
    private sealed record Token(TokenType Type, string Value);
    private sealed record TokenResult(Token? Token, Position SubExpression, int ParenthesesCount = 0);
    internal sealed record ConjunctionResult(IAndConjunction Conjunction, Position SubExpression);
    private sealed record ComparisonResult(IComparison Comparison, Position SubExpression);
    private sealed record ValuesResult(IReadOnlyList<string> Values, Position SubExpression);
    private sealed record ValueResult(string Value, Position SubExpression);
}
