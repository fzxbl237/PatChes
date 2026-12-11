using System.Diagnostics;
using Pinnacle21.Validator.Api;
using Pinnacle21.Validator.Api.Model;
using Pinnacle21.Validator.Data;
using Pinnacle21.Validator.Rules;
using Pinnacle21.Validator.Settings;

namespace Pinnacle21.Validator;

public sealed class ValidationImpl : IValidation
{
    private readonly IReadOnlyList<SourceOptions> sourceOptions;
    private readonly ConfigOptions config;
    private readonly ValidationOptions options;
    private bool disposed;

    internal ValidationImpl(IEnumerable<SourceOptions> sources, ConfigOptions config, ValidationOptions? options)
    {
        sourceOptions = sources.ToArray();
        this.config = config;
        this.options = options ?? new ValidationOptions();
    }

    public event Action<Diagnostic>? DiagnosticReported;
    public event Action<RuleMetrics>? RuleCompleted;

    public ValidationResult Run(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        var stopwatch = Stopwatch.StartNew();
        var diagnostics = new List<Diagnostic>();
        var metrics = new List<RuleMetrics>();
        var sources = new List<SourceDetails>();
        var factory = new DataEntryFactory(options);
        using var sourceProvider = new SourceProvider(factory);
        using var referenceProvider = new SourceProvider(factory);
        using var session = new ValidationSession(sourceProvider, options, cancellationToken, referenceProvider);

        var manager = ParseConfiguration();
        cancellationToken.ThrowIfCancellationRequested();
        AddSources(sourceProvider, RenameSources(sourceOptions, manager.PrimaryStandardType));
        AddReferenceSources(referenceProvider);
        var supplements = CreateSupplements(sourceProvider, manager);

        foreach (var sourceName in sourceProvider.SourceNames.ToArray())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var source = sourceProvider.GetSource(sourceName, true);
            try
            {
                sources.Add(source.Details);
                ValidateSource(source, supplements, manager, session, diagnostics, metrics, cancellationToken);
            }
            finally
            {
                source.Dispose();
            }
        }

