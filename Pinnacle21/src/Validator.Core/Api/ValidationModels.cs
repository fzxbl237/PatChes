using Pinnacle21.Validator.Api.Model;

namespace Pinnacle21.Validator.Api.Model
{
    public enum DiagnosticType { Reject, Error, Warning, Notice, Info }
    public sealed record RuleInstance(string Id, string Domain, string Context, string Message, DiagnosticType Type)
    {
        public string? Category { get; init; }
        public string? Description { get; init; }
        public string? PublisherId { get; init; }
        public IReadOnlyDictionary<string, string?> Metadata { get; init; } = new Dictionary<string, string?>();
    }
    public record DiagnosticLocation(string? SheetName, string? ColumnName, int Id);
    public sealed record Diagnostic(RuleInstance Rule, SourceDetails Source, DataDetails? Data, IReadOnlyDictionary<string, string?> Values, string? Description = null)
    {
        public long Timestamp { get; init; } = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        public IReadOnlyDictionary<string, string?> Properties { get; init; } = new Dictionary<string, string?>();
        public DiagnosticLocation? Locator { get; init; }
    }
    public sealed record RuleMetrics(string RuleId, string Domain, string Context, long Invoked, long Executed, long Failed);
    public sealed record ValidationResult(IReadOnlyList<Diagnostic> Diagnostics, IReadOnlyList<RuleMetrics> Metrics, IReadOnlyList<SourceDetails> Sources, TimeSpan Duration)
    {
        public bool CompletedSuccessfully { get; init; } = true;
        public Exception? Cause { get; init; }
        public bool IsValid => CompletedSuccessfully && Diagnostics.All(d => d.Rule.Type is not (DiagnosticType.Reject or DiagnosticType.Error));
    }
}

namespace Pinnacle21.Validator.Api
{
    public interface IDataValidator
    {
        IValidation Prepare(IEnumerable<SourceOptions> sources, ConfigOptions config, ValidationOptions? options = null);
        bool SupportsFeature(string feature);
    }
    public interface IDefineValidator
    {
        IValidation Prepare(SourceOptions source, ConfigOptions config, ValidationOptions? options = null);
        bool SupportsFeature(string feature);
    }
    public interface IValidation : IDisposable
    {
        event Action<Diagnostic>? DiagnosticReported;
        event Action<RuleMetrics>? RuleCompleted;
        ValidationResult Run(CancellationToken cancellationToken = default);
        Task<ValidationResult> RunAsync(CancellationToken cancellationToken = default);
    }
}
