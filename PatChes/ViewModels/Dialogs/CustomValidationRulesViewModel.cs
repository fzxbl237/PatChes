using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AsyncNavigation;
using AsyncNavigation.Abstractions;
using AsyncNavigation.Core;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PatChes.Models;
using PatChes.Models.Enums;
using PatChes.Services;
using PatChes.Services.Interface;

namespace PatChes.ViewModels.Dialogs;

public sealed record RuleChoiceOption(object Value, string Label)
{
    public override string ToString() => Label;
}

public sealed record RegexPresetOption(string Label, string Pattern);

public sealed partial class SelectableDatasetClass(string name, bool isSelected, Action onChanged) : ObservableObject
{
    public string Name { get; } = name;

    [ObservableProperty]
    private bool _isSelected = isSelected;

    partial void OnIsSelectedChanged(bool value) => onChanged();
}

public sealed partial class CustomRuleListItem : ObservableObject
{
    private readonly Action<CustomRuleListItem, bool> _onToggleEnabled;
    private bool _suppressToggle;

    public CustomRuleListItem(CustomXptValidationRule rule, Action<CustomRuleListItem, bool> onToggleEnabled)
    {
        _rule = rule;
        _isEnabled = rule.IsEnabled;
        _onToggleEnabled = onToggleEnabled;
    }

    private CustomXptValidationRule _rule;
    public CustomXptValidationRule Rule
    {
        get => _rule;
        set
        {
            _rule = value;
            _suppressToggle = true;
            IsEnabled = value.IsEnabled;
            _suppressToggle = false;
            OnPropertyChanged(nameof(Rule));
            OnPropertyChanged(nameof(Id));
            OnPropertyChanged(nameof(DisplayName));
            OnPropertyChanged(nameof(Severity));
            OnPropertyChanged(nameof(IsBuiltIn));
            OnPropertyChanged(nameof(Summary));
        }
    }

    public string Id => _rule.Id;
    public string DisplayName => string.IsNullOrWhiteSpace(_rule.Name) ? _rule.Id : _rule.Name;
    public CustomXptRuleSeverity Severity => _rule.Severity;
    public bool IsBuiltIn => _rule.IsBuiltIn;
    public string Summary => CustomXptValidationRules.BuildSummary(_rule);

    [ObservableProperty]
    private bool _isEnabled;

    [ObservableProperty]
    private bool _isSelected;

    partial void OnIsEnabledChanged(bool value)
    {
        if (_suppressToggle)
            return;
        _rule = _rule with { IsEnabled = value };
        _onToggleEnabled(this, value);
    }
}

public sealed partial class CustomRuleConditionDraft : ObservableObject
{
    private readonly Action _onChanged;

    public CustomRuleConditionDraft(
        IReadOnlyList<RuleChoiceOption> operatorOptions,
        IReadOnlyList<RuleChoiceOption> compareTargetOptions,
        Action onChanged,
        CustomXptRuleCondition? source = null)
    {
        _onChanged = onChanged;
        OperatorOptions = operatorOptions;
        CompareTargetOptions = compareTargetOptions;

        _variable = source?.Variable ?? string.Empty;
        _selectedOperator = operatorOptions.FirstOrDefault(o => Equals(o.Value, source?.Operator ?? CustomXptConditionOperator.Equals))
                            ?? operatorOptions[0];
        _selectedCompareTarget = compareTargetOptions.FirstOrDefault(o => Equals(o.Value, source?.CompareTarget ?? CustomXptCompareTarget.Constant))
                                 ?? compareTargetOptions[0];
        _value = source?.Value ?? string.Empty;
    }

    public IReadOnlyList<RuleChoiceOption> OperatorOptions { get; }
    public IReadOnlyList<RuleChoiceOption> CompareTargetOptions { get; }

    [ObservableProperty]
    private string _variable;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NeedsValue))]
    [NotifyPropertyChangedFor(nameof(SupportsCompareTarget))]
    private RuleChoiceOption _selectedOperator;

    [ObservableProperty]
    private RuleChoiceOption _selectedCompareTarget;

    [ObservableProperty]
    private string _value;

    public CustomXptConditionOperator Operator =>
        SelectedOperator.Value is CustomXptConditionOperator op ? op : CustomXptConditionOperator.Equals;

    public CustomXptCompareTarget CompareTarget =>
        SelectedCompareTarget.Value is CustomXptCompareTarget target ? target : CustomXptCompareTarget.Constant;

    public bool NeedsValue => Operator is not (CustomXptConditionOperator.IsMissing or CustomXptConditionOperator.IsNotMissing);

    public bool SupportsCompareTarget => Operator is
        CustomXptConditionOperator.Equals or
        CustomXptConditionOperator.NotEquals or
        CustomXptConditionOperator.GreaterThan or
        CustomXptConditionOperator.GreaterThanOrEqual or
        CustomXptConditionOperator.LessThan or
        CustomXptConditionOperator.LessThanOrEqual;

    partial void OnVariableChanged(string value) => _onChanged();
    partial void OnSelectedOperatorChanged(RuleChoiceOption value) => _onChanged();
    partial void OnSelectedCompareTargetChanged(RuleChoiceOption value) => _onChanged();
    partial void OnValueChanged(string value) => _onChanged();

    public CustomXptRuleCondition ToModel() => new(
        Variable.Trim(),
        Operator,
        SupportsCompareTarget ? CompareTarget : CustomXptCompareTarget.Constant,
        NeedsValue ? Value.Trim() : string.Empty);
}

