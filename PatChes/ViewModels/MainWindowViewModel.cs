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
    private CancellationTokenSource? _saveCurrentProjectCts;
    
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
            var refreshTask = RefreshProjectsAsync();
            message.Reply(refreshTask);
        });
        LoadProjects().AwaitWithOpt();
        NavMenuConfig = BuildControlConfig(ControlAlgorithmMode.Global);
    }
    
    public AvaloniaList<NavMenuNode> NavMenuItems { get; set; } =
    [new(){ Header = "Projects",Icon = new ProjectOutlined(),ItemKey = "Projects"},
        new(){ Header = "Files",Icon = new FileAddOutlined(),ItemKey = "Files"},
        new(){ Header = "SDTM Define",Icon = new DatabaseOutlined(),ItemKey = "SdtmDefine"},
        new(){ Header = "Terminology",Icon = new CodeOutlined(),ItemKey = "Terminology"},
        new(){ Header = "XPT",Icon = new DatabaseOutlined(),ItemKey = "Xpt"}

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
        _currentProjectService.CurrentProject = value;

        if (value?.Id == null)
            return;

        _settingsService.SetAsync(CurrentProjectIdKey, value.Id).AwaitWithOpt();
        ScheduleSaveCurrentProject();
    }

    private void ScheduleSaveCurrentProject()
    {
        _saveCurrentProjectCts?.Cancel();
        _saveCurrentProjectCts?.Dispose();
        var cancellation = new CancellationTokenSource();
        _saveCurrentProjectCts = cancellation;
        SaveCurrentProjectAsync(cancellation).AwaitWithOpt();
    }

    private async Task SaveCurrentProjectAsync(CancellationTokenSource cancellation)
    {
        try
        {
            await Task.Delay(400, cancellation.Token);
            await _settingsService.SaveAsync();
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        finally
        {
            if (ReferenceEquals(_saveCurrentProjectCts, cancellation))
                _saveCurrentProjectCts = null;

            cancellation.Dispose();
        }
    }

    private async Task LoadProjects()
    {
        await RefreshProjectsAsync();
    }

    private async Task<bool> RefreshProjectsAsync()
    {
        Projects.Clear();
        var projects = await _projectService.GetAllProjectsAsync();
        Projects.AddRange(projects);

        await SetCurrentProjectFromSettingsAsync();

        return true;
    }

    private async Task SetCurrentProjectFromSettingsAsync()
    {
        var savedProjectId = await _settingsService.GetAsync<int?>(CurrentProjectIdKey);
        
        if (savedProjectId.HasValue)
        {
            var project = Projects.FirstOrDefault(p => p.Id == savedProjectId.Value);
            if (project != null)
            {
                CurrentProject = project;
                return;
            }
        }
        
        if (Projects.Count > 0)
        {
            CurrentProject = Projects[0];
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