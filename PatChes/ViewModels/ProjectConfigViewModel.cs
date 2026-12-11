using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using AsyncNavigation;
using AsyncNavigation.Abstractions;
using AsyncNavigation.Core;
using Avalonia.Collections;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PatChes.Controls.Toggles;
using PatChes.Extensions;
using PatChes.Models;
using PatChes.Models.Dto;
using PatChes.Services.Interface;
using PatChes.Utils;

namespace PatChes.ViewModels;

public partial class ProjectConfigViewModel : ViewModelBase
{
    private readonly ICurrentProjectService _currentProjectService;
    private readonly IProjectConfigService _projectConfigService;
    private readonly IMessageService _messageService;
    private readonly DefineValidationOptions _validationOptions;
    private bool _isPageActive;
    private bool _isApplyingConfig;
    private ProjectConfigDto? _savedSnapshot;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCurrentProject))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    [NotifyCanExecuteChangedFor(nameof(ResetCommand))]
    private Project? _currentProject;

    [ObservableProperty]
    private ProjectConfigDto _config = new();

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    [NotifyCanExecuteChangedFor(nameof(ResetCommand))]
    private bool _isSaving;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ResetCommand))]
    private bool _isDirty;

    [ObservableProperty]
    private IReadOnlyList<string> _validationEngines;

    [ObservableProperty]
    private IReadOnlyList<string> _dataStandardVersions;

    [ObservableProperty]
    private IReadOnlyList<string> _sdtmCtVersions;

    public AvaloniaList<SegmentedOption> SectionItems { get; } =
    [
        SegmentedOption.Localized("Basic", UiTextKey.BasicConfig),
        SegmentedOption.Localized("DefineValidation", UiTextKey.DefineValidation)
    ];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBasicSectionSelected))]
    [NotifyPropertyChangedFor(nameof(IsDefineValidationSectionSelected))]
    private SegmentedOption? _selectedSection;

    public bool IsBasicSectionSelected =>
        !string.Equals(SelectedSection?.Value?.ToString(), "DefineValidation", StringComparison.Ordinal);

    public bool IsDefineValidationSectionSelected =>
        string.Equals(SelectedSection?.Value?.ToString(), "DefineValidation", StringComparison.Ordinal);

    public bool HasCurrentProject => CurrentProject != null;

    public SdtmIgVersion[] SdtmIgVersions { get; } = Enum.GetValues<SdtmIgVersion>();
    public AdamIgVersion[] AdamIgVersions { get; } = Enum.GetValues<AdamIgVersion>();
    public Language[] Languages { get; } = Enum.GetValues<Language>();

    public ProjectConfigViewModel(
        ICurrentProjectService currentProjectService,
        IProjectConfigService projectConfigService,
        IMessageService messageService)
    {
        _currentProjectService = currentProjectService;
        _projectConfigService = projectConfigService;
        _messageService = messageService;

        _validationOptions = DefineValidationOptionsProvider.Load();
        _validationEngines = _validationOptions.Engines;
        _sdtmCtVersions = _validationOptions.SdtmCtVersions;
        _dataStandardVersions = _validationOptions.GetDataStandardsForEngine(ProjectConfig.DefaultValidationEngine);
        _selectedSection = SectionItems[0];

        _currentProjectService.Changed += OnCurrentProjectServiceChanged;
    }

    partial void OnConfigChanging(ProjectConfigDto value)
    {
        if (_config != null)
            _config.PropertyChanged -= OnConfigPropertyChanged;
    }

    partial void OnConfigChanged(ProjectConfigDto value)
    {
        value.PropertyChanged += OnConfigPropertyChanged;
        UpdateDirtyState();
    }

    private void OnConfigPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!_isApplyingConfig && e.PropertyName == nameof(ProjectConfigDto.ValidationEngine))
        {
            UpdateDataStandardOptionsForEngine(Config.ValidationEngine, preserveCurrentSelection: false);
        }

        UpdateDirtyState();
    }

    private void UpdateDirtyState()
    {
        if (_savedSnapshot == null)
        {
            IsDirty = false;
            return;
        }

        IsDirty = Config.SdtmIgVersion != _savedSnapshot.SdtmIgVersion ||
                  Config.AdamIgVersion != _savedSnapshot.AdamIgVersion ||
                  Config.Language != _savedSnapshot.Language ||
                  Config.ValidateStandardLabels != _savedSnapshot.ValidateStandardLabels ||
                  !string.Equals(Config.ValidationEngine, _savedSnapshot.ValidationEngine, StringComparison.Ordinal) ||
                  !string.Equals(Config.SdtmCtVersion, _savedSnapshot.SdtmCtVersion, StringComparison.Ordinal) ||
                  !string.Equals(Config.DataStandardVersion, _savedSnapshot.DataStandardVersion, StringComparison.Ordinal);
    }

    private void OnCurrentProjectServiceChanged()
    {
        if (!_isPageActive)
            return;

        if (Dispatcher.UIThread.CheckAccess())
        {
            RefreshForCurrentProject();
            return;
        }

        Dispatcher.UIThread.Post(RefreshForCurrentProject);
    }

    private void RefreshForCurrentProject()
    {
        if (!_isPageActive)
            return;

        CurrentProject = _currentProjectService.CurrentProject;
        LoadConfigAsync().AwaitWithOpt(onError: ex =>
            _messageService.Error($"Failed to load project configuration: {ex.Message}"));
    }

    public override async Task OnNavigatedToAsync(NavigationContext context)
    {
        _isPageActive = true;
        CurrentProject = _currentProjectService.CurrentProject;
        await LoadConfigAsync();
    }

    public override Task OnNavigatedFromAsync(NavigationContext context)
    {
        _isPageActive = false;
        return Task.CompletedTask;
    }

    private async Task LoadConfigAsync()
    {
        var project = CurrentProject;
        if (project == null)
        {
            _savedSnapshot = null;
            ApplyConfig(new ProjectConfigDto());
            IsDirty = false;
            return;
        }

        var loaded = await _projectConfigService.GetDtoByProjectIdAsync(project.Id);
        _savedSnapshot = CloneDto(loaded);
        ApplyConfig(loaded);
        IsDirty = false;
    }

    private void ApplyConfig(ProjectConfigDto config)
    {
        _isApplyingConfig = true;
        try
        {
            EnsureOptionExists(ValidationEngines, config.ValidationEngine, list => ValidationEngines = list);
            EnsureOptionExists(SdtmCtVersions, config.SdtmCtVersion, list => SdtmCtVersions = list);
            UpdateDataStandardOptionsForEngine(config.ValidationEngine, preserveCurrentSelection: true, config.DataStandardVersion);
            Config = config;
        }
        finally
        {
            _isApplyingConfig = false;
        }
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

    private bool CanSave() => HasCurrentProject && !IsSaving;

    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SaveAsync()
    {
        if (CurrentProject == null)
            return;

        IsSaving = true;
        try
        {
            Config.ProjectId = CurrentProject.Id;
            var saved = await _projectConfigService.SaveAsync(Config);
            _savedSnapshot = CloneDto(saved);
            ApplyConfig(saved);
            IsDirty = false;
            _messageService.Success("Project configuration saved successfully");
        }
        catch (Exception ex)
        {
            _messageService.Error($"Failed to save project configuration: {ex.Message}");
        }
        finally
        {
            IsSaving = false;
        }
    }

    private bool CanReset() => HasCurrentProject && IsDirty && !IsSaving;

    [RelayCommand(CanExecute = nameof(CanReset))]
    private void Reset()
    {
        if (_savedSnapshot == null)
            return;

        ApplyConfig(CloneDto(_savedSnapshot));
        IsDirty = false;
    }

    private static ProjectConfigDto CloneDto(ProjectConfigDto source) => new()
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
}
