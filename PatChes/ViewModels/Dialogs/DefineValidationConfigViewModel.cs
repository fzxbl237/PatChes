using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AsyncNavigation.Abstractions;
using AsyncNavigation.Core;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PatChes.Models;
using PatChes.Models.Dto;
using PatChes.Models.Enums;
using PatChes.Services;
using PatChes.Utils;

namespace PatChes.ViewModels.Dialogs;

public partial class DefineValidationConfigViewModel : DialogViewModelBase
{
    internal const string DialogName = "DefineValidationConfigDialog";
    private readonly DefineValidationOptions _validationOptions;
    private XptValidationSetup? _xptSetup;

    public string? XptDataType => _xptSetup?.DataType switch { CdiscDataType.Sdtm => "SDTM", CdiscDataType.Adam => "ADaM", _ => null };
    public bool IsXptValidation => _xptSetup is not null;
    public bool UsesLatestAdamCt => _xptSetup?.DataType == CdiscDataType.Adam;
    private bool _isApplyingConfig;

    [ObservableProperty]
    private string _title = UiText.Get(UiTextKey.DefineValidationConfigTitle);

    [ObservableProperty]
    private string? _projectCode;

    [ObservableProperty]
    private string? _protocolCode;

    [ObservableProperty]
    private ProjectConfigDto _config = new();

    [ObservableProperty]
    private IReadOnlyList<string> _validationEngines;

    [ObservableProperty]
    private IReadOnlyList<string> _dataStandardVersions;

    [ObservableProperty]
    private IReadOnlyList<string> _sdtmCtVersions;

    [ObservableProperty]
    private bool _includeCustomRules = true;

    [ObservableProperty]
    private string _includeCustomRulesLabel = UiText.Get(UiTextKey.XptValidationIncludeCustomRules);

    public DefineValidationConfigViewModel()
    {
        _validationOptions = DefineValidationOptionsProvider.Load();
        _validationEngines = _validationOptions.Engines;
        _sdtmCtVersions = _validationOptions.SdtmCtVersions;
        _dataStandardVersions = _validationOptions.GetDataStandardsForEngine(ProjectConfig.DefaultValidationEngine);
    }

    partial void OnConfigChanging(ProjectConfigDto value)
    {
        if (_config != null)
            _config.PropertyChanged -= OnConfigPropertyChanged;
    }

    partial void OnConfigChanged(ProjectConfigDto value)
    {
        value.PropertyChanged += OnConfigPropertyChanged;
    }

