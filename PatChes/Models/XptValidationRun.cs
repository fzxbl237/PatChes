using System;
using System.Collections.Generic;
using System.Linq;
using LiteDB;
using PatChes.Models.Enums;
using Pinnacle21.Validator.Api.Model;

namespace PatChes.Models;

public sealed record XptValidationConfig(string Engine, string DataStandard, string SdtmCtVersion, bool IncludeCustomRules = true);

public sealed record XptValidationEngineOption(string Name, IReadOnlyList<string> DataStandards);

public sealed record XptValidationSetup(CdiscDataType DataType, XptValidationConfig SuggestedConfig,
    IReadOnlyList<XptValidationEngineOption> Engines, IReadOnlyList<string> SdtmCtVersions);

public sealed record XptValidationRun(
    string Engine,
    string DataStandard,
    string DefineStandard,
    string SdtmCtVersion,
    string? AdamCtVersion,
    IReadOnlyList<XptValidationFinding> Findings);

public sealed record XptValidationSnapshot(XptValidationRun Run, DateTimeOffset CompletedAt);

public sealed record XptValidationIssueKey(bool IsDefine, string Source, string RuleId, DiagnosticType Severity, string Message)
{
    internal static XptValidationIssueKey From(XptValidationFinding finding) =>
        new(finding.IsDefine, finding.Source, finding.RuleId, finding.Severity, finding.DisplayMessage);

    internal static XptValidationIssueKey RawFrom(XptValidationFinding finding) =>
        new(finding.IsDefine, finding.Source, finding.RuleId, finding.Severity, finding.Message);
}

public sealed record XptValidationIssueSummary(XptValidationIssueKey Key, int Found, string Explanation);

public sealed record XptValidationSummary(DateTimeOffset CompletedAt, string Revision, IReadOnlyList<XptValidationIssueSummary> Issues);

public sealed record XptPhysicalRecord(ObjectId StorageId, int Number);

public sealed record XptValidationContext(string Name, string? Value);

public sealed record XptValidationCell(string Variable, string? Value, bool IsRelated);

public sealed record XptValidationFinding(
    bool IsDefine,
    string Source,
    string RuleId,
    DiagnosticType Severity,
    string Message,
    string? Description,
    IReadOnlyList<string> Variables,
    IReadOnlyList<XptValidationContext> Context,
    XptPhysicalRecord? Record)
{
    public string SourceKind => IsDefine ? "Define.xml" : "XPT";
    public bool HasContext => Context.Count != 0;
    public int? PhysicalRecordNumber => !IsDefine && Record is { Number: > 0 } record ? record.Number : null;
    public string VariableNames => Variables.Count == 0 ? "—" : string.Join(", ", Variables);
    public string DisplayMessage
    {
        get
        {
            if (!Message.Contains("%Variable%", StringComparison.Ordinal))
                return Message;

            var variable = Variables.Count == 1
                ? Variables[0]
                : Context.FirstOrDefault(item => item.Name.Equals("VARIABLE", StringComparison.OrdinalIgnoreCase))?.Value;
            return string.IsNullOrWhiteSpace(variable)
                ? Message
                : Message.Replace("%Variable%", variable, StringComparison.Ordinal);
        }
    }
    public string? ContextValues
    {
        get
        {
            if (Context.Count == 0)
                return null;

            var hasAnyValue = false;
            var values = new string[Context.Count];
            for (var i = 0; i < Context.Count; i++)
            {
                var value = Context[i].Value;
                if (!string.IsNullOrEmpty(value))
                    hasAnyValue = true;
                values[i] = value ?? string.Empty;
            }

            return hasAnyValue ? string.Join(", ", values) : null;
        }
    }
}
