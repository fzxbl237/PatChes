using AsyncNavigation.Abstractions;
using AsyncNavigation.Core;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using PatChes.Controls.DataGrid;
using PatChes.Extensions;
using PatChes.Models;
using PatChes.Models.Dto;
using PatChes.Models.Enums;
using PatChes.Models.Settings;
using PatChes.Services;
using PatChes.Services.Interface;
using PatChes.Validations;
using PatChes.ViewModels.Defines;
using SqlSugar;
using DictionaryEntity = PatChes.Models.Dictionary;

namespace PatChes.Xpt.Tests;

[Collection(HeadlessUiCollection.Name)]
public sealed class DuplicateValidationOptimizationTests(TrialDesignHeadlessFixture headless)
{
    [Fact]
    public async Task ValidateDtoAsync_WithSelectedProperties_IntersectsRuleSetsAndSkipsUnrelatedAsyncDbRules()
    {
        var versionSpy = new CountingDictionaryVersionService();
        var dictValidator = new DictionaryValidator(versionSpy);

        var dto = new DictionaryDto
        {
            Id = 10,
            UniqueId = "DICT.1",
            Name = "MedDRA",
            DictionaryName = "MedDRA",
            Version = "26.0",
            IsReferenced = false,
            IsUniqueIdDuplicate = true
        };

        // Full validation executes Version CustomAsync + default rules + Exclude ruleset
        await dictValidator.ValidateDtoAsync(dto);
        Assert.Equal(1, versionSpy.VersionLookupCalls);
        var initialUniqueIdErrors = dto.GetErrors(nameof(DictionaryDto.UniqueId)).Cast<DataGridValidationResult>().ToList();
        Assert.Contains(initialUniqueIdErrors, e => e.Message == "Dictionary unique id is duplicate");
        Assert.Contains(initialUniqueIdErrors, e => e.Message == "Dictionary is not referenced");

        // Targeted UniqueId revalidation must keep Exclude ruleset AND skip Version CustomAsync DB lookup
        dto.IsUniqueIdDuplicate = false;
        await dictValidator.ValidateDtoAsync(dto, nameof(DictionaryDto.UniqueId));
        Assert.Equal(1, versionSpy.VersionLookupCalls);
        var updatedUniqueIdErrors = dto.GetErrors(nameof(DictionaryDto.UniqueId)).Cast<DataGridValidationResult>().ToList();
        Assert.DoesNotContain(updatedUniqueIdErrors, e => e.Message == "Dictionary unique id is duplicate");
        Assert.Contains(updatedUniqueIdErrors, e => e.Message == "Dictionary is not referenced");

        // VariableValidator with DependentRules: validating VariableName executes dependent rules without clearing Label error
        var varValidator = new VariableValidator();
        var varDto = new VariableDto
        {
            DatasetName = "DM",
            VariableName = "CUSTOMVAR",
            Label = string.Empty,
            IsDuplicate = true
        };
        var templates = new Dictionary<TemplateVariableKey, TemplateVariableDefinition>
        {
            [new TemplateVariableKey("DM", "STUDYID")] = new TemplateVariableDefinition("Study Identifier", ["Required"])
        };

        await varValidator.ValidateDtoAsync(varDto, templates);
        Assert.NotEmpty(varDto.GetErrors(nameof(VariableDto.Label)).Cast<object>());
        Assert.Contains(varDto.GetErrors(nameof(VariableDto.VariableName)).Cast<DataGridValidationResult>(),
            e => e.Message == "Variable name is duplicate");
        Assert.Contains(varDto.GetErrors(nameof(VariableDto.VariableName)).Cast<DataGridValidationResult>(),
            e => e.Message.Contains("is not defined in standard variables"));

        varDto.IsDuplicate = false;
        await varValidator.ValidateDtoAsync(varDto, templates, nameof(VariableDto.VariableName));
        Assert.DoesNotContain(varDto.GetErrors(nameof(VariableDto.VariableName)).Cast<DataGridValidationResult>(),
            e => e.Message == "Variable name is duplicate");
        Assert.Contains(varDto.GetErrors(nameof(VariableDto.VariableName)).Cast<DataGridValidationResult>(),
            e => e.Message.Contains("is not defined in standard variables"));
        // Label error was untouched because Label rules were not re-run
        Assert.NotEmpty(varDto.GetErrors(nameof(VariableDto.Label)).Cast<object>());
    }

