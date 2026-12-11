using System.Diagnostics;
using Pinnacle21.Define.Validator.Report;
using Pinnacle21.Define.Validator.Resources;
using Pinnacle21.Validator.Api;
using Pinnacle21.Validator.Api.Model;

namespace Pinnacle21.Define.Validator;

public sealed class DefineValidator : IDefineValidator
{
    public IValidation Prepare(SourceOptions source, ConfigOptions config, ValidationOptions? options = null) => new ValidationImpl(source, config, options);
    public IValidation Prepare(SourceOptions source, ConfigOptions config, IReadOnlyDictionary<string, string> ruleIdMap) => new ValidationImpl(source, config, null, ruleIdMap);
    public IValidation Prepare(SourceOptions source, ConfigOptions config, ValidationOptions? options, TaskScheduler sharedScheduler) => new ValidationImpl(source, config, options, sharedScheduler: sharedScheduler);
    public bool SupportsFeature(string feature) => false;
}

public sealed class ValidationImpl : IValidation
{
    private readonly SourceOptions source;
    private readonly ConfigOptions config;
    private readonly ValidationOptions options;
    private readonly IReadOnlyDictionary<string, string>? ruleIdMap;
    private readonly TaskScheduler sharedScheduler;
    private bool disposed;
    public event Action<Diagnostic>? DiagnosticReported;
    public event Action<RuleMetrics>? RuleCompleted;
    public event Action<Rule>? RuleTemplateReported;

    public ValidationImpl(SourceOptions source, ConfigOptions config, ValidationOptions? options = null, IReadOnlyDictionary<string, string>? ruleIdMap = null, TaskScheduler? sharedScheduler = null)
    {
        this.source = source;
        this.config = config;
        this.options = options ?? new ValidationOptions();
        this.ruleIdMap = ruleIdMap;
        this.sharedScheduler = sharedScheduler ?? TaskScheduler.Default;
    }

    public ValidationResult Run(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        var timer = Stopwatch.StartNew();
        var sourceDetails = DefineStructureValidator.CreateSource(source.Source);
        var metrics = new WritableRuleMetricsImpl();
        IReadOnlyList<Diagnostic> diagnostics = [];
        Exception? cause = null;
        var completed = false;
        try
        {
            if (!File.Exists(source.Source)) throw new FileNotFoundException("Define.xml file does not exist.", source.Source);
            using var reader = new DefaultDefineLineReader(source.Source);
            var rules = RuleSet.ParseConfig(config, rule => Dispatch(RuleTemplateReported, rule));
            var transformer = new MessageTransformer(sourceDetails, rules, reader, ruleIdMap);
            completed = DefineStructureValidator.Validate(source.Source, config, transformer, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            diagnostics = transformer.GetDiagnostics().Take(Math.Max(0, options.MaxDiagnostics)).ToArray();
            foreach (var diagnostic in diagnostics)
            {
                cancellationToken.ThrowIfCancellationRequested();
                metrics.RecordFailure(diagnostic);
                Dispatch(DiagnosticReported, diagnostic);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception exception) { cause = exception; }
        var ruleMetrics = metrics.ToMetrics();
        foreach (var metric in ruleMetrics) Dispatch(RuleCompleted, metric);
        return new ValidationResult(diagnostics, ruleMetrics, [sourceDetails], timer.Elapsed) { CompletedSuccessfully = completed && cause is null, Cause = cause };
    }

    public Task<ValidationResult> RunAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        return Task.Factory.StartNew(() => Run(cancellationToken), cancellationToken, TaskCreationOptions.DenyChildAttach, sharedScheduler);
    }

    private static void Dispatch<T>(Action<T>? handlers, T value)
    {
        if (handlers is null) return;
        foreach (var handler in handlers.GetInvocationList().Cast<Action<T>>())
        {
            try { handler(value); }
            catch (Exception exception) { Trace.TraceError("Define validation listener failed: {0}", exception); }
        }
    }
    public void Dispose() => disposed = true;
}
