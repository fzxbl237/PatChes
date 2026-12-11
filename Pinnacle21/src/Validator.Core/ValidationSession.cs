using System.Collections.Concurrent;
using Pinnacle21.Validator.Api.Model;
using Pinnacle21.Validator.Data;

namespace Pinnacle21.Validator;

public sealed class ValidationSession : IDisposable
{
    private readonly ConcurrentDictionary<string, Lazy<IReadOnlyList<IDataRecord>>> cache = new(StringComparer.OrdinalIgnoreCase);
    public ValidationSession(SourceProvider provider, ValidationOptions? options = null, CancellationToken cancellationToken = default, SourceProvider? referenceProvider = null)
    {
        SourceProvider = provider;
        ReferenceProvider = referenceProvider ?? provider;
        Options = options ?? new ValidationOptions();
        DataEntryFactory = new DataEntryFactory(Options);
        CancellationToken = cancellationToken;
    }
    public SourceProvider SourceProvider { get; }
    public SourceProvider ReferenceProvider { get; }
    public ValidationOptions Options { get; }
    public DataEntryFactory DataEntryFactory { get; }
    public CancellationToken CancellationToken { get; }
    public IReadOnlyList<IDataRecord> GetReference(string name) => cache.GetOrAdd(name, key => new Lazy<IReadOnlyList<IDataRecord>>(() =>
    {
        var provider = ReferenceProvider.ContainsSource(key)
            ? ReferenceProvider
            : SourceProvider;
        if (!provider.ContainsSource(key) && key.StartsWith("file:", StringComparison.OrdinalIgnoreCase)) provider.Add(provider.ParseSource(key));
        if (!provider.ContainsSource(key)) throw new Rules.CorruptRuleException($"Missing lookup source {key}.");
        using var source = provider.GetSource(key, true);
        var records = new List<IDataRecord>();
        while (source.HasRecords)
        {
            CancellationToken.ThrowIfCancellationRequested();
            var batch = source.GetRecords(Options.BatchSize);
            records.AddRange(batch);
            if (batch.Count == 0) break;
        }
        return records.AsReadOnly();
    })).Value;
    public void Dispose() => cache.Clear();
}