    private void OnConfigPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_isApplyingConfig)
            return;
        if (e.PropertyName == nameof(ProjectConfigDto.ValidationEngine))
        {
            if (_xptSetup is null)
                UpdateDataStandardOptionsForEngine(Config.ValidationEngine, preserveCurrentSelection: false);
            else
                UpdateXptDataStandards();
        }
        ConfirmCommand.NotifyCanExecuteChanged();
    }

    public override Task OnDialogOpenedAsync(IDialogParameters? parameters, CancellationToken cancellationToken)
    {
        parameters ??= new DialogParameters();

        if (parameters.ContainsKey("Title"))
        {
            var title = parameters.GetValue<string>("Title");
            if (!string.IsNullOrWhiteSpace(title))
                Title = title;
        }

        if (parameters.ContainsKey("Project"))
        {
            var project = parameters.GetValue<Project>("Project");
            ProjectCode = project.ProjectCode;
            ProtocolCode = project.ProtocolCode;
        }

        if (parameters.ContainsKey("XptSetup"))
        {
            _xptSetup = parameters.GetValue<XptValidationSetup>("XptSetup");
            var suggested = _xptSetup.SuggestedConfig;
            ValidationEngines = _xptSetup.Engines.Select(engine => engine.Name).ToArray();
            SdtmCtVersions = _xptSetup.SdtmCtVersions;
            DataStandardVersions = _xptSetup.Engines.First(engine => engine.Name == suggested.Engine).DataStandards;
            Config = new ProjectConfigDto
            {
                ValidationEngine = suggested.Engine,
                DataStandardVersion = suggested.DataStandard,
                SdtmCtVersion = suggested.SdtmCtVersion
            };
            IncludeCustomRules = suggested.IncludeCustomRules;
            IncludeCustomRulesLabel = parameters.ContainsKey("EnabledCustomRuleCount")
                ? string.Format(UiText.Get(UiTextKey.XptValidationIncludeCustomRulesCount), parameters.GetValue<int>("EnabledCustomRuleCount"))
                : UiText.Get(UiTextKey.XptValidationIncludeCustomRules);
            OnPropertyChanged(nameof(IsXptValidation));
            OnPropertyChanged(nameof(XptDataType));
            OnPropertyChanged(nameof(UsesLatestAdamCt));
            ConfirmCommand.NotifyCanExecuteChanged();
            return Task.CompletedTask;
        }

        var source = parameters.ContainsKey("Config")
            ? parameters.GetValue<ProjectConfigDto>("Config")
            : new ProjectConfigDto();

        var workingCopy = new ProjectConfigDto
        {
            Id = source.Id,
            ProjectId = source.ProjectId,
            SdtmIgVersion = source.SdtmIgVersion,
            AdamIgVersion = source.AdamIgVersion,
            Language = source.Language,
            ValidationEngine = source.ValidationEngine,
            SdtmCtVersion = source.SdtmCtVersion,
            DataStandardVersion = source.DataStandardVersion,
            ValidateStandardLabels = source.ValidateStandardLabels
        };

        _isApplyingConfig = true;
        try
        {
            EnsureOptionExists(ValidationEngines, workingCopy.ValidationEngine, list => ValidationEngines = list);
            EnsureOptionExists(SdtmCtVersions, workingCopy.SdtmCtVersion, list => SdtmCtVersions = list);
            UpdateDataStandardOptionsForEngine(workingCopy.ValidationEngine, preserveCurrentSelection: true, workingCopy.DataStandardVersion);
            Config = workingCopy;
        }
        finally
        {
            _isApplyingConfig = false;
        }

        return Task.CompletedTask;
    }

    private void UpdateDataStandardOptionsForEngine(
        string? engine,
        bool preserveCurrentSelection,
        string? explicitDataStandard = null)
    {
        var options = _validationOptions.GetDataStandardsForEngine(engine);
        var current = explicitDataStandard ?? Config.DataStandardVersion;

        if (preserveCurrentSelection)
        {
            if (!string.IsNullOrWhiteSpace(current) &&
                !options.Contains(current, StringComparer.Ordinal))
            {
                options = [current, .. options];
            }

            DataStandardVersions = options;
            return;
        }

        DataStandardVersions = options;
        if (options.Count == 0)
            return;

        if (!string.IsNullOrWhiteSpace(current) &&
            options.Contains(current, StringComparer.Ordinal))
        {
            return;
        }

        var matched = DefineValidationOptions.FindMatchingDataStandard(options, current);
        Config.DataStandardVersion = matched ?? options[0];
    }

    private static void EnsureOptionExists(
        IReadOnlyList<string> existing,
        string? value,
        Action<IReadOnlyList<string>> assign)
    {
        if (string.IsNullOrWhiteSpace(value) || existing.Contains(value, StringComparer.Ordinal))
            return;

        assign([value, .. existing]);
    }

    private void UpdateXptDataStandards()
    {
        var previous = Config.DataStandardVersion;
        var options = _xptSetup!.Engines.FirstOrDefault(engine => engine.Name == Config.ValidationEngine)?.DataStandards ?? [];
        var guide = previous?.Split('(', 2)[0].TrimEnd();
        DataStandardVersions = options;
        Config.DataStandardVersion = options.FirstOrDefault(option => option.Split('(', 2)[0].TrimEnd() == guide)
            ?? options.FirstOrDefault();
    }

    private bool CanConfirm() => _xptSetup is null ||
        (ValidationEngines.Contains(Config.ValidationEngine) && DataStandardVersions.Contains(Config.DataStandardVersion) &&
         SdtmCtVersions.Contains(Config.SdtmCtVersion));

    [RelayCommand(CanExecute = nameof(CanConfirm))]
    private void Confirm()
    {
        if (!CanConfirm())
            return;
        Close(new DialogHostResult
        {
            Result = DialogButtonResult.OK,
            Parameters = new DialogParameters
            {
                { "Config", _xptSetup is null ? Config : new XptValidationConfig(Config.ValidationEngine!,
                    Config.DataStandardVersion!, Config.SdtmCtVersion!, IncludeCustomRules) }
            }
        });
    }

    [RelayCommand]
    private void Cancel()
    {
        Close(new DialogHostResult(DialogButtonResult.Cancel));
    }
}
