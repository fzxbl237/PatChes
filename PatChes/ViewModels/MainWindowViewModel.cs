using System;
using System.Collections.Generic;
using System.Threading;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using AtomUI.Controls;
using AtomUI.Controls.Primitives;
using AtomUI.Controls.Utils;
using AtomUI.Desktop.Controls;
using AtomUI.Desktop.Controls.Primitives;
using AtomUI.Icons;
using AtomUI.Icons.AntDesign;
using AtomUI.Theme.Configuration;
using AtomUI.Theme.DesignTokens;
using AtomUI.Theme.Schema;
using Avalonia.Collections;
using Avalonia.Controls;
using PatChes.Diagnostics;
using PatChes.Extensions;
using PatChes.Messages;
using PatChes.Models;
using PatChes.Models.Enums;
using PatChes.Services.Interface;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using AsyncNavigation.Abstractions;

namespace PatChes.ViewModels;

public partial class MainWindowViewModel : ObservableObject
{
    private readonly IRegionManager _regionManager;
    private readonly IProjectService _projectService;
    private readonly ICurrentProjectService _currentProjectService;
    private readonly ISettingsService _settingsService;

    [ObservableProperty] private NavMenuNode? _selectedNavMenuItem;

    [ObservableProperty] private Project? _currentProject;
    [ObservableProperty] private bool _isNavigationCollapsed;
    
    public int NavigationWidth => IsNavigationCollapsed ? 80 : 220;

    public TreeNodePath DefaultSelectedPath { get; set; } = new("/Projects");

    public AvaloniaList<Project> Projects { get; set; } = [];

    private const string CurrentProjectIdKey = "CurrentProjectId";
    
    public ThemeConfig NavMenuConfig { get; }

    public string DisplayVersion => $"v{Version}";

    private static string Version
    {
        get
        {
            var assembly = typeof(MainWindowViewModel).Assembly;
            var metadataVersion = assembly
                .GetCustomAttributes<AssemblyMetadataAttribute>()
                .FirstOrDefault(attribute => attribute.Key == "PatChesVersion")
                ?.Value;

            return !string.IsNullOrWhiteSpace(metadataVersion)
                ? metadataVersion
                : assembly.GetName().Version?.ToString(3) ?? string.Empty;
        }
    }

    public MainWindowViewModel(
        IRegionManager regionManager,
        IProjectService projectService,
        ICurrentProjectService currentProjectService,
        ISettingsService settingsService)
    {
        _regionManager = regionManager;
        _projectService = projectService;
        _currentProjectService = currentProjectService;
        _settingsService = settingsService;
        WeakReferenceMessenger.Default.Register<ProjectChangedMessage>(this, (_, message) =>
        {
            ProjectSwitchDiagnostics.Write("ProjectChangedMessage.received", "starting refresh");
            var refreshTask = RefreshProjectsAsync();
            message.Reply(refreshTask);
            ProjectSwitchDiagnostics.Write("ProjectChangedMessage.replied", $"task status={refreshTask.Status}");
        });
        ProjectSwitchDiagnostics.Write("LoadProjects.start", "constructor scheduled initial refresh");
        LoadProjects().AwaitWithOpt(
            () => ProjectSwitchDiagnostics.Write("LoadProjects.completed", "initial refresh completed"),
            exception => ProjectSwitchDiagnostics.Write("LoadProjects.failed", $"{exception.GetType().Name}: {exception.Message}"));
        NavMenuConfig = BuildControlConfig(ControlAlgorithmMode.Global);
    }
    
    public AvaloniaList<NavMenuNode> NavMenuItems { get; set; } =
    [new(){ Header = "Projects",Icon = new ProjectOutlined(),ItemKey = "Projects"},
        new(){ Header = "Files",Icon = new FileAddOutlined(),ItemKey = "Files"},
        new(){ Header = "SDTM Define",Icon = new DatabaseOutlined(),ItemKey = "SdtmDefine"},
        new(){ Header = "Terminology",Icon = new CodeOutlined(),ItemKey = "Terminology"}

    ];

    partial void OnIsNavigationCollapsedChanged(bool value)
    {
        OnPropertyChanged(nameof(NavigationWidth));
    }

    [RelayCommand]
    private void ToggleNavigation()
    {
        IsNavigationCollapsed = !IsNavigationCollapsed;
    }

    partial void OnSelectedNavMenuItemChanged(NavMenuNode? value)
    {
        if (value == null)
            return;

        if (value.ItemKey == "SdtmDefine")
        {
            _currentProjectService.CdiscDataType = CdiscDataType.Sdtm;
        }

        _ = _regionManager.RequestNavigateAsync("ContentRegion", value.ItemKey.ToString()!);
    }