public partial class CustomValidationRulesViewModel : DialogViewModelBase
{
    internal const string DialogName = "CustomValidationRulesDialog";

    private static readonly string[] AllSdtmClasses =
    [
        "FINDINGS",
        "FINDINGS ABOUT",
        "EVENTS",
        "INTERVENTIONS",
        "SPECIAL PURPOSE",
        "TRIAL DESIGN",
        "RELATIONSHIP",
        "STUDY REFERENCE"
    ];

    private static readonly string[] DefaultQuickVariables =
    [
        "--TOXGR",
        "--DTC",
        "--ORRES",
        "--STRESC",
        "VISIT",
        "VISITNUM",
        "USUBJID"
    ];

    private ICustomXptRuleStore _ruleStore;
    private IMessageService? _messageService;
    private IXptValidationService? _validator;
    private Project? _project;
    private CdiscDataType _dataType = CdiscDataType.Sdtm;
    private readonly List<CustomRuleListItem> _allRules = [];
    private IReadOnlyDictionary<string, IReadOnlyList<string>> _uploadedDatasetVars =
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
    private bool _loadingDraft;

    public CustomValidationRulesViewModel(
        ICustomXptRuleStore? ruleStore = null,
        IMessageService? messageService = null)
    {
        _ruleStore = ruleStore ?? CustomXptRuleStore.BuiltInOnly;
        _messageService = messageService;
        foreach (var cls in AllSdtmClasses)
            DatasetClassOptions.Add(new SelectableDatasetClass(cls, false, OnDraftFieldChanged));
        foreach (var variable in DefaultQuickVariables)
            QuickVariableChips.Add(variable);
        foreach (var ds in DefaultReferenceDatasets)
            ReferenceDatasetQuickChips.Add(ds);
    }

    private static readonly string[] DefaultReferenceDatasets = ["DM", "SV", "TV", "TS", "SE"];

    public IReadOnlyList<string> GroupByQuickChips { get; } = ["--TESTCD", "VISITNUM", "USUBJID", "AETERM"];

    public IReadOnlyList<RuleChoiceOption> SeverityOptions { get; } =
    [
        new(CustomXptRuleSeverity.Error, "Error（错误）"),
        new(CustomXptRuleSeverity.Warning, "Warning（警告）"),
        new(CustomXptRuleSeverity.Notice, "Notice（提示）")
    ];

    public IReadOnlyList<RuleChoiceOption> DataTypeOptions { get; } =
    [
        new(CustomXptDataTypeScope.All, "全部（SDTM / ADaM）"),
        new(CustomXptDataTypeScope.Sdtm, "仅 SDTM"),
        new(CustomXptDataTypeScope.Adam, "仅 ADaM")
    ];

    public IReadOnlyList<RuleChoiceOption> DatasetScopeOptions { get; } =
    [
        new(CustomXptDatasetScopeKind.All, "全部数据集"),
        new(CustomXptDatasetScopeKind.Classes, "按 SDTM 域类别选择"),
        new(CustomXptDatasetScopeKind.Names, "指定数据集名称"),
        new(CustomXptDatasetScopeKind.Wildcard, "数据集通配符")
    ];

    public IReadOnlyList<RuleChoiceOption> VariableMatchOptions { get; } =
    [
        new(CustomXptVariableMatchKind.Exact, "精确变量名（逗号分隔）"),
        new(CustomXptVariableMatchKind.DomainPrefix, "域前缀模式（如 --TOXGR）"),
        new(CustomXptVariableMatchKind.Wildcard, "变量通配符（如 *DTC）")
    ];

    public IReadOnlyList<RuleChoiceOption> CheckKindOptions { get; } =
    [
        new(CustomXptRuleCheckKind.NotMissing, "非空校验（不能为空）"),
        new(CustomXptRuleCheckKind.Regex, "正则格式校验"),
        new(CustomXptRuleCheckKind.AllowedValues, "枚举 / 白名单校验"),
        new(CustomXptRuleCheckKind.Compare, "数值 / 日期比较"),
        new(CustomXptRuleCheckKind.MaxLength, "字符最大长度"),
        new(CustomXptRuleCheckKind.Unique, "键组合唯一性"),
        new(CustomXptRuleCheckKind.CrossDatasetLookup, "跨表存在性校验 (Lookup)"),
        new(CustomXptRuleCheckKind.GroupConsistency, "分组一致性校验")
    ];

    public IReadOnlyList<RuleChoiceOption> CompareOperatorOptions { get; } =
    [
        new(CustomXptConditionOperator.Equals, "等于 (=)"),
        new(CustomXptConditionOperator.NotEquals, "不等于 (!=)"),
        new(CustomXptConditionOperator.GreaterThan, "大于 (>)"),
        new(CustomXptConditionOperator.GreaterThanOrEqual, "大于等于 (>=)"),
        new(CustomXptConditionOperator.LessThan, "小于 (<)"),
        new(CustomXptConditionOperator.LessThanOrEqual, "小于等于 (<=)")
    ];

