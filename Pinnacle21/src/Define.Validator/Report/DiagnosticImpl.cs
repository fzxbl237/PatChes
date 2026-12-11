using System.Collections.ObjectModel;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Pinnacle21.Validator.Api.Model;

namespace Pinnacle21.Define.Validator.Report;

public sealed class DiagnosticImpl
{
    public DiagnosticImpl(string id, string? category, string message, string? description, DiagnosticType type,
        SourceDetails sourceDetails, DataDetails? dataDetails, IReadOnlyDictionary<string, string?> values,
        IReadOnlyDictionary<string, string?> properties, DiagnosticLocator? locator = null)
    {
        Id = id;
        Category = category;
        Message = message;
        Description = description;
        Type = type;
        SourceDetails = sourceDetails;
        DataDetails = dataDetails;
        Context = Convert.ToHexString(SHA512.HashData(Encoding.UTF8.GetBytes(message)))[..15];
        Locator = locator;
        Timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        VariableValues = values is IDictionary<string, string?> mutable ? new ReadOnlyDictionary<string, string?>(mutable) : values;
        PropertyValues = properties;
    }

    public string Id { get; }
    public string? Category { get; }
    public string Context { get; }
    public DiagnosticLocator? Locator { get; }
    public string Message { get; }
    public string? Description { get; }
    public long Timestamp { get; }
    public DiagnosticType Type { get; }
    public SourceDetails SourceDetails { get; }
    public DataDetails? DataDetails { get; }
    public IReadOnlyDictionary<string, string?> VariableValues { get; }
    public IReadOnlyDictionary<string, string?> PropertyValues { get; }
    public IReadOnlySet<string> Variables => VariableValues.Keys.ToHashSet(StringComparer.Ordinal);
    public IReadOnlySet<string> Properties => PropertyValues.Keys.ToHashSet(StringComparer.Ordinal);
    public string? GetVariable(string variable) => VariableValues.GetValueOrDefault(variable);
    public string? GetProperty(string property) => PropertyValues.GetValueOrDefault(property);

    public Diagnostic ToDiagnostic(string? publisherId = null) => new(new RuleInstance(Id, SourceDetails.Name, Context, Message, Type)
    {
        Category = Category, Description = Description, PublisherId = publisherId, Metadata = PropertyValues
    }, SourceDetails, DataDetails, VariableValues, Description)
    {
        Timestamp = Timestamp, Properties = PropertyValues,
        Locator = Locator is null ? null : new DiagnosticLocation(Locator.SheetName, Locator.ColumnName, Locator.Id)
    };

    public override string ToString()
    {
        var additional = string.Join(',', VariableValues.Select(pair => $"{pair.Key}: {pair.Value ?? "null"}"));
        return string.Format(CultureInfo.InvariantCulture, "{0}: {1} ({2}/{3}{4})", Id, Message, Category ?? "null", Type, additional.Length == 0 ? "" : "/" + additional);
    }
}
