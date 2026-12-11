using System.Globalization;
using System.Text;
using Pinnacle21.Validator.Data;
using Pinnacle21.Validator.Temporal;

namespace Pinnacle21.Validator.Rules.Expressions;

public sealed class SyntaxException(string message) : Exception(message);
public sealed class EvaluationException(string message, Exception? inner = null) : Exception(message, inner);

public static class Functions
{
    private static readonly Dictionary<string, int> Arities = new(StringComparer.OrdinalIgnoreCase)
    {
        ["DATE"] = 1, ["TIME"] = 1, ["MAX"] = -1, ["DIV"] = 2, ["DY"] = 2,
        ["DIFF"] = 2, ["PCTDIFF"] = 2, ["DYADD"] = 2, ["EXISTS"] = 1,
        ["VALIDDATE"] = 2, ["VALIDDATEFORMAT"] = 2, ["LENGTH"] = 1,
        ["STARTSWITH"] = 2, ["CONTAINS"] = 2, ["VALIDISODATE"] = 1,
        ["TO_EPOCH_MILLIS"] = 2, ["ADD"] = 2, ["NOW"] = 0, ["NOW_UTC"] = 0
    };
    public static void ValidateArguments(string name, int count)
    {
        if (!Arities.TryGetValue(name, out var arity)) throw new SyntaxException($"Unknown function '{name}'.");
        if (arity >= 0 && count != arity || arity == -1 && count < 1) throw new SyntaxException($"Function {name} requires {(arity == -1 ? "at least 1" : arity)} arguments; {count} given.");
    }
    public static DataEntry Compute(string name, IReadOnlyList<DataEntry> args, IDataRecord record, DataEntryFactory factory)
    {
        ValidateArguments(name, args.Count);
        decimal Number(int i) => args[i].NumericValue ?? throw new EvaluationException($"Argument {i + 1} of {name} is not numeric.");
        DateOnly Date(int i)
        {
            var value = args[i].ToString();
            if (!args[i].IsDate || value.Length < 10 || !DateOnly.TryParseExact(value[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) throw new EvaluationException($"Argument {i + 1} of {name} is not a complete date.");
            return date;
        }
        DataEntry Boolean(bool value) => factory.Create(value ? 1 : 0);
        try
        {
            switch (name.ToUpperInvariant())
            {
                case "ADD": return factory.Create(Number(0) + Number(1));
                case "DIFF": return factory.Create(Number(0) - Number(1));
                case "DIV": return factory.Create(decimal.Round(Number(0) / Number(1), 8, MidpointRounding.AwayFromZero));
                case "PCTDIFF": return factory.Create(decimal.Round((Number(0) - Number(1)) / Number(1), 8, MidpointRounding.AwayFromZero) * 100);
                case "DATE": return factory.Create(decimal.Truncate(Number(0) / 86400));
                case "TIME": return factory.Create(Number(0) % 86400);
                case "MAX": return args.Aggregate((a, b) => a.CompareToAny(b) < 0 ? b : a);
                case "DY":
                    var days = Date(1).DayNumber - Date(0).DayNumber;
                    return factory.Create(days < 0 ? days : days + 1);
                case "DYADD": return factory.Create(Date(0).AddDays(decimal.ToInt32(Number(1))).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                case "EXISTS": return Boolean(!record.IsTransient(args[0].ToString()));
                case "STARTSWITH": return Boolean(args[0].HasValue && args[1].HasValue && args[0].ToString().StartsWith(args[1].ToString(), StringComparison.Ordinal));
                case "CONTAINS": return Boolean(args[0].HasValue && args[1].HasValue && args[0].ToString().Contains(args[1].ToString(), StringComparison.Ordinal));
                case "LENGTH":
                    var text = args[0].IsNumeric ? args[0].NumericValue!.Value.ToString("0.############################", CultureInfo.InvariantCulture).Replace(".", "", StringComparison.Ordinal) : args[0].ToString();
                    return factory.Create(text.Length);
                case "VALIDISODATE":
                    var temporal = args[0].TemporalValue;
                    if (temporal is null && args[0].DataType == DataType.Integer && args[0].NumericValue is decimal number)
                    {
                        if (number is >= 0 and < 24) return Boolean(true);
                        if (number is > 0 and < 10000) return Boolean(true);
                    }
                    return Boolean(temporal is not null && (temporal.IsDateProvided ? temporal.ToDateTimeOffset(true, true) is not null : temporal.ToTimeOnly(true, true) is not null));
                case "VALIDDATE": case "VALIDDATEFORMAT":
                    return Boolean(DateTimeFormatterParser.ParseDate(args[0].ToString(), args[1].ToString()) is not null);
                case "TO_EPOCH_MILLIS":
                    return factory.Create(DateTimeFormatterParser.ParseDate(args[0].ToString(), args[1].ToString())?.ToUnixTimeMilliseconds());
                case "NOW": case "NOW_UTC": return factory.Create(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
                default: throw new SyntaxException($"Unknown function {name}.");
            }
        }
        catch (Exception ex) when (ex is DivideByZeroException or OverflowException or ArgumentOutOfRangeException)
        { throw new EvaluationException($"Could not evaluate {name}: {ex.Message}", ex); }
    }
}

public static class DateTimeFormatterParser
{
    // Common Java DateTimeFormatter patterns are translated explicitly, never interpreted as .NET patterns silently.
    public static string TranslatePattern(string pattern)
    {
        var result = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < pattern.Length;)
        {
            var ch = pattern[i];
            if (ch == '\'') { result.Append(ch); quoted = !quoted; i++; continue; }
            if (quoted || !char.IsLetter(ch)) { result.Append(ch); i++; continue; }
            var end = i + 1;
            while (end < pattern.Length && pattern[end] == ch) end++;
            var size = end - i;
            result.Append(ch switch
            {
                'u' or 'y' => new string('y', size),
                'M' or 'd' or 'H' or 'h' or 'm' or 's' => new string(ch, size),
                'S' when size <= 7 => new string('f', size),
                'a' => "tt",
                'E' => size >= 4 ? "dddd" : "ddd",
                'X' or 'x' when size == 3 => "zzz",
                _ => throw new SyntaxException($"Unsupported Java date pattern token '{new string(ch, size)}'.")
            });
            i = end;
        }
        if (quoted) throw new SyntaxException("Unclosed date pattern literal.");
        return result.ToString();
    }
    public static DateTimeOffset? ParseDate(string value, string pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern)) throw new EvaluationException("Date format is required.");
        var format = TranslatePattern(pattern);
        return DateTimeOffset.TryParseExact(value, format, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date) ? date : null;
    }
}

public static class ComparisonUtils
{
    public static bool NearlyEqual(decimal a, decimal b, double epsilon = 0.001)
    {
        if (a == b) return true;
        var x = (double)a;
        var y = (double)b;
        var difference = Math.Abs(x - y);
        const double minimum = 1.1754943508222875E-38;
        return x == 0 || y == 0 || difference < minimum ? difference < epsilon * minimum : difference / (Math.Abs(x) + Math.Abs(y)) < epsilon;
    }
}
