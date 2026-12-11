using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using PatChes.Models;
using PatChes.Services.Interface;

namespace PatChes.Services;

public sealed class CustomXptRuleStore : ICustomXptRuleStore
{
    private readonly string? _filePath;
    private readonly object _sync = new();
    private List<CustomXptValidationRule>? _cached;

    public static ICustomXptRuleStore BuiltInOnly { get; } = new CustomXptRuleStore(filePath: null);

    public CustomXptRuleStore()
        : this(ResolveDefaultFilePath())
    {
    }

    internal CustomXptRuleStore(string? filePath)
    {
        _filePath = filePath;
    }

    public static IReadOnlyList<CustomXptValidationRule> CreateBuiltInRules() =>
    [
        new CustomXptValidationRule(
            Id: CustomXptValidationRules.ToxgrRuleId,
            Name: "--TOXGR 毒性分级必须为 1-5",
            Message: "{Variable} value must be a digit from 1 to 5",
            Description: "All --TOXGR variables must be formatted as a single digit from 1 to 5 (regex: ^[1-5]$).",
            Severity: CustomXptRuleSeverity.Error,
            DataTypeScope: CustomXptDataTypeScope.All,
            IsEnabled: true,
            IsBuiltIn: true,
            DatasetScopeKind: CustomXptDatasetScopeKind.All,
            VariableMatchKind: CustomXptVariableMatchKind.DomainPrefix,
            VariablePattern: "--TOXGR",
            CheckKind: CustomXptRuleCheckKind.Regex,
            IgnoreMissing: true,
            IgnoreCase: false,
            RegexPattern: "^[1-5]$"),
        new CustomXptValidationRule(
            Id: CustomXptValidationRules.FindingsVisitRuleId,
            Name: "Findings 域 VISIT 不能为空",
            Message: "VISIT value is missing",
            Description: "VISIT must not be missing in Findings domains.",
            Severity: CustomXptRuleSeverity.Warning,
            DataTypeScope: CustomXptDataTypeScope.Sdtm,
            IsEnabled: true,
            IsBuiltIn: true,
            DatasetScopeKind: CustomXptDatasetScopeKind.Classes,
            DatasetClasses: ["FINDINGS", "FINDINGS ABOUT"],
            VariableMatchKind: CustomXptVariableMatchKind.Exact,
            VariablePattern: "VISIT",
            CheckKind: CustomXptRuleCheckKind.NotMissing,
            ReportMissingVariable: true),
        new CustomXptValidationRule(
            Id: CustomXptValidationRules.FindingsVisitNumRuleId,
            Name: "Findings 域 VISITNUM 不能为空",
            Message: "VISITNUM value is missing",
            Description: "VISITNUM must not be missing in Findings domains.",
            Severity: CustomXptRuleSeverity.Warning,
            DataTypeScope: CustomXptDataTypeScope.Sdtm,
            IsEnabled: true,
            IsBuiltIn: true,
            DatasetScopeKind: CustomXptDatasetScopeKind.Classes,
            DatasetClasses: ["FINDINGS", "FINDINGS ABOUT"],
            VariableMatchKind: CustomXptVariableMatchKind.Exact,
            VariablePattern: "VISITNUM",
            CheckKind: CustomXptRuleCheckKind.NotMissing,
            ReportMissingVariable: true)
    ];

    public IReadOnlyList<CustomXptValidationRule> GetRules()
    {
        lock (_sync)
        {
            _cached ??= LoadOrSeedRules();
            return _cached.ToArray();
        }
    }

    public void SaveRules(IReadOnlyList<CustomXptValidationRule> rules)
    {
        ArgumentNullException.ThrowIfNull(rules);
        lock (_sync)
        {
            var normalized = rules.Select(NormalizeRule).ToList();
            _cached = normalized;
            Persist(normalized);
        }
    }

    public IReadOnlyList<CustomXptValidationRule> ResetBuiltInRules()
    {
        lock (_sync)
        {
            var current = _cached ?? LoadOrSeedRules();
            var builtIns = CreateBuiltInRules();
            var builtInIds = builtIns.Select(r => r.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var customRules = current.Where(r => !r.IsBuiltIn && !builtInIds.Contains(r.Id)).ToList();
            var merged = builtIns.Concat(customRules).Select(NormalizeRule).ToList();
            _cached = merged;
            Persist(merged);
            return merged.ToArray();
        }
    }

    private List<CustomXptValidationRule> LoadOrSeedRules()
    {
        var defaults = CreateBuiltInRules();
        if (string.IsNullOrWhiteSpace(_filePath) || !File.Exists(_filePath))
            return defaults.Select(NormalizeRule).ToList();

        try
        {
            var json = File.ReadAllText(_filePath);
            var loaded = JsonSerializer.Deserialize(json, CustomXptRuleJsonContext.Default.ListCustomXptValidationRule);
            if (loaded is null || loaded.Count == 0)
                return defaults.Select(NormalizeRule).ToList();

            var merged = loaded.Select(NormalizeRule).ToList();
            var existingIds = merged.Select(r => r.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var builtIn in defaults)
            {
                if (!existingIds.Contains(builtIn.Id))
                    merged.Insert(0, NormalizeRule(builtIn));
            }
            return merged;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return defaults.Select(NormalizeRule).ToList();
        }
    }

    private void Persist(List<CustomXptValidationRule> rules)
    {
        if (string.IsNullOrWhiteSpace(_filePath))
            return;

        var directory = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        var json = JsonSerializer.Serialize(rules, CustomXptRuleJsonContext.Default.ListCustomXptValidationRule);
        File.WriteAllText(_filePath, json);
    }

    private static CustomXptValidationRule NormalizeRule(CustomXptValidationRule rule) => rule with
    {
        Id = rule.Id?.Trim() ?? string.Empty,
        Name = rule.Name?.Trim() ?? string.Empty,
        Message = rule.Message?.Trim() ?? string.Empty,
        Description = rule.Description?.Trim() ?? string.Empty,
        DatasetClasses = (rule.DatasetClasses ?? []).Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
        DatasetNames = rule.DatasetNames?.Trim() ?? string.Empty,
        DatasetWildcard = rule.DatasetWildcard?.Trim() ?? string.Empty,
        VariablePattern = rule.VariablePattern?.Trim() ?? string.Empty,
        RegexPattern = rule.RegexPattern ?? string.Empty,
        AllowedValues = rule.AllowedValues?.Trim() ?? string.Empty,
        CompareValue = rule.CompareValue?.Trim() ?? string.Empty,
        MaxLength = rule.MaxLength > 0 ? rule.MaxLength : 200,
        ReferenceDataset = rule.ReferenceDataset?.Trim() ?? string.Empty,
        ReferenceVariables = rule.ReferenceVariables?.Trim() ?? string.Empty,
        GroupByVariables = rule.GroupByVariables?.Trim() ?? string.Empty,
        Conditions = (rule.Conditions ?? [])
            .Where(c => !string.IsNullOrWhiteSpace(c.Variable))
            .Select(c => c with { Variable = c.Variable.Trim(), Value = c.Value?.Trim() ?? string.Empty })
            .ToArray()
    };

    private static string ResolveDefaultFilePath()
    {
        var appFolder = App.GetDataDirectoryOverride() ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CdiscDataset");
        return Path.Combine(appFolder, "custom-xpt-rules.json");
    }
}
