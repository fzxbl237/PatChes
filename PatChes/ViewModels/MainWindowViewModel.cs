using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using AtomUI.Icons.AntDesign;
using AtomUI.Localization;
using PatChes.Controls.Arc;
using PatChes.Controls.Toggles;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Threading;
using PatChes.Extensions;
using PatChes.Messages;
using PatChes.Models;
using PatChes.Models.Enums;
using PatChes.Services.Interface;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using AsyncNavigation;
using AsyncNavigation.Abstractions;
using AsyncNavigation.Core;

namespace PatChes.ViewModels;

public partial class MainWindowViewModel : ObservableObject
{
    private readonly IRegionManager _regionManager;
    private readonly IProjectService _projectService;
    private readonly ICurrentProjectService _currentProjectService;
    private readonly ISettingsService _settingsService;
    private readonly ILanguageManager _languageManager;
    private readonly IMessageService _messageService;
    private readonly IUpdateService _updateService;
    private readonly App _app;

    public const string DefaultNavigationKey = "Projects";
    private static readonly TimeSpan SidebarGlideNavigationDelay = TimeSpan.FromMilliseconds(240);

    [ObservableProperty] private string? _selectedNavigationKey;

    [ObservableProperty] private Project? _currentProject;
    [ObservableProperty] private bool _isNavigationCollapsed;
    private CancellationTokenSource? _saveCurrentProjectCts;
    private CancellationTokenSource? _pendingNavigationCts;
    private bool _suppressNavSelectionNavigation;
    private bool _hasInitialNavigationCompleted;
    private int? _lastPersistedProjectId;

    public AvaloniaList<Project> Projects { get; set; } = [];

    internal const string CurrentProjectIdKey = "CurrentProjectId";
    
    public IReadOnlyList<SegmentedOption> ThemeOptions { get; } =
    [
        SegmentedOption.LocalizedIcon(UiTheme.System, static () => new DesktopOutlined(), UiTextKey.ThemeSystem),
        SegmentedOption.LocalizedIcon(UiTheme.Light, static () => new SunOutlined(), UiTextKey.ThemeLight),
        SegmentedOption.LocalizedIcon(UiTheme.Dark, static () => new MoonOutlined(), UiTextKey.ThemeDark)
    ];

    private SegmentedOption _selectedThemeOption;
    [ObservableProperty] private bool _isApplyingTheme;

    public SegmentedOption SelectedThemeOption
    {
        get => _selectedThemeOption;
        set
        {
            if (value is null || IsApplyingTheme || !SetProperty(ref _selectedThemeOption, value))
                return;

            SwitchThemeAsync((string)value.Value!).AwaitWithOpt();
        }
    }

    public IReadOnlyList<SegmentedOption> LanguageOptions { get; } =
    [
        new(UiText.SimplifiedChinese, "简体中文"),
        new(UiText.English, "English")
    ];

    private SegmentedOption _selectedLanguageOption;

    public SegmentedOption SelectedLanguageOption
    {
        get => _selectedLanguageOption;
        set
        {
            if (value?.Value is not string preference || UiText.FromPreference(preference) is not { } language ||
                !SetProperty(ref _selectedLanguageOption, value))
                return;

            SwitchInterfaceLanguageAsync(preference, language).AwaitWithOpt();
        }
    }

    private SegmentedOption CurrentLanguageOption =>
        _languageManager.Current.CurrentLanguage == LanguageTags.EnUS ? LanguageOptions[1] : LanguageOptions[0];

    public IReadOnlyList<SegmentedOption> MotionOptions { get; } =
    [
        SegmentedOption.Localized(UiMotion.Full, UiTextKey.MotionFull),
        SegmentedOption.Localized(UiMotion.Reduced, UiTextKey.MotionReduced),
        SegmentedOption.Localized(UiMotion.Off, UiTextKey.MotionOff)
    ];

    private SegmentedOption _selectedMotionOption;

    public SegmentedOption SelectedMotionOption
    {
        get => _selectedMotionOption;
        set
        {
            if (value?.Value is not string preference || !SetProperty(ref _selectedMotionOption, value))
                return;

            SwitchMotionPreferenceAsync(preference).AwaitWithOpt();
        }
    }

    private SegmentedOption MotionOptionFor(string preference) =>
        MotionOptions.FirstOrDefault(option => Equals(option.Value, preference)) ?? MotionOptions[0];