    [Fact]
    public void DuplicateKeyTracker_SupportsO1UpdatesThreeWayTransitionsReplaceAndTupleComparers()
    {
        var tracker = new DuplicateKeyTracker<VariableDto, (string Dataset, string Name)>(
            static v => (v.DatasetName?.Trim() ?? string.Empty, v.VariableName?.Trim() ?? string.Empty),
            static v => v.IsDuplicate,
            static (v, dup) => v.IsDuplicate = dup,
            static key => key.Dataset.Length > 0 && key.Name.Length > 0,
            DuplicateKeyComparers.PairOrdinalIgnoreCase);

        var a = new VariableDto { Id = 1, DatasetName = "DM", VariableName = "USUBJID" };
        var b = new VariableDto { Id = 2, DatasetName = " dm ", VariableName = "usubjid" };
        var c = new VariableDto { Id = 3, DatasetName = "DM", VariableName = "USUBJID" };
        var d = new VariableDto { Id = 4, DatasetName = "DM", VariableName = "AGE" };

        var snap = tracker.BuildSnapshot([a, b, c, d]);
        tracker.Adopt(snap);
        Assert.True(a.IsDuplicate);
        Assert.True(b.IsDuplicate);
        Assert.True(c.IsDuplicate);
        Assert.False(d.IsDuplicate);

        // 3-way -> 2-way: renaming c to empty clears only c; a and b stay duplicate
        c.VariableName = "  ";
        var changed = tracker.Update(c);
        Assert.Same(c, Assert.Single(changed));
        Assert.False(c.IsDuplicate);
        Assert.True(a.IsDuplicate);
        Assert.True(b.IsDuplicate);

        // 2-way -> 1-way: renaming b to AGE resolves a and makes BOTH b and d duplicate
        b.VariableName = "age";
        changed = tracker.Update(b);
        Assert.Contains(a, changed);
        Assert.Contains(d, changed);
        Assert.DoesNotContain(b, changed); // b stayed duplicate (true -> true)
        Assert.False(a.IsDuplicate);
        Assert.True(b.IsDuplicate);
        Assert.True(d.IsDuplicate);

        // Replace with same key does not spuriously mark unchanged sibling d
        var bReplacement = new VariableDto { Id = 2, DatasetName = "DM", VariableName = "AGE" };
        changed = tracker.Replace(b, bReplacement);
        Assert.True(bReplacement.IsDuplicate);
        Assert.True(d.IsDuplicate);
        Assert.DoesNotContain(d, changed);

        // Remove bReplacement resolves d
        changed = tracker.Remove(bReplacement);
        Assert.Same(d, Assert.Single(changed));
        Assert.False(d.IsDuplicate);
    }

