using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml.Linq;
using PatChes.Models;
using PatChes.Models.Enums;
using Pinnacle21.Validator.Api.Model;
using Pinnacle21.Validator.Data;

namespace PatChes.Services;

internal static partial class CustomXptValidationRules
{
    internal const string ToxgrRuleId = "KT0001";
    internal const string FindingsVisitRuleId = "KT0002";
    internal const string FindingsVisitNumRuleId = "KT0003";

    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(1);

    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9]TESTCD$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FindingsTestcdVariablePattern();

    internal static IReadOnlyList<string> ValidateRule(CustomXptValidationRule rule)
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(rule.Id))
            errors.Add("规则编号不能为空。");
        if (string.IsNullOrWhiteSpace(rule.VariablePattern))
            errors.Add("目标变量不能为空。");

        if (rule.DatasetScopeKind == CustomXptDatasetScopeKind.Classes &&
            (rule.DatasetClasses is null || rule.DatasetClasses.Count == 0))
            errors.Add("请至少选择一个 SDTM 域类别。");
        if (rule.DatasetScopeKind == CustomXptDatasetScopeKind.Names &&
            SplitTokens(rule.DatasetNames).Length == 0)
            errors.Add("请填写至少一个数据集名称。");
        if (rule.DatasetScopeKind == CustomXptDatasetScopeKind.Wildcard &&
            string.IsNullOrWhiteSpace(rule.DatasetWildcard))
            errors.Add("请填写数据集通配符。");

        switch (rule.CheckKind)
        {
            case CustomXptRuleCheckKind.Regex:
                if (string.IsNullOrWhiteSpace(rule.RegexPattern))
                    errors.Add("正则表达式不能为空。");
                else if (!TryCreateRegex(rule.RegexPattern, rule.IgnoreCase, out _, out var regexError))
                    errors.Add($"正则表达式语法无效：{regexError}");
                break;
            case CustomXptRuleCheckKind.AllowedValues:
                if (SplitTokens(rule.AllowedValues).Length == 0)
                    errors.Add("请填写至少一个枚举值。");
                break;
            case CustomXptRuleCheckKind.Compare:
                if (string.IsNullOrWhiteSpace(rule.CompareValue))
                    errors.Add(rule.CompareTarget == CustomXptCompareTarget.Variable
                        ? "请填写要对比的目标变量名。"
                        : "请填写要对比的固定值。");
                break;
            case CustomXptRuleCheckKind.MaxLength:
                if (rule.MaxLength <= 0)
                    errors.Add("最大长度必须大于 0。");
                break;
            case CustomXptRuleCheckKind.CrossDatasetLookup:
                if (string.IsNullOrWhiteSpace(rule.ReferenceDataset))
                    errors.Add("请填写参考数据集名称（如 DM、SV）。");
                var refVars = SplitTokens(rule.ReferenceVariables);
                var targetVars = SplitTokens(rule.VariablePattern);
                if (refVars.Length > 1 &&
                    rule.VariableMatchKind == CustomXptVariableMatchKind.Exact &&
                    targetVars.Length != refVars.Length)
                {
                    errors.Add("参考变量数量需与目标变量数量一致，或留空以同名匹配。");
                }
                break;
            case CustomXptRuleCheckKind.GroupConsistency:
                if (SplitTokens(rule.GroupByVariables).Length == 0)
                    errors.Add("请填写分组键变量（如 --TESTCD、VISITNUM）。");
                break;
        }

        if (rule.Conditions is not null)
        {
            foreach (var condition in rule.Conditions)
            {
                if (string.IsNullOrWhiteSpace(condition.Variable))
                    continue;
                if (condition.Operator == CustomXptConditionOperator.RegexMatch)
                {
                    if (string.IsNullOrWhiteSpace(condition.Value))
                        errors.Add($"前置条件 {condition.Variable} 的正则表达式不能为空。");
                    else if (!TryCreateRegex(condition.Value, ignoreCase: false, out _, out var condError))
                        errors.Add($"前置条件 {condition.Variable} 正则语法无效：{condError}");
                }
            }
        }

        return errors;
    }

    internal static string BuildSummary(CustomXptValidationRule rule)
    {
        var dataTypeText = rule.DataTypeScope switch
        {
            CustomXptDataTypeScope.Sdtm => "SDTM",
            CustomXptDataTypeScope.Adam => "ADaM",
            _ => "SDTM / ADaM"
        };

        var datasetText = rule.DatasetScopeKind switch
        {
            CustomXptDatasetScopeKind.Classes => rule.DatasetClasses is { Count: > 0 }
                ? $"{string.Join(" / ", rule.DatasetClasses)} 域"
                : "未选定域类别",
            CustomXptDatasetScopeKind.Names => string.IsNullOrWhiteSpace(rule.DatasetNames)
                ? "未指定数据集"
                : $"数据集 {rule.DatasetNames}",
            CustomXptDatasetScopeKind.Wildcard => string.IsNullOrWhiteSpace(rule.DatasetWildcard)
                ? "未指定通配符"
                : $"匹配 {rule.DatasetWildcard} 的数据集",
            _ => "全部数据集"
        };

        var variableText = string.IsNullOrWhiteSpace(rule.VariablePattern)
            ? "(未指定变量)"
            : rule.VariableMatchKind switch
            {
                CustomXptVariableMatchKind.DomainPrefix => $"所有 {NormalizeDomainPrefixDisplay(rule.VariablePattern)} 变量",
                CustomXptVariableMatchKind.Wildcard => $"匹配 {rule.VariablePattern} 的变量",
                _ => rule.VariablePattern
            };

        var conditionText = string.Empty;
        var activeConditions = (rule.Conditions ?? []).Where(c => !string.IsNullOrWhiteSpace(c.Variable)).ToArray();
        if (activeConditions.Length > 0)
        {
            var joiner = rule.ConditionLogic == CustomXptConditionLogic.Or ? " 或 " : " 且 ";
            var parts = activeConditions.Select(FormatCondition);
            conditionText = $"当 {string.Join(joiner, parts)} 时，";
        }

        var checkText = rule.CheckKind switch
        {
            CustomXptRuleCheckKind.NotMissing => rule.ReportMissingVariable
                ? "不能为空（缺列时也提示）"
                : "不能为空",
            CustomXptRuleCheckKind.Regex => $"须匹配正则 `{rule.RegexPattern}`" + (rule.IgnoreMissing ? "（忽略空值）" : ""),
            CustomXptRuleCheckKind.AllowedValues => (rule.InvertAllowedValues ? "不能为 " : "必须属于 ") + $"[{rule.AllowedValues}]" + (rule.IgnoreMissing ? "（忽略空值）" : ""),
            CustomXptRuleCheckKind.Compare => $"须 {FormatOperator(rule.CompareOperator)} " +
                (rule.CompareTarget == CustomXptCompareTarget.Variable ? $"变量 {rule.CompareValue}" : rule.CompareValue) +
                (rule.IgnoreMissing ? "（忽略空值）" : ""),
            CustomXptRuleCheckKind.MaxLength => $"字符长度不能超过 {rule.MaxLength}",
            CustomXptRuleCheckKind.Unique => "组合值在数据集内必须唯一",
            CustomXptRuleCheckKind.CrossDatasetLookup =>
                (rule.InvertLookup ? "不能存在于" : "必须存在于") +
                $"参考数据集 {(string.IsNullOrWhiteSpace(rule.ReferenceDataset) ? "(未指定)" : rule.ReferenceDataset)}" +
                $"（{(string.IsNullOrWhiteSpace(rule.ReferenceVariables) ? "同名列" : $"列 {rule.ReferenceVariables}")}）" +
                (rule.IgnoreMissing ? "（忽略空值）" : ""),
            CustomXptRuleCheckKind.GroupConsistency =>
                $"在同一 {(string.IsNullOrWhiteSpace(rule.GroupByVariables) ? "(未指定分组键)" : rule.GroupByVariables)} 分组内必须保持一致" +
                (rule.IgnoreMissing ? "（忽略空值）" : ""),
            _ => string.Empty
        };

        return $"对 {dataTypeText} 的{datasetText}，{conditionText}检查 {variableText} {checkText}，违规报 {rule.Severity}。";
    }

    internal static IReadOnlyList<XptValidationFinding> Evaluate(
        IReadOnlyDictionary<string, ProjectFile> stagedFiles,
        CdiscDataType dataType,
        XDocument? defineDocument,
        XDocument? standardDocument,
        CancellationToken cancellationToken,
        IReadOnlyList<CustomXptValidationRule>? rules = null)
    {
        var activeRules = (rules ?? CustomXptRuleStore.CreateBuiltInRules())
            .Where(rule => rule.IsEnabled && MatchesDataType(rule.DataTypeScope, dataType))
            .ToArray();
        if (activeRules.Length == 0 || stagedFiles.Count == 0)
            return [];

        return EvaluateCore(stagedFiles, dataType, defineDocument, standardDocument, activeRules, cancellationToken).Findings;
    }

    internal static CustomXptRuleDryRunResult EvaluateDryRun(
        IReadOnlyDictionary<string, ProjectFile> stagedFiles,
        CdiscDataType dataType,
        XDocument? defineDocument,
        XDocument? standardDocument,
        CustomXptValidationRule rule,
        CancellationToken cancellationToken)
    {
        if (!MatchesDataType(rule.DataTypeScope, dataType))
            return new CustomXptRuleDryRunResult(stagedFiles.Count, 0, []);

        return EvaluateCore(stagedFiles, dataType, defineDocument, standardDocument, [rule], cancellationToken);
    }

    private static CustomXptRuleDryRunResult EvaluateCore(
        IReadOnlyDictionary<string, ProjectFile> stagedFiles,
        CdiscDataType dataType,
        XDocument? defineDocument,
        XDocument? standardDocument,
        IReadOnlyList<CustomXptValidationRule> rules,
        CancellationToken cancellationToken)
    {
        var findings = new List<XptValidationFinding>();
        var entryFactory = new DataEntryFactory();
        var defineClasses = dataType == CdiscDataType.Sdtm ? ReadDatasetClasses(defineDocument) : null;
        var standardClasses = dataType == CdiscDataType.Sdtm ? ReadDatasetClasses(standardDocument) : null;
        var datasetPathLookup = stagedFiles
            .GroupBy(kv => Path.GetFileNameWithoutExtension(kv.Value.FileName), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().Key, StringComparer.OrdinalIgnoreCase);
        var lookupCache = new Dictionary<string, HashSet<string>?>(StringComparer.Ordinal);
        var compiledRules = rules
            .Select(CompileRule)
            .Where(compiled => compiled is not null)
            .Cast<CompiledRule>()
            .ToArray();

        if (compiledRules.Length == 0)
            return new CustomXptRuleDryRunResult(stagedFiles.Count, 0, findings);

        var matchingDatasets = 0;

        foreach (var (path, file) in stagedFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var source = new SasTransportDataSource(
                SourceOptions.FromFile(path, type: SourceType.SasTransport),
                entryFactory);

            var variables = source.GetVariables();
            var datasetName = Path.GetFileNameWithoutExtension(file.FileName);
            var datasetClass = dataType == CdiscDataType.Sdtm
                ? ResolveDatasetClass(datasetName, variables, defineClasses, standardClasses)
                : null;

            var datasetRules = new List<DatasetBoundRule>();
            foreach (var compiled in compiledRules)
            {
                if (!MatchesDatasetScope(compiled.Rule, datasetName, datasetClass, variables))
                    continue;

                var bound = BindRuleToDataset(
                    compiled,
                    file,
                    variables,
                    datasetName,
                    datasetClass,
                    datasetPathLookup,
                    lookupCache,
                    entryFactory,
                    cancellationToken,
                    findings);
                if (bound is not null)
                    datasetRules.Add(bound);
            }

            if (datasetRules.Count == 0)
                continue;

            matchingDatasets++;

            while (source.HasRecords)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var batch = source.GetRecords(256);
                if (batch.Count == 0)
                    break;

                foreach (var record in batch)
                {
                    var physicalRecord = record.DataDetails.PhysicalRecord is > 0
                        ? new XptPhysicalRecord(file.StorageId, record.DataDetails.PhysicalRecord.Value)
                        : null;

                    foreach (var bound in datasetRules)
                    {
                        if (!EvaluateConditions(bound, record, entryFactory))
                            continue;

                        EvaluateRecordRule(bound, file, record, physicalRecord, entryFactory, findings);
                    }
                }
            }

            FinalizeDatasetRules(datasetRules, file, findings);
        }

        return new CustomXptRuleDryRunResult(stagedFiles.Count, matchingDatasets, findings);
    }

    private static DatasetBoundRule? BindRuleToDataset(
        CompiledRule compiled,
        ProjectFile file,
        IReadOnlyList<string> variables,
        string datasetName,
        string? datasetClass,
        Dictionary<string, string> datasetPathLookup,
        Dictionary<string, HashSet<string>?> lookupCache,
        DataEntryFactory entryFactory,
        CancellationToken cancellationToken,
        List<XptValidationFinding> findings)
    {
        var rule = compiled.Rule;
        var matchedVariables = MatchVariables(rule, variables);

        if (rule.CheckKind == CustomXptRuleCheckKind.NotMissing &&
            rule.ReportMissingVariable &&
            rule.VariableMatchKind == CustomXptVariableMatchKind.Exact)
        {
            var requested = SplitTokens(rule.VariablePattern);
            var actualSet = variables.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var isFindingsScope = rule.DatasetScopeKind == CustomXptDatasetScopeKind.Classes &&
                                  (rule.DatasetClasses ?? []).Any(IsFindingsClass);
            foreach (var name in requested)
            {
                if (!actualSet.Contains(name))
                {
                    var message = isFindingsScope
                        ? $"{name} variable is missing in Findings domain"
                        : $"{name} variable is missing";
                    findings.Add(new XptValidationFinding(
                        IsDefine: false,
                        Source: file.FileName,
                        RuleId: rule.Id,
                        Severity: rule.ToDiagnosticType(),
                        Message: message,
                        Description: ResolveDescription(rule),
                        Variables: [name],
                        Context: [new XptValidationContext(name, string.Empty)],
                        Record: null));
                }
            }
        }

        if (matchedVariables.Length == 0)
            return null;

        var boundConditions = compiled.Conditions
            .Select(cond => new BoundCondition(
                cond,
                ResolveSingleVariable(cond.Source.Variable, variables, datasetName),
                cond.Source.CompareTarget == CustomXptCompareTarget.Variable
                    ? ResolveSingleVariable(cond.Source.Value, variables, datasetName)
                    : null))
            .ToArray();

        string? compareTargetVariable = null;
        if (rule.CheckKind == CustomXptRuleCheckKind.Compare &&
            rule.CompareTarget == CustomXptCompareTarget.Variable)
        {
            compareTargetVariable = ResolveSingleVariable(rule.CompareValue, variables, datasetName);
            if (compareTargetVariable is null)
                return null;
        }

        HashSet<string>? lookupKeys = null;
        var isCompositeLookup = false;
        if (rule.CheckKind == CustomXptRuleCheckKind.CrossDatasetLookup)
        {
            if (rule.DatasetScopeKind != CustomXptDatasetScopeKind.Names &&
                datasetName.Equals(rule.ReferenceDataset, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            if (!datasetPathLookup.TryGetValue(rule.ReferenceDataset, out var refPath))
                return null;

            var explicitRefVars = SplitTokens(rule.ReferenceVariables);
            var refVarNames = explicitRefVars.Length == 0 ? matchedVariables : explicitRefVars;
            if (refVarNames.Length == matchedVariables.Length && refVarNames.Length > 1)
            {
                isCompositeLookup = true;
            }
            else if (refVarNames.Length != 1)
            {
                return null;
            }

            lookupKeys = LoadReferenceLookupKeys(
                rule.ReferenceDataset,
                refPath,
                refVarNames,
                rule.IgnoreCase,
                lookupCache,
                entryFactory,
                cancellationToken);
            if (lookupKeys is null)
                return null;
        }

        string[]? groupByVariables = null;
        Dictionary<(string TargetVariable, string GroupKey), GroupBucket>? groupBuckets = null;
        if (rule.CheckKind == CustomXptRuleCheckKind.GroupConsistency)
        {
            var requestedGroupVars = SplitTokens(rule.GroupByVariables);
            var resolvedGroupVars = new List<string>(requestedGroupVars.Length);
            foreach (var rawGroupVar in requestedGroupVars)
            {
                var resolved = ResolveSingleVariable(rawGroupVar, variables, datasetName);
                if (resolved is null)
                    return null;
                resolvedGroupVars.Add(resolved);
            }

            if (resolvedGroupVars.Count == 0)
                return null;

            groupByVariables = resolvedGroupVars.ToArray();
            groupBuckets = new Dictionary<(string TargetVariable, string GroupKey), GroupBucket>();
        }

        return new DatasetBoundRule(
            compiled,
            matchedVariables,
            boundConditions,
            compareTargetVariable,
            rule.CheckKind == CustomXptRuleCheckKind.Unique ? new HashSet<string>(StringComparer.Ordinal) : null,
            lookupKeys,
            isCompositeLookup,
            groupByVariables,
            groupBuckets);
    }

    private static void EvaluateRecordRule(
        DatasetBoundRule bound,
        ProjectFile file,
        IDataRecord record,
        XptPhysicalRecord? physicalRecord,
        DataEntryFactory entryFactory,
        List<XptValidationFinding> findings)
    {
        var rule = bound.Compiled.Rule;
        var severity = rule.ToDiagnosticType();
        var description = ResolveDescription(rule);

        if (rule.CheckKind == CustomXptRuleCheckKind.Unique)
        {
            var keyParts = new string[bound.TargetVariables.Length];
            var contexts = new XptValidationContext[bound.TargetVariables.Length];
            var hasMissing = false;
            for (var i = 0; i < bound.TargetVariables.Length; i++)
            {
                var variable = bound.TargetVariables[i];
                var entry = record.GetValue(variable);
                if (IsMissingValue(entry))
                    hasMissing = true;
                var text = entry.HasValue ? entry.ToString() : string.Empty;
                keyParts[i] = $"{text.Length}:{text}";
                contexts[i] = new XptValidationContext(variable, text);
            }

            if (hasMissing && rule.IgnoreMissing)
                return;

            var compositeKey = string.Join("|", keyParts);
            if (!bound.SeenUniqueKeys!.Add(compositeKey))
            {
                var varsText = string.Join(", ", bound.TargetVariables);
                findings.Add(new XptValidationFinding(
                    IsDefine: false,
                    Source: file.FileName,
                    RuleId: rule.Id,
                    Severity: severity,
                    Message: FormatMessage(rule, varsText, $"Duplicate values for {varsText}"),
                    Description: description,
                    Variables: bound.TargetVariables,
                    Context: contexts,
                    Record: physicalRecord));
            }
            return;
        }

        if (rule.CheckKind == CustomXptRuleCheckKind.CrossDatasetLookup && bound.IsCompositeLookup)
        {
            var rawValues = new string[bound.TargetVariables.Length];
            var contexts = new XptValidationContext[bound.TargetVariables.Length];
            var hasMissing = false;
            for (var i = 0; i < bound.TargetVariables.Length; i++)
            {
                var variable = bound.TargetVariables[i];
                var entry = record.GetValue(variable);
                if (IsMissingValue(entry))
                    hasMissing = true;
                var text = entry.HasValue ? entry.ToString() : string.Empty;
                rawValues[i] = text;
                contexts[i] = new XptValidationContext(variable, text);
            }

            if (hasMissing && rule.IgnoreMissing)
                return;

            var key = BuildNormalizedKey(rawValues, rule.IgnoreCase);
            var exists = bound.LookupKeys!.Contains(key);
            var passed = rule.InvertLookup ? !exists : exists;
            if (!passed)
            {
                var varsText = string.Join(", ", bound.TargetVariables);
                var fallback = rule.InvertLookup
                    ? $"{varsText} values must not exist in {rule.ReferenceDataset}"
                    : $"{varsText} values not found in {rule.ReferenceDataset}";
                findings.Add(new XptValidationFinding(
                    IsDefine: false,
                    Source: file.FileName,
                    RuleId: rule.Id,
                    Severity: severity,
                    Message: FormatMessage(rule, varsText, fallback),
                    Description: description,
                    Variables: bound.TargetVariables,
                    Context: contexts,
                    Record: physicalRecord));
            }
            return;
        }

        if (rule.CheckKind == CustomXptRuleCheckKind.GroupConsistency)
        {
            var groupVars = bound.GroupByVariables!;
            var groupValues = new string[groupVars.Length];
            var groupContexts = new XptValidationContext[groupVars.Length];
            var groupHasMissing = false;
            for (var i = 0; i < groupVars.Length; i++)
            {
                var gv = groupVars[i];
                var gEntry = record.GetValue(gv);
                if (IsMissingValue(gEntry))
                    groupHasMissing = true;
                var text = gEntry.HasValue ? gEntry.ToString() : string.Empty;
                groupValues[i] = text;
                groupContexts[i] = new XptValidationContext(gv, text);
            }

            if (groupHasMissing && rule.IgnoreMissing)
                return;

            var groupKey = BuildNormalizedKey(groupValues, rule.IgnoreCase);
            foreach (var variable in bound.TargetVariables)
            {
                var entry = record.GetValue(variable);
                if (IsMissingValue(entry) && rule.IgnoreMissing)
                    continue;

                var text = entry.HasValue ? entry.ToString() : string.Empty;
                var bucketKey = (variable, groupKey);
                if (!bound.GroupBuckets!.TryGetValue(bucketKey, out var bucket))
                {
                    bucket = new GroupBucket(groupContexts, []);
                    bound.GroupBuckets[bucketKey] = bucket;
                }
                bucket.Rows.Add((physicalRecord, text));
            }
            return;
        }

        foreach (var variable in bound.TargetVariables)
        {
            var entry = record.GetValue(variable);
            var isMissing = IsMissingValue(entry);
            var rawValue = entry.HasValue ? entry.ToString() : string.Empty;

            switch (rule.CheckKind)
            {
                case CustomXptRuleCheckKind.NotMissing:
                    if (isMissing)
                    {
                        findings.Add(new XptValidationFinding(
                            IsDefine: false,
                            Source: file.FileName,
                            RuleId: rule.Id,
                            Severity: severity,
                            Message: FormatMessage(rule, variable, $"{variable} value is missing"),
                            Description: description,
                            Variables: [variable],
                            Context: [new XptValidationContext(variable, string.Empty)],
                            Record: physicalRecord));
                    }
                    break;

                case CustomXptRuleCheckKind.Regex:
                    if (isMissing && rule.IgnoreMissing)
                        continue;
                    if (!SafeRegexIsMatch(bound.Compiled.CheckRegex!, rawValue))
                    {
                        findings.Add(new XptValidationFinding(
                            IsDefine: false,
                            Source: file.FileName,
                            RuleId: rule.Id,
                            Severity: severity,
                            Message: FormatMessage(rule, variable, $"{variable} value does not match pattern {rule.RegexPattern}"),
                            Description: description,
                            Variables: [variable],
                            Context: [new XptValidationContext(variable, rawValue)],
                            Record: physicalRecord));
                    }
                    break;

                case CustomXptRuleCheckKind.AllowedValues:
                    if (isMissing && rule.IgnoreMissing)
                        continue;
                    var contains = bound.Compiled.AllowedSet!.Contains(rawValue);
                    var passed = rule.InvertAllowedValues ? !contains : contains;
                    if (!passed)
                    {
                        var fallback = rule.InvertAllowedValues
                            ? $"{variable} value '{rawValue}' is not allowed"
                            : $"{variable} value '{rawValue}' is not in allowed values";
                        findings.Add(new XptValidationFinding(
                            IsDefine: false,
                            Source: file.FileName,
                            RuleId: rule.Id,
                            Severity: severity,
                            Message: FormatMessage(rule, variable, fallback),
                            Description: description,
                            Variables: [variable],
                            Context: [new XptValidationContext(variable, rawValue)],
                            Record: physicalRecord));
                    }
                    break;

                case CustomXptRuleCheckKind.Compare:
                    if (isMissing && rule.IgnoreMissing)
                        continue;
                    DataEntry rhsEntry;
                    IReadOnlyList<string> vars;
                    IReadOnlyList<XptValidationContext> ctx;
                    if (rule.CompareTarget == CustomXptCompareTarget.Variable)
                    {
                        rhsEntry = record.GetValue(bound.CompareTargetVariable!);
                        if (IsMissingValue(rhsEntry) && rule.IgnoreMissing)
                            continue;
                        vars = string.Equals(variable, bound.CompareTargetVariable, StringComparison.OrdinalIgnoreCase)
                            ? [variable]
                            : [variable, bound.CompareTargetVariable!];
                        ctx =
                        [
                            new XptValidationContext(variable, rawValue),
                            new XptValidationContext(bound.CompareTargetVariable!, rhsEntry.HasValue ? rhsEntry.ToString() : string.Empty)
                        ];
                    }
                    else
                    {
                        rhsEntry = bound.Compiled.CompareConstantEntry ?? entryFactory.Create(rule.CompareValue);
                        vars = [variable];
                        ctx = [new XptValidationContext(variable, rawValue)];
                    }

                    if (!CompareEntries(entry, rhsEntry, rule.CompareOperator, !rule.IgnoreCase))
                    {
                        var rhsLabel = rule.CompareTarget == CustomXptCompareTarget.Variable
                            ? bound.CompareTargetVariable!
                            : rule.CompareValue;
                        findings.Add(new XptValidationFinding(
                            IsDefine: false,
                            Source: file.FileName,
                            RuleId: rule.Id,
                            Severity: severity,
                            Message: FormatMessage(rule, variable, $"{variable} must be {FormatOperator(rule.CompareOperator)} {rhsLabel}"),
                            Description: description,
                            Variables: vars,
                            Context: ctx,
                            Record: physicalRecord));
                    }
                    break;

                case CustomXptRuleCheckKind.MaxLength:
                    if (isMissing && rule.IgnoreMissing)
                        continue;
                    if (rawValue.Length > rule.MaxLength)
                    {
                        findings.Add(new XptValidationFinding(
                            IsDefine: false,
                            Source: file.FileName,
                            RuleId: rule.Id,
                            Severity: severity,
                            Message: FormatMessage(rule, variable, $"{variable} length exceeds {rule.MaxLength} characters"),
                            Description: description,
                            Variables: [variable],
                            Context: [new XptValidationContext(variable, rawValue)],
                            Record: physicalRecord));
                    }
                    break;

                case CustomXptRuleCheckKind.CrossDatasetLookup:
                    if (isMissing && rule.IgnoreMissing)
                        continue;
                    var singleKey = BuildNormalizedKey([rawValue], rule.IgnoreCase);
                    var found = bound.LookupKeys!.Contains(singleKey);
                    var lookupPassed = rule.InvertLookup ? !found : found;
                    if (!lookupPassed)
                    {
                        var fallback = rule.InvertLookup
                            ? $"{variable} value '{rawValue}' must not exist in {rule.ReferenceDataset}"
                            : $"{variable} value '{rawValue}' not found in {rule.ReferenceDataset}";
                        findings.Add(new XptValidationFinding(
                            IsDefine: false,
                            Source: file.FileName,
                            RuleId: rule.Id,
                            Severity: severity,
                            Message: FormatMessage(rule, variable, fallback),
                            Description: description,
                            Variables: [variable],
                            Context: [new XptValidationContext(variable, rawValue)],
                            Record: physicalRecord));
                    }
                    break;
            }
        }
    }

    private static void FinalizeDatasetRules(
        IReadOnlyList<DatasetBoundRule> datasetRules,
        ProjectFile file,
        List<XptValidationFinding> findings)
    {
        foreach (var bound in datasetRules)
        {
            var rule = bound.Compiled.Rule;
            if (rule.CheckKind != CustomXptRuleCheckKind.GroupConsistency || bound.GroupBuckets is null)
                continue;

            var severity = rule.ToDiagnosticType();
            var description = ResolveDescription(rule);
            var comparer = rule.IgnoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
            var groupVars = bound.GroupByVariables!;
            var groupVarsText = string.Join(", ", groupVars);

            foreach (var ((targetVariable, _), bucket) in bound.GroupBuckets)
            {
                if (bucket.Rows.Count <= 1)
                    continue;

                var counts = new Dictionary<string, (int Count, int FirstIndex, string Canonical)>(comparer);
                for (var i = 0; i < bucket.Rows.Count; i++)
                {
                    var val = bucket.Rows[i].Value;
                    if (counts.TryGetValue(val, out var existing))
                        counts[val] = (existing.Count + 1, existing.FirstIndex, existing.Canonical);
                    else
                        counts[val] = (1, i, val);
                }

                if (counts.Count <= 1)
                    continue;

                var canonical = counts.Values
                    .OrderByDescending(v => v.Count)
                    .ThenBy(v => v.FirstIndex)
                    .First()
                    .Canonical;

                var allVariables = groupVars.Contains(targetVariable, StringComparer.OrdinalIgnoreCase)
                    ? groupVars
                    : [.. groupVars, targetVariable];

                foreach (var (physicalRecord, value) in bucket.Rows)
                {
                    if (comparer.Equals(value, canonical))
                        continue;

                    var contexts = bucket.GroupContexts
                        .Append(new XptValidationContext(targetVariable, value))
                        .ToArray();
                    findings.Add(new XptValidationFinding(
                        IsDefine: false,
                        Source: file.FileName,
                        RuleId: rule.Id,
                        Severity: severity,
                        Message: FormatMessage(
                            rule,
                            targetVariable,
                            $"Inconsistent value for {targetVariable} within {groupVarsText} ('{value}' vs '{canonical}')"),
                        Description: description,
                        Variables: allVariables,
                        Context: contexts,
                        Record: physicalRecord));
                }
            }
        }
    }

    private static HashSet<string>? LoadReferenceLookupKeys(
        string referenceDataset,
        string referencePath,
        string[] refVarNames,
        bool ignoreCase,
        Dictionary<string, HashSet<string>?> lookupCache,
        DataEntryFactory entryFactory,
        CancellationToken cancellationToken)
    {
        var cacheKey = $"{referenceDataset.ToUpperInvariant()}|{string.Join(",", refVarNames).ToUpperInvariant()}|{ignoreCase}";
        if (lookupCache.TryGetValue(cacheKey, out var cached))
            return cached;

        using var refSource = new SasTransportDataSource(
            SourceOptions.FromFile(referencePath, type: SourceType.SasTransport),
            entryFactory);
        var actualVars = refSource.GetVariables();
        var resolvedVars = new string[refVarNames.Length];
        for (var i = 0; i < refVarNames.Length; i++)
        {
            var resolved = ResolveSingleVariable(refVarNames[i], actualVars, referenceDataset);
            if (resolved is null)
            {
                lookupCache[cacheKey] = null;
                return null;
            }
            resolvedVars[i] = resolved;
        }

        var keys = new HashSet<string>(StringComparer.Ordinal);
        while (refSource.HasRecords)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var batch = refSource.GetRecords(256);
            if (batch.Count == 0)
                break;

            foreach (var record in batch)
            {
                var values = new string[resolvedVars.Length];
                var anyMissing = false;
                for (var i = 0; i < resolvedVars.Length; i++)
                {
                    var entry = record.GetValue(resolvedVars[i]);
                    if (IsMissingValue(entry))
                    {
                        anyMissing = true;
                        break;
                    }
                    values[i] = entry.ToString();
                }

                if (!anyMissing)
                    keys.Add(BuildNormalizedKey(values, ignoreCase));
            }
        }

        lookupCache[cacheKey] = keys;
        return keys;
    }

    private static string BuildNormalizedKey(string[] values, bool ignoreCase)
    {
        var parts = new string[values.Length];
        for (var i = 0; i < values.Length; i++)
        {
            var text = ignoreCase ? values[i].ToUpperInvariant() : values[i];
            parts[i] = $"{text.Length}:{text}";
        }
        return string.Join("|", parts);
    }

    private static bool EvaluateConditions(DatasetBoundRule bound, IDataRecord record, DataEntryFactory entryFactory)
    {
        if (bound.Conditions.Length == 0)
            return true;

        var isOr = bound.Compiled.Rule.ConditionLogic == CustomXptConditionLogic.Or;
        foreach (var condition in bound.Conditions)
        {
            var matched = EvaluateSingleCondition(condition, record, entryFactory);
            if (isOr && matched)
                return true;
            if (!isOr && !matched)
                return false;
        }

        return !isOr;
    }

    private static bool EvaluateSingleCondition(BoundCondition bound, IDataRecord record, DataEntryFactory entryFactory)
    {
        var source = bound.Compiled.Source;
        if (bound.ResolvedVariable is null)
            return source.Operator == CustomXptConditionOperator.IsMissing;

        var lhs = record.GetValue(bound.ResolvedVariable);
        var lhsMissing = IsMissingValue(lhs);
        var lhsText = lhs.HasValue ? lhs.ToString() : string.Empty;

        switch (source.Operator)
        {
            case CustomXptConditionOperator.IsMissing:
                return lhsMissing;
            case CustomXptConditionOperator.IsNotMissing:
                return !lhsMissing;
            case CustomXptConditionOperator.In:
                return !lhsMissing && bound.Compiled.TokenSet!.Contains(lhsText);
            case CustomXptConditionOperator.NotIn:
                return lhsMissing || !bound.Compiled.TokenSet!.Contains(lhsText);
            case CustomXptConditionOperator.RegexMatch:
                return !lhsMissing && bound.Compiled.Regex is not null && SafeRegexIsMatch(bound.Compiled.Regex, lhsText);
        }

        DataEntry rhs;
        if (source.CompareTarget == CustomXptCompareTarget.Variable)
        {
            if (bound.ResolvedTargetVariable is null)
                return false;
            rhs = record.GetValue(bound.ResolvedTargetVariable);
        }
        else
        {
            rhs = bound.Compiled.ConstantEntry ?? entryFactory.Create(source.Value);
        }

        if (lhsMissing || IsMissingValue(rhs))
            return source.Operator == CustomXptConditionOperator.NotEquals && lhsMissing != IsMissingValue(rhs);

        return CompareEntries(lhs, rhs, source.Operator, caseSensitive: false);
    }

    private static bool CompareEntries(DataEntry lhs, DataEntry rhs, CustomXptConditionOperator op, bool caseSensitive)
    {
        var cmp = lhs.CompareToAny(rhs, caseSensitive);
        return op switch
        {
            CustomXptConditionOperator.Equals => cmp == 0,
            CustomXptConditionOperator.NotEquals => cmp != 0,
            CustomXptConditionOperator.GreaterThan => cmp > 0,
            CustomXptConditionOperator.GreaterThanOrEqual => cmp >= 0,
            CustomXptConditionOperator.LessThan => cmp < 0,
            CustomXptConditionOperator.LessThanOrEqual => cmp <= 0,
            _ => false
        };
    }

    private static CompiledRule? CompileRule(CustomXptValidationRule rule)
    {
        if (ValidateRule(rule).Count > 0)
            return null;

        var entryFactory = new DataEntryFactory();
        Regex? checkRegex = null;
        HashSet<string>? allowedSet = null;
        DataEntry? compareEntry = null;

        switch (rule.CheckKind)
        {
            case CustomXptRuleCheckKind.Regex:
                if (!TryCreateRegex(rule.RegexPattern, rule.IgnoreCase, out checkRegex, out _))
                    return null;
                break;
            case CustomXptRuleCheckKind.AllowedValues:
                allowedSet = new HashSet<string>(
                    SplitTokens(rule.AllowedValues),
                    rule.IgnoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
                break;
            case CustomXptRuleCheckKind.Compare when rule.CompareTarget == CustomXptCompareTarget.Constant:
                compareEntry = entryFactory.Create(rule.CompareValue);
                break;
        }

        var compiledConditions = new List<CompiledCondition>();
        foreach (var condition in rule.Conditions ?? [])
        {
            if (string.IsNullOrWhiteSpace(condition.Variable))
                continue;
            HashSet<string>? tokenSet = null;
            Regex? condRegex = null;
            DataEntry? condEntry = null;
            if (condition.Operator is CustomXptConditionOperator.In or CustomXptConditionOperator.NotIn)
                tokenSet = new HashSet<string>(SplitTokens(condition.Value), StringComparer.OrdinalIgnoreCase);
            else if (condition.Operator == CustomXptConditionOperator.RegexMatch)
            {
                if (!TryCreateRegex(condition.Value, ignoreCase: false, out condRegex, out _))
                    return null;
            }
            else if (condition.CompareTarget == CustomXptCompareTarget.Constant &&
                     condition.Operator is not (CustomXptConditionOperator.IsMissing or CustomXptConditionOperator.IsNotMissing))
            {
                condEntry = entryFactory.Create(condition.Value);
            }

            compiledConditions.Add(new CompiledCondition(condition, tokenSet, condRegex, condEntry));
        }

        return new CompiledRule(rule, checkRegex, allowedSet, compareEntry, compiledConditions.ToArray());
    }

    private static bool MatchesDataType(CustomXptDataTypeScope scope, CdiscDataType dataType) => scope switch
    {
        CustomXptDataTypeScope.Sdtm => dataType == CdiscDataType.Sdtm,
        CustomXptDataTypeScope.Adam => dataType == CdiscDataType.Adam,
        _ => true
    };

    private static bool MatchesDatasetScope(
        CustomXptValidationRule rule,
        string datasetName,
        string? datasetClass,
        IReadOnlyList<string> variables)
    {
        switch (rule.DatasetScopeKind)
        {
            case CustomXptDatasetScopeKind.All:
                return true;

            case CustomXptDatasetScopeKind.Classes:
                var classes = rule.DatasetClasses ?? [];
                if (classes.Count == 0)
                    return false;
                if (!string.IsNullOrWhiteSpace(datasetClass))
                    return classes.Any(c => c.Equals(datasetClass, StringComparison.OrdinalIgnoreCase));
                if (classes.Any(IsFindingsClass))
                    return variables.Any(name => FindingsTestcdVariablePattern().IsMatch(name));
                return false;

            case CustomXptDatasetScopeKind.Names:
                return SplitTokens(rule.DatasetNames)
                    .Any(name => name.Equals(datasetName, StringComparison.OrdinalIgnoreCase));

            case CustomXptDatasetScopeKind.Wildcard:
                return SplitTokens(rule.DatasetWildcard)
                    .Any(pattern => MatchesWildcard(datasetName, pattern));

            default:
                return false;
        }
    }

    private static string[] MatchVariables(CustomXptValidationRule rule, IReadOnlyList<string> variables)
    {
        var tokens = SplitTokens(rule.VariablePattern);
        if (tokens.Length == 0)
            return [];

        switch (rule.VariableMatchKind)
        {
            case CustomXptVariableMatchKind.Exact:
                var byName = variables
                    .GroupBy(v => v, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
                return tokens
                    .Where(byName.ContainsKey)
                    .Select(token => byName[token])
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();

            case CustomXptVariableMatchKind.DomainPrefix:
                var suffixRegexes = tokens
                    .Select(token => token.StartsWith("--", StringComparison.Ordinal) ? token[2..] : token)
                    .Where(suffix => suffix.Length > 0)
                    .Select(suffix => new Regex(
                        $"^[A-Za-z][A-Za-z0-9]{Regex.Escape(suffix)}$",
                        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
                        RegexTimeout))
                    .ToArray();
                return variables.Where(name => suffixRegexes.Any(rx => SafeRegexIsMatch(rx, name))).ToArray();

            case CustomXptVariableMatchKind.Wildcard:
                return variables.Where(name => tokens.Any(pattern => MatchesWildcard(name, pattern))).ToArray();

            default:
                return [];
        }
    }

    private static string? ResolveSingleVariable(string rawName, IReadOnlyList<string> variables, string datasetName)
    {
        var trimmed = rawName.Trim();
        if (string.IsNullOrEmpty(trimmed))
            return null;

        if (trimmed.StartsWith("--", StringComparison.Ordinal) && trimmed.Length > 2)
        {
            var suffix = trimmed[2..];
            if (datasetName.Length >= 2)
            {
                var candidate = datasetName[..2] + suffix;
                var direct = variables.FirstOrDefault(v => v.Equals(candidate, StringComparison.OrdinalIgnoreCase));
                if (direct is not null)
                    return direct;
            }
            var rx = new Regex($"^[A-Za-z][A-Za-z0-9]{Regex.Escape(suffix)}$",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeout);
            return variables.FirstOrDefault(v => SafeRegexIsMatch(rx, v));
        }

        return variables.FirstOrDefault(v => v.Equals(trimmed, StringComparison.OrdinalIgnoreCase));
    }

    private static string? ResolveDatasetClass(
        string datasetName,
        IReadOnlyList<string> variables,
        Dictionary<string, string>? defineClasses,
        Dictionary<string, string>? standardClasses)
    {
        if (defineClasses is not null && defineClasses.TryGetValue(datasetName, out var defineClass))
            return defineClass;

        if (standardClasses is not null && standardClasses.TryGetValue(datasetName, out var standardClass))
            return standardClass;

        if (variables.Any(name => FindingsTestcdVariablePattern().IsMatch(name)))
            return "FINDINGS";

        return null;
    }

    private static bool IsFindingsClass(string? datasetClass)
    {
        if (string.IsNullOrWhiteSpace(datasetClass))
            return false;

        var normalized = datasetClass.Trim();
        return normalized.Equals("FINDINGS", StringComparison.OrdinalIgnoreCase) ||
               normalized.Equals("FINDINGS ABOUT", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsMissingValue(DataEntry entry) =>
        !entry.HasValue || string.IsNullOrWhiteSpace(entry.ToString());

    private static bool MatchesWildcard(string text, string wildcard)
    {
        var pattern = "^" + Regex.Escape(wildcard).Replace("\\*", ".*").Replace("\\?", ".") + "$";
        var regex = new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeout);
        return SafeRegexIsMatch(regex, text);
    }

    private static bool TryCreateRegex(string pattern, bool ignoreCase, out Regex? regex, out string? error)
    {
        try
        {
            var options = RegexOptions.CultureInvariant | (ignoreCase ? RegexOptions.IgnoreCase : RegexOptions.None);
            regex = new Regex(pattern, options, RegexTimeout);
            error = null;
            return true;
        }
        catch (ArgumentException ex)
        {
            regex = null;
            error = ex.Message;
            return false;
        }
    }

    private static bool SafeRegexIsMatch(Regex regex, string input)
    {
        try
        {
            return regex.IsMatch(input);
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }

    private static string[] SplitTokens(string? text) =>
        string.IsNullOrWhiteSpace(text)
            ? []
            : text.Split([',', ';', '，', '；', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static string FormatMessage(CustomXptValidationRule rule, string variable, string fallback)
    {
        if (string.IsNullOrWhiteSpace(rule.Message))
            return fallback;
        return rule.Message
            .Replace("{Variable}", variable, StringComparison.OrdinalIgnoreCase)
            .Replace("%Variable%", variable, StringComparison.OrdinalIgnoreCase);
    }

    private static string ResolveDescription(CustomXptValidationRule rule) =>
        !string.IsNullOrWhiteSpace(rule.Description)
            ? rule.Description
            : !string.IsNullOrWhiteSpace(rule.Name)
                ? rule.Name
                : BuildSummary(rule);

    private static string NormalizeDomainPrefixDisplay(string pattern)
    {
        var tokens = SplitTokens(pattern)
            .Select(t => t.StartsWith("--", StringComparison.Ordinal) ? t : "--" + t);
        return string.Join(", ", tokens);
    }

    private static string FormatCondition(CustomXptRuleCondition condition)
    {
        return condition.Operator switch
        {
            CustomXptConditionOperator.IsMissing => $"{condition.Variable} 为空",
            CustomXptConditionOperator.IsNotMissing => $"{condition.Variable} 非空",
            _ => $"{condition.Variable} {FormatOperator(condition.Operator)} " +
                 (condition.CompareTarget == CustomXptCompareTarget.Variable ? $"变量 {condition.Value}" : condition.Value)
        };
    }

    private static string FormatOperator(CustomXptConditionOperator op) => op switch
    {
        CustomXptConditionOperator.Equals => "=",
        CustomXptConditionOperator.NotEquals => "!=",
        CustomXptConditionOperator.In => "属于",
        CustomXptConditionOperator.NotIn => "不属于",
        CustomXptConditionOperator.IsMissing => "为空",
        CustomXptConditionOperator.IsNotMissing => "非空",
        CustomXptConditionOperator.GreaterThan => ">",
        CustomXptConditionOperator.GreaterThanOrEqual => ">=",
        CustomXptConditionOperator.LessThan => "<",
        CustomXptConditionOperator.LessThanOrEqual => "<=",
        CustomXptConditionOperator.RegexMatch => "匹配正则",
        _ => op.ToString()
    };

    private static Dictionary<string, string> ReadDatasetClasses(XDocument? document)
    {
        var classes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (document is null)
            return classes;

        foreach (var itemGroup in document.Descendants().Where(el => el.Name.LocalName.Equals("ItemGroupDef", StringComparison.OrdinalIgnoreCase)))
        {
            var datasetClass = ExtractClassName(itemGroup);
            if (string.IsNullOrWhiteSpace(datasetClass))
                continue;

            var name = AttributeValue(itemGroup, "Name");
            if (!string.IsNullOrWhiteSpace(name))
                classes[name] = datasetClass;

            var sasName = AttributeValue(itemGroup, "SASDatasetName");
            if (!string.IsNullOrWhiteSpace(sasName))
                classes[sasName] = datasetClass;
        }

        return classes;
    }

    private static string? ExtractClassName(XElement itemGroup)
    {
        var attr = AttributeValue(itemGroup, "Class");
        if (!string.IsNullOrWhiteSpace(attr))
            return attr;

        var classElement = itemGroup.Elements()
            .FirstOrDefault(el => el.Name.LocalName.Equals("Class", StringComparison.OrdinalIgnoreCase));
        return classElement is null ? null : AttributeValue(classElement, "Name");
    }

    private static string? AttributeValue(XElement element, string localName) =>
        element.Attributes()
            .FirstOrDefault(attr => attr.Name.LocalName.Equals(localName, StringComparison.OrdinalIgnoreCase))
            ?.Value.Trim();

    private sealed record CompiledCondition(
        CustomXptRuleCondition Source,
        HashSet<string>? TokenSet,
        Regex? Regex,
        DataEntry? ConstantEntry);

    private sealed record CompiledRule(
        CustomXptValidationRule Rule,
        Regex? CheckRegex,
        HashSet<string>? AllowedSet,
        DataEntry? CompareConstantEntry,
        CompiledCondition[] Conditions);

    private sealed record BoundCondition(
        CompiledCondition Compiled,
        string? ResolvedVariable,
        string? ResolvedTargetVariable);

    private sealed record GroupBucket(
        XptValidationContext[] GroupContexts,
        List<(XptPhysicalRecord? Record, string Value)> Rows);

    private sealed record DatasetBoundRule(
        CompiledRule Compiled,
        string[] TargetVariables,
        BoundCondition[] Conditions,
        string? CompareTargetVariable,
        HashSet<string>? SeenUniqueKeys,
        HashSet<string>? LookupKeys,
        bool IsCompositeLookup,
        string[]? GroupByVariables,
        Dictionary<(string TargetVariable, string GroupKey), GroupBucket>? GroupBuckets);
}
