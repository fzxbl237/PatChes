using System;
using System.Collections.ObjectModel;
using System.Reactive.Concurrency;
using System.Reactive.Linq;
using System.Threading;
using System.Threading.Tasks;
using PatChes.Models.Dto;
using AtomUI.Desktop.Controls;
using PatChes.Services;
using PatChes.Messages;
using PatChes.Services.Interface;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using AsyncNavigation.Abstractions;
using AsyncNavigation.Core;
using DynamicData;
using DynamicData.Binding;
using PatChes.Extensions;

namespace PatChes.ViewModels;

public static class ProjectGridFields
{
    public static DataGridFieldId ProjectCode { get; } = new("projectCode");
    public static DataGridFieldId ProtocolCode { get; } = new("protocolCode");
    public static DataGridFieldId ProtocolDescription { get; } = new("protocolDescription");
    public static DataGridFieldId DrugCode { get; } = new("drugCode");
}

public partial class ProjectViewModel : ViewModelBase
{
    private readonly IProjectService _projectService;
    private readonly IDialogHostService _dialogHostService;
    private readonly IMessageService _messageService;

    private readonly SourceCache<ProjectDto, int> _sourceCache = new(project => project.Id);
    private readonly ReadOnlyObservableCollection<ProjectDto> _projects;

    public ReadOnlyObservableCollection<ProjectDto> Projects => _projects;

    [ObservableProperty]
    private IDataGridSource? _dataGridSource;

    [ObservableProperty]
    private DataGridQuery _query = DataGridQuery.Empty;

    private static readonly DataGridLocalSourceDescriptor<ProjectDto> DataGridSourceDescriptor =
        DataGridLocalSourceDescriptor.For<ProjectDto>(static project => DataGridRowKey.FromInt64(project.Id))
            .Field(ProjectGridFields.ProjectCode, static project => project.ProjectCode ?? string.Empty, StringComparer.Ordinal)
            .Field(ProjectGridFields.ProtocolCode, static project => project.ProtocolCode ?? string.Empty, StringComparer.Ordinal)
            .Field(ProjectGridFields.ProtocolDescription, static project => project.ProtocolDescription ?? string.Empty, StringComparer.Ordinal)
            .Field(ProjectGridFields.DrugCode, static project => project.DrugCode ?? string.Empty, StringComparer.Ordinal);

    public ProjectViewModel(IProjectService projectService, IDialogHostService dialogHostService,IMessageService messageService)
    {
        _projectService = projectService;
        _dialogHostService = dialogHostService;
        _messageService = messageService;

        _sourceCache.Connect()
            .ObserveOn(new SynchronizationContextScheduler(SynchronizationContext.Current!))
            .Bind(out _projects)
            .Subscribe();

        DataGridSource = DataGridLocalSource.Create(_projects, DataGridSourceDescriptor);
        LoadProjectsAsync().AwaitWithOpt(onError: exception => _messageService.Error($"Failed to load projects: {exception.Message}"));
    }

    private async Task LoadProjectsAsync()
    {
        var projects = await _projectService.GetAllProjectDtosAsync();
        _sourceCache.Edit(cache =>
        {
            cache.Clear();
            cache.AddOrUpdate(projects);
        });
    }

    [RelayCommand]
    private async Task Delete(ProjectDto project)
    {
        if (!await UiDialog.ConfirmAsync(
                UiText.Get(UiTextKey.DeleteProjectPrompt),
                UiText.Get(UiTextKey.Delete)))
        {
            return;
        }

        int deleted;
        try
        {
            deleted = await _projectService.DeleteProjectAsync(project);
        }
        catch (Exception exception)
        {
            try
            {
                await LoadProjectsAsync();
            }
            catch (Exception refreshException)
            {
                Console.Error.WriteLine($"Failed to refresh projects after delete error: {refreshException}");
            }

            await WeakReferenceMessenger.Default.Send(new ProjectChangedMessage());
            _messageService.Error($"Failed to delete project: {exception.Message}");
            return;
        }

        _sourceCache.Remove(project);
        await WeakReferenceMessenger.Default.Send(new ProjectChangedMessage());
        if (deleted == 0)
        {
            _messageService.Warning("Project was already deleted");
            return;
        }

        _messageService.Success("Project deleted successfully");
    }

    [RelayCommand]
    private async Task Modify(ProjectDto project)
    {
        var parameters = new DialogParameters
        {
            { "Title", UiText.Get(UiTextKey.ModifyProject) },
            { "Project", project },
            { "IsNotEditMode", false }
        };

        var result = await _dialogHostService.ShowDialogAsync("ProjectDialog", parameters);
        if (result.Result != DialogButtonResult.Yes || !result.Parameters.ContainsKey("Project"))
            return;

        var updatedProject = result.Parameters.GetValue<ProjectDto>("Project");

        try
        {
            var updated = await _projectService.UpdateProjectAsync(updatedProject);
            if (updated == 0)
            {
                _messageService.Warning("Project was not updated because it no longer exists");
                await LoadProjectsAsync();
                return;
            }

            _sourceCache.AddOrUpdate(updatedProject);
            await WeakReferenceMessenger.Default.Send(new ProjectChangedMessage());
            _messageService.Success("Project updated successfully");
        }
        catch (Exception exception)
        {
            _messageService.Error($"Failed to update project: {exception.Message}");
        }
    }
    
    [RelayCommand]
    private async Task AddProjectAsync()
    {
        var parameters = new DialogParameters
        {
            { "Title", UiText.Get(UiTextKey.NewProject) }
        };
        var result = await _dialogHostService.ShowDialogAsync("NewProjectDialog", parameters);
        if (result.Result != DialogButtonResult.Yes ||
            result.Parameters == null ||
            !result.Parameters.ContainsKey("Project"))
            return;

        var insertedProject = result.Parameters.GetValue<ProjectDto>("Project");
        var uploadedFileCount = result.Parameters.ContainsKey("UploadedFileCount")
            ? result.Parameters.GetValue<int>("UploadedFileCount")
            : 0;

        _sourceCache.AddOrUpdate(insertedProject);
        await WeakReferenceMessenger.Default.Send(new ProjectChangedMessage(insertedProject.Id));
        _messageService.Success(uploadedFileCount > 0
            ? $"Project added successfully ({uploadedFileCount} file(s) uploaded)"
            : "Project added successfully");
    }
}
