using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AtomUI.Desktop.Controls;
using Avalonia.Collections;
using Avalonia.Threading;
using PatChes.Extensions;
using PatChes.Models.Dto;
using PatChes.Services;
using PatChes.Services.Interface;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AsyncNavigation.Abstractions;
using AsyncNavigation.Core;
using NavigationContext = AsyncNavigation.NavigationContext;

namespace PatChes.ViewModels.Defines;

public partial class DefineIssuesViewModel : ConfirmNavigationViewModelBase
{
    private readonly IDefineIssueService _defineIssueService;
    private readonly ICurrentProjectService _currentProjectService;
    private readonly IProjectConfigService _projectConfigService;
    private readonly IDialogHostService _dialogHostService;
    private readonly IMessageService _messageService;
    private readonly INotificationService _notificationService;
    private readonly IDefineXmlValidationService _defineXmlValidationService;

    [ObservableProperty]
    private AvaloniaList<DefineIssueDto> _issues = [];

    private IDisposable? _activeProjectRefresh;

    public DefineIssuesViewModel(
        IDefineIssueService defineIssueService,
        ICurrentProjectService currentProjectService,
        IProjectConfigService projectConfigService,
        IDialogHostService dialogHostService,
        IMessageService messageService,
        INotificationService notificationService,
        IDefineXmlValidationService defineXmlValidationService)
    {
        _defineIssueService = defineIssueService;
        _currentProjectService = currentProjectService;
        _projectConfigService = projectConfigService;
        _dialogHostService = dialogHostService;
        _messageService = messageService;
        _notificationService = notificationService;
        _defineXmlValidationService = defineXmlValidationService;
    }

    public override async Task OnNavigatedToAsync(NavigationContext navigationContext)
    {
        await base.OnNavigatedToAsync(navigationContext);
        _activeProjectRefresh?.Dispose();
        _activeProjectRefresh = RegisterActiveProjectRefresh(RefreshForCurrentProjectAsync);
    }

    public override Task OnNavigatedFromAsync(NavigationContext navigationContext)
    {
        return base.OnNavigatedFromAsync(navigationContext);
    }

    private Task RefreshForCurrentProjectAsync(CancellationToken cancellationToken)
        => RefreshProjectDataAsync(LoadDataAsync, cancellationToken);

    [RelayCommand]
    private async Task ValidateDefineXmlAsync()
    {
        var project = _currentProjectService.CurrentProject;
        if (project == null)
        {
            _messageService.Error("Please select a project before validating Define XML.");
            return;
        }

        try
        {
            var currentConfig = await _projectConfigService.GetDtoByProjectIdAsync(project.Id);
            var dialogResult = await _dialogHostService.ShowDialogAsync("DefineValidationConfigDialog", new DialogParameters
            {
                { "Title", UiText.Get(UiTextKey.DefineValidationConfigTitle) },
                { "Project", project },
                { "CdiscDataType", _currentProjectService.CdiscDataType },
                { "Config", currentConfig }
            });
            if (dialogResult.Result != DialogButtonResult.OK ||
                dialogResult.Parameters == null ||
                !dialogResult.Parameters.ContainsKey("Config"))
                return;

            var confirmedConfig = dialogResult.Parameters.GetValue<ProjectConfigDto>("Config");
            confirmedConfig.ProjectId = project.Id;

            await ExecuteLoadingAsync(async () =>
            {
                await _projectConfigService.SaveAsync(confirmedConfig);
                var result = await _defineXmlValidationService.ValidateAsync();
                await LoadDataAsync();
                _notificationService.Success(
                    $"Define XML validation completed: {result.ErrorCount} error(s), {result.WarningCount} warning(s).");
            });
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"Define XML validation failed: {exception}");
            _notificationService.Error("Define XML validation failed", exception.Message);
        }
    }

    [RelayCommand]
    public Task LoadDataAsync() => LoadDataAsync(CancellationToken.None);

    public async Task LoadDataAsync(CancellationToken cancellationToken)
    {
        var project = _currentProjectService.CurrentProject;
        if (project == null)
        {
            Issues.Clear();
            return;
        }

        var projectId = project.Id;
        var cdiscDataType = _currentProjectService.CdiscDataType;
        var issues = await Task.Run(
            () => _defineIssueService.GetProjectIssuesAsync(projectId, cdiscDataType),
            cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        Issues.Clear();
        Issues.AddRange(issues.OrderBy(issue => issue.Pinnacle21Id, StringComparer.Ordinal));
    }

    [RelayCommand]
    private async Task DeleteSelectedAsync(IReadOnlyList<object>? selectedItems)
    {
        var selectedIds = selectedItems?.OfType<DefineIssueDto>().Select(issue => issue.Id).ToList() ?? [];
        if (selectedIds.Count == 0)
        {
            _messageService.Info("Please select at least one issue to delete.");
            return;
        }

        var project = _currentProjectService.CurrentProject;
        if (project == null)
            return;

        var result = await _dialogHostService.ShowDialogAsync("ConfirmDialog", new DialogParameters
        {
            { "Title", UiText.Get(UiTextKey.DeleteSelectedDefineIssuesTitle) },
            { "Message", string.Format(UiText.Get(UiTextKey.DeleteSelectedDefineIssuesMessage), selectedIds.Count) }
        });
        if (result.Result != DialogButtonResult.OK)
            return;

        var deletedCount = await _defineIssueService.DeleteIssuesAsync(
            project.Id,
            _currentProjectService.CdiscDataType,
            selectedIds);
        await LoadDataAsync();
        _notificationService.Success($"{deletedCount} issue(s) deleted successfully.");
    }
}
