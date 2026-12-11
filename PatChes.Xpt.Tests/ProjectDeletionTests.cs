using System.Diagnostics;
using AsyncNavigation;
using AsyncNavigation.Abstractions;
using AsyncNavigation.Avalonia;
using AsyncNavigation.Core;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Messaging;
using FluentValidation;
using LiteDB;
using Microsoft.Extensions.DependencyInjection;
using PatChes.Controls.DataGrid;
using PatChes.Messages;
using PatChes.Models;
using PatChes.Models.Dto;
using PatChes.Models.Enums;
using PatChes.Services;
using PatChes.Services.Interface;
using PatChes.ViewModels;
using PatChes.ViewModels.Defines;
using PatChes.ViewModels.Dialogs;
using PatChes.Views;
using PatChes.Views.Dialogs;
using SqlSugar;
using AtomButton = AtomUI.Desktop.Controls.Button;
using AtomMenuFlyout = AtomUI.Desktop.Controls.MenuFlyout;
using AtomMenuItem = AtomUI.Desktop.Controls.MenuItem;
using AtomSplitButton = AtomUI.Desktop.Controls.SplitButton;
using Window = AtomUI.Desktop.Controls.Window;

namespace PatChes.Xpt.Tests;

public sealed class ProjectDeletionTests
{
    [Fact]
    public async Task DeleteProjectAsync_WithManyLiteDbFilesAndEnableAot_DeletesAllProjectDataAndFilesQuickly()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"patches_del_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var projectDbPath = Path.Combine(tempDir, "PatChes.db");
        var filesDbPath = Path.Combine(tempDir, "cdisc_files.db");
        var previousAot = StaticConfig.EnableAot;
        try
        {
            StaticConfig.EnableAot = true;
            using var db = new AotSqlSugarScope([
                new ConnectionConfig
                {
                    ConfigId = "project",
                    DbType = DbType.Sqlite,
                    ConnectionString = $"DataSource={projectDbPath};Default Timeout=30;Pooling=True",
                    IsAutoCloseConnection = true,
                    InitKeyType = InitKeyType.Attribute
                }
            ]);

            var projectDb = db.AsTenant().GetConnection("project");
            projectDb.Ado.ExecuteCommand("PRAGMA journal_mode=WAL");
            projectDb.CodeFirst.InitTables<Project, ProjectConfig, Document, Dataset, Variable>();
            projectDb.CodeFirst.InitTables<CodeList, Term, Comment, Method, ValueLevel>();
            projectDb.CodeFirst.InitTables<Dictionary, Issue, DefineIssue, WhereClause>();

            var targetProject = await projectDb.Insertable(new Project { ProjectCode = "DEL01" }).ExecuteReturnEntityAsync();
            var keepProject = await projectDb.Insertable(new Project { ProjectCode = "KEEP01" }).ExecuteReturnEntityAsync();

            await projectDb.Insertable(new ProjectConfig { ProjectId = targetProject.Id }).ExecuteCommandAsync();
            await projectDb.Insertable(new ProjectConfig { ProjectId = keepProject.Id }).ExecuteCommandAsync();
            await projectDb.Insertable(new DefineIssue { ProjectId = targetProject.Id, Domain = "AE", Pinnacle21Id = "SD0001", Message = "m", Severity = "Error" }).ExecuteCommandAsync();
            await projectDb.Insertable(new DefineIssue { ProjectId = keepProject.Id, Domain = "DM", Pinnacle21Id = "SD0002", Message = "m", Severity = "Error" }).ExecuteCommandAsync();

            var targetVl = await projectDb.Insertable(new ValueLevel { ProjectId = targetProject.Id, Dataset = "LB", Variable = "LBORRES" }).ExecuteReturnEntityAsync();
            var keepVl = await projectDb.Insertable(new ValueLevel { ProjectId = keepProject.Id, Dataset = "VS", Variable = "VSORRES" }).ExecuteReturnEntityAsync();
            await projectDb.Insertable(new WhereClause { ValueLevelId = targetVl.Id, Variable = "LBTESTCD", Comparator = "EQ", Values = "ALT" }).ExecuteCommandAsync();
            await projectDb.Insertable(new WhereClause { ValueLevelId = keepVl.Id, Variable = "VSTESTCD", Comparator = "EQ", Values = "SYSBP" }).ExecuteCommandAsync();

            await projectDb.Insertable(new Dataset { ProjectId = targetProject.Id, Name = "AE" }).ExecuteCommandAsync();
            await projectDb.Insertable(new Dataset { ProjectId = keepProject.Id, Name = "DM" }).ExecuteCommandAsync();
            await projectDb.Insertable(new Variable { ProjectId = targetProject.Id, DatasetName = "AE", VariableName = "USUBJID" }).ExecuteCommandAsync();
            await projectDb.Insertable(new Variable { ProjectId = keepProject.Id, DatasetName = "DM", VariableName = "USUBJID" }).ExecuteCommandAsync();

            using var liteDb = new LiteDatabase($"Filename={filesDbPath};Connection=direct");
            var files = liteDb.GetCollection<ProjectFile>("project_files");
            files.EnsureIndex(x => x.ProjectId);

            var payload = new byte[4096];
            var targetStorageIds = new List<string>();
            var setupTx = liteDb.BeginTrans();
            for (var i = 0; i < 50; i++)
            {
                var storageId = ObjectId.NewObjectId();
                targetStorageIds.Add(storageId.ToString());
                using var ms = new MemoryStream(payload);
                liteDb.FileStorage.Upload(storageId.ToString(), $"dom{i:D2}.xpt", ms);
                files.Insert(new ProjectFile
                {
                    ProjectId = targetProject.Id,
                    FileType = ProjectFileType.Sdtm,
                    FileName = $"dom{i:D2}.xpt",
                    Size = payload.Length,
                    StorageId = storageId
                });
            }

            var keepStorageId = ObjectId.NewObjectId();
            using (var ms = new MemoryStream(payload))
                liteDb.FileStorage.Upload(keepStorageId.ToString(), "keep.xpt", ms);
            files.Insert(new ProjectFile
            {
                ProjectId = keepProject.Id,
                FileType = ProjectFileType.Sdtm,
                FileName = "keep.xpt",
                Size = payload.Length,
                StorageId = keepStorageId
            });

            var trialDesigns = liteDb.GetCollection(TrialDesignStore.CollectionName);
            trialDesigns.Upsert(new BsonDocument { ["_id"] = targetProject.Id, ["v"] = 1 });
            trialDesigns.Upsert(new BsonDocument { ["_id"] = keepProject.Id, ["v"] = 1 });
            if (setupTx)
                liteDb.Commit();

            var currentProjectService = new StubCurrentProjectService(targetProject);
            var lookupStore = new StubLookupStore();
            var datasetService = new DatasetService(db, null!, currentProjectService, lookupStore);
            var projectService = new ProjectService(db, null!, datasetService, liteDb);

            var stopwatch = Stopwatch.StartNew();
            var deleted = await projectService.DeleteProjectAsync(new ProjectDto { Id = targetProject.Id });
            stopwatch.Stop();

            Assert.Equal(1, deleted);
            Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(5),
                $"Project deletion with 50 shared LiteDB files took {stopwatch.Elapsed.TotalSeconds:F2}s.");

