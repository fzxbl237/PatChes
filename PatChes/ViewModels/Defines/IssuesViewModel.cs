using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AtomUI.Desktop.Controls;
using Avalonia.Collections;
using Avalonia.Threading;
using PatChes.Extensions;
using PatChes.Models;
using PatChes.Models.Dto;
using PatChes.Models.Enums;
using PatChes.Services;
using PatChes.Services.Interface;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AsyncNavigation.Abstractions;
using AsyncNavigation.Core;
using NavigationContext = AsyncNavigation.NavigationContext;

namespace PatChes.ViewModels.Defines;

public partial class IssuesViewModel : ConfirmNavigationViewModelBase
{
    private readonly IIssueService _issueService;
    private readonly ICurrentProjectService _currentProjectService;
    private readonly IDialogHostService _dialogHostService;
    private readonly IMessageService _messageService;

    [ObservableProperty]
    private AvaloniaList<IssueDto> _issues = [];

    private IDisposable? _activeProjectRefresh;

    public IssuesViewModel(
        IIssueService issueService,
        ICurrentProjectService currentProjectService,
        IDialogHostService dialogHostService,
        IMessageService messageService)
    {
        _issueService = issueService;
        _currentProjectService = currentProjectService;
        _dialogHostService = dialogHostService;
        _messageService = messageService;
    }

    public override async Task OnNavigatedToAsync(NavigationContext navigationContext)
    {
        await base.OnNavigatedToAsync(navigationContext);
        _activeProjectRefresh?.Dispose();
        _activeProjectRefresh = RegisterActiveProjectRefresh(RefreshForCurrentProjectAsync);
        if (!ProjectDataLoadCompleted)
            Dispatcher.UIThread.Post(() => RefreshForCurrentProjectAsync(CancellationToken.None).AwaitWithOpt());
    }

    public override Task OnNavigatedFromAsync(NavigationContext navigationContext)
    {
        _activeProjectRefresh?.Dispose();
        _activeProjectRefresh = null;
        return base.OnNavigatedFromAsync(navigationContext);
    }

    private Task RefreshForCurrentProjectAsync(CancellationToken cancellationToken)
        => RefreshProjectDataAsync(LoadDataAsync, cancellationToken);

    [RelayCommand]
    public Task LoadDataAsync() => LoadDataAsync(CancellationToken.None);

    public async Task LoadDataAsync(CancellationToken cancellationToken)
    {
        var currentProject = _currentProjectService.CurrentProject;
        if (currentProject == null)
        {
            Issues.Clear();
            return;
        }

        var projectId = currentProject.Id;
        var cdiscDataType = _currentProjectService.CdiscDataType;
        var issues = await Task.Run(
            () => _issueService.GetProjectIssuesAsync(projectId, cdiscDataType),
            cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        Issues.Clear();
        Issues.AddRange(issues);
    }

    [RelayCommand]
    private async Task DeleteSelectedAsync(IReadOnlyList<object>? selectedItems)
    {
        var selectedIssueIds = selectedItems?.OfType<IssueDto>().Select(o => o.Id).ToList() ?? [];
        if (selectedIssueIds.Count == 0)
        {
            _messageService.Info("Please select at least one issue to delete.");
            return;
        }

        var currentProject = _currentProjectService.CurrentProject;
        if (currentProject == null)
            return;

        var result = await _dialogHostService.ShowDialogAsync("ConfirmDialog", new DialogParameters
        {
            { "Title", "Delete Selected Issues" },
            { "Message", $"Are you sure you want to delete {selectedIssueIds.Count} selected issue(s)?" }
        });
        if (result.Result != DialogButtonResult.OK)
            return;

        var deletedCount = await _issueService.DeleteIssuesAsync(
            currentProject.Id,
            _currentProjectService.CdiscDataType,
            selectedIssueIds);
        await LoadDataAsync();
        _messageService.Success($"{deletedCount} issue(s) deleted successfully.");
    }
}
