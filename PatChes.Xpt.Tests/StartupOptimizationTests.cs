using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using LiteDB;
using PatChes.Models;
using PatChes.Services;
using PatChes.Services.Interface;
using SqlSugar;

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
}