            Assert.Equal(0, await projectDb.Queryable<Project>().CountAsync(p => p.Id == targetProject.Id));
            Assert.Equal(0, await projectDb.Queryable<ProjectConfig>().CountAsync(p => p.ProjectId == targetProject.Id));
            Assert.Equal(0, await projectDb.Queryable<DefineIssue>().CountAsync(p => p.ProjectId == targetProject.Id));
            Assert.Equal(0, await projectDb.Queryable<Dataset>().CountAsync(p => p.ProjectId == targetProject.Id));
            Assert.Equal(0, await projectDb.Queryable<Variable>().CountAsync(p => p.ProjectId == targetProject.Id));
            Assert.Equal(0, await projectDb.Queryable<ValueLevel>().CountAsync(p => p.ProjectId == targetProject.Id));
            Assert.Equal(0, await projectDb.Queryable<WhereClause>().CountAsync(w => w.ValueLevelId == targetVl.Id));
            Assert.Empty(files.Find(f => f.ProjectId == targetProject.Id));
            Assert.All(targetStorageIds, id => Assert.False(liteDb.FileStorage.Exists(id)));
            Assert.Null(trialDesigns.FindById(targetProject.Id));

            // Ensure other projects and their files are untouched.
            Assert.Equal(1, await projectDb.Queryable<Project>().CountAsync(p => p.Id == keepProject.Id));
            Assert.Equal(1, await projectDb.Queryable<ProjectConfig>().CountAsync(p => p.ProjectId == keepProject.Id));
            Assert.Equal(1, await projectDb.Queryable<DefineIssue>().CountAsync(p => p.ProjectId == keepProject.Id));
            Assert.Equal(1, await projectDb.Queryable<Dataset>().CountAsync(p => p.ProjectId == keepProject.Id));
            Assert.Equal(1, await projectDb.Queryable<WhereClause>().CountAsync(w => w.ValueLevelId == keepVl.Id));
            Assert.Single(files.Find(f => f.ProjectId == keepProject.Id));
            Assert.True(liteDb.FileStorage.Exists(keepStorageId.ToString()));
            Assert.NotNull(trialDesigns.FindById(keepProject.Id));
        }
        finally
        {
            StaticConfig.EnableAot = previousAot;
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Fact]
    public async Task ProjectIssueRestoreBatchesQueriesAndKeepsAllIssueScopes()
    {
        using var db = new SqlSugarScope(new ConnectionConfig
        {
            ConfigId = "project", DbType = DbType.Sqlite, ConnectionString = "Data Source=:memory:"
        });
        db.CodeFirst.InitTables<Project, Issue>();
        db.Insertable(Enumerable.Range(1, 502).Select(i => new Project { ProjectCode = $"P{i}" }).ToArray())
            .ExecuteCommand();
        var projectIds = db.Queryable<Project>().OrderBy(project => project.Id).ToList();
        var first = projectIds[0].Id;
        var last = projectIds[^1].Id;
        db.Insertable(new[]
        {
            CreateIssue(first, first, "first"),
            CreateIssue(last, last, "last"),
            CreateIssue(last, first, "other entity"),
            CreateIssue(first, first, "other data type", CdiscDataType.Adam),
            CreateIssue(first, first, "other entity type", type: nameof(DatasetDto))
        }).ExecuteCommand();

        var queries = 0;
        db.Aop.OnLogExecuting = (_, _) => queries++;
        var issues = new IssueService(db);
        var service = new ProjectService(db, issues, null!, null!);
        var projects = (await service.GetAllProjectDtosAsync()).ToDictionary(dto => dto.Id);

        Assert.Equal(3, queries); // One project query, two issue batches.
        Assert.Equal(502, projects.Count);
        AssertIssue(projects[first], "first");
        AssertIssue(projects[last], "last");
        Assert.All(projects.Values.Where(dto => dto.Id != first && dto.Id != last), dto => Assert.False(dto.HasErrors));

        var adam = new ProjectDto { Id = first, ProjectId = first, CdiscDataType = CdiscDataType.Adam };
        await issues.RestoreErrorsAsync([projects[first], adam], nameof(ProjectDto), dto => dto.Id);
        AssertIssue(projects[first], "first");
        AssertIssue(adam, "other data type");

        static Issue CreateIssue(int projectId, int entityId, string message, CdiscDataType dataType = CdiscDataType.Sdtm,
            string type = nameof(ProjectDto)) => new()
        {
            ProjectId = projectId, EntityId = entityId, EntityType = type, CdiscDataType = dataType,
            PropertyName = nameof(ProjectDto.ProjectCode), ErrorMessage = message, Severity = "Warning"
        };

        static void AssertIssue(ProjectDto dto, string message)
        {
            Assert.True(dto.HasErrors);
            var issue = Assert.Single(Assert.Single(dto.Errors).Value);
            Assert.Equal(message, issue.Message);
            Assert.Equal(DataGridValidationSeverity.Warning, issue.Severity);
        }
    }

    private sealed class StubCurrentProjectService(Project project) : ICurrentProjectService
    {
        public Project? CurrentProject { get; set; } = project;
        public CdiscDataType CdiscDataType { get; set; } = CdiscDataType.Sdtm;
        public event Action? Changed { add { } remove { } }
    }

    internal sealed class StubLookupStore : ILookupStore
    {
        public System.Collections.Frozen.FrozenDictionary<string, Comment> CommentsByUniqueId =>
            System.Collections.Frozen.FrozenDictionary<string, Comment>.Empty;
        public System.Collections.Frozen.FrozenDictionary<string, Method> MethodsByUniqueId =>
            System.Collections.Frozen.FrozenDictionary<string, Method>.Empty;
        public System.Collections.Frozen.FrozenDictionary<string, CodeList> CodeListsByUniqueId =>
            System.Collections.Frozen.FrozenDictionary<string, CodeList>.Empty;
        public System.Collections.Frozen.FrozenDictionary<string, Dictionary> DictionariesByUniqueId =>
            System.Collections.Frozen.FrozenDictionary<string, Dictionary>.Empty;
        public System.Collections.Frozen.FrozenDictionary<string, Document> DocumentsByUniqueId =>
            System.Collections.Frozen.FrozenDictionary<string, Document>.Empty;
        public IObservable<DynamicData.IChangeSet<Comment, int>> Comments => throw new NotSupportedException();
        public IObservable<DynamicData.IChangeSet<Method, int>> Methods => throw new NotSupportedException();
        public IObservable<DynamicData.IChangeSet<CodeList, int>> CodeLists => throw new NotSupportedException();
        public IObservable<DynamicData.IChangeSet<Dictionary, int>> Dictionaries => throw new NotSupportedException();
        public IObservable<DynamicData.IChangeSet<Dataset, int>> Datasets => throw new NotSupportedException();
        public IObservable<DynamicData.IChangeSet<Document, int>> Documents => throw new NotSupportedException();
        public void UpsertMethod(Method method) { }
        public void RemoveMethod(int methodId) { }
        public Func<Task>? OnRefreshAll { get; init; }
        public Task RefreshAsync(LookupKind kind) => Task.CompletedTask;
        public Task RefreshAllAsync() => OnRefreshAll?.Invoke() ?? Task.CompletedTask;
    }

    [Fact]
    public void ResolveCurrentProject_PrefersNewlyCreatedProjectOverSavedProject()
    {
        var existing = new Project { Id = 1, ProjectCode = "OLD01" };
        var created = new Project { Id = 2, ProjectCode = "NEW01" };

        var selected = MainWindowViewModel.ResolveCurrentProject([existing, created], selectedProjectId: 2, savedProjectId: 1);
        var fallbackSaved = MainWindowViewModel.ResolveCurrentProject([existing, created], selectedProjectId: null, savedProjectId: 1);
        var fallbackFirst = MainWindowViewModel.ResolveCurrentProject([existing, created], selectedProjectId: 99, savedProjectId: 98);

        Assert.Same(created, selected);
        Assert.Same(existing, fallbackSaved);
        Assert.Same(existing, fallbackFirst);
    }

    [Fact]
    public async Task AddProjectCommand_SendsProjectChangedMessageWithCreatedProjectId()
    {
        var previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new SynchronizationContext());
        var recipient = new object();
        int? receivedSelectedProjectId = null;
        try
        {
            WeakReferenceMessenger.Default.Register<ProjectChangedMessage>(recipient, (_, message) =>
            {
                receivedSelectedProjectId = message.SelectedProjectId;
                message.Reply(Task.FromResult(true));
            });

            var created = new ProjectDto { Id = 42, ProjectId = 42, ProjectCode = "NEW01" };
            var vm = new ProjectViewModel(
                new StubProjectService(),
                new StubDialogHostService(created),
                new StubMessageService());

            await vm.AddProjectCommand.ExecuteAsync(null);

            Assert.Equal(42, receivedSelectedProjectId);
        }
        finally
        {
            WeakReferenceMessenger.Default.UnregisterAll(recipient);
            SynchronizationContext.SetSynchronizationContext(previousContext);
        }
    }

    private sealed class StubProjectService : IProjectService
    {
        public Task<List<Project>> GetAllProjectsAsync() => Task.FromResult<List<Project>>([]);
        public Task<List<ProjectDto>> GetAllProjectDtosAsync() => Task.FromResult<List<ProjectDto>>([]);
        public Task<int> DeleteProjectAsync(ProjectDto projectDto) => Task.FromResult(0);
        public Task<int> UpdateProjectAsync(ProjectDto projectDto) => Task.FromResult(0);
        public Task<bool> ProjectCodeExistsAsync(string? projectCode) => Task.FromResult(false);
        public Task<ProjectDto> InsertProjectAsync(Project project) => throw new NotSupportedException();
        public Task<ProjectDto> InsertProjectAsync(ProjectDto projectDto) => throw new NotSupportedException();
        public Task<ProjectDto> CreateProjectAsync(ProjectDto projectDto, ProjectConfigDto configDto, IReadOnlyList<PendingProjectFileUpload>? files = null) =>
            throw new NotSupportedException();
        public Task<int> SaveProjectsAsync(List<ProjectDto> projects) => Task.FromResult(0);
    }

    private sealed class StubDialogHostService(ProjectDto createdProject) : IDialogHostService
    {
        public Task<IDialogResult> ShowDialogAsync(string name, IDialogParameters? parameters, string dialogHostName = "Root") =>
            Task.FromResult<IDialogResult>(new DialogHostResult
            {
                Result = DialogButtonResult.Yes,
                Parameters = new DialogParameters
                {
                    { "Project", createdProject },
                    { "UploadedFileCount", 0 }
                }
            });
    }

    private sealed class StubMessageService : IMessageService
    {
        public void Info(string message, Action? onClose = null) => onClose?.Invoke();
        public void Success(string message, Action? onClose = null) => onClose?.Invoke();
        public void Warning(string message, Action? onClose = null) => onClose?.Invoke();
        public void Error(string message, Action? onClose = null) => onClose?.Invoke();
        public ILoadingMessageHandle Loading(string message, Action? onClose = null, TimeSpan? expiration = null) =>
            new NoOpHandle(onClose);

        private sealed class NoOpHandle(Action? onClose) : ILoadingMessageHandle
        {
            public void Success(string message, Action? callback = null) => Close(callback);
            public void Info(string message, Action? callback = null) => Close(callback);
            public void Warning(string message, Action? callback = null) => Close(callback);
            public void Error(string message, Action? callback = null) => Close(callback);
            public void Close(Action? callback = null) => (callback ?? onClose)?.Invoke();
            public void Dispose() => Close();
        }
    }
}

