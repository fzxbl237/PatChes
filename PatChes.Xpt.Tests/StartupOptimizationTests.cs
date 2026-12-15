using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using AsyncNavigation;
using AsyncNavigation.Abstractions;
using AsyncNavigation.Core;
using AtomUI.Desktop.Controls;
using AtomUI.Theme;
using Avalonia.Controls;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Messaging;
using LiteDB;
using Microsoft.Extensions.DependencyInjection;
using PatChes.Messages;
using PatChes.Models;
using PatChes.Models.Dto;
using PatChes.Models.Enums;
using PatChes.Services;
using PatChes.Services.Interface;
using PatChes.ViewModels;
using PatChes.Views;
using SqlSugar;
using AtomDataGrid = AtomUI.Desktop.Controls.DataGrid;
using AtomDataGridRow = AtomUI.Desktop.Controls.DataGridRow;
using AtomPagination = AtomUI.Desktop.Controls.Pagination;
using AtomWindow = AtomUI.Desktop.Controls.Window;

namespace PatChes.Xpt.Tests;

public sealed class StartupOptimizationTests
{
    [Fact]
    public void EnsureProjectSchema_SetsUserVersionAndSkipsRedundantMigrationsOnSubsequentStartups()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"patches_startup_schema_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var projectDbPath = Path.Combine(tempDir, "PatChes.db");
        try
        {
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
            Assert.Equal(0, projectDb.Ado.GetInt("PRAGMA user_version"));

            App.EnsureProjectSchema(projectDb);

            Assert.Equal(App.CurrentProjectSchemaVersion, projectDb.Ado.GetInt("PRAGMA user_version"));
            Assert.True(projectDb.DbMaintenance.IsAnyTable("Project", false));
            Assert.True(projectDb.DbMaintenance.IsAnyTable("ProjectConfig", false));
            Assert.False(projectDb.DbMaintenance.IsAnyTable("config_dictionary_version", false));
            Assert.True(projectDb.DbMaintenance.IsAnyColumn("Document", "IsUniqueIdDuplicate", false));
            Assert.True(projectDb.DbMaintenance.IsAnyColumn("ProjectConfig", "ValidationEngine", false));
            projectDb.Ado.ExecuteCommand("INSERT INTO ProjectConfig (ProjectId, SdtmIgVersion, AdamIgVersion, Language) VALUES (1, 2, 2, 0)");
            Assert.True(projectDb.Queryable<ProjectConfig>().Single().ValidateStandardLabels);

            // Calling EnsureProjectSchema again hits the PRAGMA user_version fast-path without executing DDL.
            var executedCommands = 0;
            projectDb.Aop.OnLogExecuting = (sql, _) =>
            {
                if (!sql.Contains("PRAGMA user_version", StringComparison.OrdinalIgnoreCase))
                    executedCommands++;
            };

            App.EnsureProjectSchema(projectDb);
            Assert.Equal(0, executedCommands);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task CodeListService_GetSingleDtoMatchesScopedFullQueryAndRestoresOnlyItsIssues()
    {
        var directory = Directory.CreateTempSubdirectory("patches-code-list-single-");
        try
        {
            using var db = new AotSqlSugarScope([
                new ConnectionConfig
                {
                    ConfigId = "project",
                    DbType = DbType.Sqlite,
                    ConnectionString = $"Data Source={Path.Combine(directory.FullName, "project.db")};Pooling=False",
                    IsAutoCloseConnection = true,
                    InitKeyType = InitKeyType.Attribute
                }
            ]);
            var projectDb = db.GetConnection("project");
            App.EnsureProjectSchema(projectDb);
            var project = await projectDb.Insertable(new Project { ProjectCode = "CL01" }).ExecuteReturnEntityAsync();
            var otherProject = await projectDb.Insertable(new Project { ProjectCode = "CL02" }).ExecuteReturnEntityAsync();
            var comment = await projectDb.Insertable(new Comment
            {
                ProjectId = project.Id,
                CdiscDataType = CdiscDataType.Sdtm,
                UniqueId = "COM.CL01",
                Description = "Code list comment"
            }).ExecuteReturnEntityAsync();
            var codeList = await projectDb.Insertable(new CodeList
            {
                ProjectId = project.Id,
                CdiscDataType = CdiscDataType.Sdtm,
                UniqueId = "CL.TEST",
                Name = "Test list",
                CommentId = comment.Id
            }).ExecuteReturnEntityAsync();
            var sameScopeCodeList = await projectDb.Insertable(new CodeList
            {
                ProjectId = project.Id,
                CdiscDataType = CdiscDataType.Sdtm,
                UniqueId = "CL.OTHER",
                Name = "Other list"
            }).ExecuteReturnEntityAsync();
            var otherProjectCodeList = await projectDb.Insertable(new CodeList
            {
                ProjectId = otherProject.Id,
                CdiscDataType = CdiscDataType.Sdtm,
                UniqueId = "CL.FOREIGN",
                Name = "Foreign list"
            }).ExecuteReturnEntityAsync();
            var otherTypeCodeList = await projectDb.Insertable(new CodeList
            {
                ProjectId = project.Id,
                CdiscDataType = CdiscDataType.Adam,
                UniqueId = "CL.ADAM",
                Name = "Other type list"
            }).ExecuteReturnEntityAsync();

            await projectDb.Insertable(new Term
            {
                ProjectId = project.Id,
                CdiscDataType = CdiscDataType.Sdtm,
                CodeListId = codeList.Id,
                CodeListUniqueId = codeList.UniqueId,
                Name = "Valid term",
                Code = "A",
                DecodedValue = "Alpha",
                Order = 1
            }).ExecuteCommandAsync();
            await projectDb.Insertable(new Term
            {
                ProjectId = otherProject.Id,
                CdiscDataType = CdiscDataType.Sdtm,
                CodeListId = codeList.Id,
                CodeListUniqueId = codeList.UniqueId,
                Name = "Wrong project child",
                Code = "OUT",
                Order = 2
            }).ExecuteCommandAsync();
            await projectDb.Insertable(new Term
            {
                ProjectId = project.Id,
                CdiscDataType = CdiscDataType.Adam,
                CodeListId = codeList.Id,
                CodeListUniqueId = codeList.UniqueId,
                Name = "Wrong type child",
                Code = "OUT2",
                Order = 3
            }).ExecuteCommandAsync();

            await projectDb.Insertable(new List<Issue>
            {
                new()
                {
                    ProjectId = project.Id,
                    CdiscDataType = CdiscDataType.Sdtm,
                    EntityType = nameof(CodeListDto),
                    EntityId = codeList.Id,
                    PropertyName = "Name",
                    ErrorMessage = "Target issue",
                    Severity = "Error"
                },
                new()
                {
                    ProjectId = otherProject.Id,
                    CdiscDataType = CdiscDataType.Sdtm,
                    EntityType = nameof(CodeListDto),
                    EntityId = codeList.Id,
                    PropertyName = "Name",
                    ErrorMessage = "Foreign project issue",
                    Severity = "Error"
                },
                new()
                {
                    ProjectId = project.Id,
                    CdiscDataType = CdiscDataType.Adam,
                    EntityType = nameof(CodeListDto),
                    EntityId = codeList.Id,
                    PropertyName = "Name",
                    ErrorMessage = "Foreign type issue",
                    Severity = "Error"
                }
            }).ExecuteCommandAsync();

            var currentProject = new CurrentProjectService
            {
                CurrentProject = project,
                CdiscDataType = CdiscDataType.Sdtm
            };
            var service = new CodeListService(db, new IssueService(db), currentProject, null!);
            var all = await service.GetAllCodeListDtosAsync();
            var fullDto = Assert.Single(all.Where(dto => dto.Id == codeList.Id));
            var singleDto = await service.GetCodeListDtoAsync(codeList.Id);

            Assert.NotNull(singleDto);
            Assert.Equal(fullDto.Id, singleDto!.Id);
            Assert.Equal(fullDto.UniqueId, singleDto.UniqueId);
            Assert.Equal(fullDto.Name, singleDto.Name);
            Assert.Equal(comment.Id, singleDto.Comment?.Id);
            Assert.Equal("Code list comment", singleDto.Comment?.Description);
            Assert.Equal(fullDto.Terms!.Select(term => (term.Id, term.Name, term.Code, term.DecodedValue)),
                singleDto.Terms!.Select(term => (term.Id, term.Name, term.Code, term.DecodedValue)));
            Assert.Equal(new[] { "Target issue" }, singleDto.Errors["Name"].Select(error => error.Message));
            Assert.Equal(fullDto.Errors["Name"].Select(error => error.Message), singleDto.Errors["Name"].Select(error => error.Message));
            Assert.Single(singleDto.Terms);
            Assert.Equal("A", singleDto.Terms[0].Code);
            Assert.Equal(new[] { codeList.Id, sameScopeCodeList.Id }, all.Select(dto => dto.Id));
            Assert.Null(await service.GetCodeListDtoAsync(int.MaxValue));
            Assert.Null(await service.GetCodeListDtoAsync(otherProjectCodeList.Id));

            currentProject.CdiscDataType = CdiscDataType.Adam;
            Assert.Null(await service.GetCodeListDtoAsync(codeList.Id));
            Assert.Equal(otherTypeCodeList.Id, (await service.GetCodeListDtoAsync(otherTypeCodeList.Id))?.Id);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task TermService_GetTermCodesProjectsOnlyCodeAndPreservesFirstSeenOrder()
    {
        var directory = Directory.CreateTempSubdirectory("patches-term-codes-");
        try
        {
            using var db = new AotSqlSugarScope([
                new ConnectionConfig
                {
                    ConfigId = "project",
                    DbType = DbType.Sqlite,
                    ConnectionString = $"Data Source={Path.Combine(directory.FullName, "project.db")};Pooling=False",
                    IsAutoCloseConnection = true,
                    InitKeyType = InitKeyType.Attribute
                }
            ]);
            var projectDb = db.GetConnection("project");
            App.EnsureProjectSchema(projectDb);
            var project = await projectDb.Insertable(new Project { ProjectCode = "TC01" }).ExecuteReturnEntityAsync();
            var otherProject = await projectDb.Insertable(new Project { ProjectCode = "TC02" }).ExecuteReturnEntityAsync();
            var currentProject = new CurrentProjectService
            {
                CurrentProject = project,
                CdiscDataType = CdiscDataType.Sdtm
            };
            var service = new TermService(db, new IssueService(db), currentProject);
            foreach (var term in new[]
                     {
                         new Term { ProjectId = project.Id, CdiscDataType = CdiscDataType.Sdtm, CodeListUniqueId = "CL.CODES", Code = "B", Name = "First" },
                         new Term { ProjectId = project.Id, CdiscDataType = CdiscDataType.Sdtm, CodeListUniqueId = "CL.CODES", Code = "A", Name = "Second" },
                         new Term { ProjectId = project.Id, CdiscDataType = CdiscDataType.Sdtm, CodeListUniqueId = "CL.CODES", Code = "B", Name = "Duplicate" },
                         new Term { ProjectId = project.Id, CdiscDataType = CdiscDataType.Sdtm, CodeListUniqueId = "CL.CODES", Code = "   ", Name = "Blank" },
                         new Term { ProjectId = project.Id, CdiscDataType = CdiscDataType.Sdtm, CodeListUniqueId = "CL.CODES", Code = "\t\u3000", Name = "Whitespace" },
                         new Term { ProjectId = otherProject.Id, CdiscDataType = CdiscDataType.Sdtm, CodeListUniqueId = "CL.CODES", Code = "FOREIGN", Name = "Foreign project" },
                         new Term { ProjectId = project.Id, CdiscDataType = CdiscDataType.Adam, CodeListUniqueId = "CL.CODES", Code = "FOREIGN-TYPE", Name = "Foreign type" },
                         new Term { ProjectId = project.Id, CdiscDataType = CdiscDataType.Sdtm, CodeListUniqueId = "CL.OTHER", Code = "OTHER", Name = "Other list" }
                     })
                await projectDb.Insertable(term).ExecuteCommandAsync();

            var executedSql = new List<string>();
            projectDb.Aop.OnLogExecuting = (sql, _) => executedSql.Add(sql);
            var codes = await service.GetTermCodesByCodeListIdAsync("CL.CODES");

            Assert.Equal(new[] { "B", "A" }, codes);
            var query = Assert.Single(executedSql.Where(sql => sql.Contains("Term", StringComparison.OrdinalIgnoreCase)));
            var selectClause = query[..query.IndexOf("FROM", StringComparison.OrdinalIgnoreCase)];
            Assert.Contains("Code", selectClause, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Name", selectClause, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("CodeList", selectClause, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("HasErrors", selectClause, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void EnsureProjectSchema_V5IndexesImproveScopedQueryPlansAndSkipMissingTablesOrColumns()
    {
        var directory = Directory.CreateTempSubdirectory("patches-project-indexes-");
        try
        {
            var connection = new ConnectionConfig
            {
                ConfigId = "project",
                DbType = DbType.Sqlite,
                ConnectionString = $"Data Source={Path.Combine(directory.FullName, "project.db")};Pooling=False",
                IsAutoCloseConnection = true,
                InitKeyType = InitKeyType.Attribute
            };
            using (var db = new AotSqlSugarScope([connection]))
            {
                var projectDb = db.GetConnection("project");
                projectDb.CodeFirst.InitTables<CodeList, Term, WhereClause, Issue, Variable>();
                projectDb.CodeFirst.InitTables<ValueLevel>();
                projectDb.Ado.ExecuteCommand("PRAGMA user_version = 4");

                var plans = new Dictionary<string, string>
                {
                    ["IX_CodeList_ProjectScope"] = "SELECT Id FROM CodeList WHERE ProjectId = 7 AND CdiscDataType = 0 ORDER BY Id",
                    ["IX_Term_CodeListId"] = "SELECT Id FROM Term WHERE CodeListId = 11 ORDER BY Id",
                    ["IX_Term_ProjectTypeCodeListUniqueId"] = "SELECT Id FROM Term WHERE ProjectId = 7 AND CdiscDataType = 0 AND CodeListUniqueId = 'CL.7' ORDER BY Id",
                    ["IX_WhereClause_ValueLevelId"] = "SELECT Id FROM WhereClause WHERE ValueLevelId = 11",
                    ["IX_Issue_ProjectTypeEntity"] = "SELECT Id FROM Issue WHERE ProjectId = 7 AND CdiscDataType = 0 AND EntityType = 'CodeListDto' AND EntityId = 11",
                    ["IX_Variable_ProjectTypeCodeList"] = "SELECT Id FROM Variable WHERE ProjectId = 7 AND CdiscDataType = 0 AND CodeListId = 11",
                    ["IX_ValueLevel_ProjectTypeCodeList"] = "SELECT Id FROM ValueLevel WHERE ProjectId = 7 AND CdiscDataType = 0 AND CodeListId = 11"
                };
                foreach (var (index, sql) in plans)
                    Assert.DoesNotContain(index, string.Join(Environment.NewLine, ExplainQueryPlan(projectDb, sql)));

                App.EnsureProjectSchema(projectDb);

                Assert.Equal(App.CurrentProjectSchemaVersion, projectDb.Ado.GetInt("PRAGMA user_version"));
                foreach (var (index, sql) in plans)
                {
                    var plan = string.Join(Environment.NewLine, ExplainQueryPlan(projectDb, sql));
                    Assert.Contains(index, plan);
                    Assert.Equal(1, projectDb.Ado.GetInt($"SELECT COUNT(*) FROM sqlite_master WHERE type = 'index' AND name = '{index}'"));
                }
            }

            var partialConnection = new ConnectionConfig
            {
                ConfigId = "project",
                DbType = DbType.Sqlite,
                ConnectionString = $"Data Source={Path.Combine(directory.FullName, "partial.db")};Pooling=False",
                IsAutoCloseConnection = true,
                InitKeyType = InitKeyType.Attribute
            };
            using var partialDb = new AotSqlSugarScope([partialConnection]);
            var partialProjectDb = partialDb.GetConnection("project");
            partialProjectDb.Ado.ExecuteCommand("CREATE TABLE CodeList (Id INTEGER PRIMARY KEY, ProjectId INTEGER); CREATE TABLE Term (CodeListId INTEGER); PRAGMA user_version = 4;");

            App.EnsureProjectSchema(partialProjectDb);

            Assert.Equal(App.CurrentProjectSchemaVersion, partialProjectDb.Ado.GetInt("PRAGMA user_version"));
            Assert.Equal(0, partialProjectDb.Ado.GetInt("SELECT COUNT(*) FROM sqlite_master WHERE type = 'index' AND name = 'IX_CodeList_ProjectScope'"));
            Assert.Equal(1, partialProjectDb.Ado.GetInt("SELECT COUNT(*) FROM sqlite_master WHERE type = 'index' AND name = 'IX_Term_CodeListId'"));
            Assert.Equal(0, partialProjectDb.Ado.GetInt("SELECT COUNT(*) FROM sqlite_master WHERE type = 'index' AND name = 'IX_Term_ProjectTypeCodeListUniqueId'"));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static string[] ExplainQueryPlan(ISqlSugarClient projectDb, string sql) =>
        projectDb.Ado.GetDataTable($"EXPLAIN QUERY PLAN {sql}").Rows
            .Cast<System.Data.DataRow>()
            .Select(row => row["detail"]?.ToString() ?? string.Empty)
            .ToArray();

    [Fact]
    public async Task StandardLabelValidation_MigratesEnabledAndPersistsPerProjectWithoutBeingOverwrittenByXptSettings()
    {
        var directory = Directory.CreateTempSubdirectory("patches-project-config-");
        try
        {
            var connection = new ConnectionConfig
            {
                ConfigId = "project",
                DbType = DbType.Sqlite,
                ConnectionString = $"Data Source={Path.Combine(directory.FullName, "project.db")};Pooling=False",
                IsAutoCloseConnection = true
            };
            using (var db = new AotSqlSugarScope([connection]))
            {
                var projectDb = db.GetConnection("project");
                projectDb.CodeFirst.InitTables<Project>();
                projectDb.Ado.ExecuteCommand("""
                    INSERT INTO Project (Id, ProjectCode, HasErrors) VALUES (1, 'A', 0), (2, 'B', 0), (3, 'C', 0);
                    CREATE TABLE ProjectConfig (
                        Id INTEGER PRIMARY KEY AUTOINCREMENT, ProjectId INTEGER NOT NULL UNIQUE,
                        SdtmIgVersion INTEGER NOT NULL, AdamIgVersion INTEGER NOT NULL, Language INTEGER NOT NULL,
                        ValidationEngine TEXT, SdtmCtVersion TEXT, DataStandardVersion TEXT
                    );
                    INSERT INTO ProjectConfig (ProjectId, SdtmIgVersion, AdamIgVersion, Language) VALUES (1, 2, 2, 0);
                    PRAGMA user_version = 3;
                    """);
                App.EnsureProjectSchema(projectDb);
                Assert.Equal(App.CurrentProjectSchemaVersion, projectDb.Ado.GetInt("PRAGMA user_version"));

                var configs = new ProjectConfigService(db);
                var existing = await configs.GetDtoByProjectIdAsync(1);
                var missing = await configs.GetDtoByProjectIdAsync(2);
                Assert.True(existing.ValidateStandardLabels);
                Assert.True(missing.ValidateStandardLabels);
                existing.ValidateStandardLabels = false;
                Assert.False((await configs.SaveAsync(existing)).ValidateStandardLabels);
                missing.ValidateStandardLabels = false;
                Assert.False((await configs.SaveAsync(missing)).ValidateStandardLabels);

                var xptSettings = new XptValidationConfig("NMPA (2508.1)", "SDTM-IG 3.3 (NMPA)", "2026-09-25");
                await configs.SaveValidationSettingsAsync(1, xptSettings, default);
                await configs.SaveValidationSettingsAsync(3, xptSettings, default);
            }

            using var reopened = new AotSqlSugarScope([connection]);
            App.EnsureProjectSchema(reopened.GetConnection("project"));
            var saved = new ProjectConfigService(reopened);
            Assert.False((await saved.GetDtoByProjectIdAsync(1)).ValidateStandardLabels);
            Assert.False((await saved.GetDtoByProjectIdAsync(2)).ValidateStandardLabels);
            var xptOnly = await saved.GetDtoByProjectIdAsync(3);
            Assert.True(xptOnly.Id > 0);
            Assert.True(xptOnly.ValidateStandardLabels);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ProjectService_DefersLiteDbAndDatasetServiceDuringStartupQueries()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"patches_startup_lazy_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var projectDbPath = Path.Combine(tempDir, "PatChes.db");
        try
        {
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
            App.EnsureProjectSchema(projectDb);
            await projectDb.Insertable(new Project { ProjectCode = "FAST01" }).ExecuteCommandAsync();

            var sqlSugarLazy = new Lazy<SqlSugarScope>(() => db);
            var issueServiceLazy = new Lazy<IIssueService>(() => new IssueService(db));
            var datasetServiceLazy = new Lazy<IDatasetService>(() => throw new InvalidOperationException("DatasetService must stay lazy on startup."));
            var liteDbLazy = new Lazy<ILiteDatabase>(() => throw new InvalidOperationException("LiteDB must not be opened on startup."));

            var projectService = new ProjectService(sqlSugarLazy, issueServiceLazy, datasetServiceLazy, liteDbLazy);

            // Construction itself touches zero database dependencies.
            Assert.False(sqlSugarLazy.IsValueCreated);
            Assert.False(issueServiceLazy.IsValueCreated);
            Assert.False(datasetServiceLazy.IsValueCreated);
            Assert.False(liteDbLazy.IsValueCreated);

            var projects = await projectService.GetAllProjectsAsync();
            Assert.Single(projects);
            Assert.Equal("FAST01", projects[0].ProjectCode);
            Assert.True(sqlSugarLazy.IsValueCreated);
            Assert.False(issueServiceLazy.IsValueCreated);
            Assert.False(datasetServiceLazy.IsValueCreated);
            Assert.False(liteDbLazy.IsValueCreated);

            var dtos = await projectService.GetAllProjectDtosAsync();
            Assert.Single(dtos);
            Assert.True(issueServiceLazy.IsValueCreated);
            Assert.False(datasetServiceLazy.IsValueCreated);
            Assert.False(liteDbLazy.IsValueCreated);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void CreateDatabases_RetainsSqlSugarDynamicDependencyAttributesForAot()
    {
        var method = typeof(App).GetMethod("CreateDatabases", BindingFlags.Static | BindingFlags.NonPublic);
        Assert.NotNull(method);

        var preservedTypes = method!
            .GetCustomAttributes<DynamicDependencyAttribute>()
            .Select(attr => attr.Type)
            .ToHashSet();

        Assert.Contains(typeof(SqliteProvider), preservedTypes);
        Assert.Contains(typeof(SqliteCodeFirst), preservedTypes);
        Assert.Contains(typeof(SqliteQueryBuilder), preservedTypes);
        Assert.Contains(typeof(Project), preservedTypes);
        Assert.Contains(typeof(Dataset), preservedTypes);
        Assert.Contains(typeof(Variable), preservedTypes);
    }

    [Fact]
    public async Task CreateThemeSelection_FollowsSystemAppearanceWhenPreferenceIsSystem()
    {
        var tempPath = Path.Combine(Path.GetTempPath(), $"patches_theme_sel_{Guid.NewGuid():N}.json");
        try
        {
            var systemApp = new App(new SettingsService(tempPath), () => true);
            var systemSelection = systemApp.CreateThemeSelection();
            Assert.True(systemSelection.FollowSystem);
            Assert.Null(systemSelection.Appearance);

            var darkSettings = new SettingsService(tempPath);
            await darkSettings.SetAsync(UiTheme.PreferenceKey, UiTheme.Dark);
            await darkSettings.SaveAsync();

            var darkApp = new App(new SettingsService(tempPath), () => true);
            var darkSelection = darkApp.CreateThemeSelection();
            Assert.False(darkSelection.FollowSystem);
            Assert.Equal(ThemeAppearance.Dark, darkSelection.Appearance);

            var lightSettings = new SettingsService(tempPath);
            await lightSettings.SetAsync(UiTheme.PreferenceKey, UiTheme.Light);
            await lightSettings.SaveAsync();

            var lightApp = new App(new SettingsService(tempPath), () => true);
            var lightSelection = lightApp.CreateThemeSelection();
            Assert.False(lightSelection.FollowSystem);
            Assert.Equal(ThemeAppearance.Light, lightSelection.Appearance);
        }
        finally
        {
            if (File.Exists(tempPath))
                File.Delete(tempPath);
        }
    }

    [Fact]
    public async Task ProjectService_GetStartupProjectsAsync_ReturnsProjectsAndDtosWithSingleProjectQuery()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"patches_startup_projects_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var projectDbPath = Path.Combine(tempDir, "PatChes.db");
        try
        {
            using var db = new AotSqlSugarScope([
                new ConnectionConfig
                {
                    ConfigId = "project",
                    DbType = DbType.Sqlite,
                    ConnectionString = $"DataSource={projectDbPath};Default Timeout=30;Pooling=False",
                    IsAutoCloseConnection = true,
                    InitKeyType = InitKeyType.Attribute
                }
            ]);
            var projectDb = db.AsTenant().GetConnection("project");
            App.EnsureProjectSchema(projectDb);
            await projectDb.Insertable(new Project { ProjectCode = "P01", ProtocolCode = "PROTO-1" }).ExecuteCommandAsync();

            var projectService = new ProjectService(
                new Lazy<SqlSugarScope>(() => db),
                new Lazy<IIssueService>(() => new IssueService(db)),
                new Lazy<IDatasetService>(() => throw new InvalidOperationException("DatasetService must stay lazy.")),
                new Lazy<ILiteDatabase>(() => throw new InvalidOperationException("LiteDB must stay lazy.")));

            var (projects, dtos) = await projectService.GetStartupProjectsAsync();

            var project = Assert.Single(projects);
            var dto = Assert.Single(dtos);
            Assert.Equal("P01", project.ProjectCode);
            Assert.Equal(project.Id, dto.Id);
            Assert.Equal("PROTO-1", dto.ProtocolCode);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task ProjectViewModel_UsesPreloadedStartupProjectsWithoutRedundantQuery()
    {
        var previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new ImmediateSynchronizationContext());
        try
        {
            var stubService = new CountingProjectService();
            var vm = new ProjectViewModel(stubService, null!, null!);
            Assert.Equal(0, stubService.DtoQueryCount);

            var preloaded = new List<ProjectDto>
            {
                new() { Id = 7, ProjectId = 7, ProjectCode = "PRELOADED-01" }
            };
            var parameters = new NavigationParameters
            {
                { ProjectViewModel.StartupProjectsParameterKey, (IReadOnlyList<ProjectDto>)preloaded }
            };
            await vm.EnsureInitialLoadAsync(parameters);

            Assert.Equal(0, stubService.DtoQueryCount);
            var row = Assert.Single(vm.Projects);
            Assert.Equal("PRELOADED-01", row.ProjectCode);

            // Without preloaded parameters, a fresh ProjectViewModel loads via IProjectService once.
            var fallbackVm = new ProjectViewModel(stubService, null!, null!);
            await fallbackVm.EnsureInitialLoadAsync();
            await fallbackVm.EnsureInitialLoadAsync();
            Assert.Equal(1, stubService.DtoQueryCount);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previousContext);
        }
    }

    [Fact]
    public async Task LookupStore_EnsureLoadedForCurrentProject_LoadsOnceAndSkipsDuplicateRefresh()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"patches_lookup_lazy_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var projectDbPath = Path.Combine(tempDir, "PatChes.db");
        try
        {
            var commentReads = 0;
            using var db = new AotSqlSugarScope([
                new ConnectionConfig
                {
                    ConfigId = "project",
                    DbType = DbType.Sqlite,
                    ConnectionString = $"DataSource={projectDbPath};Default Timeout=30;Pooling=False",
                    IsAutoCloseConnection = true,
                    InitKeyType = InitKeyType.Attribute
                }
            ], client => client.GetConnection("project").Aop.OnLogExecuting = (sql, _) =>
            {
                if (System.Text.RegularExpressions.Regex.IsMatch(sql, @"(?i)\bFROM\s+\W*Comment\b"))
                    Interlocked.Increment(ref commentReads);
            });
            var projectDb = db.AsTenant().GetConnection("project");
            App.EnsureProjectSchema(projectDb);
            var project = await projectDb.Insertable(new Project { ProjectCode = "LK01" }).ExecuteReturnEntityAsync();
            await projectDb.Insertable(new Comment
            {
                ProjectId = project.Id,
                CdiscDataType = CdiscDataType.Sdtm,
                UniqueId = "COM.1",
                Description = "Lazy loaded"
            }).ExecuteCommandAsync();

            var currentProject = new CurrentProjectService { CurrentProject = project, CdiscDataType = CdiscDataType.Sdtm };
            var services = new ServiceCollection();
            services.AddSingleton<ISqlSugarClient>(db);
            services.AddSingleton<SqlSugarScope>(db);
            services.AddSingleton<ICurrentProjectService>(currentProject);
            services.AddSingleton<IIssueService, IssueService>();
            services.AddSingleton<ILookupStore>(sp => new LookupStore(sp, currentProject));
            services.AddSingleton<ICommentService, CommentService>();
            services.AddSingleton<IMethodService, MethodService>();
            services.AddSingleton<ICodeListService, CodeListService>();
            services.AddSingleton<IDictionaryService, DictionaryService>();
            services.AddSingleton<IDatasetService, DatasetService>();
            services.AddSingleton<IDocumentService, DocumentService>();
            services.AddSingleton<IVariableService, VariableService>();
            using var provider = services.BuildServiceProvider();

            var store = provider.GetRequiredService<ILookupStore>();
            Assert.Empty(store.CommentsByUniqueId);

            // Other stores publish the same process-wide notification. Only this database's
            // reads and this store's cache can tell us whether it refreshed twice.
            Interlocked.Exchange(ref commentReads, 0);
            var refreshed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var recipient = new object();
            WeakReferenceMessenger.Default.Register<DefineDataChangedMessage>(recipient, (_, message) =>
            {
                if (message.Reason == DefineDataChangeReason.LookupRefreshed && store.CommentsByUniqueId.ContainsKey("COM.1"))
                    refreshed.TrySetResult();
            });
            try
            {
                store.EnsureLoadedForCurrentProject();
                await refreshed.Task.WaitAsync(TimeSpan.FromSeconds(5));

                var loaded = store.CommentsByUniqueId;
                Assert.True(loaded.ContainsKey("COM.1"));
                Assert.Equal(1, Volatile.Read(ref commentReads));

                store.EnsureLoadedForCurrentProject();
                await Task.Delay(120);
                Assert.Equal(1, Volatile.Read(ref commentReads));
                Assert.Same(loaded, store.CommentsByUniqueId);
            }
            finally
            {
                WeakReferenceMessenger.Default.UnregisterAll(recipient);
            }
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task SettingsService_DoesNotCreateDirectoryOnLoadOrRewriteWhenUnchanged()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"patches_settings_dirty_{Guid.NewGuid():N}");
        var settingsPath = Path.Combine(tempDir, "settings.json");
        try
        {
            var settings = new SettingsService(settingsPath);
            Assert.False(Directory.Exists(tempDir));

            await settings.SetAsync("CurrentProjectId", 10);
            await settings.SaveAsync();
            Assert.True(File.Exists(settingsPath));

            var sentinelTime = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(settingsPath, sentinelTime);

            // Setting the exact same value and calling SaveAsync must be a disk no-op.
            await settings.SetAsync("CurrentProjectId", 10);
            await settings.SaveAsync();
            Assert.Equal(sentinelTime, File.GetLastWriteTimeUtc(settingsPath));

            // Reloading from disk and saving without changes must also be a disk no-op.
            var reloaded = new SettingsService(settingsPath);
            await reloaded.SaveAsync();
            Assert.Equal(sentinelTime, File.GetLastWriteTimeUtc(settingsPath));

            // Changing to a new value writes to disk.
            await reloaded.SetAsync("CurrentProjectId", 11);
            await reloaded.SaveAsync();
            Assert.True(File.GetLastWriteTimeUtc(settingsPath) > sentinelTime);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task LookupStore_ParallelRefreshAll_PopulatesAllLookupsWithoutScanningTerms()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"patches_lookup_parallel_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var projectDbPath = Path.Combine(tempDir, "PatChes.db");
        try
        {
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
            App.EnsureProjectSchema(projectDb);
            var project = await projectDb.Insertable(new Project { ProjectCode = "PAR01" }).ExecuteReturnEntityAsync();
            var comment = await projectDb.Insertable(new Comment
            {
                ProjectId = project.Id,
                CdiscDataType = CdiscDataType.Sdtm,
                UniqueId = "COM.PAR",
                Description = "Comment"
            }).ExecuteReturnEntityAsync();
            var doc = await projectDb.Insertable(new Document
            {
                ProjectId = project.Id,
                CdiscDataType = CdiscDataType.Sdtm,
                UniqueId = "DOC.PAR",
                Title = "Protocol",
                Href = "protocol.pdf"
            }).ExecuteReturnEntityAsync();
            await projectDb.Insertable(new Method
            {
                ProjectId = project.Id,
                CdiscDataType = CdiscDataType.Sdtm,
                UniqueId = "MT.PAR",
                Name = "Method",
                DocumentId = doc.Id
            }).ExecuteCommandAsync();
            var codeList = await projectDb.Insertable(new CodeList
            {
                ProjectId = project.Id,
                CdiscDataType = CdiscDataType.Sdtm,
                UniqueId = "CL.PAR",
                Name = "Sex",
                CommentId = comment.Id
            }).ExecuteReturnEntityAsync();
            await projectDb.Insertable(new Term
            {
                ProjectId = project.Id,
                CdiscDataType = CdiscDataType.Sdtm,
                CodeListId = codeList.Id,
                Name = "M"
            }).ExecuteCommandAsync();
            await projectDb.Insertable(new Dictionary
            {
                ProjectId = project.Id,
                CdiscDataType = CdiscDataType.Sdtm,
                UniqueId = "DICT.PAR",
                Name = "MedDRA"
            }).ExecuteCommandAsync();
            await projectDb.Insertable(new Dataset
            {
                ProjectId = project.Id,
                CdiscDataType = CdiscDataType.Sdtm,
                Name = "DM",
                CommentId = comment.Id
            }).ExecuteCommandAsync();

            var currentProject = new CurrentProjectService { CurrentProject = project, CdiscDataType = CdiscDataType.Sdtm };
            var services = new ServiceCollection();
            services.AddSingleton<ISqlSugarClient>(db);
            services.AddSingleton<SqlSugarScope>(db);
            services.AddSingleton<ICurrentProjectService>(currentProject);
            services.AddSingleton<IIssueService, IssueService>();
            services.AddSingleton<ILookupStore>(sp => new LookupStore(sp, currentProject));
            services.AddSingleton<ICommentService, CommentService>();
            services.AddSingleton<IMethodService, MethodService>();
            services.AddSingleton<ICodeListService, CodeListService>();
            services.AddSingleton<IDictionaryService, DictionaryService>();
            services.AddSingleton<IDatasetService, DatasetService>();
            services.AddSingleton<IDocumentService, DocumentService>();
            services.AddSingleton<IVariableService, VariableService>();
            using var provider = services.BuildServiceProvider();

            var store = provider.GetRequiredService<ILookupStore>();
            await store.RefreshAllAsync();

            Assert.True(store.CommentsByUniqueId.ContainsKey("COM.PAR"));
            Assert.True(store.DocumentsByUniqueId.ContainsKey("DOC.PAR"));
            Assert.True(store.MethodsByUniqueId.ContainsKey("MT.PAR"));
            Assert.True(store.CodeListsByUniqueId.TryGetValue("CL.PAR", out var loadedCodeList));
            Assert.Null(loadedCodeList!.Terms);
            Assert.True(store.DictionariesByUniqueId.ContainsKey("DICT.PAR"));
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    private sealed class ImmediateSynchronizationContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state) => d(state);
    }

    internal sealed class CountingProjectService : IProjectService
    {
        public int DtoQueryCount { get; private set; }
        public Task<List<Project>> GetAllProjectsAsync() => Task.FromResult<List<Project>>([]);
        public Task<List<ProjectDto>> GetAllProjectDtosAsync()
        {
            DtoQueryCount++;
            return Task.FromResult<List<ProjectDto>>([]);
        }
        public Task<int> DeleteProjectAsync(ProjectDto projectDto) => Task.FromResult(0);
        public Task<int> UpdateProjectAsync(ProjectDto projectDto) => Task.FromResult(0);
        public Task<bool> ProjectCodeExistsAsync(string? projectCode) => Task.FromResult(false);
        public Task<ProjectDto> InsertProjectAsync(Project project) => throw new NotSupportedException();
        public Task<ProjectDto> InsertProjectAsync(ProjectDto projectDto) => throw new NotSupportedException();
        public Task<ProjectDto> CreateProjectAsync(ProjectDto projectDto, ProjectConfigDto configDto, IReadOnlyList<PendingProjectFileUpload>? files = null) =>
            throw new NotSupportedException();
        public Task<int> SaveProjectsAsync(List<ProjectDto> projects) => Task.FromResult(0);
    }
}

[Collection(HeadlessUiCollection.Name)]
public sealed class StartupFirstFrameUiTests(TrialDesignHeadlessFixture headless)
{
    [Fact]
    public async Task ProjectView_RealizesPreloadedRowsAndPaginationOnFirstLayoutPass()
    {
        await headless.Session.Dispatch(async () =>
        {
            var stubService = new StartupOptimizationTests.CountingProjectService();
            var vm = new ProjectViewModel(stubService, null!, null!);
            var preloaded = new List<ProjectDto>
            {
                new() { Id = 1, ProjectId = 1, ProjectCode = "PRJ-001", ProtocolCode = "PROTO-001", DrugCode = "DRUG-A" },
                new() { Id = 2, ProjectId = 2, ProjectCode = "PRJ-002", ProtocolCode = "PROTO-002", DrugCode = "DRUG-B" }
            };
            var parameters = new NavigationParameters
            {
                { ProjectViewModel.StartupProjectsParameterKey, (IReadOnlyList<ProjectDto>)preloaded }
            };

            // Must populate synchronously on UI thread before Show() with zero extra dispatcher hop.
            await vm.EnsureInitialLoadAsync(parameters);
            Assert.Equal(2, vm.Projects.Count);
            Assert.Equal(0, stubService.DtoQueryCount);

            var view = new ProjectView { DataContext = vm };
            var window = new AtomWindow
            {
                Width = 1200,
                Height = 700,
                Content = view
            };
            window.Show();
            try
            {
                window.UpdateLayout();

                var grid = Assert.IsType<AtomDataGrid>(view.FindControl<AtomDataGrid>("ProjectsGrid"));
                var pagination = Assert.IsType<AtomPagination>(view.FindControl<AtomPagination>("ProjectsPagination"));

                Assert.True(grid.Bounds.Height > 100, $"Expected ProjectsGrid to have positive height on first layout pass, got {grid.Bounds.Height}.");
                Assert.Equal(2, grid.TotalItemCount);
                Assert.Equal(2, pagination.Total);
                Assert.Equal(2, grid.GetVisualDescendants().OfType<AtomDataGridRow>().Count());
            }
            finally
            {
                window.Close();
            }
        }, CancellationToken.None);
    }
}
