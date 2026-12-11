using Pinnacle21.Validator.Api.Model;

namespace Pinnacle21.Validator.Data;

public enum InvalidDataCode { MissingSource, CannotParseSource, NoVariables, DuplicateVariable }
public sealed class InvalidDataException(InvalidDataCode code, string? message = null, Exception? inner = null) : Exception(message ?? code.ToString(), inner)
{
    public InvalidDataCode Code { get; } = code;
}
public enum VariableProperty { Type, Length, Label, Order, Format }

public interface IDataSource : IDisposable
{
    SourceDetails Details { get; }
    string Name { get; }
    string Location { get; }
    int RecordCount { get; }
    bool HasRecords { get; }
    bool IsComposite { get; }
    bool IsMetadata { get; }
    IReadOnlyList<string> GetVariables();
    IReadOnlyList<IDataRecord> GetRecords(int count = 10);
    IDataSource GetMetadata();
    object? GetVariableProperty(string variable, VariableProperty property);
    IDataSource Replicate();
    bool Test();
}

public abstract class AbstractDataSource : IDataSource
{
    private bool initialized;
    private bool finished;
    private readonly object gate = new();
    protected AbstractDataSource(SourceOptions options, DataEntryFactory factory)
    {
        Options = options;
        Factory = factory;
        Details = new SourceDetails { Name = options.Name, Subname = options.Subname, Location = options.Source };
        Details.SetProperty("Name", options.Name);
        Details.SetProperty("Subname", options.Subname);
        Details.SetProperty("Location", options.Source);
        Metadata = new Metadata(Details, factory);
    }
    protected SourceOptions Options { get; }
    protected DataEntryFactory Factory { get; }
    protected Metadata Metadata { get; }
    public SourceDetails Details { get; }
    public string Name => Details.Name;
    public string Location => Details.Location;
    public int RecordCount => Details.Records;
    public bool HasRecords => !finished && !Details.GetBoolean("Corrupted");
    public virtual bool IsComposite => false;
    public virtual bool IsMetadata => false;

    public IReadOnlyList<string> GetVariables()
    {
        lock (gate)
        {
            if (!initialized)
            {
                try
                {
                    ParseVariables();
                    if (Details.Variables.Count == 0) throw new InvalidDataException(InvalidDataCode.NoVariables);
                    if (Details.Variables.Select(v => v.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != Details.Variables.Count)
                        throw new InvalidDataException(InvalidDataCode.DuplicateVariable);
                    initialized = true;
                }
                catch (InvalidDataException) { Details.SetProperty("Corrupted", true); throw; }
            }
            return Details.Variables.Select(v => v.Name).ToArray();
        }
    }
    public IReadOnlyList<IDataRecord> GetRecords(int count = 10)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
        GetVariables();
        if (!HasRecords) return [];
        try { return ParseRecords(count); }
        catch (InvalidDataException) { Details.SetProperty("Corrupted", true); Dispose(); throw; }
    }
    public IDataSource GetMetadata() { GetVariables(); return Metadata; }
    public object? GetVariableProperty(string variable, VariableProperty property)
    {
        GetVariables();
        var details = Details.GetVariable(variable) ?? throw new ArgumentException($"Unknown variable {variable}.", nameof(variable));
        return property switch
        {
            VariableProperty.Type => details.Type,
            VariableProperty.Length => details.Length,
            VariableProperty.Label => details.Label,
            VariableProperty.Order => details.Position,
            VariableProperty.Format => details.Format,
            _ => null
        };
    }
    protected IDataRecord NewRecord(IReadOnlyDictionary<string, DataEntry> values)
    {
        Details.Records++;
        Details.SetProperty("Records", Details.Records);
        return new DataRecordImpl(new DataDetails(RecordCount) { PhysicalRecord = RecordCount }, Details, values);
    }
    protected void MarkComplete() { finished = true; Dispose(); }
    protected abstract void ParseVariables();
    protected abstract IReadOnlyList<IDataRecord> ParseRecords(int count);
    public abstract IDataSource Replicate();
    public abstract bool Test();
    public abstract void Dispose();
}

public sealed class Metadata : IDataSource
{
    public static readonly IReadOnlyList<string> Variables = Array.AsReadOnly(new[] { "DOMAIN", "DATASET", "VARIABLE", "TYPE", "LENGTH", "LABEL", "ORDER", "FORMAT" });
    private readonly SourceDetails parent;
    private readonly DataEntryFactory factory;
    private readonly List<IDataRecord> records = [];
    private int position;
    public Metadata(SourceDetails parent, DataEntryFactory factory)
    {
        this.parent = parent;
        this.factory = factory;
        Details = new SourceDetails { Name = parent.Name, Subname = parent.Subname, Location = parent.Location, Reference = SourceReference.Metadata };
    }
    public SourceDetails Details { get; }
    public string Name => Details.Name;
    public string Location => Details.Location;
    public int RecordCount => position;
    public bool HasRecords => position < records.Count;
    public bool IsComposite => false;
    public bool IsMetadata => true;
    public void Add(string variable, string? type = null, int? length = null, string? label = null, string? format = null, string? fullFormat = null)
    {
        var order = records.Count + 1;
        var details = new VariableDetails { Name = variable, Type = type, Length = length, Label = label, Format = format, FullFormat = fullFormat ?? format, Position = order };
        details.SetProperty("Length", length);
        details.SetProperty("Label", label);
        details.SetProperty("Type", type);
        parent.AddVariable(details);
        Dictionary<string, DataEntry> values = new(StringComparer.OrdinalIgnoreCase)
        {
            ["DOMAIN"] = factory.Create(parent.Name.ToUpperInvariant()), ["DATASET"] = factory.Create(parent.Subname),
            ["VARIABLE"] = factory.Create(variable), ["TYPE"] = factory.Create(type), ["LENGTH"] = factory.Create(length),
            ["LABEL"] = factory.Create(label), ["ORDER"] = factory.Create(order), ["FORMAT"] = factory.Create(format)
        };
        records.Add(new DataRecordImpl(new DataDetails(order, DataInfo.Metadata), Details, values));
    }
    public IReadOnlyList<string> GetVariables() => Variables;
    public IReadOnlyList<IDataRecord> GetRecords(int count = 10)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
        var result = records.Skip(position).Take(count).ToArray();
        position += result.Length;
        return result;
    }
    public IDataSource GetMetadata() => throw new NotSupportedException("Metadata has no nested metadata.");
    public object? GetVariableProperty(string variable, VariableProperty property) => throw new NotSupportedException();
    public IDataSource Replicate() { var copy = new Metadata(parent, factory); copy.records.AddRange(records); return copy; }
    public void Reset() => position = 0;
    public bool Test() => true;
    public void Dispose() { }
}
