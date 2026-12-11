using System.Diagnostics;
using LiteDB;
using PatChes.Models;
using PatChes.Models.Enums;
using PatChes.Services;
using PatChes.Services.Interface;
using SqlSugar;

namespace PatChes.Xpt.Tests;

public sealed class SdtmDefineSpecImportTests
{
    [Fact]
    public async Task InsertDatasetsAsync_WithSharedCodeListsAndEnableAot_InsertsWithoutDuplicatesAndLinksIds()
    {
        var previousAot = StaticConfig.EnableAot;
        StaticConfig.EnableAot = true;
        var projectDbPath = Path.Combine(Path.GetTempPath(), $"patches_insert_test_{Guid.NewGuid():N}.db");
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
            projectDb.Ado.ExecuteCommand("PRAGMA journal_mode=WAL");
            projectDb.CodeFirst.InitTables<Dataset, Variable, CodeList, Term>();

            var sharedCodeList = new CodeList
            {
                ProjectId = 1,
                CdiscDataType = CdiscDataType.Sdtm,
                UniqueId = "NY",
                Name = "No Yes Response",
                Terms =
                [
                    new Term { ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm, Order = 1, Name = "Y", DecodedValue = "Yes", CodeListUniqueId = "NY" },
                    new Term { ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm, Order = 2, Name = "N", DecodedValue = "No", CodeListUniqueId = "NY" }
                ]
            };

            var datasets = new List<Dataset>
            {
                new()
                {
                    ProjectId = 1,
                    CdiscDataType = CdiscDataType.Sdtm,
                    Name = "AE",
                    Label = "Adverse Events",
                    Variables =
                    [
                        new Variable { ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm, DatasetName = "AE", VariableName = "STUDYID", Order = 1 },
                        new Variable { ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm, DatasetName = "AE", VariableName = "AESER", Order = 2, CodeList = sharedCodeList, CodeListUniqueId = "NY" }
                    ]
                },
                new()
                {
                    ProjectId = 1,
                    CdiscDataType = CdiscDataType.Sdtm,
                    Name = "SUPPAE",
                    Label = "Supplemental Qualifiers for AE",
                    Variables =
                    [
                        new Variable { ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm, DatasetName = "SUPPAE", VariableName = "QVAL", Order = 1, CodeList = sharedCodeList, CodeListUniqueId = "NY" }
                    ]
                }
            };

            var service = new DatasetService(db, null!, null!, null!);
            await projectDb.Ado.BeginTranAsync();
            var inserted = await service.InsertDatasetsAsync(datasets);
            await projectDb.Ado.CommitTranAsync();

            Assert.True(inserted);

            var savedDatasets = await projectDb.Queryable<Dataset>().OrderBy(d => d.Name).ToListAsync();
            var savedCodeLists = await projectDb.Queryable<CodeList>().ToListAsync();
            var savedTerms = await projectDb.Queryable<Term>().OrderBy(t => t.Order).ToListAsync();
            var savedVariables = await projectDb.Queryable<Variable>().OrderBy(v => v.DatasetName).OrderBy(v => v.Order).ToListAsync();

            Assert.Equal(2, savedDatasets.Count);
            Assert.Single(savedCodeLists);
            Assert.Equal(2, savedTerms.Count);
            Assert.All(savedTerms, t => Assert.Equal(savedCodeLists[0].Id, t.CodeListId));
            Assert.Equal(3, savedVariables.Count);
            Assert.All(savedVariables, v => Assert.True(v.DatasetId > 0));
            Assert.Equal(savedCodeLists[0].Id, savedVariables.Single(v => v.VariableName == "AESER").CodeListId);
            Assert.Equal(savedCodeLists[0].Id, savedVariables.Single(v => v.VariableName == "QVAL").CodeListId);
        }
        finally
        {
            StaticConfig.EnableAot = previousAot;
            if (File.Exists(projectDbPath))
                try { File.Delete(projectDbPath); } catch { }
        }
    }

    [Fact]
    public async Task LoadStandardSnapshotAndImport_UnderEnableAot_CompletesQuicklyAndPopulatesSuppMandatory()
    {
        var previousAot = StaticConfig.EnableAot;
        StaticConfig.EnableAot = true;
        var projectDbPath = Path.Combine(Path.GetTempPath(), $"patches_import_e2e_{Guid.NewGuid():N}.db");
        var settingDbPath = Path.Combine(AppContext.BaseDirectory, "Assets", "cdisc_setting.db");
        Assert.True(File.Exists(settingDbPath), $"Bundled cdisc_setting.db not found at {settingDbPath}");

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
                },
                new ConnectionConfig
                {
                    ConfigId = "setting",
                    DbType = DbType.Sqlite,
                    ConnectionString = $"DataSource={settingDbPath};Mode=ReadOnly;Default Timeout=30;Pooling=True",
                    IsAutoCloseConnection = true
                }
            ]);
            var projectDb = db.AsTenant().GetConnection("project");
            projectDb.Ado.ExecuteCommand("PRAGMA journal_mode=WAL");
            projectDb.CodeFirst.InitTables<Project, Dataset, Variable, CodeList, Term>();
            projectDb.CodeFirst.InitTables<Method, ValueLevel, Comment, Document, Dictionary>();
            projectDb.CodeFirst.InitTables<Issue, WhereClause>();

            using var liteDbStream = new MemoryStream();
            using var liteDb = new LiteDatabase(liteDbStream);
            var files = liteDb.GetCollection<ProjectFile>("project_files");

            var suppFile = new ProjectFile
            {
                Id = ObjectId.NewObjectId(),
                ProjectId = 42,
                FileType = ProjectFileType.Sdtm,
                FileName = "suppae.xpt",
                Size = 1024,
                UploadedAt = DateTime.UtcNow,
                StorageId = ObjectId.NewObjectId()
            };
            files.Insert(suppFile);

            var currentProjectService = new StubCurrentProjectService(new Project { Id = 42, ProjectCode = "P42" });
            var lookupStore = new StubLookupStore();
            var datasetService = new DatasetService(db, null!, currentProjectService, lookupStore);
            var variableService = new VariableService(db, currentProjectService);
            var codeListService = new CodeListService(db, null!, currentProjectService, lookupStore);
            var methodService = new MethodService(db, null!, currentProjectService, lookupStore, variableService);
            var xptService = new StubXptImportService(
                new SdtmXptImportResult(
                    "SUPPAE",
                    "Supplemental Qualifiers for AE",
                    2,
                    new Dictionary<string, SdtmXptVariable>(StringComparer.OrdinalIgnoreCase)
                    {
                        ["STUDYID"] = new("STUDYID", "Study Identifier", null, 1, "text", null, 10, true, []),
                        ["RDOMAIN"] = new("RDOMAIN", "Related Domain Abbreviation", null, 2, "text", null, 2, true, ["AE"]),
                        ["USUBJID"] = new("USUBJID", "Unique Subject Identifier", null, 3, "text", null, 20, true, []),
                        ["QNAM"] = new("QNAM", "Qualifier Variable Name", null, 4, "text", null, 8, true, ["AETRTEM"]),
                        ["QVAL"] = new("QVAL", "Data Value", null, 5, "text", null, 20, true, ["Y"])
                    },
                    [new SdtmXptValueLevelKey("QVAL", "QNAM EQ AETRTEM", "Treatment Emergent Flag", "AETRTEM", "text", 1, null, null)]));

            var importService = new SdtmDefineSpecImportService(
                liteDb,
                db,
                variableService,
                codeListService,
                new StubMessageService(),
                new StubNotificationService(),
                currentProjectService,
                datasetService,
                methodService,
                lookupStore,
                xptService);

            var stopwatch = Stopwatch.StartNew();
            var importedCount = await importService.ImportAsync(42, [suppFile]);
            stopwatch.Stop();

            Assert.Equal(1, importedCount);
            Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(5),
                $"AOT SDTM import took {stopwatch.Elapsed.TotalSeconds:F2}s, expected <5s.");

            var savedVariables = await projectDb.Queryable<Variable>()
                .Where(v => v.ProjectId == 42 && v.DatasetName == "SUPPAE")
                .ToListAsync();
            Assert.Equal("Yes", savedVariables.Single(v => v.VariableName == "STUDYID").Mandatory);
            Assert.Equal("Yes", savedVariables.Single(v => v.VariableName == "RDOMAIN").Mandatory);
            Assert.Equal("No", savedVariables.Single(v => v.VariableName == "USUBJID").Mandatory);
            Assert.Equal("Yes", savedVariables.Single(v => v.VariableName == "QNAM").Mandatory);
            Assert.Equal("Yes", savedVariables.Single(v => v.VariableName == "QVAL").Mandatory);
        }
        finally
        {
            StaticConfig.EnableAot = previousAot;
            if (File.Exists(projectDbPath))
                try { File.Delete(projectDbPath); } catch { }
        }
    }

    [Fact]
    public async Task ImportManyDatasetsAndVariables_UnderEnableAot_CompletesWithinBudgetAndLinksMethods()
    {
        var settingDbPath = Path.GetFullPath(
            Path.Combine(AppContext.BaseDirectory, "Assets", "cdisc_setting.db"));
        Assert.True(File.Exists(settingDbPath), $"Missing setting db at {settingDbPath}");

        var projectDbPath = Path.Combine(Path.GetTempPath(), $"patches_sdtm_bulk_{Guid.NewGuid():N}.db");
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
                },
                new ConnectionConfig
                {
                    ConfigId = "setting",
                    DbType = DbType.Sqlite,
                    ConnectionString = $"DataSource={settingDbPath};Mode=ReadOnly;Default Timeout=30;Pooling=True",
                    IsAutoCloseConnection = true
                }
            ]);
            var projectDb = db.AsTenant().GetConnection("project");
            projectDb.Ado.ExecuteCommand("PRAGMA journal_mode=WAL");
            projectDb.CodeFirst.InitTables<Project, Dataset, Variable, CodeList, Term>();
            projectDb.CodeFirst.InitTables<Method, ValueLevel, Comment, Document, Dictionary>();
            projectDb.CodeFirst.InitTables<Issue, WhereClause>();

            using var liteDbStream = new MemoryStream();
            using var liteDb = new LiteDatabase(liteDbStream);
            var files = liteDb.GetCollection<ProjectFile>("project_files");

            var projectFiles = new List<ProjectFile>();
            var resultsByFileName = new Dictionary<string, SdtmXptImportResult>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < 30; i++)
            {
                var domain = i == 0 ? "DM" : i == 1 ? "AE" : $"D{i:D2}";
                var fileName = $"{domain.ToLowerInvariant()}.xpt";
                var projectFile = new ProjectFile
                {
                    Id = ObjectId.NewObjectId(),
                    ProjectId = 99,
                    FileType = ProjectFileType.Sdtm,
                    FileName = fileName,
                    Size = 4096,
                    UploadedAt = DateTime.UtcNow,
                    StorageId = ObjectId.NewObjectId()
                };
                files.Insert(projectFile);
                projectFiles.Add(projectFile);

                var variables = new Dictionary<string, SdtmXptVariable>(StringComparer.OrdinalIgnoreCase)
                {
                    ["STUDYID"] = new("STUDYID", "Study Identifier", null, 1, "text", null, 10, true, []),
                    ["DOMAIN"] = new("DOMAIN", "Domain Abbreviation", null, 2, "text", null, 2, true, [domain]),
                    ["USUBJID"] = new("USUBJID", "Unique Subject Identifier", null, 3, "text", null, 20, true, []),
                    ["EPOCH"] = new("EPOCH", "Epoch", null, 4, "text", null, 20, true, ["SCREENING", "TREATMENT"]),
                    ["AGE"] = new("AGE", "Age", null, 5, "integer", null, 3, true, [])
                };
                for (var v = 6; v <= 25; v++)
                {
                    var varName = $"VAR{v:D2}";
                    variables[varName] = new(varName, $"Variable {v}", null, v, "text", null, 20, true, []);
                }

                var vlKeys = new List<SdtmXptValueLevelKey>();
                for (var k = 1; k <= 10; k++)
                {
                    vlKeys.Add(new SdtmXptValueLevelKey(
                        "VAR06",
                        $"VAR07 EQ VAL{k}",
                        $"Value Level {k}",
                        $"VAL{k}",
                        "text",
                        10,
                        null,
                        null));
                }

                resultsByFileName[fileName] = new SdtmXptImportResult(
                    domain,
                    $"Dataset {domain}",
                    50,
                    variables,
                    vlKeys);
            }

            var currentProjectService = new StubCurrentProjectService(new Project { Id = 99, ProjectCode = "P99" });
            var lookupStore = new StubLookupStore();
            var datasetService = new DatasetService(db, null!, currentProjectService, lookupStore);
            var variableService = new VariableService(db, currentProjectService);
            var codeListService = new CodeListService(db, null!, currentProjectService, lookupStore);
            var methodService = new MethodService(db, null!, currentProjectService, lookupStore, variableService);
            var xptService = new MapXptImportService(resultsByFileName);

            var importService = new SdtmDefineSpecImportService(
                liteDb,
                db,
                variableService,
                codeListService,
                new StubMessageService(),
                new StubNotificationService(),
                currentProjectService,
                datasetService,
                methodService,
                lookupStore,
                xptService);

            var stopwatch = Stopwatch.StartNew();
            var importedCount = await importService.ImportAsync(99, projectFiles);
            stopwatch.Stop();

            Assert.Equal(30, importedCount);
            Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(5),
                $"Bulk AOT SDTM import (30 datasets, 750 vars, 300 value levels) took {stopwatch.Elapsed.TotalSeconds:F2}s.");
            Assert.Equal(30, await projectDb.Queryable<Dataset>().CountAsync(d => d.ProjectId == 99));
            Assert.Equal(750, await projectDb.Queryable<Variable>().CountAsync(v => v.ProjectId == 99));
            Assert.Equal(300, await projectDb.Queryable<ValueLevel>().CountAsync(vl => vl.ProjectId == 99));
        }
        finally
        {
            StaticConfig.EnableAot = previousAot;
            if (File.Exists(projectDbPath))
                try { File.Delete(projectDbPath); } catch { }
        }
    }

    [Fact]
    public async Task ExcelRoundTripKeepsExplicitScopesAndRejectsImportIntoNonemptyScope()
    {
        var directory = Directory.CreateTempSubdirectory("patches-excel-test-");
        var databasePath = Path.Combine(directory.FullName, "PatChes.db");
        try
        {
            using var db = new AotSqlSugarScope([
                new ConnectionConfig
                {
                    ConfigId = "project", DbType = DbType.Sqlite, IsAutoCloseConnection = true,
                    ConnectionString = $"Data Source={databasePath};Pooling=False"
                }
            ]);
            var projectDb = db.GetConnectionScope("project");
            projectDb.CodeFirst.InitTables(typeof(ProjectConfig), typeof(Dataset), typeof(Variable), typeof(ValueLevel),
                typeof(WhereClause), typeof(CodeList), typeof(Term), typeof(PatChes.Models.Dictionary), typeof(Method),
                typeof(Comment), typeof(Document));
            var source = new Project { Id = 7, ProtocolCode = "SOURCE" };
            var destination = new Project { Id = 8, ProtocolCode = "DESTINATION" };
            projectDb.Insertable(new[]
            {
                new Dataset { ProjectId = 7, Name = "AE", Label = "Synthetic AE" },
                new Dataset { ProjectId = 7, CdiscDataType = CdiscDataType.Adam, Name = "ADAE" },
                new Dataset { ProjectId = 8, CdiscDataType = CdiscDataType.Adam, Name = "ADSL" }
            }).ExecuteCommand();
            var currentProject = new StubCurrentProjectService(destination);
            var lookups = new StubLookupStore();
            using var workbook = new MemoryStream();
            await new DefineExcelExportService(db, currentProject).ExportAsync(workbook, source, CdiscDataType.Sdtm);

            workbook.Position = 0;
            var importer = new DefineExcelImportService(db, currentProject, lookups);
            var result = await importer.ImportAsync(workbook, destination.Id, CdiscDataType.Sdtm);
            Assert.Equal(1, result.DatasetCount);
            Assert.Equal(1, lookups.RefreshAllCount);
            var imported = Assert.Single(await projectDb.Queryable<Dataset>()
                .Where(dataset => dataset.ProjectId == destination.Id && dataset.CdiscDataType == CdiscDataType.Sdtm)
                .ToListAsync());
            Assert.Equal("AE", imported.Name);
            Assert.Equal("Synthetic AE", imported.Label);

            workbook.Position = 0;
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                importer.ImportAsync(workbook, destination.Id, CdiscDataType.Sdtm));
            Assert.Equal(1, lookups.RefreshAllCount);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private sealed class StubCurrentProjectService(Project project) : ICurrentProjectService
    {
        public Project? CurrentProject { get; set; } = project;
        public CdiscDataType CdiscDataType { get; set; } = CdiscDataType.Sdtm;
        public event Action? Changed { add { } remove { } }
    }

    private sealed class StubLookupStore : ILookupStore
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
        public Task RefreshAsync(LookupKind kind) => Task.CompletedTask;
        public int RefreshAllCount { get; private set; }
        public Task RefreshAllAsync()
        {
            RefreshAllCount++;
            return Task.CompletedTask;
        }
    }

    private sealed class StubMessageService : IMessageService
    {
        public void Success(string content, Action? onClose = null) => onClose?.Invoke();
        public void Error(string content, Action? onClose = null) => onClose?.Invoke();
        public void Warning(string content, Action? onClose = null) => onClose?.Invoke();
        public void Info(string content, Action? onClose = null) => onClose?.Invoke();
        public ILoadingMessageHandle Loading(string content, Action? onClose = null, TimeSpan? expiration = null) =>
            new StubLoadingMessageHandle(onClose);
    }

    private sealed class StubLoadingMessageHandle(Action? initialOnClose) : ILoadingMessageHandle
    {
        private Action? _onClose = initialOnClose;
        private bool _closed;

        public void Success(string message, Action? onClose = null) => Close(onClose);
        public void Info(string message, Action? onClose = null) => Close(onClose);
        public void Warning(string message, Action? onClose = null) => Close(onClose);
        public void Error(string message, Action? onClose = null) => Close(onClose);

        public void Close(Action? onClose = null)
        {
            if (_closed) return;
            _closed = true;
            var callback = onClose ?? _onClose;
            _onClose = null;
            callback?.Invoke();
        }

        public void Dispose() => Close();
    }

    private sealed class StubNotificationService : INotificationService
    {
        public void Info(string content) { }
        public void Info(string title, string content) { }
        public void Success(string content) { }
        public void Success(string title, string content) { }
        public void Warning(string content) { }
        public void Warning(string title, string content) { }
        public void Error(string content) { }
        public void Error(string title, string content) { }
    }

    private sealed class StubXptImportService(SdtmXptImportResult result) : ISdtmXptImportService
    {
        public Task<SdtmXptImportResult?> ImportAsync(ProjectFile file, SdtmXptImportOptions options, IProgress<SdtmXptImportProgress>? progress = null, CancellationToken cancellationToken = default) =>
            Task.FromResult<SdtmXptImportResult?>(result);
        public Task<IReadOnlyList<string>> ReadDistinctValuesAsync(ProjectFile file, string variableName, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>([]);
        public Task<IReadOnlyDictionary<string, string?>> ReadDistinctValuesWithDecodedValuesAsync(ProjectFile file, string variableName, string decodedValueVariableName, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyDictionary<string, string?>>(new Dictionary<string, string?>());
        public Task<SdtmXptDataResult?> ReadDataAsync(ProjectFile file, CancellationToken cancellationToken = default) =>
            Task.FromResult<SdtmXptDataResult?>(null);
        public Task<IReadOnlyDictionary<string, SdtmXptValueLevelDimension>?> ReadValueLevelDimensionsAsync(ProjectFile file, IReadOnlyList<SdtmXptValueLevelDimensionRequest> requests, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyDictionary<string, SdtmXptValueLevelDimension>?>(null);
    }

    private sealed class MapXptImportService(IReadOnlyDictionary<string, SdtmXptImportResult> results) : ISdtmXptImportService
    {
        public Task<SdtmXptImportResult?> ImportAsync(ProjectFile file, SdtmXptImportOptions options, IProgress<SdtmXptImportProgress>? progress = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(results.GetValueOrDefault(file.FileName));
        public Task<IReadOnlyList<string>> ReadDistinctValuesAsync(ProjectFile file, string variableName, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>([]);
        public Task<IReadOnlyDictionary<string, string?>> ReadDistinctValuesWithDecodedValuesAsync(ProjectFile file, string variableName, string decodedValueVariableName, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyDictionary<string, string?>>(new Dictionary<string, string?>());
        public Task<SdtmXptDataResult?> ReadDataAsync(ProjectFile file, CancellationToken cancellationToken = default) =>
            Task.FromResult<SdtmXptDataResult?>(null);
        public Task<IReadOnlyDictionary<string, SdtmXptValueLevelDimension>?> ReadValueLevelDimensionsAsync(ProjectFile file, IReadOnlyList<SdtmXptValueLevelDimensionRequest> requests, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyDictionary<string, SdtmXptValueLevelDimension>?>(null);
    }
}