    partial void OnCurrentProjectChanged(Project? value)
    {
        ProjectSwitchDiagnostics.Write("CurrentProject.changed", $"value={ProjectSwitchDiagnostics.Describe(value)}");
        ProjectSwitchDiagnostics.Write("CurrentProjectService.write.start", $"value={ProjectSwitchDiagnostics.Describe(value)}");
        _currentProjectService.CurrentProject = value;
        ProjectSwitchDiagnostics.Write("CurrentProjectService.write.end", $"serviceValue={ProjectSwitchDiagnostics.Describe(_currentProjectService.CurrentProject)}");

        if (value?.Id != null)
        {
            ProjectSwitchDiagnostics.Write("Settings.Set.start", $"key={CurrentProjectIdKey},value={value.Id}");
            _settingsService.SetAsync(CurrentProjectIdKey, value.Id).AwaitWithOpt(
                () => ProjectSwitchDiagnostics.Write("Settings.Set.completed", $"value={value.Id}"),
                exception => ProjectSwitchDiagnostics.Write("Settings.Set.failed", $"value={value.Id},{exception.GetType().Name}: {exception.Message}"));
            ProjectSwitchDiagnostics.Write("Settings.Save.start", $"value={value.Id}");
            _settingsService.SaveAsync().AwaitWithOpt(
                () => ProjectSwitchDiagnostics.Write("Settings.Save.completed", $"value={value.Id}"),
                exception => ProjectSwitchDiagnostics.Write("Settings.Save.failed", $"value={value.Id},{exception.GetType().Name}: {exception.Message}"));
        }
    }

    private async Task LoadProjects()
    {
        ProjectSwitchDiagnostics.Write("LoadProjects.enter", "refreshing projects");
        await RefreshProjectsAsync();
        ProjectSwitchDiagnostics.Write("LoadProjects.exit", "refresh completed");
    }

    private async Task<bool> RefreshProjectsAsync()
    {
        ProjectSwitchDiagnostics.Write("RefreshProjects.start", $"countBefore={Projects.Count},current={ProjectSwitchDiagnostics.Describe(CurrentProject)}");
        Projects.Clear();
        ProjectSwitchDiagnostics.Write("RefreshProjects.cleared", "project list cleared");
        var projects = await _projectService.GetAllProjectsAsync();
        ProjectSwitchDiagnostics.Write("RefreshProjects.loaded", $"loadedCount={projects.Count}");
        Projects.AddRange(projects);
        ProjectSwitchDiagnostics.Write("RefreshProjects.added", $"countAfter={Projects.Count}");

        await SetCurrentProjectFromSettingsAsync();
        ProjectSwitchDiagnostics.Write("RefreshProjects.end", $"current={ProjectSwitchDiagnostics.Describe(CurrentProject)}");

        return true;
    }

    private async Task SetCurrentProjectFromSettingsAsync()
    {
        ProjectSwitchDiagnostics.Write("RefreshProjects.selectFromSettings.start", "reading saved project id");
        var savedProjectId = await _settingsService.GetAsync<int?>(CurrentProjectIdKey);
        ProjectSwitchDiagnostics.Write("RefreshProjects.selectFromSettings.loaded", $"savedProjectId={savedProjectId?.ToString() ?? "<null>"}");
        
        if (savedProjectId.HasValue)
        {
            var project = Projects.FirstOrDefault(p => p.Id == savedProjectId.Value);
            ProjectSwitchDiagnostics.Write("RefreshProjects.selectFromSettings.match", $"project={ProjectSwitchDiagnostics.Describe(project)}");
            if (project != null)
            {
                ProjectSwitchDiagnostics.Write("CurrentProject.assignment.start", $"source=settings,value={ProjectSwitchDiagnostics.Describe(project)}");
                CurrentProject = project;
                ProjectSwitchDiagnostics.Write("CurrentProject.assignment.end", $"value={ProjectSwitchDiagnostics.Describe(CurrentProject)}");
                return;
            }
        }
        
        if (Projects.Count > 0)
        {
            ProjectSwitchDiagnostics.Write("CurrentProject.assignment.start", $"source=first,value={ProjectSwitchDiagnostics.Describe(Projects[0])}");
            CurrentProject = Projects[0];
            ProjectSwitchDiagnostics.Write("CurrentProject.assignment.end", $"value={ProjectSwitchDiagnostics.Describe(CurrentProject)}");
        }
    }

    private static ThemeConfig BuildControlConfig(ControlAlgorithmMode algorithm)
    {
        return new ThemeConfigBuilder()
            .WithControl(
                new ControlTokenIdentity("AtomUI", "NavMenu"),
                new ControlThemeConfigBuilder()
                    .WithAlgorithm(algorithm)
                    .WithToken("DarkMenuBg", "#1C1E22")
                    .Build())
            .Build();
    }

}