    [Fact]
    public Task SiblingDuplicateResolutionAndCreation_PersistsHasErrorsFlagsAndIssuesOnSave() =>
        headless.Session.Dispatch(async () =>
        {
            var directory = Directory.CreateTempSubdirectory("patches-dup-sibling-save-");
            try
            {
                using var db = CreateDb(directory.FullName);
                App.EnsureProjectSchema(db.GetConnection("project"));
                var project = new CurrentProjectService { CurrentProject = new Project { Id = 1 }, CdiscDataType = CdiscDataType.Sdtm };

                var mt1Id = db.Insertable(new Method
                {
                    UniqueId = "MT.1", Name = "Calc A", Type = "Computation", Description = "Desc A",
                    HasErrors = true, IsUniqueIdDuplicate = true, ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm
                }).ExecuteReturnIdentity();
                var mt2Id = db.Insertable(new Method
                {
                    UniqueId = "MT.1", Name = "Calc B", Type = "Computation", Description = "Desc B",
                    HasErrors = true, IsUniqueIdDuplicate = true, ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm
                }).ExecuteReturnIdentity();
                var mt3Id = db.Insertable(new Method
                {
                    UniqueId = "MT.3", Name = "Calc C", Type = "Computation", Description = "Desc C",
                    HasErrors = false, IsUniqueIdDuplicate = false, ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm
                }).ExecuteReturnIdentity();

                db.Insertable(new[]
                {
                    new Issue { EntityType = nameof(MethodDto), EntityId = mt1Id, ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm, PropertyName = "UniqueId", ErrorMessage = "Method id is duplicate", Severity = "Error" },
                    new Issue { EntityType = nameof(MethodDto), EntityId = mt2Id, ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm, PropertyName = "UniqueId", ErrorMessage = "Method id is duplicate", Severity = "Error" }
                }).ExecuteCommand();

                var doc1Id = db.Insertable(new Document
                {
                    UniqueId = "DOC.1", Title = "Title 1", Href = "a.pdf",
                    HasErrors = true, IsUniqueIdDuplicate = true, ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm
                }).ExecuteReturnIdentity();
                var doc2Id = db.Insertable(new Document
                {
                    UniqueId = "DOC.1", Title = "Title 2", Href = "b.pdf",
                    HasErrors = true, IsUniqueIdDuplicate = true, ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm
                }).ExecuteReturnIdentity();

                using var services = BuildServices(db, project);
                using var messages = new MessageService();
                var lookup = services.GetRequiredService<ILookupStore>();

                // --- Methods: resolve MT.1/MT.1 duplicate by renaming mt1 -> MT.3 (creating duplicate with mt3) ---
                var mtVm = new MethodsViewModel(
                    messages, null!, services.GetRequiredService<IMethodService>(), null!, null!, null!,
                    project, null!, null!, new MethodValidator(), null!, lookup);
                await mtVm.LoadMethodsAsync();
                await FlushUiAsync();

                var mt1 = Assert.Single(mtVm.Methods, m => m.Id == mt1Id);
                var mt2 = Assert.Single(mtVm.Methods, m => m.Id == mt2Id);
                var mt3 = Assert.Single(mtVm.Methods, m => m.Id == mt3Id);

                mt1.UniqueId = "MT.3";
                Dispatcher.UIThread.RunJobs();

                // Siblings are NOT marked user-edited (HasChanged == false), but ARE marked validation-dirty
                Assert.True(mt1.HasChanged);
                Assert.False(mt2.HasChanged);
                Assert.False(mt3.HasChanged);
                Assert.True(mt2.HasValidationDirty);
                Assert.True(mt3.HasValidationDirty);
                Assert.False(mt2.IsUniqueIdDuplicate);
                Assert.True(mt3.IsUniqueIdDuplicate);

                // Saving commits mt1 plus both affected siblings mt2 and mt3 atomically
                await mtVm.SaveCommand.ExecuteAsync(null);
                Assert.False(mtVm.HasChanges);
                Assert.False(mt2.HasValidationDirty);
                Assert.False(mt3.HasValidationDirty);

                var dbMt2 = db.Queryable<Method>().InSingle(mt2Id);
                var dbMt3 = db.Queryable<Method>().InSingle(mt3Id);
                Assert.False(dbMt2.IsUniqueIdDuplicate);
                Assert.True(dbMt3.IsUniqueIdDuplicate);
                Assert.True(dbMt3.HasErrors);

                var mt2Issues = db.Queryable<Issue>().Where(i => i.EntityType == nameof(MethodDto) && i.EntityId == mt2Id).ToList();
                var mt3Issues = db.Queryable<Issue>().Where(i => i.EntityType == nameof(MethodDto) && i.EntityId == mt3Id).ToList();
                Assert.DoesNotContain(mt2Issues, i => i.ErrorMessage == "Method id is duplicate");
                Assert.Contains(mt3Issues, i => i.ErrorMessage == "Method id is duplicate");

                // --- Documents: resolving duplicate persists sibling's IsUniqueIdDuplicate=false and HasErrors=false ---
                var docVm = new DocumentsViewModel(
                    messages, null!, services.GetRequiredService<IDocumentService>(), null!, null!, null!,
                    project, new DocumentValidator(), null!);
                await docVm.LoadDocumentsAsync();
                await FlushUiAsync();

                var doc1 = Assert.Single(docVm.Documents, d => d.Id == doc1Id);
                var doc2 = Assert.Single(docVm.Documents, d => d.Id == doc2Id);
                doc1.UniqueId = "DOC.UNIQUE";
                Dispatcher.UIThread.RunJobs();
                Assert.False(doc2.HasChanged);
                Assert.True(doc2.HasValidationDirty);

                await docVm.SaveCommand.ExecuteAsync(null);
                var dbDoc2 = db.Queryable<Document>().InSingle(doc2Id);
                Assert.False(doc2.IsUniqueIdDuplicate);
                Assert.False(doc2.HasErrors);
                Assert.False(dbDoc2.HasErrors);

                return true;
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }, CancellationToken.None);

    [Fact]
    public Task DeleteDuplicateRow_PersistsCleanSiblingImmediatelyWithoutCommittingEditedSibling() =>
        headless.Session.Dispatch(async () =>
        {
            var directory = Directory.CreateTempSubdirectory("patches-dup-sibling-delete-");
            try
            {
                using var db = CreateDb(directory.FullName);
                App.EnsureProjectSchema(db.GetConnection("project"));
                var project = new CurrentProjectService { CurrentProject = new Project { Id = 1 }, CdiscDataType = CdiscDataType.Sdtm };

                var aId = db.Insertable(new Method { UniqueId = "MT.1", Name = "A", Type = "Computation", Description = "Desc A", HasErrors = true, IsUniqueIdDuplicate = true, ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm }).ExecuteReturnIdentity();
                var bId = db.Insertable(new Method { UniqueId = "MT.1", Name = "B", Type = "Computation", Description = "Desc B", HasErrors = true, IsUniqueIdDuplicate = true, ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm }).ExecuteReturnIdentity();
                var cId = db.Insertable(new Method { UniqueId = "MT.2", Name = "C", Type = "Computation", Description = "Desc C", HasErrors = true, IsUniqueIdDuplicate = true, ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm }).ExecuteReturnIdentity();
                var dId = db.Insertable(new Method { UniqueId = "MT.2", Name = "D", Type = "Computation", Description = "Original D", HasErrors = true, IsUniqueIdDuplicate = true, ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm }).ExecuteReturnIdentity();

                db.Insertable(new[]
                {
                    new Issue { EntityType = nameof(MethodDto), EntityId = bId, ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm, PropertyName = "UniqueId", ErrorMessage = "Method id is duplicate", Severity = "Error" },
                    new Issue { EntityType = nameof(MethodDto), EntityId = dId, ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm, PropertyName = "UniqueId", ErrorMessage = "Method id is duplicate", Severity = "Error" }
                }).ExecuteCommand();

                using var services = BuildServices(db, project);
                using var messages = new MessageService();
                var lookup = services.GetRequiredService<ILookupStore>();
                var confirmOkHost = new ConfirmOkDialogHostService();
                var notices = new StubNotificationService();

                var mtVm = new MethodsViewModel(
                    messages, notices, services.GetRequiredService<IMethodService>(), null!, null!, null!,
                    project, confirmOkHost, null!, new MethodValidator(), null!, lookup);
                await mtVm.LoadMethodsAsync();
                await FlushUiAsync();

                var rowA = Assert.Single(mtVm.Methods, m => m.Id == aId);
                var rowB = Assert.Single(mtVm.Methods, m => m.Id == bId);
                var rowC = Assert.Single(mtVm.Methods, m => m.Id == cId);
                var rowD = Assert.Single(mtVm.Methods, m => m.Id == dId);

                // Make an unsaved edit on rowD before deleting rowA and rowC
                rowD.Description = "Unsaved D Edit";
                Dispatcher.UIThread.RunJobs();

                await mtVm.DeleteSelectedCommand.ExecuteAsync(new object[] { rowA, rowC });

                // Clean sibling rowB was persisted immediately without user clicking Save
                var dbB = db.Queryable<Method>().InSingle(bId);
                Assert.False(dbB.IsUniqueIdDuplicate);
                Assert.DoesNotContain(
                    db.Queryable<Issue>().Where(i => i.EntityType == nameof(MethodDto) && i.EntityId == bId).ToList(),
                    i => i.ErrorMessage == "Method id is duplicate");

                // Dirty sibling rowD was NOT prematurely committed to DB; its unsaved Description remains pending
                var dbDBeforeSave = db.Queryable<Method>().InSingle(dId);
                Assert.Equal("Original D", dbDBeforeSave.Description);
                Assert.True(rowD.HasChanged);
                Assert.True(mtVm.HasChanges);

                // Saving now commits both rowD's edited Description and its resolved duplicate flag
                await mtVm.SaveCommand.ExecuteAsync(null);
                var dbDAfterSave = db.Queryable<Method>().InSingle(dId);
                Assert.Equal("Unsaved D Edit", dbDAfterSave.Description);
                Assert.False(dbDAfterSave.IsUniqueIdDuplicate);
                Assert.DoesNotContain(
                    db.Queryable<Issue>().Where(i => i.EntityType == nameof(MethodDto) && i.EntityId == dId).ToList(),
                    i => i.ErrorMessage == "Method id is duplicate");

                return true;
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }, CancellationToken.None);

    [Fact]
    public Task Dictionaries_EditingUniqueId_SkipsVersionDbQueriesAndUpdatesUiSafely() =>
        headless.Session.Dispatch(async () =>
        {
            var directory = Directory.CreateTempSubdirectory("patches-dup-dict-scoped-");
            try
            {
                using var db = CreateDb(directory.FullName);
                App.EnsureProjectSchema(db.GetConnection("project"));
                var project = new CurrentProjectService { CurrentProject = new Project { Id = 1 }, CdiscDataType = CdiscDataType.Sdtm };

                db.Insertable(new[]
                {
                    new DictionaryEntity { UniqueId = "DICT.1", Name = "MedDRA", DataType = "text", DictionaryName = "MedDRA", Version = "26.0", ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm },
                    new DictionaryEntity { UniqueId = "DICT.2", Name = "WHODrug", DataType = "text", DictionaryName = "WHODrug", Version = "2024", ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm }
                }).ExecuteCommand();

                using var services = BuildServices(db, project);
                using var messages = new MessageService();
                var spyDictService = new SpyDictionaryService(services.GetRequiredService<IDictionaryService>());
                var vm = new DictionariesViewModel(
                    spyDictService, messages, null!, null!, null!,
                    project, new DictionaryValidator(spyDictService), null!);

                await vm.LoadDictionariesAsync();
                await FlushUiAsync();
                var callsAfterLoad = spyDictService.VersionLookupCalls;

                var d1 = Assert.Single(vm.Dictionaries, d => d.UniqueId == "DICT.1");
                var d2 = Assert.Single(vm.Dictionaries, d => d.UniqueId == "DICT.2");

                // Renaming UniqueId to collide with DICT.2 must NOT query dictionary version table for either row
                d1.UniqueId = "DICT.2";
                await Task.Delay(50);
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(callsAfterLoad, spyDictService.VersionLookupCalls);
                Assert.True(d1.IsUniqueIdDuplicate);
                Assert.True(d2.IsUniqueIdDuplicate);
                Assert.Contains(d2.GetErrors(nameof(DictionaryDto.UniqueId)).Cast<DataGridValidationResult>(),
                    r => r.Message == "Dictionary unique id is duplicate");

                return true;
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }, CancellationToken.None);

    private static async Task FlushUiAsync()
    {
        await Task.Delay(320);
        Dispatcher.UIThread.RunJobs();
    }

    private static SqlSugarScope CreateDb(string directory)
    {
        var settingDbPath = Path.Combine(AppContext.BaseDirectory, "Assets", "cdisc_setting.db");
        return new SqlSugarScope([
            new ConnectionConfig
            {
                ConfigId = "project",
                DbType = DbType.Sqlite,
                ConnectionString = $"Data Source={Path.Combine(directory, "project.db")};Pooling=False",
                IsAutoCloseConnection = true
            },
            new ConnectionConfig
            {
                ConfigId = "setting",
                DbType = DbType.Sqlite,
                ConnectionString = $"Data Source={settingDbPath};Mode=ReadOnly;Pooling=False",
                IsAutoCloseConnection = true
            }
        ]);
    }

    private static ServiceProvider BuildServices(SqlSugarScope db, ICurrentProjectService project)
    {
        var services = new ServiceCollection();
        services.AddSingleton<ISqlSugarClient>(db);
        services.AddSingleton(db);
        services.AddSingleton(project);
        services.AddSingleton<IIssueService>(_ => new IssueService(db));
        services.AddSingleton<ILookupStore>(sp => new LookupStore(sp, project));
        services.AddSingleton<IVariableService>(_ => new VariableService(db, project));
        services.AddSingleton<IDictionaryService>(sp => new DictionaryService(db, project, sp.GetRequiredService<IIssueService>(), sp.GetRequiredService<ILookupStore>()));
        services.AddSingleton<IDocumentService>(sp => new DocumentService(db, project, sp.GetRequiredService<ILookupStore>()));
        services.AddSingleton<IMethodService>(sp => new MethodService(db, sp.GetRequiredService<IIssueService>(), project, sp.GetRequiredService<ILookupStore>(), sp.GetRequiredService<IVariableService>()));
        return services.BuildServiceProvider();
    }

    private sealed class CountingDictionaryVersionService : IDictionaryService
    {
        public int VersionLookupCalls { get; private set; }

        public Task<List<string?>> GetDictionaryVersionsByDictionaryNameAsync(string dictionaryName)
        {
            VersionLookupCalls++;
            return Task.FromResult<List<string?>>(["26.0"]);
        }

        public Task<List<DictionaryEntity>> GetAllDictionariesAsync() => throw new NotSupportedException();
        public Task<List<DictionaryEntity>> GetAllDictionariesWithoutErrorAsync() => throw new NotSupportedException();
        public Task<List<DictionaryDto>> GetAllDictionaryDtosAsync() => throw new NotSupportedException();
        public Task<List<DictionaryDto>> GetAllDictionaryDtosWithoutErrorAsync() => throw new NotSupportedException();
        public Task<Dictionary<string, DictionaryDto>> GetAllDictionaryDtosWithoutErrorDictionaryAsync() => throw new NotSupportedException();
        public Task<List<string>> GetAllDictionaryNamesAsync() => throw new NotSupportedException();
        public Task<bool> DictionaryExistsAsync(string dictionaryUniqueId) => throw new NotSupportedException();
        public Task<DictionaryEntity?> GetDictionaryByIdAsync(int id) => throw new NotSupportedException();
        public Task<DictionaryEntity> InsertDictionaryAsync(DictionaryDto dictionary) => throw new NotSupportedException();
        public Task<DictionaryEntity> UpdateDictionaryAsync(DictionaryDto dictionary) => throw new NotSupportedException();
        public Task<Dictionary<string, string>> ConfirmDictionaryReferenceAsync(DictionaryDto dictionary) => throw new NotSupportedException();
        public Task<HashSet<int>> GetReferencedDictionaryIdsAsync() => throw new NotSupportedException();
        public Task<int> DeleteDictionaryAsync(DictionaryDto dictionary, bool clearReferences = false) => throw new NotSupportedException();
        public Task<int> DeleteDictionariesAsync(IReadOnlyList<DictionaryDto> dictionaries) => throw new NotSupportedException();
        public Task<int> SaveDictionariesAsync(List<DictionaryDto> dictionaries) => throw new NotSupportedException();
    }

    private sealed class SpyDictionaryService(IDictionaryService inner) : IDictionaryService
    {
        public int VersionLookupCalls { get; private set; }

        public Task<List<string?>> GetDictionaryVersionsByDictionaryNameAsync(string dictionaryName)
        {
            VersionLookupCalls++;
            return inner.GetDictionaryVersionsByDictionaryNameAsync(dictionaryName);
        }

        public Task<List<DictionaryEntity>> GetAllDictionariesAsync() => inner.GetAllDictionariesAsync();
        public Task<List<DictionaryEntity>> GetAllDictionariesWithoutErrorAsync() => inner.GetAllDictionariesWithoutErrorAsync();
        public Task<List<DictionaryDto>> GetAllDictionaryDtosAsync() => inner.GetAllDictionaryDtosAsync();
        public Task<List<DictionaryDto>> GetAllDictionaryDtosWithoutErrorAsync() => inner.GetAllDictionaryDtosWithoutErrorAsync();
        public Task<Dictionary<string, DictionaryDto>> GetAllDictionaryDtosWithoutErrorDictionaryAsync() => inner.GetAllDictionaryDtosWithoutErrorDictionaryAsync();
        public Task<List<string>> GetAllDictionaryNamesAsync() => inner.GetAllDictionaryNamesAsync();
        public Task<bool> DictionaryExistsAsync(string dictionaryUniqueId) => inner.DictionaryExistsAsync(dictionaryUniqueId);
        public Task<DictionaryEntity?> GetDictionaryByIdAsync(int id) => inner.GetDictionaryByIdAsync(id);
        public Task<DictionaryEntity> InsertDictionaryAsync(DictionaryDto dictionary) => inner.InsertDictionaryAsync(dictionary);
        public Task<DictionaryEntity> UpdateDictionaryAsync(DictionaryDto dictionary) => inner.UpdateDictionaryAsync(dictionary);
        public Task<Dictionary<string, string>> ConfirmDictionaryReferenceAsync(DictionaryDto dictionary) => inner.ConfirmDictionaryReferenceAsync(dictionary);
        public Task<HashSet<int>> GetReferencedDictionaryIdsAsync() => inner.GetReferencedDictionaryIdsAsync();
        public Task<int> DeleteDictionaryAsync(DictionaryDto dictionary, bool clearReferences = false) => inner.DeleteDictionaryAsync(dictionary, clearReferences);
        public Task<int> DeleteDictionariesAsync(IReadOnlyList<DictionaryDto> dictionaries) => inner.DeleteDictionariesAsync(dictionaries);
        public Task<int> SaveDictionariesAsync(List<DictionaryDto> dictionaries) => inner.SaveDictionariesAsync(dictionaries);
    }

    private sealed class ConfirmOkDialogHostService : IDialogHostService
    {
        public Task<IDialogResult> ShowDialogAsync(string name, IDialogParameters? parameters, string dialogHostName = "Root") =>
            Task.FromResult<IDialogResult>(new DialogResult(DialogButtonResult.OK));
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
}
