using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AsyncNavigation.Abstractions;
using AsyncNavigation.Core;
using AtomUI.Controls;
using AtomUI.Desktop.Controls;
using Avalonia;
using Avalonia.Collections;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FluentValidation;
using PatChes.Controls.Toggles;
using PatChes.Models;
using PatChes.Models.Dto;
using PatChes.Models.Enums;
using PatChes.Services;
using PatChes.Services.Interface;
using PatChes.Utils;
using PatChes.Validations.Form;

namespace PatChes.ViewModels.Dialogs;

public partial class NewProjectViewModel : DialogViewModelBase
{
    private const int LastStepIndex = 2;

    private readonly IValidator<ProjectDto> _validator;
    private readonly FormProjectValidator _formProjectValidator;
    private readonly IProjectService _projectService;
    private readonly IMessageService _messageService;
    private readonly DefineValidationOptions _validationOptions;
    private bool _isApplyingConfig;

    [ObservableProperty]
    private string _title = "New Project";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStep0))]
    [NotifyPropertyChangedFor(nameof(IsStep1))]
    [NotifyPropertyChangedFor(nameof(IsStep2))]
    [NotifyPropertyChangedFor(nameof(CanGoPrevious))]
    [NotifyPropertyChangedFor(nameof(CanGoNext))]
    [NotifyPropertyChangedFor(nameof(IsLastStep))]
    [NotifyCanExecuteChangedFor(nameof(PreviousStepCommand))]
    [NotifyCanExecuteChangedFor(nameof(NextStepCommand))]
    [NotifyCanExecuteChangedFor(nameof(FinishCommand))]
    private int _currentStep;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PreviousStepCommand))]
    [NotifyCanExecuteChangedFor(nameof(NextStepCommand))]
    [NotifyCanExecuteChangedFor(nameof(FinishCommand))]
    private bool _isValidatingStep;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PreviousStepCommand))]
    [NotifyCanExecuteChangedFor(nameof(NextStepCommand))]
    [NotifyCanExecuteChangedFor(nameof(FinishCommand))]
    private bool _isSubmitting;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStepError))]
    private string? _stepErrorMessage;

    [ObservableProperty]
    private ProjectDto _project = new();

    [ObservableProperty]
    private ProjectConfigDto _config = new();

    [ObservableProperty]
    private IList<IFormValidator> _validators = [];

    [ObservableProperty]
    private IReadOnlyList<string> _validationEngines;

    [ObservableProperty]
    private IReadOnlyList<string> _dataStandardVersions;

    [ObservableProperty]
    private IReadOnlyList<string> _sdtmCtVersions;

    public AvaloniaList<SegmentedOption> UploadFileTypeSegments { get; } =
    [
        new(ProjectFileType.Protocol, "Protocol"),
        new(ProjectFileType.Acrf, "aCRF"),
        new(ProjectFileType.Sdtm, "SDTM"),
        new(ProjectFileType.Adam, "ADaM")
    ];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsProtocolUploadSelected))]
    [NotifyPropertyChangedFor(nameof(IsAcrfUploadSelected))]
    [NotifyPropertyChangedFor(nameof(IsSdtmUploadSelected))]
    [NotifyPropertyChangedFor(nameof(IsAdamUploadSelected))]
    private SegmentedOption? _selectedUploadSegment;

    public ObservableCollection<UploadFileItem> ProtocolFiles { get; } = [];
    public ObservableCollection<UploadFileItem> AcrfFiles { get; } = [];
    public ObservableCollection<UploadFileItem> SdtmFiles { get; } = [];
    public ObservableCollection<UploadFileItem> AdamFiles { get; } = [];

    public IReadOnlyList<FilePickerFileType> PdfFileTypes { get; } =
    [
        new FilePickerFileType("PDF Files")
        {
            Patterns = ["*.pdf"],
            MimeTypes = ["application/pdf"]
        }
    ];

    public IReadOnlyList<FilePickerFileType> XptFileTypes { get; } =
    [
        new FilePickerFileType("XPT Files")
        {
            Patterns = ["*.xpt"]
        }
    ];

    public SdtmIgVersion[] SdtmIgVersions { get; } = Enum.GetValues<SdtmIgVersion>();
    public AdamIgVersion[] AdamIgVersions { get; } = Enum.GetValues<AdamIgVersion>();
    public Language[] Languages { get; } = Enum.GetValues<Language>();

    public bool IsStep0 => CurrentStep == 0;
    public bool IsStep1 => CurrentStep == 1;
    public bool IsStep2 => CurrentStep == 2;
    public bool CanGoPrevious => CurrentStep > 0;
    public bool CanGoNext => CurrentStep < LastStepIndex;
    public bool IsLastStep => CurrentStep == LastStepIndex;
    public bool HasStepError => !string.IsNullOrWhiteSpace(StepErrorMessage);

    public bool IsProtocolUploadSelected => SelectedUploadFileType == ProjectFileType.Protocol;
    public bool IsAcrfUploadSelected => SelectedUploadFileType == ProjectFileType.Acrf;
    public bool IsSdtmUploadSelected => SelectedUploadFileType == ProjectFileType.Sdtm;
    public bool IsAdamUploadSelected => SelectedUploadFileType == ProjectFileType.Adam;

    private ProjectFileType SelectedUploadFileType =>
        SelectedUploadSegment?.Value is ProjectFileType fileType
            ? fileType
            : ProjectFileType.Protocol;

    public string UploadSummaryText =>
        $"已选择文件：Protocol {CountValid(ProtocolFiles)} · aCRF {CountValid(AcrfFiles)} · SDTM {CountValid(SdtmFiles)} · ADaM {CountValid(AdamFiles)}";

    public NewProjectViewModel(
        IValidator<ProjectDto> validator,
        FormProjectValidator formProjectValidator,
        IProjectService projectService,
        IMessageService messageService)
    {
        _validator = validator;
        _formProjectValidator = formProjectValidator;
        _projectService = projectService;
        _messageService = messageService;

        _validationOptions = DefineValidationOptionsProvider.Load();
        _validationEngines = _validationOptions.Engines;
        _sdtmCtVersions = _validationOptions.SdtmCtVersions;
        _dataStandardVersions = _validationOptions.GetDataStandardsForEngine(ProjectConfig.DefaultValidationEngine);
        _selectedUploadSegment = UploadFileTypeSegments[0];

        AttachUploadCollection(ProtocolFiles);
        AttachUploadCollection(AcrfFiles);
        AttachUploadCollection(SdtmFiles);
        AttachUploadCollection(AdamFiles);

        _config.PropertyChanged += OnConfigPropertyChanged;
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

    private void AttachUploadCollection(ObservableCollection<UploadFileItem> collection)
    {
        collection.CollectionChanged += OnUploadCollectionChanged;
    }

    private void OnUploadCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.OldItems != null)
        {
            foreach (UploadFileItem item in e.OldItems)
                item.PropertyChanged -= OnUploadFileItemPropertyChanged;
        }

        if (e.NewItems != null)
        {
            foreach (UploadFileItem item in e.NewItems)
                item.PropertyChanged += OnUploadFileItemPropertyChanged;
        }

        OnPropertyChanged(nameof(UploadSummaryText));
    }

    private void OnUploadFileItemPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == UploadFileItem.StatusProperty)
            OnPropertyChanged(nameof(UploadSummaryText));
    }

    private void OnConfigPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!_isApplyingConfig && e.PropertyName == nameof(ProjectConfigDto.ValidationEngine))
        {
            UpdateDataStandardOptionsForEngine(Config.ValidationEngine);
        }
    }

    private void UpdateDataStandardOptionsForEngine(string? engine)
    {
        var options = _validationOptions.GetDataStandardsForEngine(engine);
        DataStandardVersions = options;
        if (options.Count == 0)
            return;

        if (!string.IsNullOrWhiteSpace(Config.DataStandardVersion) &&
            options.Contains(Config.DataStandardVersion, StringComparer.Ordinal))
        {
            return;
        }

        var matched = DefineValidationOptions.FindMatchingDataStandard(options, Config.DataStandardVersion);
        Config.DataStandardVersion = matched ?? options[0];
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

        _formProjectValidator.IsInEditMode = false;
        _formProjectValidator.Validator = _validator;
        _formProjectValidator.ProjectDto = Project;

        Validators.Clear();
        Validators.Add(_formProjectValidator);

        _isApplyingConfig = true;
        try
        {
            Config = new ProjectConfigDto
            {
                SdtmIgVersion = SdtmIgVersion.SDTMIG3_4,
                AdamIgVersion = AdamIgVersion.ADAMIG1_3,
                Language = Language.En,
                ValidationEngine = ValidationEngines.Contains(ProjectConfig.DefaultValidationEngine, StringComparer.Ordinal)
                    ? ProjectConfig.DefaultValidationEngine
                    : ValidationEngines.FirstOrDefault() ?? ProjectConfig.DefaultValidationEngine,
                SdtmCtVersion = SdtmCtVersions.Contains(ProjectConfig.DefaultSdtmCtVersion, StringComparer.Ordinal)
                    ? ProjectConfig.DefaultSdtmCtVersion
                    : SdtmCtVersions.FirstOrDefault() ?? ProjectConfig.DefaultSdtmCtVersion,
                DataStandardVersion = ProjectConfig.DefaultDataStandardVersion
            };
            UpdateDataStandardOptionsForEngine(Config.ValidationEngine);
        }
        finally
        {
            _isApplyingConfig = false;
        }

        CurrentStep = 0;
        StepErrorMessage = null;
        return Task.CompletedTask;
    }

    public async Task TryNavigateToStepAsync(int targetStep)
    {
        if (IsSubmitting || IsValidatingStep)
            return;

        if (targetStep < 0 || targetStep > LastStepIndex || targetStep == CurrentStep)
            return;

        if (targetStep < CurrentStep)
        {
            StepErrorMessage = null;
            CurrentStep = targetStep;
            return;
        }

        if (CurrentStep == 0)
        {
            var valid = await ValidateBasicInfoStepAsync();
            if (!valid)
                return;
        }

        StepErrorMessage = null;
        CurrentStep = targetStep;
    }

    private async Task<bool> ValidateBasicInfoStepAsync()
    {
        IsValidatingStep = true;
        try
        {
            StepErrorMessage = null;
            var validationResult = await _validator.ValidateAsync(Project);
            if (!validationResult.IsValid)
            {
                StepErrorMessage = validationResult.Errors.FirstOrDefault()?.ErrorMessage
                    ?? "Please complete all required project fields.";
                return false;
            }

            if (await _projectService.ProjectCodeExistsAsync(Project.ProjectCode))
            {
                StepErrorMessage = "Project Code already exists and cannot be added.";
                return false;
            }

            return true;
        }
        finally
        {
            IsValidatingStep = false;
        }
    }

    private bool CanExecutePrevious() => CanGoPrevious && !IsValidatingStep && !IsSubmitting;

    [RelayCommand(CanExecute = nameof(CanExecutePrevious))]
    private void PreviousStep()
    {
        if (CurrentStep > 0)
        {
            StepErrorMessage = null;
            CurrentStep--;
        }
    }

    private bool CanExecuteNext() => CanGoNext && !IsValidatingStep && !IsSubmitting;

    [RelayCommand(CanExecute = nameof(CanExecuteNext))]
    private async Task NextStepAsync()
    {
        if (CurrentStep == 0)
        {
            var valid = await ValidateBasicInfoStepAsync();
            if (!valid)
                return;
        }

        StepErrorMessage = null;
        if (CurrentStep < LastStepIndex)
            CurrentStep++;
    }

    private bool CanExecuteFinish() => IsLastStep && !IsValidatingStep && !IsSubmitting;

    [RelayCommand(CanExecute = nameof(CanExecuteFinish))]
    private async Task FinishAsync()
    {
        if (!await ValidateBasicInfoStepAsync())
        {
            CurrentStep = 0;
            return;
        }

        IsSubmitting = true;
        StepErrorMessage = null;
        try
        {
            var pendingFiles = CollectPendingFiles();
            var createdProject = await _projectService.CreateProjectAsync(Project, Config, pendingFiles);
            Close(new DialogHostResult
            {
                Result = DialogButtonResult.Yes,
                Parameters = new DialogParameters
                {
                    { "Project", createdProject },
                    { "UploadedFileCount", pendingFiles.Count }
                }
            });
        }
        catch (Exception ex)
        {
            StepErrorMessage = $"Failed to create project: {ex.Message}";
            _messageService.Error(StepErrorMessage);
        }
        finally
        {
            IsSubmitting = false;
        }
    }

    [RelayCommand]
    private void Cancel()
    {
        if (IsSubmitting)
            return;

        Close(new DialogHostResult(DialogButtonResult.Cancel));
    }

    public void NotifyInvalidFileRejected(string message)
    {
        _messageService.Warning(message);
    }

    private List<PendingProjectFileUpload> CollectPendingFiles()
    {
        var result = new List<PendingProjectFileUpload>();
        AppendValidFiles(result, ProjectFileType.Protocol, ProtocolFiles);
        AppendValidFiles(result, ProjectFileType.Acrf, AcrfFiles);
        AppendValidFiles(result, ProjectFileType.Sdtm, SdtmFiles);
        AppendValidFiles(result, ProjectFileType.Adam, AdamFiles);
        return result;
    }

    private static void AppendValidFiles(
        List<PendingProjectFileUpload> destination,
        ProjectFileType fileType,
        IEnumerable<UploadFileItem> items)
    {
        foreach (var item in items)
        {
            if (!IsValidUploadItem(item))
                continue;

            destination.Add(new PendingProjectFileUpload(
                fileType,
                item.Name,
                item.Path!.LocalPath));
        }
    }

    private static int CountValid(IEnumerable<UploadFileItem> items) =>
        items.Count(IsValidUploadItem);

    private static bool IsValidUploadItem(UploadFileItem item) =>
        item.Status is not (FileUploadStatus.Failed or FileUploadStatus.Cancelled) &&
        item.Path is { IsFile: true } &&
        !string.IsNullOrWhiteSpace(item.Name);
}
