using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AsyncNavigation;
using AsyncNavigation.Abstractions;
using AsyncNavigation.Core;
using AtomUI.Localization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PatChes.Controls.Toggles;
using PatChes.Models;
using PatChes.Models.Enums;
using PatChes.Services;
using PatChes.Services.Interface;

namespace PatChes.ViewModels;

public sealed record XptValidationDataTypeOption(CdiscDataType Value, string Label);

public enum XptValidationViewMode
{
    Summary,
    Details
}

public sealed partial class XptValidationSummaryRow(XptValidationIssueSummary issue) : ObservableObject
{
    public XptValidationIssueKey Key => issue.Key;
    public string SourceKind => Key.IsDefine ? "Define.xml" : "XPT";
    public int Found => issue.Found;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsDirty))]
    private string? _draft = issue.Explanation;

    private string _savedExplanation = issue.Explanation;
    public string SavedExplanation => _savedExplanation;
    public bool IsDirty => Normalize(Draft) != SavedExplanation;

    internal void AcceptSaved(string value)
    {
        if (SetProperty(ref _savedExplanation, value, nameof(SavedExplanation)))
            OnPropertyChanged(nameof(IsDirty));
    }

    internal static string Normalize(string? value) => string.IsNullOrWhiteSpace(value) ? string.Empty : value;
}