[Collection(HeadlessUiCollection.Name)]
public sealed class ClearProjectTests(TrialDesignHeadlessFixture headless)
{
    [Fact]
    public Task PreviewMenuConfirmsClearAndRefreshesDatasetsWithoutDeletingTheProject() =>
        headless.Session.Dispatch(async () =>
        {
            var directory = Directory.CreateTempSubdirectory("patches-clear-project-");
            try
            {
                using var db = new AotSqlSugarScope([
                    new ConnectionConfig
                    {
                        ConfigId = "project", DbType = DbType.Sqlite, IsAutoCloseConnection = true,
                        ConnectionString = $"Data Source={Path.Combine(directory.FullName, "project.db")};Pooling=False"
                    }
                ]);
                db.CodeFirst.InitTables<Project, ProjectConfig, Dataset, Variable, ValueLevel>();
                db.CodeFirst.InitTables<CodeList, Term, Method, Comment, Document>();
                db.CodeFirst.InitTables<Dictionary, Issue, DefineIssue, WhereClause>();
                var target = db.Insertable(new Project { ProjectCode = "CLEAR-01" }).ExecuteReturnEntity();
                var other = db.Insertable(new Project { ProjectCode = "KEEP-01" }).ExecuteReturnEntity();
                db.Insertable(new ProjectConfig { ProjectId = target.Id }).ExecuteCommand();
                db.Insertable(new[]
                {
                    new Dataset { ProjectId = target.Id, Name = "AE", CdiscDataType = CdiscDataType.Sdtm },
                    new Dataset { ProjectId = target.Id, Name = "ADAE", CdiscDataType = CdiscDataType.Adam },
                    new Dataset { ProjectId = other.Id, Name = "DM", CdiscDataType = CdiscDataType.Sdtm }
                }).ExecuteCommand();
                var level = db.Insertable(new ValueLevel { ProjectId = target.Id, Dataset = "AE", Variable = "AEDECOD" }).ExecuteReturnEntity();
                db.Insertable(new WhereClause { ValueLevelId = level.Id, Variable = "AETERM", Comparator = "EQ", Values = "SYNTHETIC" }).ExecuteCommand();
                db.Insertable(new Issue { ProjectId = target.Id, EntityType = nameof(DatasetDto), ErrorMessage = "Synthetic issue" }).ExecuteCommand();
                db.Insertable(new DefineIssue { ProjectId = target.Id, Domain = "AE", Pinnacle21Id = "DD0001", Message = "Synthetic report issue", Severity = "Error" }).ExecuteCommand();

                using var files = new LiteDatabase(new MemoryStream());
                var storageId = ObjectId.NewObjectId();
                using var payload = new MemoryStream([1, 2, 3]);
                files.FileStorage.Upload(storageId.ToString(), "ae.xpt", payload);
                files.GetCollection<ProjectFile>("project_files").Insert(new ProjectFile
                {
                    ProjectId = target.Id, FileName = "ae.xpt", FileType = ProjectFileType.Sdtm, StorageId = storageId
                });

                var projects = new CurrentProjectService { CurrentProject = target };
                var notices = new RecordingNotifications();
                using var messages = new MessageService();
                var refreshStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var releaseRefresh = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var lookup = new ProjectDeletionTests.StubLookupStore
                {
                    OnRefreshAll = () =>
                    {
                        refreshStarted.SetResult();
                        return releaseRefresh.Task;
                    }
                };
                var datasets = new DatasetService(db, null!, projects, lookup);
                var imports = new SdtmDefineSpecImportService(files, db, null!, null!, messages, notices, projects,
                    datasets, null!, lookup, null!);
                var window = new Window { Width = 1600, Height = 600 };
                ConfirmDialog? confirmation = null;
                var registrations = new ServiceCollection();
                registrations.AddNavigationSupport(new NavigationOptions { LoadingIndicatorDelay = TimeSpan.Zero });
                registrations.AddKeyedTransient<Control>("ConfirmDialog", (_, _) =>
                    confirmation = new ConfirmDialog { DataContext = new ConfirmViewModel() });
                using var services = registrations.BuildServiceProvider();
                RegionManager.SetServiceProvider(window, services);
                var dialogs = new DialogHostService(services, () => window);
                using var vm = CreateViewModel(services, projects, imports, dialogs, notices, datasets);
                var datasetsPage = new DatasetsViewModel(messages, notices, datasets, null!, null!, null!, null!, projects,
                    dialogs, null!, new InlineValidator<DatasetDto>(), lookup, files, null!, imports, new ProjectConfigService(db));
                var fileVm = new FileViewModel(files, messages, notices, projects, dialogs, imports)
                {
                    CurrentProject = target,
                    SelectedFileType = ProjectFileType.Sdtm
                };
                var uploadedFile = Assert.Single(fileVm.Files);
                var fileView = new FileView { DataContext = fileVm };
                var fileToolbar = fileView.GetLogicalDescendants().OfType<AtomButton>().ToArray();
                Assert.Contains(fileToolbar, button => ReferenceEquals(button.Command, fileVm.UploadCommand));
                Assert.Contains(fileToolbar, button => ReferenceEquals(button.Command, fileVm.LoadStandardSdtmDatasetsCommand));
                Assert.Contains(fileToolbar, button => ReferenceEquals(button.Command, fileVm.DeleteSelectedFilesCommand));
                Assert.All(fileToolbar, button => Assert.Null(button.Flyout));

                var view = new SdtmDefineView { DataContext = vm };
                window.Content = view;
                try
                {
                    window.Show();
                    Layout(window);
                    await datasetsPage.OnNavigatedToAsync(null!);
                    await WaitUntilAsync(() => !datasetsPage.IsLoading && datasetsPage.Datasets.Count == 1);
                    Assert.Equal("AE", Assert.Single(datasetsPage.Datasets).Name);
                    var split = Assert.Single(view.GetVisualDescendants().OfType<AtomSplitButton>());
                    Assert.Same(vm.PreviewDefineXmlCommand, split.Command);
                    var menu = Assert.IsType<AtomMenuFlyout>(split.Flyout);

                    await ClearFromMenuAsync(shouldConfirm: false);
                    Assert.False(imports.IsClearingProject);
                    Assert.Equal(3, db.Queryable<Dataset>().Count());
                    Assert.Single(datasetsPage.Datasets);
                    Assert.Empty(notices.Successes);

                    await ClearFromMenuAsync(shouldConfirm: true);
                    Assert.False(imports.IsClearingProject);
                    await WaitUntilAsync(() => !datasetsPage.IsLoading && datasetsPage.Datasets.Count == 0);
                    Assert.Same(target, projects.CurrentProject);
                    Assert.Contains(target.ProjectCode!, Assert.Single(notices.Successes));
                    Assert.Empty(notices.Errors);
                    Assert.Equal(other.Id, db.Queryable<Dataset>().Single().ProjectId);
                    Assert.Equal(0, db.Queryable<ValueLevel>().Count());
                    Assert.Equal(0, db.Queryable<WhereClause>().Count());
                    Assert.Equal(0, db.Queryable<Issue>().Count());
                    Assert.Equal(target.Id, db.Queryable<DefineIssue>().Single().ProjectId); // Preserve the existing clear scope.
                    Assert.Equal(2, db.Queryable<Project>().Count());
                    Assert.Equal(target.Id, db.Queryable<ProjectConfig>().Single().ProjectId);
                    Assert.Equal(target.Id, Assert.Single(files.GetCollection<ProjectFile>("project_files").FindAll()).ProjectId);
                    Assert.True(files.FileStorage.Exists(storageId.ToString()));

                    async Task ClearFromMenuAsync(bool shouldConfirm)
                    {
                        confirmation = null;
                        Assert.False(menu.IsOpen);
                        Click(split, split.Bounds.Width - 12);
                        await WaitUntilAsync(() => menu.IsOpen);
                        Layout(window);
                        var items = menu.Items.OfType<AtomMenuItem>().ToArray();
                        Assert.Equal(new[] { vm.ExportDefineXmlCommand, vm.ExportDefineExcelCommand,
                            vm.ImportDefineExcelCommand, vm.DeleteProjectDataCommand }, items.Select(item => item.Command));
                        var clear = items[^1];
                        Assert.Equal(UiText.Get(UiTextKey.ClearProject), clear.Header);
                        await WaitUntilAsync(() => IsClickTarget(clear));
                        Click(clear);
                        await WaitUntilAsync(() => confirmation is not null);
                        var dialog = Assert.IsType<ConfirmDialog>(confirmation);
                        await Task.Delay(400); // The hosted dialog cannot close until its opening animation ends.
                        Layout(window);
                        var confirm = Assert.IsType<ConfirmViewModel>(dialog.DataContext);
                        Assert.Contains(target.ProjectCode!, confirm.Message);
                        Assert.Equal(3, db.Queryable<Dataset>().Count()); // Nothing is cleared until confirmed.
                        var action = shouldConfirm ? confirm.ConfirmCommand : confirm.CancelCommand;
                        Click(Assert.Single(dialog.GetVisualDescendants().OfType<AtomButton>(), button => button.Command == action));
                        var clearTask = Assert.IsAssignableFrom<Task>(vm.DeleteProjectDataCommand.ExecutionTask);
                        if (shouldConfirm)
                        {
                            try
                            {
                                await refreshStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
                                Assert.True(imports.IsClearingProject);
                                Assert.False(clearTask.IsCompleted);
                                Assert.Null(imports.TryBeginProjectClear());
                                await vm.ImportDefineExcelCommand.ExecuteAsync(null);
                                await fileVm.LoadStandardSdtmDatasetsCommand.ExecuteAsync(null);
                                await fileVm.ImportSdtmFileCommand.ExecuteAsync(uploadedFile);
                                // The Datasets empty-page flow uses this same service entry even if it passed its UI check.
                                Assert.Equal(0, await imports.ImportAsync(target.Id, [uploadedFile]));
                                Assert.Equal(4, notices.Warnings.Count);
                                Assert.All(notices.Warnings, warning => Assert.Equal(UiText.Get(UiTextKey.ProjectClearInProgress), warning));
                                Assert.False(fileVm.IsSdtmImporting);
                                Assert.False(uploadedFile.IsProcessing);
                            }
                            finally
                            {
                                releaseRefresh.TrySetResult();
                                await clearTask.WaitAsync(TimeSpan.FromSeconds(5));
                            }
                        }
                        else
                        {
                            await clearTask.WaitAsync(TimeSpan.FromSeconds(5));
                        }
                        Layout(window);
                    }
                }
                finally
                {
                    await datasetsPage.OnNavigatedFromAsync(null!);
                    WeakReferenceMessenger.Default.UnregisterAll(datasetsPage);
                    window.Close();
                }
                return true;
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }, CancellationToken.None);

    [Fact]
    public Task ClearSkipsMissingProjectPendingImportsAndAProjectChangedInTheDialog() =>
        headless.Session.Dispatch(async () =>
        {
            var projects = new CurrentProjectService();
            var imports = new ImportState { IsImporting = true };
            var notices = new RecordingNotifications();
            var dialog = new ControlledConfirmation();
            var registrations = new ServiceCollection();
            registrations.AddNavigationSupport(new NavigationOptions());
            using var services = registrations.BuildServiceProvider();
            using var vm = CreateViewModel(services, projects, imports, dialog, notices);

            await vm.DeleteProjectDataCommand.ExecuteAsync(null);
            Assert.Equal(0, dialog.CallCount);
            Assert.Empty(notices.Warnings);

            var target = new Project { Id = 1, ProjectCode = "FIRST" };
            projects.CurrentProject = target;
            await vm.DeleteProjectDataCommand.ExecuteAsync(null);
            Assert.Equal(0, dialog.CallCount);
            Assert.Single(notices.Warnings);

            imports.IsImporting = false;
            var pending = vm.DeleteProjectDataCommand.ExecuteAsync(null);
            Assert.Equal(1, dialog.CallCount);
            Assert.False(vm.DeleteProjectDataCommand.CanExecute(null));
            projects.CurrentProject = new Project { Id = 2, ProjectCode = "SECOND" };
            dialog.Confirm();
            await pending;
            Assert.Single(notices.Warnings);

            projects.CurrentProject = target;
            pending = vm.DeleteProjectDataCommand.ExecuteAsync(null);
            Assert.Equal(2, dialog.CallCount);
            imports.IsImporting = true;
            dialog.Confirm();
            await pending;
            Assert.Equal(2, notices.Warnings.Count);
            Assert.Empty(notices.Successes);
            Assert.Empty(notices.Errors);
            return true;
        }, CancellationToken.None);

    private static SdtmDefineViewModel CreateViewModel(IServiceProvider services, CurrentProjectService project,
        ISdtmDefineSpecImportService import, IDialogHostService dialogs, RecordingNotifications notices, IDatasetService? datasets = null) =>
        new(null!, services.GetRequiredService<IRegionManager>(), project, null!, null!, null!, null!, null!, notices, datasets!, dialogs, import);

    private static void Layout(Window window)
    {
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private static bool IsClickTarget(Control control)
    {
        var top = TopLevel.GetTopLevel(control);
        if (top is null || control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), top) is not { } point)
            return false;

        return top.InputHitTest(point) is Visual hit && hit.GetSelfAndVisualAncestors().Contains(control);
    }