        stopwatch.Stop();
        return new ValidationResult(diagnostics.AsReadOnly(), metrics.AsReadOnly(), sources.AsReadOnly(), stopwatch.Elapsed);
    }

    public Task<ValidationResult> RunAsync(CancellationToken cancellationToken = default) =>
        Task.Run(() => Run(cancellationToken), cancellationToken);

    private ConfigurationManager ParseConfiguration()
    {
        var manager = new ConfigurationManager(config.Properties,
            config.UseDefaultPrototypesForDefinedDatasets && config.StandardFiles.Count == 0 && config.ConfigurationFiles.Count == 1);
        var parser = new XmlConfigurationParser();
        if ((config.DefineFile is not null || config.ConfigurationFiles.Count > 0 || config.StandardFiles.Count > 0 || config.TerminologyFiles.Count > 0) &&
            !parser.Parse(config.DefineFile, config.ConfigurationFiles, manager, config.StandardFiles,
                config.TerminologyFiles, config.Properties, config.DefaultTerminologies, config.ConfigurationDocumentLoader))
            throw new ConfigurationException(string.Join(Environment.NewLine, parser.Errors));
        return manager;
    }

    private void ValidateSource(
        IDataSource source,
        IReadOnlyList<IDataSupplement> supplements,
        ConfigurationManager manager,
        ValidationSession session,
        List<Diagnostic> diagnostics,
        List<RuleMetrics> metrics,
        CancellationToken cancellationToken)
    {
        var actualVariables = source.GetVariables();
        using var metadata = source.GetMetadata();
        var metadataRules = manager.CreateRules(source.Name, metadata, session, true, actualVariables);
        var dataRules = manager.CreateRules(source.Name, source, session, false, actualVariables);

        ValidateRecords(metadata, [], metadataRules, diagnostics, cancellationToken);
        ValidateRecords(source, CreateFilters(dataRules), dataRules, diagnostics, cancellationToken, supplements);
        ValidateDatasets(metadata, metadataRules, diagnostics, cancellationToken);
        ValidateDatasets(source, dataRules, diagnostics, cancellationToken);

        foreach (var rule in metadataRules.Concat(dataRules))
        {
            var result = rule.Metrics;
            metrics.Add(result);
            RuleCompleted?.Invoke(result);
        }
    }

    private void ValidateRecords(
        IDataSource source,
        IReadOnlyList<IValidationRule> filters,
        IReadOnlyList<IValidationRule> rules,
        List<Diagnostic> diagnostics,
        CancellationToken cancellationToken,
        IReadOnlyList<IDataSupplement>? supplements = null)
    {
        var activeFilters = filters.Where(rule => rule.Target == RuleTarget.Record).ToList();
        var activeRuleSet = rules.Where(rule => !rule.IsFilter).ToList();
        var filtered = false;

        while (source.HasRecords)
        {
            cancellationToken.ThrowIfCancellationRequested();
            IReadOnlyList<IDataRecord> records;
            try
            {
                records = source.GetRecords(options.BatchSize);
            }
            catch (Pinnacle21.Validator.Data.InvalidDataException)
            {
                break;
            }

            if (records.Count == 0) break;
            foreach (var originalRecord in records)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var record = originalRecord;
                if (supplements is not null && !source.IsMetadata)
                    foreach (var supplement in supplements) record = supplement.Augment(record);

                var isFiltered = false;
                for (var index = 0; index < activeFilters.Count && !isFiltered; index++)
                {
                    var filter = activeFilters[index];
                    try
                    {
                        isFiltered = filter.Validate(record) == false;
                    }
                    catch (CorruptRuleException exception)
                    {
                        if (exception.State == CorruptRuleState.Unrecoverable)
                        {
                            activeFilters.RemoveAt(index--);
                        }
                    }
                }

                if (isFiltered)
                {
                    filtered = true;
                    continue;
                }

                for (var index = 0; index < activeRuleSet.Count; index++)
                {
                    var rule = activeRuleSet[index];
                    try
                    {
                        rule.Validate(record, diagnostic => Report(diagnostic, diagnostics));
                    }
                    catch (CorruptRuleException exception)
                    {
                        if (exception.State == CorruptRuleState.Unrecoverable)
                            activeRuleSet.RemoveAt(index--);
                    }
                }
            }
        }

        if (!source.IsMetadata)
            source.Details.SetProperty("Filtered", filtered);

        var revalidationRules = activeRuleSet.Where(rule => rule.IsRevalidationNeeded()).ToArray();
        if (revalidationRules.Length == 0) return;

        using var replicated = source.Replicate();
        ValidateRevalidatedRecords(
            replicated,
            activeFilters,
            revalidationRules,
            diagnostics,
            cancellationToken,
            supplements);
    }

    private void ValidateRevalidatedRecords(
        IDataSource source,
        IReadOnlyList<IValidationRule> filters,
        IReadOnlyList<IValidationRule> rules,
        List<Diagnostic> diagnostics,
        CancellationToken cancellationToken,
        IReadOnlyList<IDataSupplement>? supplements)
    {
        var activeFilters = filters.Where(rule => rule.Target == RuleTarget.Record).ToList();
        var activeRuleSet = rules.Where(rule => !rule.IsFilter).ToList();
        while (source.HasRecords)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var records = source.GetRecords(options.BatchSize);
            if (records.Count == 0) break;
            foreach (var originalRecord in records)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var record = originalRecord;
                if (supplements is not null && !source.IsMetadata)
                    foreach (var supplement in supplements) record = supplement.Augment(record);

                var isFiltered = false;
                for (var index = 0; index < activeFilters.Count && !isFiltered; index++)
                {
                    var filter = activeFilters[index];
                    try
                    {
                        isFiltered = filter.Validate(record) == false;
                    }
                    catch (CorruptRuleException exception)
                    {
                        if (exception.State == CorruptRuleState.Unrecoverable)
                            activeFilters.RemoveAt(index--);
                    }
                }

                if (isFiltered) continue;
                for (var index = 0; index < activeRuleSet.Count; index++)
                {
                    var rule = activeRuleSet[index];
                    try
                    {
                        rule.Revalidate(record, diagnostic => Report(diagnostic, diagnostics));
                    }
                    catch (CorruptRuleException exception)
                    {
                        if (exception.State == CorruptRuleState.Unrecoverable)
                            activeRuleSet.RemoveAt(index--);
                    }
                }
            }
        }
    }

    private static IReadOnlyList<IValidationRule> CreateFilters(
        IReadOnlyList<IValidationRule> rules) =>
        rules.Where(rule => rule.IsFilter).ToArray();

    private void ValidateDatasets(
        IDataSource source,
        IReadOnlyList<IValidationRule> rules,
        List<Diagnostic> diagnostics,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        foreach (var rule in rules)
        {
            if (rule.Target != RuleTarget.Dataset) continue;
            rule.ValidateDataset(source.Details, diagnostic => Report(diagnostic, diagnostics));
        }
    }

    private void Report(Diagnostic diagnostic, List<Diagnostic> diagnostics)
    {
        if (diagnostics.Count < options.MaxDiagnostics)
        {
            diagnostics.Add(diagnostic);
            DiagnosticReported?.Invoke(diagnostic);
        }
    }

    private static IReadOnlyList<IDataSupplement> CreateSupplements(SourceProvider provider, ConfigurationManager manager)
    {
        var supplements = new List<IDataSupplement>();
        foreach (var sourceName in provider.SourceNames.ToArray())
        {
            using var source = provider.GetSource(sourceName, true);
            if (source.Name.Equals("TS", StringComparison.OrdinalIgnoreCase))
            {
                supplements.Add(GlobalDataSupplement.FromSource(source));
                continue;
            }

            foreach (var definition in manager.SupplementDefinitions)
            {
                if (!definition.Supplements(source.Details)) continue;
                var supplement = definition.Create(source);
                if (supplement is not null) supplements.Add(supplement);
            }
        }
        return supplements.AsReadOnly();
    }

    private void AddReferenceSources(SourceProvider provider)
    {
        foreach (var property in config.Properties)
        {
            if (!property.Key.StartsWith("reference=", StringComparison.OrdinalIgnoreCase)) continue;
            var name = property.Key["reference=".Length..].Trim();
            if (name.Length == 0 || string.IsNullOrWhiteSpace(property.Value)) continue;
            provider.Add(SourceOptions.FromFile(property.Value, name));
        }
    }

    private static IEnumerable<SourceOptions> RenameSources(IEnumerable<SourceOptions> sources, StandardType standardType)
    {
        foreach (var source in sources)
        {
            if (!standardType.IsCdisc() || string.IsNullOrWhiteSpace(source.Source))
            {
                yield return source;
                continue;
            }

            var fileName = Path.GetFileNameWithoutExtension(source.Source);
            if (string.IsNullOrWhiteSpace(fileName))
            {
                yield return source;
                continue;
            }

            var name = fileName.ToUpperInvariant();
            var isAdam = name.StartsWith("AD", StringComparison.Ordinal) || name.StartsWith("AX", StringComparison.Ordinal);
            var padding = name.StartsWith("AP", StringComparison.Ordinal) ? 2 :
                name.StartsWith("SUPP", StringComparison.Ordinal) || name.StartsWith("SQ", StringComparison.Ordinal) ? 4 : 0;
            var normalized = !isAdam && (name.Length == 3 + padding || name.Length == 4 + padding)
                ? name[..(2 + padding)]
                : name;
            yield return source.Copy(normalized, name);
        }
    }

    private static void AddSources(SourceProvider provider, IEnumerable<SourceOptions> sources) => provider.Add(sources);

    public void Dispose()
    {
        disposed = true;
    }
}