public partial class XptValidationViewModel(ICurrentProjectService projects, IXptValidationService validator,
    IXptValidationStore store, IDialogHostService dialogs, IProjectConfigService projectConfig,
    ILanguageManager? languageManager = null, IXptValidationSummaryStore? summaryStore = null,
    IMessageService? messageService = null, ICustomXptRuleStore? customRuleStore = null) : ViewModelBase
{
    public const string NavigationKey = "XptValidation";

    private static readonly XptValidationDataTypeOption[] Options =
        [new(CdiscDataType.Sdtm, "SDTM"), new(CdiscDataType.Adam, "ADaM")];

    private readonly IXptValidationSummaryStore? _summaryStore = summaryStore ?? store as IXptValidationSummaryStore;
    private Project? _project;
    private CdiscDataType _projectDataType;
    private bool _active;
    private bool _saving;
    private XptValidationSummary? _summary;
    private bool _summaryStale;
    private CancellationTokenSource? _restore;
    private CancellationTokenSource? _validation;
    private CancellationTokenSource? _preview;
    private CancellationTokenSource? _saveExplanation;
    private UiTextKey _status = UiTextKey.XptValidationSelectProject;
    private string? _validationError;
    private UiTextKey? _previewStatus;
    private string? _previewError;
    private UiTextKey? _saveStatus;
    private string? _saveError;

    internal event Action? ExplanationSaved;

    public IReadOnlyList<XptValidationDataTypeOption> DataTypes => Options;

    public IReadOnlyList<SegmentedOption> ViewModeOptions { get; } =
    [
        SegmentedOption.Localized(XptValidationViewMode.Summary, UiTextKey.XptValidationSummaryTab),
        SegmentedOption.Localized(XptValidationViewMode.Details, UiTextKey.XptValidationDetailsTab)
    ];

    private SegmentedOption? _selectedViewModeOption;

    public SegmentedOption SelectedViewModeOption
    {
        get => _selectedViewModeOption ??= ViewModeOptions[0];
        set
        {
            if (value is null || !SetProperty(ref _selectedViewModeOption, value))
                return;

            if (!IsDetailsSelected)
                CloseDetails();
            OnPropertyChanged(nameof(SelectedViewMode));
            OnPropertyChanged(nameof(IsSummarySelected));
            OnPropertyChanged(nameof(IsDetailsSelected));
        }
    }

    public XptValidationViewMode SelectedViewMode =>
        SelectedViewModeOption.Value is XptValidationViewMode mode ? mode : XptValidationViewMode.Summary;

    public bool IsSummarySelected => SelectedViewMode == XptValidationViewMode.Summary;
    public bool IsDetailsSelected => SelectedViewMode == XptValidationViewMode.Details;

    [ObservableProperty] private XptValidationDataTypeOption? _selectedDataType = Options[0];

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Run), nameof(Findings), nameof(HasFindings), nameof(ConfigurationText))]
    private XptValidationSnapshot? _snapshot;

    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(ValidateCommand), nameof(CancelValidationCommand), nameof(SaveExplanationCommand), nameof(ManageCustomRulesCommand))]
    private bool _isRunning;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasSummaryRows), nameof(SummaryTotalsText))]
    private IReadOnlyList<XptValidationSummaryRow> _summaryRows = [];

    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasSelectedSummaryIssue)), NotifyCanExecuteChangedFor(nameof(SaveExplanationCommand))]
    private XptValidationSummaryRow? _selectedSummaryIssue;

    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(SaveExplanationCommand))]
    private bool _isSavingExplanation;

    private XptValidationFinding? _detailFinding;

    public XptValidationFinding? DetailFinding
    {
        get => _detailFinding;
        private set
        {
            if (SetProperty(ref _detailFinding, value))
            {
                OnPropertyChanged(nameof(HasPreviewLocation));
                OnPropertyChanged(nameof(PreviewRecordText));
            }
        }
    }

    [ObservableProperty] private IReadOnlyList<XptValidationCell> _previewCells = [];

    public XptValidationRun? Run => Snapshot?.Run;
    public IReadOnlyList<XptValidationFinding> Findings => Run?.Findings ?? [];
    public bool HasFindings => Findings.Count != 0;
    public bool HasSummaryRows => SummaryRows.Count != 0;
    public bool HasSelectedSummaryIssue => SelectedSummaryIssue is not null;
    public bool HasPreviewLocation => DetailFinding?.PhysicalRecordNumber is not null;

    public string StatusText => _status switch
    {
        UiTextKey.XptValidationReady => Format(_status, SelectedDataType?.Label),
        UiTextKey.XptValidationNoFiles => Format(_status, SelectedDataType?.Label) + ShowingSavedText,
        UiTextKey.XptValidationCompleted => CompletedText(),
        UiTextKey.XptValidationFailed or UiTextKey.XptValidationSaveFailed or UiTextKey.XptValidationSaveConfigFailed =>
            Format(_status, _validationError) + ShowingSavedText,
        UiTextKey.XptValidationLoadSavedFailed => Format(_status, _validationError),
        UiTextKey.XptValidationCancelled => UiText.Get(_status) + ShowingSavedText,
        _ => UiText.Get(_status)
    };

    private string ShowingSavedText => Snapshot is null ? string.Empty : UiText.Get(UiTextKey.XptValidationShowingSaved);

    public string? SummaryTotalsText => HasSummaryRows
        ? Format(UiTextKey.XptValidationSummaryTotals, SummaryRows.Count, SummaryRows.Sum(row => row.Found))
        : null;

    public string? ConfigurationText => Snapshot is { Run: var run, CompletedAt: var completed }
        ? Format(UiTextKey.XptValidationConfiguration, run.Engine, run.DataStandard, run.DefineStandard, run.SdtmCtVersion) +
          (run.AdamCtVersion is { } adam ? Format(UiTextKey.XptValidationAdamCt, adam) : string.Empty) +
          Format(UiTextKey.XptValidationLastCompleted, completed.ToLocalTime())
        : null;

    public string? PreviewRecordText => DetailFinding is { PhysicalRecordNumber: { } number } finding
        ? Format(UiTextKey.XptValidationPhysicalRecord, finding.Source, number)
        : null;

    public string? PreviewStatusText => _previewStatus switch
    {
        UiTextKey.XptValidationPreviewFailed => Format(UiTextKey.XptValidationPreviewFailed, _previewError),
        { } key => UiText.Get(key),
        _ => null
    };

    public string? SaveStatusText => _saveStatus switch
    {
        UiTextKey.XptValidationExplanationSaveFailed => Format(_saveStatus.Value, _saveError),
        { } key => UiText.Get(key),
        _ => null
    };

    public override Task OnNavigatedToAsync(NavigationContext context) => Dispatcher.UIThread.CheckAccess()
        ? ActivateAsync()
        : Dispatcher.UIThread.InvokeAsync(ActivateAsync);

    private Task ActivateAsync()
    {
        if (_active)
            return Task.CompletedTask;
        _project = projects.CurrentProject;
        _projectDataType = projects.CdiscDataType;
        SelectedDataType = OptionFor(_projectDataType);
        _active = true;
        projects.Changed += OnProjectChanged;
        if (languageManager is not null)
            languageManager.LanguageChanged += OnLanguageChanged;
        return RefreshContextAsync();
    }

    public override Task OnNavigatedFromAsync(NavigationContext context) => OnUiThreadAsync(Deactivate);

    public override Task OnUnloadAsync(CancellationToken cancellationToken) => OnUiThreadAsync(Deactivate);

    private void Deactivate()
    {
        if (!_active)
            return;
        _active = false;
        projects.Changed -= OnProjectChanged;
        if (languageManager is not null)
            languageManager.LanguageChanged -= OnLanguageChanged;
        _project = null;
        ResetContext();
        SetStatus(UiTextKey.XptValidationSelectProject);
        ValidateCommand.NotifyCanExecuteChanged();
        SaveExplanationCommand.NotifyCanExecuteChanged();
    }

    private void OnProjectChanged()
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(OnProjectChanged);
            return;
        }
        if (!_active || MatchesProjectContext())
            return;
        var dataTypeChanged = _projectDataType != projects.CdiscDataType;
        _project = projects.CurrentProject;
        _projectDataType = projects.CdiscDataType;
        if (dataTypeChanged && SelectedDataType != OptionFor(_projectDataType))
            SelectedDataType = OptionFor(_projectDataType);
        else
            _ = RefreshContextAsync();
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => OnLanguageChanged(sender, e));
            return;
        }
        if (!_active)
            return;
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(SummaryTotalsText));
        OnPropertyChanged(nameof(ConfigurationText));
        OnPropertyChanged(nameof(PreviewRecordText));
        OnPropertyChanged(nameof(PreviewStatusText));
        OnPropertyChanged(nameof(SaveStatusText));
    }

    partial void OnSelectedDataTypeChanged(XptValidationDataTypeOption? value)
    {
        if (_active)
            _ = RefreshContextAsync();
    }

    partial void OnSelectedSummaryIssueChanged(XptValidationSummaryRow? oldValue, XptValidationSummaryRow? newValue)
    {
        if (oldValue is not null)
            oldValue.PropertyChanged -= OnSelectedSummaryIssuePropertyChanged;
        if (newValue is not null)
            newValue.PropertyChanged += OnSelectedSummaryIssuePropertyChanged;
        if (!_summaryStale && !IsSavingExplanation)
            SetSaveStatus(null);
    }

    private void OnSelectedSummaryIssuePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(XptValidationSummaryRow.IsDirty))
            SaveExplanationCommand.NotifyCanExecuteChanged();
        if (e.PropertyName == nameof(XptValidationSummaryRow.Draft) && !_summaryStale && !IsSavingExplanation)
            SetSaveStatus(null);
    }

    internal bool TryOpenDetails(XptValidationFinding finding)
    {
        if (!_active || _validation is not null || DetailFinding is not null || !MatchesProjectContext() ||
            !Findings.Any(current => ReferenceEquals(current, finding)))
            return false;

        DetailFinding = finding;
        if (finding.PhysicalRecordNumber is not null)
            _ = ReadPreviewAsync(finding);
        return true;
    }

    internal void CloseDetails()
    {
        if (DetailFinding is null)
            return;

        ResetPreview();
        DetailFinding = null;
    }

    private bool CanValidate() => _active && _project is not null && SelectedDataType is not null &&
                                  MatchesProjectContext() && _restore is null && _validation is null;

    [RelayCommand(CanExecute = nameof(CanValidate), AllowConcurrentExecutions = true)]
    private async Task ValidateAsync()
    {
        if (!CanValidate() || _project is not { } project || SelectedDataType is not { } dataType)
            return;

        using var request = new CancellationTokenSource();
        _validation = request;
        ValidateCommand.NotifyCanExecuteChanged();
        SaveExplanationCommand.NotifyCanExecuteChanged();
        CloseDetails();
        ILoadingMessageHandle? loadingToast = null;
        try
        {
            var setup = await validator.GetSetupAsync(project, dataType.Value, request.Token);
            if (!IsCurrent(_validation, request) || request.IsCancellationRequested)
                return;
            var enabledCustomRuleCount = (customRuleStore ?? CustomXptRuleStore.BuiltInOnly)
                .GetRules()
                .Count(rule => rule.IsEnabled);
            var decision = await dialogs.ShowDialogAsync("DefineValidationConfigDialog", new DialogParameters
            {
                { "Title", UiText.Get(UiTextKey.XptValidationConfirmConfig) },
                { "Project", project },
                { "XptSetup", setup },
                { "EnabledCustomRuleCount", enabledCustomRuleCount },
                { "CancellationToken", request.Token }
            });
            if (!IsCurrent(_validation, request) || request.IsCancellationRequested ||
                decision.Result != DialogButtonResult.OK || decision.Parameters?.ContainsKey("Config") != true)
                return;
            var config = decision.Parameters.GetValue<XptValidationConfig>("Config");
            loadingToast = messageService?.Loading(UiText.Get(UiTextKey.XptValidationRunning));
            SetStatus(UiTextKey.XptValidationSavingConfig);
            await projectConfig.SaveValidationSettingsAsync(project.Id, config, request.Token);
            if (!IsCurrent(_validation, request) || request.IsCancellationRequested)
                return;

            IsRunning = true;
            SetStatus(UiTextKey.XptValidationRunning);
            var result = await validator.ValidateAsync(project, dataType.Value, config, request.Token);
            request.Token.ThrowIfCancellationRequested();
            if (!IsCurrent(_validation, request))
                return;

            if (result is null)
            {
                SetStatus(UiTextKey.XptValidationNoFiles);
                loadingToast?.Warning(Format(UiTextKey.XptValidationNoFiles, dataType.Label));
                return;
            }

            var snapshot = new XptValidationSnapshot(result, DateTimeOffset.UtcNow);
            _saving = true;
            CancelValidationCommand.NotifyCanExecuteChanged();
            SetStatus(UiTextKey.XptValidationSaving);
            await store.SaveAsync(project.Id, dataType.Value, snapshot, request.Token);
            var summary = await LoadSummaryForSnapshotAsync(project.Id, dataType.Value, snapshot, request.Token);
            if (IsCurrent(_validation, request))
            {
                ShowSnapshot(snapshot, summary);
                loadingToast?.Success(StatusText);
            }
        }
        catch (Exception exception)
        {
            if (IsCurrent(_validation, request))
            {
                if (request.IsCancellationRequested)
                {
                    SetStatus(UiTextKey.XptValidationCancelled);
                    loadingToast?.Info(UiText.Get(UiTextKey.XptValidationCancelled));
                }
                else
                {
                    var key = _status == UiTextKey.XptValidationSavingConfig
                        ? UiTextKey.XptValidationSaveConfigFailed
                        : _saving ? UiTextKey.XptValidationSaveFailed : UiTextKey.XptValidationFailed;
                    SetStatus(key, exception.Message);
                    loadingToast?.Error(Format(key, exception.Message));
                }
            }
        }
        finally
        {
            loadingToast?.Dispose();
            if (ReferenceEquals(_validation, request))
            {
                _validation = null;
                _saving = false;
                if (IsRunning)
                    IsRunning = false;
                else
                {
                    ValidateCommand.NotifyCanExecuteChanged();
                    SaveExplanationCommand.NotifyCanExecuteChanged();
                }
            }
        }
    }

    private bool CanCancelValidation() => IsRunning && !_saving && _validation is { IsCancellationRequested: false };

    private bool CanManageCustomRules() => !IsRunning;

    [RelayCommand(CanExecute = nameof(CanManageCustomRules))]
    private async Task ManageCustomRulesAsync()
    {
        if (!CanManageCustomRules())
            return;

        var parameters = new DialogParameters
        {
            { "Title", UiText.Get(UiTextKey.XptValidationCustomRules) },
            { "RuleStore", customRuleStore ?? CustomXptRuleStore.BuiltInOnly },
            { "Validator", validator },
            { "DataType", SelectedDataType?.Value ?? CdiscDataType.Sdtm }
        };
        if (_project is not null)
            parameters.Add("Project", _project);
        if (messageService is not null)
            parameters.Add("MessageService", messageService);

        await dialogs.ShowDialogAsync(Dialogs.CustomValidationRulesViewModel.DialogName, parameters);
    }

    [RelayCommand(CanExecute = nameof(CanCancelValidation))]
    private void CancelValidation()
    {
        if (!CanCancelValidation())
            return;
        SetStatus(UiTextKey.XptValidationCancelling);
        _validation?.Cancel();
        CancelValidationCommand.NotifyCanExecuteChanged();
    }

    private bool CanSaveExplanation() => _active && MatchesProjectContext() && _summaryStore is not null &&
        _summary is not null && !_summaryStale && _validation is null && !IsRunning && !IsSavingExplanation &&
        SelectedSummaryIssue is { IsDirty: true } row && SummaryRows.Contains(row);

    [RelayCommand(CanExecute = nameof(CanSaveExplanation), AllowConcurrentExecutions = true)]
    private async Task SaveExplanationAsync()
    {
        if (!CanSaveExplanation() || _summaryStore is null || _project is not { } project ||
            SelectedDataType is not { } dataType || _summary is not { } summary || SelectedSummaryIssue is not { } row)
            return;

        using var request = new CancellationTokenSource();
        _saveExplanation = request;
        IsSavingExplanation = true;
        SetSaveStatus(UiTextKey.XptValidationExplanationSaving);
        var text = XptValidationSummaryRow.Normalize(row.Draft);
        try
        {
            var saved = await _summaryStore.TrySaveExplanationAsync(project.Id, dataType.Value, summary.Revision, row.Key, text, request.Token);
            if (!IsCurrent(_saveExplanation, request))
                return;
            if (!saved)
            {
                _summaryStale = true;
                SetSaveStatus(UiTextKey.XptValidationExplanationStale);
                SaveExplanationCommand.NotifyCanExecuteChanged();
                return;
            }
            row.AcceptSaved(text);
            SetSaveStatus(ReferenceEquals(row, SelectedSummaryIssue) ? UiTextKey.XptValidationExplanationSaved : null);
            ExplanationSaved?.Invoke();
        }
        catch (Exception exception)
        {
            if (IsCurrent(_saveExplanation, request))
                SetSaveStatus(UiTextKey.XptValidationExplanationSaveFailed, exception.Message);
        }
        finally
        {
            if (ReferenceEquals(_saveExplanation, request))
            {
                _saveExplanation = null;
                IsSavingExplanation = false;
            }
        }
    }

    private async Task ReadPreviewAsync(XptValidationFinding finding)
    {
        using var request = new CancellationTokenSource();
        _preview = request;
        SetPreviewStatus(UiTextKey.XptValidationPreviewLoading);
        try
        {
            var cells = await validator.ReadRecordAsync(finding, request.Token);
            if (!IsCurrent(_preview, request))
                return;

            PreviewCells = cells ?? [];
            SetPreviewStatus(PreviewCells.Count == 0 ? UiTextKey.XptValidationPreviewUnavailable : null);
        }
        catch (Exception exception)
        {
            if (IsCurrent(_preview, request) && !request.IsCancellationRequested)
                SetPreviewStatus(UiTextKey.XptValidationPreviewFailed, exception.Message);
        }
        finally
        {
            if (ReferenceEquals(_preview, request))
                _preview = null;
        }
    }

    private async Task RefreshContextAsync()
    {
        ResetContext();
        if (_project is not { } project || SelectedDataType is not { } dataType)
        {
            SetStatus(_project is null ? UiTextKey.XptValidationSelectProject : UiTextKey.XptValidationReady);
            ValidateCommand.NotifyCanExecuteChanged();
            SaveExplanationCommand.NotifyCanExecuteChanged();
            return;
        }

        using var request = new CancellationTokenSource();
        _restore = request;
        SetStatus(UiTextKey.XptValidationLoadingSaved);
        ValidateCommand.NotifyCanExecuteChanged();
        SaveExplanationCommand.NotifyCanExecuteChanged();
        try
        {
            var saved = await store.LoadAsync(project.Id, dataType.Value, request.Token);
            if (!IsCurrent(_restore, request))
                return;

            if (saved is null)
            {
                SetStatus(UiTextKey.XptValidationReady);
                return;
            }

            var summary = await LoadSummaryForSnapshotAsync(project.Id, dataType.Value, saved, request.Token);
            if (!IsCurrent(_restore, request))
                return;

            ShowSnapshot(saved, summary);
        }
        catch (Exception exception)
        {
            if (IsCurrent(_restore, request))
                SetStatus(UiTextKey.XptValidationLoadSavedFailed, exception.Message);
        }
        finally
        {
            if (ReferenceEquals(_restore, request))
            {
                _restore = null;
                ValidateCommand.NotifyCanExecuteChanged();
                SaveExplanationCommand.NotifyCanExecuteChanged();
            }
        }
    }

    private async Task<XptValidationSummary> LoadSummaryForSnapshotAsync(
        int projectId, CdiscDataType dataType, XptValidationSnapshot snapshot, CancellationToken cancellationToken)
    {
        if (_summaryStore is not null &&
            await _summaryStore.LoadSummaryAsync(projectId, dataType, cancellationToken) is { } loaded)
            return loaded;

        return BuildInMemorySummary(snapshot);
    }

    private static XptValidationSummary BuildInMemorySummary(XptValidationSnapshot snapshot)
    {
        var issues = snapshot.Run.Findings.GroupBy(XptValidationIssueKey.From)
            .OrderByDescending(group => group.Key.IsDefine)
            .ThenBy(group => group.Key.Source, StringComparer.OrdinalIgnoreCase)
            .ThenBy(group => group.Key.RuleId, StringComparer.Ordinal)
            .ThenBy(group => group.Key.Message, StringComparer.Ordinal)
            .ThenBy(group => group.Key.Severity)
            .Select(group => new XptValidationIssueSummary(group.Key, group.Count(), string.Empty))
            .ToArray();
        return new XptValidationSummary(snapshot.CompletedAt, string.Empty, issues);
    }

    private void ResetContext()
    {
        var previousRestore = _restore;
        _restore = null;
        previousRestore?.Cancel();
        var previousValidation = _validation;
        _validation = null;
        previousValidation?.Cancel();
        var previousSave = _saveExplanation;
        _saveExplanation = null;
        previousSave?.Cancel();
        _saving = false;
        CloseDetails();
        Snapshot = null;
        _summary = null;
        _summaryStale = false;
        SelectedSummaryIssue = null;
        SummaryRows = [];
        IsSavingExplanation = false;
        SetSaveStatus(null);
        IsRunning = false;
    }

    private void ShowSnapshot(XptValidationSnapshot snapshot, XptValidationSummary summary)
    {
        var previousSave = _saveExplanation;
        _saveExplanation = null;
        previousSave?.Cancel();
        IsSavingExplanation = false;
        _summaryStale = false;
        SetSaveStatus(null);
        SelectedSummaryIssue = null;
        _summary = summary;
        SummaryRows = summary.Issues.Select(issue => new XptValidationSummaryRow(issue)).ToArray();
        Snapshot = snapshot;
        SetStatus(HasFindings ? UiTextKey.XptValidationCompleted : UiTextKey.XptValidationNoFindings);
        SaveExplanationCommand.NotifyCanExecuteChanged();
    }

    private void ResetPreview()
    {
        var previous = _preview;
        _preview = null;
        previous?.Cancel();
        PreviewCells = [];
        SetPreviewStatus(null);
    }

    private bool MatchesProjectContext() => ReferenceEquals(_project, projects.CurrentProject) &&
                                            _projectDataType == projects.CdiscDataType;

    private bool IsCurrent(CancellationTokenSource? current, CancellationTokenSource request) =>
        ReferenceEquals(current, request) && _active && MatchesProjectContext();

    private void SetStatus(UiTextKey status, string? error = null)
    {
        _status = status;
        _validationError = error;
        OnPropertyChanged(nameof(StatusText));
    }

    private void SetPreviewStatus(UiTextKey? status, string? error = null)
    {
        _previewStatus = status;
        _previewError = error;
        OnPropertyChanged(nameof(PreviewStatusText));
    }

    private void SetSaveStatus(UiTextKey? status, string? error = null)
    {
        _saveStatus = status;
        _saveError = error;
        OnPropertyChanged(nameof(SaveStatusText));
    }

    private string CompletedText()
    {
        var defineCount = Findings.Count(finding => finding.IsDefine);
        return Format(UiTextKey.XptValidationCompleted, Findings.Count - defineCount, defineCount);
    }

    private static XptValidationDataTypeOption OptionFor(CdiscDataType value) =>
        Options.First(option => option.Value == value);

    private static string Format(UiTextKey key, params object?[] args) =>
        string.Format(CultureInfo.CurrentCulture, UiText.Get(key), args);

    private static async Task OnUiThreadAsync(Action action)
    {
        if (Dispatcher.UIThread.CheckAccess())
            action();
        else
            await Dispatcher.UIThread.InvokeAsync(action);
    }
}
