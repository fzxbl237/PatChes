using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using PatChes.Models;
using PatChes.Models.Enums;

namespace PatChes.Services.Interface;

public interface IXptValidationService
{
    Task<XptValidationSetup> GetSetupAsync(Project project, CdiscDataType dataType, CancellationToken cancellationToken);

    // Null indicates that the project has no uploaded XPT files of the selected type.
    Task<XptValidationRun?> ValidateAsync(Project project, CdiscDataType dataType, XptValidationConfig config,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<XptValidationCell>?> ReadRecordAsync(
        XptValidationFinding finding, CancellationToken cancellationToken = default);

    Task<CustomXptRuleDryRunResult?> TestCustomRuleAsync(
        Project project, CdiscDataType dataType, CustomXptValidationRule rule,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<CustomXptRuleDryRunResult?>(null);

    Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> GetUploadedDatasetVariablesAsync(
        Project project, CdiscDataType dataType, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyDictionary<string, IReadOnlyList<string>>>(new Dictionary<string, IReadOnlyList<string>>());
}

public interface ICustomXptRuleStore
{
    IReadOnlyList<CustomXptValidationRule> GetRules();
    void SaveRules(IReadOnlyList<CustomXptValidationRule> rules);
    IReadOnlyList<CustomXptValidationRule> ResetBuiltInRules();
}

public interface IXptValidationStore
{
    Task<XptValidationSnapshot?> LoadAsync(int projectId, CdiscDataType dataType, CancellationToken cancellationToken);
    Task SaveAsync(int projectId, CdiscDataType dataType, XptValidationSnapshot snapshot, CancellationToken cancellationToken);
}

public interface IXptValidationSummaryStore
{
    Task<XptValidationSummary?> LoadSummaryAsync(int projectId, CdiscDataType dataType, CancellationToken cancellationToken);

    // False means the displayed validation result is no longer current.
    Task<bool> TrySaveExplanationAsync(int projectId, CdiscDataType dataType, string revision,
        XptValidationIssueKey issue, string explanation, CancellationToken cancellationToken);
}
