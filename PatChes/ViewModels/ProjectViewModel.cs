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
    public static DataGridFieldId SdtmIgVersion { get; } = new("sdtmIgVersion");
    public static DataGridFieldId AdamIgVersion { get; } = new("adamIgVersion");
    public static DataGridFieldId Language { get; } = new("language");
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
            .Field(ProjectGridFields.DrugCode, static project => project.DrugCode ?? string.Empty, StringComparer.Ordinal)
            .Field(ProjectGridFields.SdtmIgVersion, static project => (int)project.SdtmIgVersion)
            .Field(ProjectGridFields.AdamIgVersion, static project => (int)project.AdamIgVersion)
            .Field(ProjectGridFields.Language, static project => (int)project.Language);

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
        LoadProjectsAsync().AwaitWithOpt();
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
        await _projectService.DeleteProjectAsync(project);
        _sourceCache.Remove(project);
        await WeakReferenceMessenger.Default.Send(new ProjectChangedMessage());
        _messageService.Success("Project deleted successfully");
    }

    [RelayCommand]
    private async Task Modify(ProjectDto project)
    {
        var parameters = new DialogParameters
        {
            { "Title", "Modify Project" },
            { "Project", project },
            { "IsNotEditMode", false }
        };

        var result = await _dialogHostService.ShowDialogAsync("ProjectDialog", parameters);
        if (result.Result != DialogButtonResult.Yes || !result.Parameters.ContainsKey("Project"))
            return;

        var updatedProject = result.Parameters.GetValue<ProjectDto>("Project");
        
        await _projectService.UpdateProjectAsync(updatedProject);
        await WeakReferenceMessenger.Default.Send(new ProjectChangedMessage());
        _messageService.Success("Project updated successfully");
    }
    
    [RelayCommand]
    private async Task AddProjectAsync()
    {
        var parameters = new DialogParameters
        {
            { "Title", "New Project" },
            { "IsNotEditMode", true }
        };
        var result = await _dialogHostService.ShowDialogAsync("ProjectDialog", parameters);
        if (result.Result != DialogButtonResult.Yes || !result.Parameters.ContainsKey("Project"))
            return;

        var project = result.Parameters.GetValue<ProjectDto>("Project");
        if (await _projectService.ProjectCodeExistsAsync(project.ProjectCode))
        {
            _messageService.Error("ProjectCode already exists and cannot be added");
            return;
        }

        var insertedProject = await _projectService.InsertProjectAsync(project);
        _sourceCache.AddOrUpdate(insertedProject);
        await WeakReferenceMessenger.Default.Send(new ProjectChangedMessage());
        _messageService.Success("Project added successfully");
    }
}
