using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;
using Pinnacle21.Validator.Api.Model;

namespace PatChes.Models;

[JsonConverter(typeof(JsonStringEnumConverter<CustomXptRuleSeverity>))]
public enum CustomXptRuleSeverity
{
    Error,
    Warning,
    Notice
}

[JsonConverter(typeof(JsonStringEnumConverter<CustomXptDataTypeScope>))]
public enum CustomXptDataTypeScope
{
    All,
    Sdtm,
    Adam
}

[JsonConverter(typeof(JsonStringEnumConverter<CustomXptDatasetScopeKind>))]
public enum CustomXptDatasetScopeKind
{
    All,
    Classes,
    Names,
    Wildcard
}

[JsonConverter(typeof(JsonStringEnumConverter<CustomXptVariableMatchKind>))]
public enum CustomXptVariableMatchKind
{
    Exact,
    DomainPrefix,
    Wildcard
}

[JsonConverter(typeof(JsonStringEnumConverter<CustomXptRuleCheckKind>))]
public enum CustomXptRuleCheckKind
{
    NotMissing,
    Regex,
    AllowedValues,
    Compare,
    MaxLength,
    Unique,
    CrossDatasetLookup,
    GroupConsistency
}

[JsonConverter(typeof(JsonStringEnumConverter<CustomXptConditionLogic>))]
public enum CustomXptConditionLogic
{
    And,
    Or
}

[JsonConverter(typeof(JsonStringEnumConverter<CustomXptConditionOperator>))]
public enum CustomXptConditionOperator
{
    Equals,
    NotEquals,
    In,
    NotIn,
    IsMissing,
    IsNotMissing,
    GreaterThan,
    GreaterThanOrEqual,
    LessThan,
    LessThanOrEqual,
    RegexMatch
}

[JsonConverter(typeof(JsonStringEnumConverter<CustomXptCompareTarget>))]
public enum CustomXptCompareTarget
{
    Constant,
    Variable
}

public sealed record CustomXptRuleCondition(
    string Variable,
    CustomXptConditionOperator Operator,
    CustomXptCompareTarget CompareTarget = CustomXptCompareTarget.Constant,
    string Value = "");

public sealed record CustomXptValidationRule(
    string Id,
    string Name,
    string Message,
    string Description,
    CustomXptRuleSeverity Severity = CustomXptRuleSeverity.Error,
    CustomXptDataTypeScope DataTypeScope = CustomXptDataTypeScope.All,
    bool IsEnabled = true,
    bool IsBuiltIn = false,
    CustomXptDatasetScopeKind DatasetScopeKind = CustomXptDatasetScopeKind.All,
    IReadOnlyList<string>? DatasetClasses = null,
    string DatasetNames = "",
    string DatasetWildcard = "",
    CustomXptVariableMatchKind VariableMatchKind = CustomXptVariableMatchKind.Exact,
    string VariablePattern = "",
    CustomXptRuleCheckKind CheckKind = CustomXptRuleCheckKind.NotMissing,
    bool IgnoreMissing = true,
    bool IgnoreCase = false,
    bool ReportMissingVariable = false,
    string RegexPattern = "",
    string AllowedValues = "",
    bool InvertAllowedValues = false,
    CustomXptConditionOperator CompareOperator = CustomXptConditionOperator.GreaterThanOrEqual,
    CustomXptCompareTarget CompareTarget = CustomXptCompareTarget.Constant,
    string CompareValue = "",
    int MaxLength = 200,
    CustomXptConditionLogic ConditionLogic = CustomXptConditionLogic.And,
    IReadOnlyList<CustomXptRuleCondition>? Conditions = null,
    string ReferenceDataset = "",
    string ReferenceVariables = "",
    bool InvertLookup = false,
    string GroupByVariables = "")
{
    public DiagnosticType ToDiagnosticType() => Severity switch
    {
        CustomXptRuleSeverity.Error => DiagnosticType.Error,
        CustomXptRuleSeverity.Warning => DiagnosticType.Warning,
        CustomXptRuleSeverity.Notice => DiagnosticType.Notice,
        _ => DiagnosticType.Warning
    };
}

public sealed record CustomXptRuleDryRunResult(
    int FilesChecked,
    int MatchingDatasets,
    IReadOnlyList<XptValidationFinding> Findings);

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(List<CustomXptValidationRule>))]
[JsonSerializable(typeof(CustomXptValidationRule))]
internal sealed partial class CustomXptRuleJsonContext : JsonSerializerContext;