    public IReadOnlyList<RuleChoiceOption> CompareTargetOptions { get; } =
    [
        new(CustomXptCompareTarget.Constant, "固定值"),
        new(CustomXptCompareTarget.Variable, "同行变量")
    ];

    public IReadOnlyList<RuleChoiceOption> ConditionLogicOptions { get; } =
    [
        new(CustomXptConditionLogic.And, "满足全部条件 (AND)"),
        new(CustomXptConditionLogic.Or, "满足任一条件 (OR)")
    ];

    public IReadOnlyList<RuleChoiceOption> ConditionOperatorOptions { get; } =
    [
        new(CustomXptConditionOperator.Equals, "="),
        new(CustomXptConditionOperator.NotEquals, "!="),
        new(CustomXptConditionOperator.In, "属于 (IN)"),
        new(CustomXptConditionOperator.NotIn, "不属于 (NOT IN)"),
        new(CustomXptConditionOperator.IsMissing, "为空"),
        new(CustomXptConditionOperator.IsNotMissing, "非空"),
        new(CustomXptConditionOperator.GreaterThan, ">"),
        new(CustomXptConditionOperator.GreaterThanOrEqual, ">="),
        new(CustomXptConditionOperator.LessThan, "<"),
        new(CustomXptConditionOperator.LessThanOrEqual, "<="),
        new(CustomXptConditionOperator.RegexMatch, "匹配正则")
    ];

    public IReadOnlyList<RegexPresetOption> RegexPresets { get; } =
    [
        new("1-5 整数", "^[1-5]$"),
        new("ISO8601 日期", @"^\d{4}(-\d{2}(-\d{2}(T\d{2}:\d{2}(:\d{2})?)?)?)?$"),
        new("纯数字", @"^[+-]?\d+(\.\d+)?$"),
        new("全大写", @"^[A-Z0-9_\-\s]+$"),
        new("Y / N", @"^(Y|N)$")
    ];