    public string DisplayVersion =>
        _updateService.IsChecking
            ? UiText.Get(UiTextKey.CheckingForUpdates)
            : _updateService.HasUpdateAvailable && !string.IsNullOrWhiteSpace(_updateService.LatestVersion)
                ? $"v{Version} → v{_updateService.LatestVersion}"
                : $"v{Version}";

    public string VersionTagColor =>
        _updateService.IsChecking || _updateService.IsDownloading
            ? "blue"
            : _updateService.HasUpdateAvailable
                ? "orange"
                : "green";

    public bool IsUpdateBusy => _updateService.IsChecking || _updateService.IsDownloading;
    public bool IsDownloadingUpdate => _updateService.IsDownloading;
    public double DownloadProgressPercentage => _updateService.DownloadProgressPercentage;
    public string? UpdateStatusText => _updateService.StatusText;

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
        ISettingsService settingsService,
        ILanguageManager languageManager,
        IMessageService messageService,
        IUpdateService updateService,
        App app)
    {
        _regionManager = regionManager;
        _projectService = projectService;
        _currentProjectService = currentProjectService;
        _settingsService = settingsService;
        _languageManager = languageManager;
        _messageService = messageService;
        _updateService = updateService;
        _app = app;
        _updateService.PropertyChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(DisplayVersion));
            OnPropertyChanged(nameof(VersionTagColor));
            OnPropertyChanged(nameof(IsUpdateBusy));
            OnPropertyChanged(nameof(IsDownloadingUpdate));
            OnPropertyChanged(nameof(DownloadProgressPercentage));
            OnPropertyChanged(nameof(UpdateStatusText));
            CheckForUpdatesCommand.NotifyCanExecuteChanged();
        };
        _selectedThemeOption = ThemeOptions.First(option => Equals(option.Value, _app.ThemePreference));
        _selectedLanguageOption = CurrentLanguageOption;
        _selectedMotionOption = MotionOptionFor(_app.MotionPreference);
        _app.MotionLevelChanged += _ =>
            SetProperty(ref _selectedMotionOption, MotionOptionFor(_app.MotionPreference), nameof(SelectedMotionOption));
        _languageManager.LanguageChanged += (_, _) =>
            SetProperty(ref _selectedLanguageOption, CurrentLanguageOption, nameof(SelectedLanguageOption));
        WeakReferenceMessenger.Default.Register<ProjectChangedMessage>(this, (_, message) =>
        {
            var refreshTask = RefreshProjectsAsync(message.SelectedProjectId);
            message.Reply(refreshTask);
        });
        WeakReferenceMessenger.Default.Register<NavigateToFilesMessage>(this, (_, message) =>
        {
            _ = NavigateToFilesAsync(message.FileType);
        });
        CheckForUpdatesOnStartupAsync().AwaitWithOpt();
    }

    internal void InitializeStartupProjects(IReadOnlyList<Project> projects, int? savedProjectId)
    {
        Projects.Clear();
        Projects.AddRange(projects);
        var resolved = ResolveCurrentProject(Projects, selectedProjectId: null, savedProjectId);
        // Never rewrite settings.json during initial restore (even when falling back to Projects[0]);
        // only persist when the user or a project-mutation flow changes CurrentProject afterwards.
        _lastPersistedProjectId = resolved?.Id ?? savedProjectId;
        CurrentProject = resolved;
    }

    internal async Task InitializeNavigationAsync(
        string viewName,
        INavigationParameters? parameters = null,
        CancellationToken cancellationToken = default)
    {
        CancelPendingNavigation();

        if (viewName is "SdtmDefine" or "TrialDesign")
        {
            _currentProjectService.CdiscDataType = CdiscDataType.Sdtm;
        }

        _suppressNavSelectionNavigation = true;
        try
        {
            SelectedNavigationKey = viewName;
        }
        finally
        {
            _suppressNavSelectionNavigation = false;
        }

        _hasInitialNavigationCompleted = true;
        await NavigateAsync(viewName, parameters, cancellationToken);
    }
    
    public AvaloniaList<SidebarItem> SidebarItems { get; } = BuildSidebarItems();

    internal static AvaloniaList<SidebarItem> BuildSidebarItems()
    {
        var projectGroup = LocalizeItem(new SidebarItem
        {
            Icon = SidebarIcons.LayoutGrid,
            Key = "Project",
            IsExpanded = true
        }, UiTextKey.Project);
        projectGroup.Items.Add(LocalizeItem(new SidebarItem { Icon = SidebarIcons.List, Key = "Projects" }, UiTextKey.Projects));
        projectGroup.Items.Add(LocalizeItem(new SidebarItem { Icon = SidebarIcons.Settings, Key = "ProjectConfig" }, UiTextKey.ProjectConfig));

        var fileGroup = LocalizeItem(new SidebarItem
        {
            Icon = SidebarIcons.Folder,
            Key = "File"
        }, UiTextKey.File);
        fileGroup.Items.Add(LocalizeItem(new SidebarItem { Icon = SidebarIcons.FilePlus, Key = "Files" }, UiTextKey.Files));
        fileGroup.Items.Add(new SidebarItem { Label = "XPT", Icon = SidebarIcons.Table, Key = "Xpt" });
        fileGroup.Items.Add(LocalizeItem(new SidebarItem { Icon = SidebarIcons.List, Key = XptValidationViewModel.NavigationKey },
            UiTextKey.XptValidationResults));

        return
        [
            projectGroup,
            fileGroup,
            LocalizeItem(new SidebarItem { Icon = SidebarIcons.Database, Key = "SdtmDefine" }, UiTextKey.SdtmDefine),
            LocalizeItem(new SidebarItem { Icon = SidebarIcons.Layers, Key = "TrialDesign" }, UiTextKey.TrialDesign)
        ];
    }

    private static SidebarItem LocalizeItem(SidebarItem item, UiTextKey key)
    {
        item.Label = UiText.Get(key);
        UiText.Bind(item, SidebarItem.LabelProperty, key);
        return item;
    }

    private async Task SwitchInterfaceLanguageAsync(string preference, LanguageTag language)
    {
        try
        {
            _languageManager.ChangeLanguage(language);
        }
        catch (InvalidOperationException exception)
        {
            Console.Error.WriteLine(exception);
            SetProperty(ref _selectedLanguageOption, CurrentLanguageOption, nameof(SelectedLanguageOption));
            _messageService.Error(UiText.Get(UiTextKey.LanguageChangeFailed));
            return;
        }

        try
        {
            await _settingsService.SetAsync(UiText.PreferenceKey, preference);
            await _settingsService.SaveAsync();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine(exception);
            _messageService.Error(UiText.Get(UiTextKey.LanguageSaveFailed));
        }
    }

    private async Task SwitchThemeAsync(string preference)
    {
        IsApplyingTheme = true;
        try
        {
            if (!await _app.ChangeThemeAsync(preference))
            {
                SetProperty(ref _selectedThemeOption,
                    ThemeOptions.First(option => Equals(option.Value, _app.ThemePreference)), nameof(SelectedThemeOption));
                _messageService.Error(UiText.Get(UiTextKey.ThemeChangeFailed));
                return;
            }

            await _settingsService.SetAsync(UiTheme.PreferenceKey, preference);
            await _settingsService.SaveAsync();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine(exception);
            _messageService.Error(UiText.Get(UiTextKey.ThemeSaveFailed));
        }
        finally
        {
            IsApplyingTheme = false;
        }
    }

    private async Task SwitchMotionPreferenceAsync(string preference)
    {
        if (!_app.ChangeMotionPreference(preference))
        {
            SetProperty(ref _selectedMotionOption, MotionOptionFor(_app.MotionPreference), nameof(SelectedMotionOption));
            return;
        }

        try
        {
            await _settingsService.SetAsync(UiMotion.PreferenceKey, _app.MotionPreference);
            await _settingsService.SaveAsync();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine(exception);
            _messageService.Error(UiText.Get(UiTextKey.MotionSaveFailed));
        }
    }

    [RelayCommand]
    private void ToggleNavigation()
    {
        IsNavigationCollapsed = !IsNavigationCollapsed;
    }

    private bool CanCheckForUpdates() => !IsUpdateBusy;

    [RelayCommand(CanExecute = nameof(CanCheckForUpdates))]
    private Task CheckForUpdatesAsync() => _updateService.CheckForUpdatesAsync(isManualCheck: true);

    private async Task CheckForUpdatesOnStartupAsync()
    {
        await Task.Delay(TimeSpan.FromSeconds(2.5));
        await _updateService.CheckForUpdatesAsync(isManualCheck: false);
    }

    partial void OnSelectedNavigationKeyChanged(string? value)
    {
        if (_suppressNavSelectionNavigation || string.IsNullOrWhiteSpace(value))
            return;

        if (value is "SdtmDefine" or "TrialDesign")
        {
            _currentProjectService.CdiscDataType = CdiscDataType.Sdtm;
        }

        CancelPendingNavigation();

        if (!_hasInitialNavigationCompleted)
        {
            _hasInitialNavigationCompleted = true;
            _ = NavigateAsync(value);
            return;
        }

        var cts = new CancellationTokenSource();
        _pendingNavigationCts = cts;
        var targetKey = value;
        Dispatcher.UIThread.Post(
            () => _ = NavigateAfterSidebarMotionAsync(targetKey, cts),
            DispatcherPriority.Loaded);
    }

    private void CancelPendingNavigation()
    {
        if (_pendingNavigationCts is null)
            return;

        _pendingNavigationCts.Cancel();
        _pendingNavigationCts.Dispose();
        _pendingNavigationCts = null;
    }

    private async Task NavigateAfterSidebarMotionAsync(string viewName, CancellationTokenSource cts)
    {
        var token = cts.Token;
        try
        {
            if (_app.EffectiveMotionLevel == ArcMotionLevel.Full && SidebarGlideNavigationDelay > TimeSpan.Zero)
                await Task.Delay(SidebarGlideNavigationDelay, token);

            if (token.IsCancellationRequested)
                return;

            await NavigateAsync(viewName, cancellationToken: token);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (ReferenceEquals(_pendingNavigationCts, cts))
            {
                _pendingNavigationCts = null;
                cts.Dispose();
            }
        }
    }

    private async Task NavigateToFilesAsync(ProjectFileType? fileType)
    {
        CancelPendingNavigation();

        if (FindParentOfKey(SidebarItems, "Files") is { } fileGroup)
        {
            fileGroup.IsExpanded = true;
        }

        if (!string.Equals(SelectedNavigationKey, "Files", StringComparison.Ordinal))
        {
            _suppressNavSelectionNavigation = true;
            try
            {
                SelectedNavigationKey = "Files";
            }
            finally
            {
                _suppressNavSelectionNavigation = false;
            }
        }

        _hasInitialNavigationCompleted = true;

        INavigationParameters? parameters = null;
        if (fileType.HasValue)
        {
            parameters = new NavigationParameters
            {
                { FileViewModel.FileTypeParameterKey, fileType.Value }
            };
        }

        await NavigateAsync("Files", parameters);
    }

    private static SidebarItem? FindParentOfKey(IEnumerable<SidebarItem> items, string childKey)
    {
        foreach (var item in items)
        {
            if (item.Items.Any(child => string.Equals(child.Key, childKey, StringComparison.Ordinal)))
                return item;
        }

        return null;
    }

    private async Task NavigateAsync(
        string viewName,
        INavigationParameters? parameters = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var result = parameters is null
                ? await _regionManager.RequestNavigateAsync("ContentRegion", viewName, cancellationToken: cancellationToken)
                : await _regionManager.RequestNavigateAsync("ContentRegion", viewName, parameters, cancellationToken: cancellationToken);
            if (result.IsFailed && !cancellationToken.IsCancellationRequested)
                Console.Error.WriteLine($"Navigation to '{viewName}' failed: {result.Exception}");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"Navigation to '{viewName}' failed: {exception}");
        }
    }

    partial void OnCurrentProjectChanged(Project? value)
    {
        _currentProjectService.CurrentProject = value;

        if (value?.Id is not { } projectId || projectId == _lastPersistedProjectId)
            return;

        _lastPersistedProjectId = projectId;
        _settingsService.SetAsync(CurrentProjectIdKey, projectId).AwaitWithOpt();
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

    private async Task<bool> RefreshProjectsAsync(int? selectedProjectId = null)
    {
        var projects = await _projectService.GetAllProjectsAsync();
        Projects.Clear();
        Projects.AddRange(projects);

        await SetCurrentProjectAsync(selectedProjectId);

        return true;
    }

    private async Task SetCurrentProjectAsync(int? selectedProjectId = null)
    {
        var savedProjectId = await _settingsService.GetAsync<int?>(CurrentProjectIdKey);
        _lastPersistedProjectId = savedProjectId;
        CurrentProject = ResolveCurrentProject(Projects, selectedProjectId, savedProjectId);
    }

    internal static Project? ResolveCurrentProject(
        IReadOnlyList<Project> projects,
        int? selectedProjectId,
        int? savedProjectId)
    {
        if (selectedProjectId.HasValue)
        {
            var selectedProject = projects.FirstOrDefault(p => p.Id == selectedProjectId.Value);
            if (selectedProject != null)
                return selectedProject;
        }

        if (savedProjectId.HasValue)
        {
            var project = projects.FirstOrDefault(p => p.Id == savedProjectId.Value);
            if (project != null)
                return project;
        }

        return projects.Count > 0 ? projects[0] : null;
    }

}