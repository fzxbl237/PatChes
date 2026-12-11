using Pinnacle21.Validator.Api.Model;

namespace Pinnacle21.Validator.Data;

public sealed class CombinedDataSource : IDataSource
{
    private readonly List<IDataSource> sources = [];
    private readonly DataEntryFactory factory;
    private int position;
    private int recordCount;
    public CombinedDataSource(DataEntryFactory factory, params IDataSource[] sources)
    {
        if (sources.Length == 0) throw new ArgumentException("At least one source is required.", nameof(sources));
        this.factory = factory;
        Details = new SourceDetails { Name = sources[0].Name, Subname = sources[0].Name, Location = string.Join(Path.PathSeparator, sources.Select(s => s.Location)), Reference = sources[0].IsMetadata ? SourceReference.Metadata : SourceReference.Data };
        Details.SetProperty("Combined", true);
        foreach (var source in sources) Add(source);
    }
    public IReadOnlyList<IDataSource> Sources => sources.AsReadOnly();
    public SourceDetails Details { get; }
    public string Name => Details.Name;
    public string Location => string.Join(Path.PathSeparator, sources.Select(s => s.Location));
    public int RecordCount => recordCount;
    public bool HasRecords => position < sources.Count;
    public bool IsComposite => true;
    public bool IsMetadata => Details.Reference == SourceReference.Metadata;
    public void Add(IDataSource source)
    {
        if (source.IsMetadata != IsMetadata) throw new ArgumentException("Sources must have the same reference type.", nameof(source));
        source.GetVariables();
        foreach (var variable in source.Details.Variables)
            if (Details.GetVariable(variable.Name) is null) Details.AddVariable(variable);
        sources.Add(source);
        Details.AddSubentity(source.Details);
    }
    public IReadOnlyList<string> GetVariables() => sources.SelectMany(s => s.GetVariables()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    public IReadOnlyList<IDataRecord> GetRecords(int count = 10)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
        // count is an upper limit (including int.MaxValue for metadata), not the expected size.
        var result = new List<IDataRecord>();
        var variables = GetVariables();
        while (position < sources.Count && result.Count < count)
        {
            var source = sources[position];
            var batch = source.GetRecords(count - result.Count);
            foreach (var record in batch)
            {
                recordCount++;
                if (IsMetadata) { result.Add(record); continue; }
                var supplemental = variables.Where(v => !record.DefinesVariable(v)).ToDictionary(v => v, _ => DataEntry.NullEntry, StringComparer.OrdinalIgnoreCase);
                supplemental["VAL:DATASET"] = factory.Create(source.Details.Subname ?? source.Name);
                result.Add(new SupplementalDataRecord(record, supplemental, false, recordCount));
            }
            if (batch.Count == 0 || !source.HasRecords) position++;
        }
        Details.Records = recordCount;
        Details.SetProperty("Records", recordCount);
        return result;
    }
    public IDataSource GetMetadata() => new CombinedDataSource(factory, sources.Select(s => s.GetMetadata().Replicate()).ToArray());
    public object? GetVariableProperty(string variable, VariableProperty property) => throw new NotSupportedException("Query metadata of the individual split sources instead.");
    public IDataSource Replicate() => new CombinedDataSource(factory, sources.Select(s => s.Replicate()).ToArray());
    public bool Test() => sources.All(s => s.Test());
    public void Dispose() { foreach (var source in sources) source.Dispose(); }
}

public sealed class InMemoryDataSource : AbstractDataSource
{
    private readonly IReadOnlyList<string> names;
    private readonly IReadOnlyList<IReadOnlyDictionary<string, object?>> rows;
    private int position;
    public InMemoryDataSource(string name, IReadOnlyList<string> variables, IReadOnlyList<IReadOnlyDictionary<string, object?>> rows, DataEntryFactory? factory = null)
        : base(new SourceOptions { Name = name, Source = $"memory:{name}" }, factory ?? new DataEntryFactory())
    { names = variables.ToArray(); this.rows = rows.ToArray(); }
    protected override void ParseVariables() { foreach (var name in names) Metadata.Add(name); }
    protected override IReadOnlyList<IDataRecord> ParseRecords(int count)
    {
        var result = new List<IDataRecord>();
        while (position < rows.Count && result.Count < count)
        {
            var row = new Dictionary<string, object?>(rows[position++], StringComparer.OrdinalIgnoreCase);
            result.Add(NewRecord(names.ToDictionary(v => v, v => Factory.Create(row.GetValueOrDefault(v)), StringComparer.OrdinalIgnoreCase)));
        }
        if (position == rows.Count) MarkComplete();
        return result;
    }
    public override IDataSource Replicate() => new InMemoryDataSource(Name, names, rows, Factory);
    public override bool Test() => names.Count > 0;
    public override void Dispose() { }
}
