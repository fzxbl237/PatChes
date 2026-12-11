using System.Text;
using System.Text.RegularExpressions;

namespace Pinnacle21.Define.Parser;

public sealed class PredecessorCondition
{
    private PredecessorCondition(string? datasetName, string variableName, string value)
    {
        DatasetName = datasetName;
        VariableName = variableName;
        Value = value;
    }

    public string? DatasetName { get; }
    public string VariableName { get; }
    public string Value { get; }
    public static PredecessorCondition Of(string variableName, string value) => Of(null, variableName, value);
    public static PredecessorCondition Of(string? datasetName, string variableName, string value)
    {
        if (JavaText.IsBlank(variableName)) throw new ArgumentException("The predecessor variable name cannot be blank.", nameof(variableName));
        return new PredecessorCondition(datasetName, variableName, value);
    }
    public string AsText()
    {
        var builder = new StringBuilder();
        if (DatasetName is not null) builder.Append(DatasetName).Append('.');
        builder.Append(VariableName).Append(" = '").Append(Value.Replace("'", "''", StringComparison.Ordinal)).Append('\'');
        return builder.ToString();
    }
    public override string ToString() => AsText();
}

public sealed class Predecessor
{
    private Predecessor(Builder builder)
    {
        if (JavaText.IsBlank(builder.DatasetName)) throw new InvalidOperationException("The predecessor dataset name cannot be null.");
        if (JavaText.IsBlank(builder.VariableName)) throw new InvalidOperationException("The predecessor variable name cannot be null.");
        DatasetName = builder.DatasetName!;
        VariableName = builder.VariableName!;
        Conditions = builder.Conditions.ToList().AsReadOnly();
    }

    public string DatasetName { get; }
    public string VariableName { get; }
    public IReadOnlyCollection<PredecessorCondition> Conditions { get; }
    public string AsText()
    {
        var builder = new StringBuilder().Append(DatasetName).Append('.').Append(VariableName);
        if (Conditions.Count > 0) builder.Append(" WHERE ").Append(string.Join(" AND ", Conditions.Select(condition => condition.AsText())));
        return builder.ToString();
    }
    public override string ToString() => AsText();
    public static Builder CreateBuilder() => new();

    public sealed class Builder
    {
        internal string? DatasetName;
        internal string? VariableName;
        internal readonly List<PredecessorCondition> Conditions = [];
        internal Builder() { }
        public Builder SetDatasetName(string? datasetName) { DatasetName = datasetName; return this; }
        public Builder SetVariableName(string? variableName) { VariableName = variableName; return this; }
        public Builder AddCondition(PredecessorCondition condition) { ArgumentNullException.ThrowIfNull(condition); Conditions.Add(condition); return this; }
        public Builder AddConditions(IEnumerable<PredecessorCondition> conditions) { foreach (var condition in conditions) AddCondition(condition); return this; }
        public Predecessor Build() => new(this);
    }
}

public sealed class PredecessorParser
{
    private static readonly Regex AndPattern = At(JavaText.AsciiIgnoreCase("AND") + JavaText.WordBoundary);
    private static readonly Regex WherePattern = At(JavaText.AsciiIgnoreCase("WHERE") + JavaText.WordBoundary);
    private static readonly Regex Identifier = At(@"[A-Za-z0-9_]{2,}");
    private static readonly Regex UnwrappedValue = At("""(?:"(?:""|[^"])*"|'(?:''|[^'])*'|[^ \t\n\u000B\f\r]+)""");
    public static readonly Regex EqOperatorPattern = At(JavaText.AsciiIgnoreCase("EQ") + JavaText.WordBoundary);

    public static PredecessorParser Create() => new();
    public Predecessor? Parse(string? text)
    {
        if (JavaText.IsBlank(text)) return null;
        return new State(text!).Parse();
    }

    private sealed class State(string text)
    {
        private int index;
        public Predecessor? Parse()
        {
            SkipWhitespace();
            var builder = ParsePrimary();
            if (builder is null) return null;
            SkipWhitespace();
            if (!ParseConditions(builder)) return null;
            SkipWhitespace();
            return index == text.Length ? builder.Build() : null;
        }

        private Predecessor.Builder? ParsePrimary()
        {
            var datasetName = MatchToken(Identifier);
            if (datasetName is null || !SkipToken('.')) return null;
            var variableName = MatchToken(Identifier);
            if (variableName is null) return null;
            return Predecessor.CreateBuilder().SetDatasetName(datasetName).SetVariableName(variableName);
        }

        private bool ParseConditions(Predecessor.Builder builder)
        {
            if (index == text.Length) return true;
            if (!SkipToken(WherePattern)) return false;
            SkipWhitespace();
            while (ParseCondition(builder))
            {
                SkipWhitespace();
                if (SkipToken(AndPattern)) { SkipWhitespace(); continue; }
                return true;
            }
            return false;
        }

        private bool ParseCondition(Predecessor.Builder builder)
        {
            var datasetOrVariable = MatchToken(Identifier);
            if (datasetOrVariable is null) return false;
            string? datasetName;
            string? variableName;
            if (SkipToken('.'))
            {
                variableName = MatchToken(Identifier);
                if (variableName is null) return false;
                datasetName = datasetOrVariable;
            }
            else
            {
                datasetName = null;
                variableName = datasetOrVariable;
            }
            SkipWhitespace();
            if (index == text.Length || (!SkipToken('=') && !SkipToken(EqOperatorPattern))) return false;
            SkipWhitespace();
            var value = ParseValue();
            if (value is null) return false;
            builder.AddCondition(PredecessorCondition.Of(datasetName, variableName, value));
            return true;
        }

        private string? ParseValue()
        {
            var builder = new StringBuilder();
            while (index < text.Length)
            {
                var part = MatchToken(UnwrappedValue);
                if (part is null) break;
                builder.Append(part);
            }
            var quoted = builder.ToString();
            return quoted.Length == 0 ? null : Unquote(quoted);
        }

        private string? MatchToken(Regex token)
        {
            var matcher = token.Match(text, index);
            if (!matcher.Success || matcher.Index != index) return null;
            index += matcher.Length;
            return matcher.Value;
        }

        private void SkipWhitespace()
        {
            while (index < text.Length && JavaText.IsWhitespace(text[index])) index++;
        }

        private bool SkipToken(char token)
        {
            if (index < text.Length && text[index] == token) { index++; return true; }
            return false;
        }

        private bool SkipToken(Regex pattern)
        {
            var matcher = pattern.Match(text, index);
            if (!matcher.Success || matcher.Index != index) return false;
            index = matcher.Index + matcher.Length;
            return true;
        }

        private static string Unquote(string quotedValue)
        {
            var first = quotedValue[0];
            if (first == '"') return JavaText.Unwrap(quotedValue, '"').Replace("\"\"", "\"", StringComparison.Ordinal);
            if (first == '\'') return JavaText.Unwrap(quotedValue, '\'').Replace("''", "'", StringComparison.Ordinal);
            return quotedValue;
        }
    }

    private static Regex At(string body) =>
        new(@"\G" + body, RegexOptions.CultureInvariant | RegexOptions.Compiled, TimeSpan.FromSeconds(2));
}
