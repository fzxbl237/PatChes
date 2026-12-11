using System.Globalization;

namespace Pinnacle21.Validator.Api.Model;

public enum SourceReference { Data, Metadata }
public enum DataInfo { Data, Metadata, Variable }

public class DetailProperties
{
    private readonly Dictionary<string, object?> properties = new(StringComparer.OrdinalIgnoreCase);
    public IReadOnlyDictionary<string, object?> Properties => properties;
    public void SetProperty(string name, object? value) => properties[name] = value;
    public bool HasProperty(string name) => properties.ContainsKey(name);
    public object? GetProperty(string name) => properties.GetValueOrDefault(name);
    public string? GetString(string name) => Convert.ToString(GetProperty(name), CultureInfo.InvariantCulture);
    public int GetInteger(string name, int fallback = 0) => int.TryParse(GetString(name), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : fallback;
    public bool GetBoolean(string name, bool fallback = false) => bool.TryParse(GetString(name), out var value) ? value : fallback;
}

public class VariableDetails : DetailProperties
{
    public required string Name { get; init; }
    public int Position { get; init; }
    public string? Type { get; init; }
    public int? Length { get; init; }
    public string? Label { get; init; }
    public string? Format { get; init; }
    public string? FullFormat { get; init; }
}

public class SourceDetails : DetailProperties
{
    private readonly List<VariableDetails> variables = [];
    private readonly List<SourceDetails> splitSources = [];
    public required string Name { get; init; }
    public string? Subname { get; init; }
    public required string Location { get; init; }
    public SourceReference Reference { get; init; }
    public int Records { get; internal set; }
    public IReadOnlyList<VariableDetails> Variables => variables.AsReadOnly();
    public IReadOnlyList<SourceDetails> SplitSources => splitSources.AsReadOnly();
    public VariableDetails? GetVariable(string name) => variables.FirstOrDefault(v => string.Equals(v.Name, name, StringComparison.OrdinalIgnoreCase));
    public void AddVariable(VariableDetails variable) => variables.Add(variable);
    public void AddSubentity(SourceDetails source) => splitSources.Add(source);
}

public record DataDetails(int Record, DataInfo Info = DataInfo.Data)
{
    // Record can be renumbered for a logical dataset. This ordinal belongs to SourceDetails.Location.
    public int? PhysicalRecord { get; init; }
}