    public ObservableCollection<CustomRuleListItem> FilteredRules { get; } = [];
    public ObservableCollection<SelectableDatasetClass> DatasetClassOptions { get; } = [];
    public ObservableCollection<string> UploadedDatasets { get; } = [];
    public ObservableCollection<string> ReferenceDatasetQuickChips { get; } = [];
    public ObservableCollection<string> QuickVariableChips { get; } = [];
    public ObservableCollection<CustomRuleConditionDraft> Conditions { get; } = [];

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedRule))]
    [NotifyPropertyChangedFor(nameof(CanDeleteSelectedRule))]
    [NotifyCanExecuteChangedFor(nameof(SaveRuleCommand))]
    [NotifyCanExecuteChangedFor(nameof(DuplicateRuleCommand))]
    [NotifyCanExecuteChangedFor(nameof(DeleteRuleCommand))]
    [NotifyCanExecuteChangedFor(nameof(DryRunRuleCommand))]
    private CustomRuleListItem? _selectedRule;

    [ObservableProperty] private string _draftId = string.Empty;
    [ObservableProperty] private string _draftName = string.Empty;
    [ObservableProperty] private string _draftMessage = string.Empty;
    [ObservableProperty] private string _draftDescription = string.Empty;
    [ObservableProperty] private RuleChoiceOption? _draftSeverity;
    [ObservableProperty] private RuleChoiceOption? _draftDataTypeScope;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsClassesScope))]
    [NotifyPropertyChangedFor(nameof(IsNamesScope))]
    [NotifyPropertyChangedFor(nameof(IsWildcardScope))]
    private RuleChoiceOption? _draftDatasetScopeKind;

    [ObservableProperty] private string _draftDatasetNames = string.Empty;
    [ObservableProperty] private string _draftDatasetWildcard = string.Empty;
    [ObservableProperty] private RuleChoiceOption? _draftVariableMatchKind;
    [ObservableProperty] private string _draftVariablePattern = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotMissingCheck))]
    [NotifyPropertyChangedFor(nameof(IsRegexCheck))]
    [NotifyPropertyChangedFor(nameof(IsAllowedValuesCheck))]
    [NotifyPropertyChangedFor(nameof(IsCompareCheck))]
    [NotifyPropertyChangedFor(nameof(IsMaxLengthCheck))]
    [NotifyPropertyChangedFor(nameof(IsUniqueCheck))]
    [NotifyPropertyChangedFor(nameof(IsCrossDatasetLookupCheck))]
    [NotifyPropertyChangedFor(nameof(IsGroupConsistencyCheck))]
    [NotifyPropertyChangedFor(nameof(ShowIgnoreMissing))]
    [NotifyPropertyChangedFor(nameof(ShowIgnoreCase))]
    private RuleChoiceOption? _draftCheckKind;

    [ObservableProperty] private bool _draftIgnoreMissing = true;
    [ObservableProperty] private bool _draftIgnoreCase;
    [ObservableProperty] private bool _draftReportMissingVariable;
    [ObservableProperty] private string _draftRegexPattern = string.Empty;
    [ObservableProperty] private string _draftAllowedValues = string.Empty;
    [ObservableProperty] private bool _draftInvertAllowedValues;
    [ObservableProperty] private RuleChoiceOption? _draftCompareOperator;
    [ObservableProperty] private RuleChoiceOption? _draftCompareTarget;
    [ObservableProperty] private string _draftCompareValue = string.Empty;
    [ObservableProperty] private string _draftMaxLengthText = "200";
    [ObservableProperty] private string _draftReferenceDataset = string.Empty;
    [ObservableProperty] private string _draftReferenceVariables = string.Empty;
    [ObservableProperty] private bool _draftInvertLookup;
    [ObservableProperty] private string _draftGroupByVariables = string.Empty;
    [ObservableProperty] private RuleChoiceOption? _draftConditionLogic;

    [ObservableProperty] private string _rulePreviewSummary = string.Empty;
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DryRunRuleCommand))]
    private bool _isTestingRule;

    public bool HasSelectedRule => SelectedRule is not null;
    public bool CanDeleteSelectedRule => SelectedRule is { IsBuiltIn: false };
    public bool HasUploadedDatasets => UploadedDatasets.Count > 0;

    public bool IsClassesScope => GetEnum(DraftDatasetScopeKind, CustomXptDatasetScopeKind.All) == CustomXptDatasetScopeKind.Classes;
    public bool IsNamesScope => GetEnum(DraftDatasetScopeKind, CustomXptDatasetScopeKind.All) == CustomXptDatasetScopeKind.Names;
    public bool IsWildcardScope => GetEnum(DraftDatasetScopeKind, CustomXptDatasetScopeKind.All) == CustomXptDatasetScopeKind.Wildcard;

    private CustomXptRuleCheckKind CurrentCheckKind => GetEnum(DraftCheckKind, CustomXptRuleCheckKind.NotMissing);
    public bool IsNotMissingCheck => CurrentCheckKind == CustomXptRuleCheckKind.NotMissing;
    public bool IsRegexCheck => CurrentCheckKind == CustomXptRuleCheckKind.Regex;
    public bool IsAllowedValuesCheck => CurrentCheckKind == CustomXptRuleCheckKind.AllowedValues;
    public bool IsCompareCheck => CurrentCheckKind == CustomXptRuleCheckKind.Compare;
    public bool IsMaxLengthCheck => CurrentCheckKind == CustomXptRuleCheckKind.MaxLength;
    public bool IsUniqueCheck => CurrentCheckKind == CustomXptRuleCheckKind.Unique;
    public bool IsCrossDatasetLookupCheck => CurrentCheckKind == CustomXptRuleCheckKind.CrossDatasetLookup;
    public bool IsGroupConsistencyCheck => CurrentCheckKind == CustomXptRuleCheckKind.GroupConsistency;
    public bool ShowIgnoreMissing => CurrentCheckKind != CustomXptRuleCheckKind.NotMissing;
    public bool ShowIgnoreCase => CurrentCheckKind is
        CustomXptRuleCheckKind.Regex or
        CustomXptRuleCheckKind.AllowedValues or
        CustomXptRuleCheckKind.Compare or
        CustomXptRuleCheckKind.CrossDatasetLookup or
        CustomXptRuleCheckKind.GroupConsistency;

    public string EnabledCountText => $"已启用 {_allRules.Count(r => r.IsEnabled)} / {_allRules.Count} 条规则";

    public override async Task OnDialogOpenedAsync(IDialogParameters? parameters, CancellationToken cancellationToken)
    {
        parameters ??= new DialogParameters();
        if (parameters.ContainsKey("RuleStore"))
            _ruleStore = parameters.GetValue<ICustomXptRuleStore>("RuleStore");
        if (parameters.ContainsKey("MessageService"))
            _messageService = parameters.GetValue<IMessageService>("MessageService");
        if (parameters.ContainsKey("Validator"))
            _validator = parameters.GetValue<IXptValidationService>("Validator");
        if (parameters.ContainsKey("Project"))
            _project = parameters.GetValue<Project>("Project");
        if (parameters.ContainsKey("DataType"))
            _dataType = parameters.GetValue<CdiscDataType>("DataType");

        ReloadRulesFromStore();
        DryRunRuleCommand.NotifyCanExecuteChanged();

        if (_validator is not null && _project is not null)
        {
            try
            {
                _uploadedDatasetVars = await _validator.GetUploadedDatasetVariablesAsync(_project, _dataType, cancellationToken);
                UploadedDatasets.Clear();
                ReferenceDatasetQuickChips.Clear();
                var refSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var name in _uploadedDatasetVars.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase))
                {
                    UploadedDatasets.Add(name);
                    if (refSeen.Add(name))
                        ReferenceDatasetQuickChips.Add(name);
                }
                foreach (var preset in DefaultReferenceDatasets)
                {
                    if (refSeen.Add(preset))
                        ReferenceDatasetQuickChips.Add(preset);
                }
                OnPropertyChanged(nameof(HasUploadedDatasets));
                RefreshQuickVariableChips();
            }
            catch
            {
                // Ignore suggestion loading failure
            }
        }
    }

    partial void OnSearchTextChanged(string value) => ApplyFilter();

    partial void OnSelectedRuleChanging(CustomRuleListItem? value)
    {
        if (_selectedRule is not null)
            _selectedRule.IsSelected = false;
    }

    partial void OnSelectedRuleChanged(CustomRuleListItem? value)
    {
        if (value is null)
            return;

        value.IsSelected = true;
        LoadRuleIntoDraft(value.Rule);
    }

    [RelayCommand]
    private void SelectRule(CustomRuleListItem? item)
    {
        if (item is not null)
            SelectedRule = item;
    }

    partial void OnDraftIdChanged(string value) => OnDraftFieldChanged();
    partial void OnDraftNameChanged(string value) => OnDraftFieldChanged();
    partial void OnDraftMessageChanged(string value) => OnDraftFieldChanged();
    partial void OnDraftDescriptionChanged(string value) => OnDraftFieldChanged();
    partial void OnDraftSeverityChanged(RuleChoiceOption? value) => OnDraftFieldChanged();
    partial void OnDraftDataTypeScopeChanged(RuleChoiceOption? value) => OnDraftFieldChanged();
    partial void OnDraftDatasetScopeKindChanged(RuleChoiceOption? value) => OnDraftFieldChanged();
    partial void OnDraftDatasetNamesChanged(string value)
    {
        OnDraftFieldChanged();
        RefreshQuickVariableChips();
    }
    partial void OnDraftDatasetWildcardChanged(string value) => OnDraftFieldChanged();
    partial void OnDraftVariableMatchKindChanged(RuleChoiceOption? value) => OnDraftFieldChanged();
    partial void OnDraftVariablePatternChanged(string value) => OnDraftFieldChanged();
    partial void OnDraftCheckKindChanged(RuleChoiceOption? value) => OnDraftFieldChanged();
    partial void OnDraftIgnoreMissingChanged(bool value) => OnDraftFieldChanged();
    partial void OnDraftIgnoreCaseChanged(bool value) => OnDraftFieldChanged();
    partial void OnDraftReportMissingVariableChanged(bool value) => OnDraftFieldChanged();
    partial void OnDraftRegexPatternChanged(string value) => OnDraftFieldChanged();
    partial void OnDraftAllowedValuesChanged(string value) => OnDraftFieldChanged();
    partial void OnDraftInvertAllowedValuesChanged(bool value) => OnDraftFieldChanged();
    partial void OnDraftCompareOperatorChanged(RuleChoiceOption? value) => OnDraftFieldChanged();
    partial void OnDraftCompareTargetChanged(RuleChoiceOption? value) => OnDraftFieldChanged();
    partial void OnDraftCompareValueChanged(string value) => OnDraftFieldChanged();
    partial void OnDraftMaxLengthTextChanged(string value) => OnDraftFieldChanged();
    partial void OnDraftReferenceDatasetChanged(string value) => OnDraftFieldChanged();
    partial void OnDraftReferenceVariablesChanged(string value) => OnDraftFieldChanged();
    partial void OnDraftInvertLookupChanged(bool value) => OnDraftFieldChanged();
    partial void OnDraftGroupByVariablesChanged(string value) => OnDraftFieldChanged();
    partial void OnDraftConditionLogicChanged(RuleChoiceOption? value) => OnDraftFieldChanged();

    private void OnDraftFieldChanged()
    {
        if (_loadingDraft)
            return;
        RulePreviewSummary = CustomXptValidationRules.BuildSummary(BuildDraftRule());
    }

    private void ReloadRulesFromStore(string? selectId = null)
    {
        _allRules.Clear();
        foreach (var rule in _ruleStore.GetRules())
            _allRules.Add(new CustomRuleListItem(rule, OnRuleEnabledToggled));

        ApplyFilter();
        SelectedRule = (selectId is not null
                ? FilteredRules.FirstOrDefault(r => r.Id.Equals(selectId, StringComparison.OrdinalIgnoreCase))
                : null)
            ?? FilteredRules.FirstOrDefault();
        OnPropertyChanged(nameof(EnabledCountText));
    }

    private void ApplyFilter()
    {
        var previousId = SelectedRule?.Id;
        var keyword = SearchText?.Trim() ?? string.Empty;
        FilteredRules.Clear();
        foreach (var item in _allRules)
        {
            if (string.IsNullOrEmpty(keyword) ||
                item.Id.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                item.DisplayName.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                item.Summary.Contains(keyword, StringComparison.OrdinalIgnoreCase))
            {
                FilteredRules.Add(item);
            }
        }

        if (previousId is not null)
        {
            var match = FilteredRules.FirstOrDefault(r => r.Id.Equals(previousId, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
                SelectedRule = match;
        }
    }

    private void OnRuleEnabledToggled(CustomRuleListItem item, bool isEnabled)
    {
        PersistAllRules();
        OnPropertyChanged(nameof(EnabledCountText));
    }

    private void LoadRuleIntoDraft(CustomXptValidationRule rule)
    {
        _loadingDraft = true;
        try
        {
            DraftId = rule.Id;
            DraftName = rule.Name;
            DraftMessage = rule.Message;
            DraftDescription = rule.Description;
            DraftSeverity = FindOption(SeverityOptions, rule.Severity);
            DraftDataTypeScope = FindOption(DataTypeOptions, rule.DataTypeScope);
            DraftDatasetScopeKind = FindOption(DatasetScopeOptions, rule.DatasetScopeKind);
            DraftDatasetNames = rule.DatasetNames;
            DraftDatasetWildcard = rule.DatasetWildcard;

            var classSet = (rule.DatasetClasses ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var cls in DatasetClassOptions)
                cls.IsSelected = classSet.Contains(cls.Name);

            DraftVariableMatchKind = FindOption(VariableMatchOptions, rule.VariableMatchKind);
            DraftVariablePattern = rule.VariablePattern;
            DraftCheckKind = FindOption(CheckKindOptions, rule.CheckKind);
            DraftIgnoreMissing = rule.IgnoreMissing;
            DraftIgnoreCase = rule.IgnoreCase;
            DraftReportMissingVariable = rule.ReportMissingVariable;
            DraftRegexPattern = rule.RegexPattern;
            DraftAllowedValues = rule.AllowedValues;
            DraftInvertAllowedValues = rule.InvertAllowedValues;
            DraftCompareOperator = FindOption(CompareOperatorOptions, rule.CompareOperator);
            DraftCompareTarget = FindOption(CompareTargetOptions, rule.CompareTarget);
            DraftCompareValue = rule.CompareValue;
            DraftMaxLengthText = rule.MaxLength.ToString();
            DraftReferenceDataset = rule.ReferenceDataset;
            DraftReferenceVariables = rule.ReferenceVariables;
            DraftInvertLookup = rule.InvertLookup;
            DraftGroupByVariables = rule.GroupByVariables;
            DraftConditionLogic = FindOption(ConditionLogicOptions, rule.ConditionLogic);

            Conditions.Clear();
            foreach (var cond in rule.Conditions ?? [])
                Conditions.Add(new CustomRuleConditionDraft(ConditionOperatorOptions, CompareTargetOptions, OnDraftFieldChanged, cond));
        }
        finally
        {
            _loadingDraft = false;
        }

        RulePreviewSummary = CustomXptValidationRules.BuildSummary(rule);
        RefreshQuickVariableChips();
    }

    private CustomXptValidationRule BuildDraftRule()
    {
        var maxLen = int.TryParse(DraftMaxLengthText, out var parsed) ? parsed : 0;
        var selectedClasses = DatasetClassOptions
            .Where(c => c.IsSelected)
            .Select(c => c.Name)
            .ToArray();

        return new CustomXptValidationRule(
            Id: DraftId.Trim(),
            Name: DraftName.Trim(),
            Message: DraftMessage.Trim(),
            Description: DraftDescription.Trim(),
            Severity: GetEnum(DraftSeverity, CustomXptRuleSeverity.Warning),
            DataTypeScope: GetEnum(DraftDataTypeScope, CustomXptDataTypeScope.Sdtm),
            IsEnabled: SelectedRule?.IsEnabled ?? true,
            IsBuiltIn: SelectedRule?.IsBuiltIn ?? false,
            DatasetScopeKind: GetEnum(DraftDatasetScopeKind, CustomXptDatasetScopeKind.All),
            DatasetClasses: selectedClasses,
            DatasetNames: DraftDatasetNames.Trim(),
            DatasetWildcard: DraftDatasetWildcard.Trim(),
            VariableMatchKind: GetEnum(DraftVariableMatchKind, CustomXptVariableMatchKind.Exact),
            VariablePattern: DraftVariablePattern.Trim(),
            CheckKind: GetEnum(DraftCheckKind, CustomXptRuleCheckKind.NotMissing),
            IgnoreMissing: DraftIgnoreMissing,
            IgnoreCase: DraftIgnoreCase,
            ReportMissingVariable: DraftReportMissingVariable,
            RegexPattern: DraftRegexPattern,
            AllowedValues: DraftAllowedValues.Trim(),
            InvertAllowedValues: DraftInvertAllowedValues,
            CompareOperator: GetEnum(DraftCompareOperator, CustomXptConditionOperator.GreaterThanOrEqual),
            CompareTarget: GetEnum(DraftCompareTarget, CustomXptCompareTarget.Constant),
            CompareValue: DraftCompareValue.Trim(),
            MaxLength: maxLen,
            ConditionLogic: GetEnum(DraftConditionLogic, CustomXptConditionLogic.And),
            Conditions: Conditions.Select(c => c.ToModel()).Where(c => !string.IsNullOrWhiteSpace(c.Variable)).ToArray(),
            ReferenceDataset: DraftReferenceDataset.Trim(),
            ReferenceVariables: DraftReferenceVariables.Trim(),
            InvertLookup: DraftInvertLookup,
            GroupByVariables: DraftGroupByVariables.Trim());
    }

    [RelayCommand]
    private void AddRule()
    {
        var nextId = GenerateNextRuleId();
        var newRule = new CustomXptValidationRule(
            Id: nextId,
            Name: $"自定义规则 {nextId}",
            Message: string.Empty,
            Description: string.Empty,
            Severity: CustomXptRuleSeverity.Warning,
            DataTypeScope: _dataType == CdiscDataType.Adam ? CustomXptDataTypeScope.Adam : CustomXptDataTypeScope.Sdtm,
            IsEnabled: true,
            IsBuiltIn: false,
            DatasetScopeKind: CustomXptDatasetScopeKind.All,
            VariableMatchKind: CustomXptVariableMatchKind.Exact,
            VariablePattern: string.Empty,
            CheckKind: CustomXptRuleCheckKind.NotMissing);

        var item = new CustomRuleListItem(newRule, OnRuleEnabledToggled);
        _allRules.Add(item);
        SearchText = string.Empty;
        ApplyFilter();
        SelectedRule = item;
        OnPropertyChanged(nameof(EnabledCountText));
        _messageService?.Info("已新建规则草稿，填写配置后点击“保存”生效。");
    }

    [RelayCommand(CanExecute = nameof(HasSelectedRule))]
    private void DuplicateRule()
    {
        if (SelectedRule is null)
            return;

        var nextId = GenerateNextRuleId();
        var cloned = BuildDraftRule() with
        {
            Id = nextId,
            Name = string.IsNullOrWhiteSpace(DraftName) ? $"复制规则 {nextId}" : $"{DraftName.Trim()} (副本)",
            IsBuiltIn = false,
            IsEnabled = true
        };
        var item = new CustomRuleListItem(cloned, OnRuleEnabledToggled);
        _allRules.Add(item);
        PersistAllRules();
        SearchText = string.Empty;
        ApplyFilter();
        SelectedRule = item;
        OnPropertyChanged(nameof(EnabledCountText));
        _messageService?.Success($"已复制为新规则 {nextId}。");
    }

    [RelayCommand(CanExecute = nameof(CanDeleteSelectedRule))]
    private void DeleteRule()
    {
        if (SelectedRule is null || SelectedRule.IsBuiltIn)
            return;

        var removedId = SelectedRule.Id;
        var index = _allRules.IndexOf(SelectedRule);
        _allRules.Remove(SelectedRule);
        PersistAllRules();
        ApplyFilter();
        SelectedRule = FilteredRules.Count == 0
            ? null
            : FilteredRules[Math.Clamp(index, 0, FilteredRules.Count - 1)];
        OnPropertyChanged(nameof(EnabledCountText));
        _messageService?.Success($"已删除规则 {removedId}。");
    }

    [RelayCommand(CanExecute = nameof(HasSelectedRule))]
    private void SaveRule()
    {
        if (SelectedRule is null)
            return;

        var draft = BuildDraftRule();
        var errors = CustomXptValidationRules.ValidateRule(draft);
        if (errors.Count > 0)
        {
            _messageService?.Warning(string.Join(" ", errors));
            return;
        }

        if (_allRules.Any(r => !ReferenceEquals(r, SelectedRule) && r.Id.Equals(draft.Id, StringComparison.OrdinalIgnoreCase)))
        {
            _messageService?.Warning($"规则编号 {draft.Id} 已存在，请使用其他编号。");
            return;
        }

        SelectedRule.Rule = draft;
        PersistAllRules();
        OnPropertyChanged(nameof(EnabledCountText));
        _messageService?.Success($"规则 {draft.Id} 已保存。");
    }

    [RelayCommand]
    private void ResetBuiltInRules()
    {
        var currentId = SelectedRule?.Id;
        _ruleStore.ResetBuiltInRules();
        ReloadRulesFromStore(currentId);
        _messageService?.Success("已恢复内置规则（KT0001–KT0003）默认配置。");
    }

    [RelayCommand]
    private void AddCondition()
    {
        Conditions.Add(new CustomRuleConditionDraft(ConditionOperatorOptions, CompareTargetOptions, OnDraftFieldChanged));
        OnDraftFieldChanged();
    }

    [RelayCommand]
    private void RemoveCondition(CustomRuleConditionDraft? condition)
    {
        if (condition is null)
            return;
        Conditions.Remove(condition);
        OnDraftFieldChanged();
    }

    [RelayCommand]
    private void ApplyRegexPreset(string? pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern))
            return;
        DraftRegexPattern = pattern;
    }

    [RelayCommand]
    private void SelectReferenceDatasetChip(string? datasetName)
    {
        if (string.IsNullOrWhiteSpace(datasetName))
            return;
        DraftReferenceDataset = datasetName.ToUpperInvariant();
    }

    [RelayCommand]
    private void ApplyGroupByChip(string? variable)
    {
        if (string.IsNullOrWhiteSpace(variable))
            return;
        var existing = DraftGroupByVariables
            .Split([',', ';', '，', '；'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();
        if (!existing.Any(x => x.Equals(variable, StringComparison.OrdinalIgnoreCase)))
            existing.Add(variable);
        DraftGroupByVariables = string.Join(", ", existing);
    }

    [RelayCommand]
    private void ToggleDatasetChip(string? datasetName)
    {
        if (string.IsNullOrWhiteSpace(datasetName))
            return;

        var existing = DraftDatasetNames
            .Split([',', ';', '，', '；'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();
        var matchIndex = existing.FindIndex(x => x.Equals(datasetName, StringComparison.OrdinalIgnoreCase));
        if (matchIndex >= 0)
            existing.RemoveAt(matchIndex);
        else
            existing.Add(datasetName.ToUpperInvariant());

        DraftDatasetNames = string.Join(", ", existing);
    }

    [RelayCommand]
    private void ApplyVariableChip(string? variable)
    {
        if (string.IsNullOrWhiteSpace(variable))
            return;

        if (variable.StartsWith("--", StringComparison.Ordinal))
        {
            DraftVariableMatchKind = FindOption(VariableMatchOptions, CustomXptVariableMatchKind.DomainPrefix);
            DraftVariablePattern = variable;
            return;
        }

        if (GetEnum(DraftVariableMatchKind, CustomXptVariableMatchKind.Exact) == CustomXptVariableMatchKind.Exact &&
            (CurrentCheckKind == CustomXptRuleCheckKind.Unique || !string.IsNullOrWhiteSpace(DraftVariablePattern)))
        {
            var existing = DraftVariablePattern
                .Split([',', ';', '，', '；'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToList();
            if (!existing.Any(x => x.Equals(variable, StringComparison.OrdinalIgnoreCase)))
                existing.Add(variable);
            DraftVariablePattern = string.Join(", ", existing);
        }
        else
        {
            DraftVariableMatchKind = FindOption(VariableMatchOptions, CustomXptVariableMatchKind.Exact);
            DraftVariablePattern = variable;
        }
    }

    private bool CanDryRunRule() => HasSelectedRule && _validator is not null && _project is not null && !IsTestingRule;

    [RelayCommand(CanExecute = nameof(CanDryRunRule))]
    private async Task DryRunRuleAsync()
    {
        if (_validator is null || _project is null || SelectedRule is null)
            return;

        var draft = BuildDraftRule();
        var errors = CustomXptValidationRules.ValidateRule(draft);
        if (errors.Count > 0)
        {
            _messageService?.Warning(string.Join(" ", errors));
            return;
        }

        IsTestingRule = true;
        using var loading = _messageService?.Loading("正在对当前项目已上传的 XPT 试跑此规则…");
        try
        {
            var result = await _validator.TestCustomRuleAsync(_project, _dataType, draft);
            if (result is null)
            {
                loading?.Info($"当前项目尚未上传 {(_dataType == CdiscDataType.Adam ? "ADaM" : "SDTM")} XPT 文件。");
                return;
            }

            if (result.Findings.Count == 0)
            {
                loading?.Success($"试跑完成：检查了 {result.FilesChecked} 个文件（匹配 {result.MatchingDatasets} 个数据集），未发现违规记录。");
                return;
            }

            var sb = new StringBuilder();
            sb.Append($"试跑完成：检查 {result.FilesChecked} 个文件（匹配 {result.MatchingDatasets} 个数据集），共命中 {result.Findings.Count} 条记录。");
            var samples = result.Findings.Take(3).Select(f =>
            {
                var row = f.Record is { } rec ? $"第 {rec.Number} 行" : "数据集级";
                var ctx = f.Context.Count > 0
                    ? string.Join(", ", f.Context.Select(c => $"{c.Name}=\"{c.Value}\""))
                    : f.DisplayMessage;
                return $"{f.Source} {row} ({ctx})";
            });
            sb.Append(" 示例：").Append(string.Join("；", samples));
            loading?.Warning(sb.ToString());
        }
        catch (Exception ex)
        {
            loading?.Error($"试跑失败：{ex.Message}");
        }
        finally
        {
            IsTestingRule = false;
        }
    }

    [RelayCommand]
    private void CloseDialog()
    {
        Close(new DialogHostResult { Result = DialogButtonResult.OK });
    }

    private void PersistAllRules()
    {
        _ruleStore.SaveRules(_allRules.Select(item => item.Rule).ToArray());
    }

    private string GenerateNextRuleId()
    {
        var maxNumber = 0;
        foreach (var item in _allRules)
        {
            if (item.Id.StartsWith("KT", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(item.Id[2..], out var number) &&
                number > maxNumber)
            {
                maxNumber = number;
            }
        }
        return $"KT{maxNumber + 1:D4}";
    }

    private void RefreshQuickVariableChips()
    {
        QuickVariableChips.Clear();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var preset in DefaultQuickVariables)
        {
            if (seen.Add(preset))
                QuickVariableChips.Add(preset);
        }

        if (_uploadedDatasetVars.Count == 0)
            return;

        var selectedDatasets = IsNamesScope
            ? DraftDatasetNames.Split([',', ';', '，', '；'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            : [];

        IEnumerable<string> sourceVars = selectedDatasets.Length > 0
            ? selectedDatasets
                .Where(_uploadedDatasetVars.ContainsKey)
                .SelectMany(ds => _uploadedDatasetVars[ds])
            : _uploadedDatasetVars.Values.SelectMany(v => v);

        foreach (var variable in sourceVars.Take(32))
        {
            if (seen.Add(variable))
                QuickVariableChips.Add(variable);
        }
    }

    private static RuleChoiceOption FindOption<TEnum>(IReadOnlyList<RuleChoiceOption> options, TEnum value) where TEnum : struct =>
        options.FirstOrDefault(o => Equals(o.Value, value)) ?? options[0];

    private static TEnum GetEnum<TEnum>(RuleChoiceOption? option, TEnum fallback) where TEnum : struct =>
        option?.Value is TEnum value ? value : fallback;
}
