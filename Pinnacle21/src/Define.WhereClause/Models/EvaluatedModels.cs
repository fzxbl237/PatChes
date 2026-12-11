using System.Text;
using Pinnacle21.Define.Evaluator;

namespace Pinnacle21.Define.Models;

public sealed class EvaluatedWhereClause(IReadOnlyList<EvaluatedRangeCheck>? rangeChecks, bool isValid)
{
    public IReadOnlyList<EvaluatedRangeCheck>? RangeChecks { get; } = rangeChecks;
    public bool IsValid { get; } = isValid;
}

public sealed class EvaluatedRangeCheck
{
    public EvaluatedRangeCheck(string? variable, string? comparator, IReadOnlyList<string?>? values)
    {
        Variable = variable;
        Comparator = comparator;
        Values = values;
    }

    public string? Variable { get; }
    public string? Comparator { get; }
    public IReadOnlyList<string?>? Values { get; }

    public static IReadOnlyList<string?> TryParseValue(string? comparator, string? value, bool throwOnError)
    {
        if (JavaText.IsBlank(value)) return ThrowOrReturn(value, throwOnError);
        if (IsMultiValueComparator(comparator)) return TrySplitParseValue(value, throwOnError);
        if (IsWrappedInParentheses(value!))
        {
            if (throwOnError) throw new RangeCheckParseException($"Multiple values provided for comparator '{comparator}'");
            return [value!];
        }
        var cleaned = JavaText.TrimToNull(value);
        if (cleaned is not null && IsQuotedValue(cleaned)) cleaned = JavaText.TrimToNull(StripQuotes(cleaned));
        return cleaned is null ? ThrowOrReturn(value, throwOnError) : CreateSingletonList(cleaned);
    }

    public static IReadOnlyList<string?> TrySplitParseValue(string? value, bool throwOnError)
    {
        var cleaned = JavaText.TrimToNull(value);
        if (cleaned is not null && IsWrappedInParentheses(cleaned))
            cleaned = JavaText.TrimToNull(RemoveOnce(RemoveOnce(cleaned, "(", fromStart: true), ")", fromStart: false));
        if (cleaned is null) return ThrowOrReturn(value, throwOnError);
        try
        {
            var raw = OpenCsvLine.ReadNext(cleaned);
            if (raw is null) return ThrowOrReturn(value, throwOnError);
            return raw.Select(JavaText.TrimToNull).Where(item => item is not null).Cast<string>().ToList();
        }
        catch (IOException)
        {
            return ThrowOrReturn(value, throwOnError);
        }
    }

    public static bool IsQuotedValue(string value) =>
        value.Length > 1 && value.StartsWith('"') && value.EndsWith('"');

    [return: System.Diagnostics.CodeAnalysis.NotNullIfNotNull(nameof(value))]
    public static string? StripQuotes(string? value)
    {
        if (value is null) return null;
        if (value.StartsWith('"')) value = value[1..];
        if (value.EndsWith('"')) value = value[..^1];
        return value;
    }

    public static bool IsWrappedInParentheses(string? value) =>
        value is not null && value.StartsWith('(') && value.EndsWith(')');

    public static bool IsMultiValueComparator(string? comparator) =>
        JavaText.EqualsAnyIgnoreCase(comparator, "IN", "NOTIN");

    public static List<string?> CreateSingletonList(string? value) => [value];

    private static IReadOnlyList<string?> ThrowOrReturn(string? value, bool throwOnError) =>
        throwOnError ? throw new Evaluator.RangeCheckParseException("Couldn't parse check value: " + (value ?? "null")) : Array.AsReadOnly(new[] { value });

    private static string RemoveOnce(string value, string token, bool fromStart)
    {
        if (fromStart && value.StartsWith(token, StringComparison.Ordinal)) return value[token.Length..];
        if (!fromStart && value.EndsWith(token, StringComparison.Ordinal)) return value[..^token.Length];
        return value;
    }

    public sealed class Builder
    {
        private string? variable;
        private string? comparator;
        private IReadOnlyList<string?>? values;
        public void SetVariable(string? variable) => this.variable = variable;
        public void SetComparator(string? comparator) => this.comparator = comparator;
        public void SetValues(string? value) => values = TrySplitParseValue(value, true);
        public void SetValues(IReadOnlyList<string?>? value) => values = value;
        public EvaluatedRangeCheck Build() => new(variable, comparator, values);
    }
}

internal static class OpenCsvLine
{
    public static string[]? ReadNext(string value)
    {
        using var reader = new StringReader(value);
        var tokens = new List<string>();
        string? pending = null;
        var inField = false;
        do
        {
            var line = reader.ReadLine();
            if (line is null) return tokens.Count == 0 ? null : tokens.ToArray();
            ParseLine(line, tokens, ref pending, ref inField);
        } while (pending is not null);
        return tokens.ToArray();
    }

    private static void ParseLine(string line, List<string> tokens, ref string? pending, ref bool inField)
    {
        const char separator = ',';
        const char quote = '"';
        const char escape = '\\';
        var sb = new StringBuilder();
        var inQuotes = pending is not null;
        if (pending is not null)
        {
            sb.Append(pending);
            pending = null;
        }
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (c == escape)
            {
                if ((inQuotes || inField) && i + 1 < line.Length && (line[i + 1] == quote || line[i + 1] == escape))
                {
                    sb.Append(line[i + 1]);
                    i++;
                }
            }
            else if (c == quote)
            {
                if ((inQuotes || inField) && i + 1 < line.Length && line[i + 1] == quote)
                {
                    sb.Append(line[i + 1]);
                    i++;
                }
                else
                {
                    if (i > 2 && line[i - 1] != separator && i + 1 < line.Length && line[i + 1] != separator)
                    {
                        if (sb.Length > 0 && IsAllWhitespace(sb)) sb.Clear();
                        else sb.Append(c);
                    }
                    inQuotes = !inQuotes;
                }
                inField = !inField;
            }
            else if (c == separator && !inQuotes)
            {
                tokens.Add(sb.ToString());
                sb.Clear();
                inField = false;
            }
            else
            {
                sb.Append(c);
                inField = true;
            }
        }
        if (inQuotes) pending = sb.Append('\n').ToString();
        else tokens.Add(sb.ToString());
    }

    private static bool IsAllWhitespace(StringBuilder value)
    {
        for (var i = 0; i < value.Length; i++)
            if (!JavaText.IsWhitespace(value[i])) return false;
        return true;
    }
}