    private static void Click(Control control, double? x = null)
    {
        var top = TopLevel.GetTopLevel(control);
        Assert.NotNull(top);
        var point = Assert.NotNull(control.TranslatePoint(new Point(x ?? control.Bounds.Width / 2, control.Bounds.Height / 2), top));
        var hit = top.InputHitTest(point) as Visual;
        Assert.True(hit?.GetSelfAndVisualAncestors().Contains(control) == true, $"Click on {control} hits {hit} at {point}.");
        top.MouseMove(point);
        top.MouseDown(point, MouseButton.Left);
        top.MouseUp(point, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!condition())
            await Task.Delay(10, timeout.Token);
    }

    private sealed class ImportState : ISdtmDefineSpecImportService
    {
        public bool IsImporting { get; set; }
        public bool IsClearingProject => false;
        public IDisposable? TryBeginProjectClear() => IsImporting ? null : throw new InvalidOperationException("Unexpected project clear.");
        public Task<int> ImportAsync(int projectId, IReadOnlyList<ProjectFile> files, bool requireNewDomain = false,
            IProgress<SdtmDefineSpecImportProgress>? progress = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class ControlledConfirmation : IDialogHostService
    {
        private TaskCompletionSource<IDialogResult> _result = null!;
        public int CallCount { get; private set; }

        public Task<IDialogResult> ShowDialogAsync(string name, IDialogParameters? parameters, string dialogHostName = "Root")
        {
            CallCount++;
            _result = new(TaskCreationOptions.RunContinuationsAsynchronously);
            return _result.Task;
        }

        public void Confirm() => _result.SetResult(new DialogHostResult(DialogButtonResult.OK));
    }

    private sealed class RecordingNotifications : INotificationService
    {
        public List<string> Successes { get; } = [];
        public List<string> Warnings { get; } = [];
        public List<string> Errors { get; } = [];
        public void Info(string content) { }
        public void Info(string title, string content) { }
        public void Success(string content) => Successes.Add(content);
        public void Success(string title, string content) => Success(content);
        public void Warning(string content) => Warnings.Add(content);
        public void Warning(string title, string content) => Warning(content);
        public void Error(string content) => Errors.Add(content);
        public void Error(string title, string content) => Error($"{title} {content}");
    }
}
