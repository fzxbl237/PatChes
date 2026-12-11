using Pinnacle21.Validator.Api.Model;

namespace Pinnacle21.Validator.Data;

public interface IDataSourceProvider
{
    bool Accepts(SourceType type);
    IDataSource Provide(SourceOptions options, DataEntryFactory factory);
}

public sealed class SourceProvider : IDisposable
{
    private readonly Dictionary<string, IDataSource> sources = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<IDataSourceProvider> providers = [];
    private readonly DataEntryFactory factory;
    public SourceProvider(DataEntryFactory? factory = null) => this.factory = factory ?? new DataEntryFactory();
    public IReadOnlyCollection<string> SourceNames => sources.Keys;
    public void Register(IDataSourceProvider provider) => providers.Add(provider);
    public IDataSource CreateSource(SourceOptions options)
    {
        foreach (var provider in providers) if (provider.Accepts(options.Type)) return provider.Provide(options, factory);
        return options.Type switch
        {
            SourceType.Delimited => new DelimitedDataSource(options, factory),
            SourceType.DatasetXml => new DatasetXmlDataSource(options, factory),
            SourceType.SasTransport => new SasTransportDataSource(options, factory),
            _ => throw new ArgumentException($"Unknown source type {options.Type}.", nameof(options))
        };
    }
    public void Add(SourceOptions options)
    {
        var source = CreateSource(options);
        if (!source.Test()) { source.Dispose(); throw new InvalidDataException(InvalidDataCode.CannotParseSource, $"Source {options.Source} failed its format check."); }
        try { Add(source); }
        catch { source.Dispose(); throw; }
    }
    public void Add(IDataSource source)
    {
        if (!sources.TryGetValue(source.Name, out var existing)) { sources.Add(source.Name, source); return; }
        if (existing is CombinedDataSource combined) combined.Add(source);
        else sources[source.Name] = new CombinedDataSource(factory, existing, source);
    }
    public void Add(IEnumerable<SourceOptions> options) { foreach (var source in options) Add(source); }
    public bool ContainsSource(string name) => sources.ContainsKey(name);
    public IDataSource GetSource(string name, bool replicated = false)
    {
        var source = sources.GetValueOrDefault(name) ?? throw new ArgumentException($"Unknown source {name}.", nameof(name));
        return replicated ? source.Replicate() : source;
    }
    public SourceOptions ParseSource(string connection)
    {
        if (connection.StartsWith("FILE:", StringComparison.Ordinal))
        {
            var pieces = connection.Split(':', 3);
            if (pieces.Length != 3) throw new ArgumentException("Invalid legacy source connection.", nameof(connection));
            var types = pieces[1].Split('-');
            var options = new SourceOptions { Source = pieces[2], Name = connection, Type = ParseType(types[0]) };
            if (types.Contains("HEADERLESS", StringComparer.OrdinalIgnoreCase)) options.SetProperty("Header", "false");
            if (types.Contains("UNQUOTED", StringComparer.OrdinalIgnoreCase)) options.SetProperty("Qualifier", "\0");
            return options;
        }
        if (!Uri.TryCreate(connection, UriKind.Absolute, out var uri) || !uri.IsFile) throw new ArgumentException("Expected a file URI.", nameof(connection));
        var parameters = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var piece in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = piece.Split('=', 2);
            parameters[Uri.UnescapeDataString(pair[0])] = pair.Length == 2 ? Uri.UnescapeDataString(pair[1].Replace('+', ' ')) : "";
        }
        var result = SourceOptions.FromFile(uri.LocalPath, connection, parameters.TryGetValue("type", out var type) ? ParseType(type) : null);
        if (parameters.Remove("headerless")) result.SetProperty("Header", "false");
        if (parameters.Remove("unquoted")) result.SetProperty("Qualifier", "\0");
        foreach (var pair in parameters.Where(p => !p.Key.Equals("type", StringComparison.OrdinalIgnoreCase))) result.SetProperty(pair.Key, pair.Value);
        return result;
    }
    private static SourceType ParseType(string type) => type.ToUpperInvariant() switch
    {
        "XPT" or "SASTRANSPORT" => SourceType.SasTransport,
        "XML" or "DATASETXML" or "DATASET-XML" => SourceType.DatasetXml,
        "CSV" or "TXT" or "DELIMITED" => SourceType.Delimited,
        _ => throw new ArgumentException($"Unknown source type {type}.", nameof(type))
    };
    public void Dispose() { foreach (var source in sources.Values) source.Dispose(); }
}
