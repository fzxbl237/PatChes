using System.Text;

namespace Pinnacle21.Define.Parser;

public interface IComparison
{
    string Identifier { get; }
    Comparator Comparator { get; }
    IReadOnlyCollection<string> Values { get; }
}

public interface IAndConjunction
{
    IReadOnlyCollection<IComparison> Comparisons { get; }
}

public interface IOrConjunction
{
    IReadOnlyCollection<IAndConjunction> Conjunctions { get; }
}

public interface IDatasetCriteria
{
    string Dataset { get; }
    IReadOnlyCollection<IComparison> Comparisons { get; }
}

public sealed class DefaultComparison : IComparison
{
    private readonly IReadOnlyCollection<string> values;
    private DefaultComparison(Builder builder)
    {
        Identifier = builder.Identifier ?? throw new InvalidOperationException("A where clause identifier cannot be blank.");
        Comparator = builder.Comparator!.Value;
        values = builder.Values.ToList().AsReadOnly();
    }

    public string Identifier { get; }
    public Comparator Comparator { get; }
    public IReadOnlyCollection<string> Values => values;

    public override string ToString()
    {
        var builder = new StringBuilder();
        builder.Append(Identifier).Append(' ').Append(Comparator.GetLiteral()).Append(' ');
        var escaped = values.Select(EscapeValue).ToList();
        if (Comparator is Comparator.In or Comparator.NotIn)
        {
            builder.Append('(').Append(string.Join(", ", escaped)).Append(')');
        }
        else
        {
            builder.Append(escaped[0]);
        }
        return builder.ToString();
    }

    private static string EscapeValue(string value) =>
        value.Contains(',') || value.Contains('"') || JavaText.ContainsWhitespace(value)
            ? "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\""
            : value;

    public static Builder CreateBuilder() => new();
    public static Builder CreateBuilder(string identifier, Comparator? comparator, params string[] values) =>
        CreateBuilder(identifier, comparator, (IEnumerable<string>)values);
    public static Builder CreateBuilder(string identifier, Comparator? comparator, IEnumerable<string> values) =>
        CreateBuilder().SetIdentifier(identifier).SetComparator(comparator).AddValues(values);

    public sealed class Builder
    {
        internal readonly List<string> Values = [];
        internal string? Identifier;
        internal Comparator? Comparator = Parser.Comparator.EqualTo;
        internal Builder() { }
        public Builder SetIdentifier(string identifier) { Identifier = identifier; return this; }
        public Builder SetComparator(Comparator? comparator) { Comparator = comparator; return this; }
        public Builder AddValue(string value) { ArgumentNullException.ThrowIfNull(value); Values.Add(value); return this; }
        public Builder AddValues(params string[] values) { ArgumentNullException.ThrowIfNull(values); foreach (var value in values) AddValue(value); return this; }
        public Builder AddValues(IEnumerable<string> values) { ArgumentNullException.ThrowIfNull(values); foreach (var value in values) AddValue(value); return this; }
        public DefaultComparison Build()
        {
            if (JavaText.IsBlank(Identifier)) throw new InvalidOperationException("A where clause identifier cannot be blank.");
            if (Comparator is not { } comparator) throw new InvalidOperationException("A where clause must specify a comparison operator");
            if (comparator.IsNullCheck())
            {
                if (Values.Count > 0) throw new InvalidOperationException("The specified comparator cannot have a value.");
            }
            else if (Values.Count == 0)
            {
                throw new InvalidOperationException("A where clause must have at least one value.");
            }
            if (!comparator.IsMultiValueCheck() && Values.Count > 1)
                throw new InvalidOperationException("The specified comparator only supports a single value.");
            return new DefaultComparison(this);
        }
    }
}

public sealed class DefaultAndConjunction : IAndConjunction
{
    private DefaultAndConjunction(IEnumerable<IComparison> comparisons) => Comparisons = comparisons.ToList().AsReadOnly();
    public IReadOnlyCollection<IComparison> Comparisons { get; }
    public override string ToString() => string.Join(" AND ", Comparisons);
    public static Builder CreateBuilder() => new();
    public static Builder CreateBuilder(params IComparison[] comparisons) => CreateBuilder().AddComparisons(comparisons);
    public static Builder CreateBuilder(IEnumerable<IComparison> comparisons) => CreateBuilder().AddComparisons(comparisons);

    public sealed class Builder
    {
        private readonly List<IComparison> comparisons = [];
        internal Builder() { }
        public Builder AddComparison(IComparison comparison) { ArgumentNullException.ThrowIfNull(comparison); comparisons.Add(comparison); return this; }
        public Builder AddComparisons(IEnumerable<IComparison> values) { foreach (var comparison in values) AddComparison(comparison); return this; }
        public DefaultAndConjunction Build() => new(comparisons);
    }
}

public sealed class DefaultOrConjunction : IOrConjunction
{
    private DefaultOrConjunction(IEnumerable<IAndConjunction> conjunctions) => Conjunctions = conjunctions.ToList().AsReadOnly();
    public IReadOnlyCollection<IAndConjunction> Conjunctions { get; }
    public override string ToString() => string.Join(" OR ", Conjunctions);
    public static Builder CreateBuilder() => new();
    public static Builder CreateBuilder(params IAndConjunction[] conjunctions) => CreateBuilder().AddConjunctions(conjunctions);
    public static Builder CreateBuilder(IEnumerable<IAndConjunction> conjunctions) => CreateBuilder().AddConjunctions(conjunctions);

    public sealed class Builder
    {
        private readonly List<IAndConjunction> conjunctions = [];
        internal Builder() { }
        public Builder AddConjunction(IAndConjunction conjunction) { ArgumentNullException.ThrowIfNull(conjunction); conjunctions.Add(conjunction); return this; }
        public Builder AddConjunctions(IEnumerable<IAndConjunction> values) { foreach (var conjunction in values) AddConjunction(conjunction); return this; }
        public DefaultOrConjunction Build() => new(conjunctions);
    }
}
