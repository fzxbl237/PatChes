using System.Text;
using System.Xml.Linq;

namespace Pinnacle21.Validator.Api.Model;

public class PropertyBag
{
    private readonly Dictionary<string, string> properties = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyDictionary<string, string> Properties => properties;
    public bool HasProperty(string name) => properties.ContainsKey(name);
    public bool HasProperty(string name, string value) => string.Equals(GetProperty(name), value, StringComparison.OrdinalIgnoreCase);
    public string? GetProperty(string name) => properties.GetValueOrDefault(name);
    public string GetProperty(string name, string fallback) => GetProperty(name) ?? fallback;
    public void SetProperty(string name, string value) => properties[name] = value;
    public bool RemoveProperty(string name) => properties.Remove(name);
}

public sealed class ValidationOptions : PropertyBag
{
    public int BatchSize { get; init; } = 1000;
    public int MaxDegreeOfParallelism { get; init; } = Environment.ProcessorCount;
    public int MaxDiagnostics { get; init; } = int.MaxValue;
}

public enum SourceType { Delimited, DatasetXml, SasTransport }

public sealed class SourceOptions : PropertyBag
{
    public required string Source { get; init; }
    public required string Name { get; init; }
    public string? Subname { get; init; }
    public SourceType Type { get; init; } = SourceType.Delimited;
    public Encoding? Charset { get; init; }

    public SourceOptions Copy(string? name = null, string? subname = null)
    {
        var copy = new SourceOptions
        {
            Source = Source,
            Name = name ?? Name,
            Subname = subname ?? Subname,
            Type = Type,
            Charset = Charset
        };
        foreach (var property in Properties) copy.SetProperty(property.Key, property.Value);
        return copy;
    }

    public static SourceOptions FromFile(string path, string? name = null, SourceType? type = null)
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();
        var options = new SourceOptions
        {
            Source = path,
            Name = name ?? Path.GetFileNameWithoutExtension(path).ToUpperInvariant(),
            Subname = Path.GetFileNameWithoutExtension(path),
            Type = type ?? extension switch
            {
                ".xpt" => SourceType.SasTransport,
                ".xml" => SourceType.DatasetXml,
                ".csv" or ".txt" or ".tsv" => SourceType.Delimited,
                _ => throw new ArgumentException($"Unknown source extension {extension}.", nameof(path))
            }
        };
        if (extension == ".csv") options.SetProperty("Delimiter", ",");
        if (extension == ".tsv") options.SetProperty("Delimiter", "\t");
        return options;
    }
}

public sealed record TerminologyCodeListItem(
    string? CodedValue,
    string? Code,
    string? DecodedValue = null,
    string? Order = null,
    string? Language = null);

public sealed record TerminologyCodeList(
    string Oid,
    string? Name,
    string? Code,
    bool IsExtensible,
    IReadOnlyList<TerminologyCodeListItem> Items,
    string? DataType = null);

public sealed record TerminologySet(
    string PublishingSet,
    string Version,
    IReadOnlyList<TerminologyCodeList> CodeLists);

public sealed class ConfigOptions : PropertyBag
{
    public IReadOnlyList<string> ConfigurationFiles { get; init; } = [];
    public string? DefineFile { get; init; }
    // Optional check for a raw Define resource reference, e.g. restricted to a staging directory.
    public Func<string, bool>? DefineResourceExists { get; init; }
    // For a single-IG run, allow Define-only datasets to match that IG's prototypes.
    public bool UseDefaultPrototypesForDefinedDatasets { get; init; }
    public IReadOnlyDictionary<string, string> StandardFiles { get; init; } = new Dictionary<string, string>();
    public IReadOnlyDictionary<string, string> TerminologyFiles { get; init; } = new Dictionary<string, string>();
    public IReadOnlyDictionary<string, TerminologySet> Terminologies { get; init; } = new Dictionary<string, TerminologySet>();
    public IReadOnlyList<TerminologySet> DefaultTerminologies { get; init; } = [];
    // Optional in-memory XML resolver for configuration, standard, and terminology documents.
    public Func<string, XDocument?>? ConfigurationDocumentLoader { get; init; }
}
