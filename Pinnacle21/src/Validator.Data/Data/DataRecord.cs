using System.Collections.ObjectModel;
using Pinnacle21.Validator.Api.Model;

namespace Pinnacle21.Validator.Data;

public interface IDataRecord
{
    int Id { get; }
    DataDetails DataDetails { get; }
    SourceDetails SourceDetails { get; }
    IReadOnlyCollection<string> Variables { get; }
    bool DefinesVariable(string name);
    bool IsTransient(string name);
    DataEntry GetValue(string name);
}

public class DataRecordImpl : IDataRecord
{
    private readonly IReadOnlyDictionary<string, DataEntry> values;
    public DataRecordImpl(DataDetails dataDetails, SourceDetails sourceDetails, IReadOnlyDictionary<string, DataEntry> values)
    {
        DataDetails = dataDetails;
        SourceDetails = sourceDetails;
        this.values = new ReadOnlyDictionary<string, DataEntry>(new Dictionary<string, DataEntry>(values, StringComparer.OrdinalIgnoreCase));
    }
    public int Id => DataDetails.Record;
    public DataDetails DataDetails { get; }
    public SourceDetails SourceDetails { get; }
    public IReadOnlyCollection<string> Variables => values.Keys.ToArray();
    public bool DefinesVariable(string name) => values.ContainsKey(name);
    public bool IsTransient(string name) => !DefinesVariable(name);
    public DataEntry GetValue(string name) => values.TryGetValue(name, out var entry) ? entry : DataEntry.NullEntry;
}

public sealed class SupplementalDataRecord : IDataRecord
{
    private readonly IDataRecord record;
    private readonly IReadOnlyDictionary<string, DataEntry> supplement;
    private readonly bool transient;
    public SupplementalDataRecord(IDataRecord record, IReadOnlyDictionary<string, DataEntry> supplement, bool transient = false, int? id = null)
    {
        this.record = record;
        this.supplement = new Dictionary<string, DataEntry>(supplement, StringComparer.OrdinalIgnoreCase);
        this.transient = transient;
        DataDetails = id is null ? record.DataDetails : record.DataDetails with { Record = id.Value };
    }
    public int Id => DataDetails.Record;
    public DataDetails DataDetails { get; }
    public SourceDetails SourceDetails => record.SourceDetails;
    public IReadOnlyCollection<string> Variables => record.Variables.Concat(supplement.Keys).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    public bool DefinesVariable(string name) => supplement.ContainsKey(name) || record.DefinesVariable(name);
    public bool IsTransient(string name) => supplement.ContainsKey(name) ? transient : record.IsTransient(name);
    public DataEntry GetValue(string name) => supplement.TryGetValue(name, out var entry) ? entry : record.GetValue(name);
}

public interface IDataSupplement { IDataRecord Augment(IDataRecord record); }

public sealed class GlobalDataSupplement(IReadOnlyDictionary<string, DataEntry> values) : IDataSupplement
{
    public static GlobalDataSupplement FromSource(IDataSource originalSource)
    {
        using var source = originalSource.Replicate();
        var variables = source.GetVariables();
        var parameterVariable = source.Name + "PARMCD";
        var valueVariable = source.Name + "VAL";
        var values = new Dictionary<string, DataEntry>(StringComparer.OrdinalIgnoreCase);
        if (variables.Contains(parameterVariable, StringComparer.OrdinalIgnoreCase) &&
            variables.Contains(valueVariable, StringComparer.OrdinalIgnoreCase))
        {
            while (source.HasRecords)
            {
                foreach (var record in source.GetRecords())
                {
                    var parameter = record.GetValue(parameterVariable).ToString().ToUpperInvariant();
                    var normalized = new string(parameter.Where(character => character is >= 'A' and <= 'Z').ToArray());
                    var name = "VAR:" + normalized;
                    if (!values.ContainsKey(name)) values[name] = record.GetValue(valueVariable);
                }
            }
        }
        return new GlobalDataSupplement(values);
    }

    public IDataRecord Augment(IDataRecord record) => new SupplementalDataRecord(record, values, true);
}

public sealed class JoinedDataSupplement : IDataSupplement
{
    private readonly string keyVariable;
    private readonly IReadOnlyDictionary<DataEntry, IReadOnlyDictionary<string, DataEntry>> lookup;
    private readonly IReadOnlyDictionary<string, DataEntry> defaults;
    public JoinedDataSupplement(string keyVariable, IEnumerable<string> variables, IReadOnlyDictionary<DataEntry, IReadOnlyDictionary<string, DataEntry>> lookup)
    {
        this.keyVariable = keyVariable;
        this.lookup = lookup;
        defaults = variables.ToDictionary(v => v, _ => DataEntry.NullEntry, StringComparer.OrdinalIgnoreCase);
    }
    public IDataRecord Augment(IDataRecord record) => record.DefinesVariable(keyVariable)
        ? new SupplementalDataRecord(record, lookup.GetValueOrDefault(record.GetValue(keyVariable)) ?? defaults)
        : record;
}
