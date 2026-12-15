using AsyncNavigation.Abstractions;
using AsyncNavigation.Core;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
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
public sealed class DefineInPlaceSaveTests(TrialDesignHeadlessFixture headless)
{
    [Fact]
    public Task AllDefinePages_SaveInPlace_PreservesDtoInstancesWithoutReloadingDatabase() =>
        headless.Session.Dispatch(async () =>
        {
            var directory = Directory.CreateTempSubdirectory("patches-inplace-save-all-");
            try
            {
                using var db = CreateDb(directory.FullName);
                App.EnsureProjectSchema(db.GetConnection("project"));
                var project = new CurrentProjectService { CurrentProject = new Project { Id = 1 }, CdiscDataType = CdiscDataType.Sdtm };

                var dmId = db.Insertable(new Dataset
                {
                    Name = "DM", Label = "Demographics", Class = "SPECIAL PURPOSE", Structure = "One record per subject",
                    KeyVariables = "STUDYID, USUBJID", Repeating = "No", ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm
                }).ExecuteReturnIdentity();
                var varId = db.Insertable(new Variable
                {
                    Order = 1, DatasetId = dmId, DatasetName = "DM", VariableName = "STUDYID", Label = "Study Identifier",
                    DataType = "text", Length = 20, Origin = "Collected", ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm
                }).ExecuteReturnIdentity();
                db.Insertable(new ValueLevel
                {
                    Order = 1, DatasetId = dmId, Dataset = "DM", VariableId = varId, Variable = "STUDYID",
                    WhereClause = "DM.ARMCD EQ 'A'", Label = "Original VL", Type = "text", ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm
                }).ExecuteCommand();
                var clId = db.Insertable(new CodeList
                {
                    UniqueId = "CL.SEX", Name = "Sex", Type = "text", ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm
                }).ExecuteReturnIdentity();
                db.Insertable(new Term
                {
                    Order = 1, CodeListId = clId, CodeListUniqueId = "CL.SEX", Name = "M", DecodedValue = "Male",
                    ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm
                }).ExecuteCommand();
                db.Insertable(new Method
                {
                    UniqueId = "MT.1", Name = "Calc 1", Type = "Computation", Description = "Original Method",
                    ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm
                }).ExecuteCommand();
                db.Insertable(new Comment
                {
                    UniqueId = "COM.1", Description = "Original Comment", ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm
                }).ExecuteCommand();
                db.Insertable(new DictionaryEntity
                {
                    UniqueId = "DICT.1", Name = "MedDRA", DataType = "text", DictionaryName = "MedDRA", Version = "26.0",
                    ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm
                }).ExecuteCommand();
                db.Insertable(new Document
                {
                    UniqueId = "DOC.1", Title = "Original Doc", Href = "acrf.pdf", ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm
                }).ExecuteCommand();

                using var services = BuildServices(db, project);
                using var messages = new MessageService();
                var lookup = services.GetRequiredService<ILookupStore>();
                var configs = new ProjectConfigService(db);

                // 1. Datasets
                var datasetsVm = new DatasetsViewModel(
                    messages, null!, services.GetRequiredService<IDatasetService>(), null!, null!, null!, null!, project,
                    null!, null!, new DatasetValidator(db), lookup, null!, null!, null!, configs);
                await datasetsVm.LoadDatasetsAsync();
                await FlushUiAsync();
                var dsRow = Assert.Single(datasetsVm.Datasets);
                dsRow.DeveloperNotes = "Updated DS note";
                Assert.True(datasetsVm.HasChanges);
                await datasetsVm.SaveCommand.ExecuteAsync(null);
                Assert.False(datasetsVm.HasChanges);
                Assert.False(dsRow.HasChanged);
                Assert.Same(dsRow, Assert.Single(datasetsVm.Datasets));
                Assert.Equal("Updated DS note", db.Queryable<Dataset>().InSingle(dsRow.Id).DeveloperNotes);

                // 2. Variables (also verify GetAllVariableDtosAsync is NOT called a second time)
                var variableSpy = new SpyVariableService(services.GetRequiredService<IVariableService>());
                var variablesVm = new VariablesViewModel(
                    variableSpy, null!, null!, null!, null!,
                    services.GetRequiredService<ICodeListService>(), services.GetRequiredService<IDictionaryService>(),
                    messages, null!, null!, null!, project, new VariableValidator(), lookup, null!, null!, configs);
                await variablesVm.LoadVariablesAsync();
                await FlushUiAsync();
                Assert.Equal(1, variableSpy.GetAllCallCount);
                var varRow = Assert.Single(variablesVm.Variables);
                varRow.DeveloperNotes = "Updated VAR note";
                await variablesVm.SaveCommand.ExecuteAsync(null);
                Assert.Equal(1, variableSpy.GetAllCallCount);
                Assert.False(variablesVm.HasChanges);
                Assert.False(varRow.HasChanged);
                Assert.Same(varRow, Assert.Single(variablesVm.Variables));
                Assert.Equal("Updated VAR note", db.Queryable<Variable>().InSingle(varRow.Id).DeveloperNotes);

                // 3. ValueLevels
                var valueLevelsVm = new ValueLevelsViewModel(
                    messages, null!, null!, services.GetRequiredService<IValueLevelService>(),
                    services.GetRequiredService<IDatasetService>(), services.GetRequiredService<IVariableService>(),
                    services.GetRequiredService<IDocumentService>(), services.GetRequiredService<ICommentService>(),
                    null!, services.GetRequiredService<ICodeListService>(), services.GetRequiredService<IDictionaryService>(),
                    services.GetRequiredService<IMethodService>(), null!, null!, project, null!,
                    new ValueLevelValidator(), lookup);
                await valueLevelsVm.LoadValueLevelsAsync();
                await FlushUiAsync();
                var vlRow = Assert.Single(valueLevelsVm.ValueLevels);
                vlRow.Label = "Updated VL";
                await valueLevelsVm.SaveCommand.ExecuteAsync(null);
                Assert.False(valueLevelsVm.HasChanges);
                Assert.False(vlRow.HasChanged);
                Assert.Same(vlRow, Assert.Single(valueLevelsVm.ValueLevels));
                Assert.Equal("Updated VL", db.Queryable<ValueLevel>().InSingle(vlRow.Id).Label);

                // 4. CodeLists
                var codeListsVm = new CodeListsViewModel(
                    services.GetRequiredService<ICodeListService>(), services.GetRequiredService<ICommentService>(),
                    null!, null!, null!, messages, null!, project, null!, null!, new CodeListValidator(), lookup);
                await codeListsVm.LoadCodeListsAsync();
                await FlushUiAsync();
                var clRow = Assert.Single(codeListsVm.CodeLists);
                clRow.DeveloperNotes = "Updated CL note";
                await codeListsVm.SaveCommand.ExecuteAsync(null);
                Assert.False(codeListsVm.HasChanges);
                Assert.False(clRow.HasChanged);
                Assert.Same(clRow, Assert.Single(codeListsVm.CodeLists));
                Assert.Equal("Updated CL note", db.Queryable<CodeList>().InSingle(clRow.Id).DeveloperNotes);

                // 5. Terms
                var termsVm = new TermsViewModel(
                    services.GetRequiredService<ITermService>(), db, services.GetRequiredService<ICodeListService>(),
                    null!, null!, null!, messages, null!, project, new TermValidator(), lookup);
                await termsVm.LoadTermsAsync();
                await FlushUiAsync();
                var termRow = Assert.Single(termsVm.Terms);
                termRow.DecodedValue = "Male Subject";
                await termsVm.SaveCommand.ExecuteAsync(null);
                Assert.False(termsVm.HasChanges);
                Assert.False(termRow.HasChanged);
                Assert.Same(termRow, Assert.Single(termsVm.Terms));
                Assert.Equal("Male Subject", db.Queryable<Term>().InSingle(termRow.Id).DecodedValue);

                // 6. Methods
                var methodsVm = new MethodsViewModel(
                    messages, null!, services.GetRequiredService<IMethodService>(), null!, null!, null!,
                    project, null!, null!, new MethodValidator(), null!, lookup);
                await methodsVm.LoadMethodsAsync();
                await FlushUiAsync();
                var methodRow = Assert.Single(methodsVm.Methods);
                methodRow.Description = "Updated Method";
                await methodsVm.SaveCommand.ExecuteAsync(null);
                Assert.False(methodsVm.HasChanges);
                Assert.False(methodRow.HasChanged);
                Assert.Same(methodRow, Assert.Single(methodsVm.Methods));
                Assert.Equal("Updated Method", db.Queryable<Method>().InSingle(methodRow.Id).Description);

                // 7. Comments
                var commentsVm = new CommentsViewModel(
                    messages, null!, services.GetRequiredService<ICommentService>(), null!, null!, null!, null!, null!, null!,
                    project, new CommentValidator(project), null!, lookup);
                await commentsVm.LoadCommentsAsync();
                await FlushUiAsync();
                var commentRow = Assert.Single(commentsVm.Comments);
                commentRow.Description = "Updated Comment";
                await commentsVm.SaveCommand.ExecuteAsync(null);
                Assert.False(commentsVm.HasChanges);
                Assert.False(commentRow.HasChanged);
                Assert.Same(commentRow, Assert.Single(commentsVm.Comments));
                Assert.Equal("Updated Comment", db.Queryable<Comment>().InSingle(commentRow.Id).Description);

                // 8. Dictionaries
                var dictionariesVm = new DictionariesViewModel(
                    services.GetRequiredService<IDictionaryService>(), messages, null!, null!, null!,
                    project, new DictionaryValidator(services.GetRequiredService<IDictionaryService>()), null!);
                await dictionariesVm.LoadDictionariesAsync();
                await FlushUiAsync();
                var dictRow = Assert.Single(dictionariesVm.Dictionaries);
                dictRow.Version = "27.0";
                await dictionariesVm.SaveCommand.ExecuteAsync(null);
                Assert.False(dictionariesVm.HasChanges);
                Assert.False(dictRow.HasChanged);
                Assert.Same(dictRow, Assert.Single(dictionariesVm.Dictionaries));
                Assert.Equal("27.0", db.Queryable<DictionaryEntity>().InSingle(dictRow.Id).Version);

                // 9. Documents
                var documentsVm = new DocumentsViewModel(
                    messages, null!, services.GetRequiredService<IDocumentService>(), null!, null!, null!,
                    project, new DocumentValidator(), null!);
                await documentsVm.LoadDocumentsAsync();
                await FlushUiAsync();
                var docRow = Assert.Single(documentsVm.Documents);
                docRow.Title = "Updated Doc";
                await documentsVm.SaveCommand.ExecuteAsync(null);
                Assert.False(documentsVm.HasChanges);
                Assert.False(docRow.HasChanged);
                Assert.Same(docRow, Assert.Single(documentsVm.Documents));
                Assert.Equal("Updated Doc", db.Queryable<Document>().InSingle(docRow.Id).Title);

                return true;
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }, CancellationToken.None);

    [Fact]
    public Task FilteredOutDirtyRows_AreStillSavedAndClearedInPlace() =>
        headless.Session.Dispatch(async () =>
        {
            var directory = Directory.CreateTempSubdirectory("patches-inplace-save-filtered-");
            try
            {
                using var db = CreateDb(directory.FullName);
                App.EnsureProjectSchema(db.GetConnection("project"));
                var project = new CurrentProjectService { CurrentProject = new Project { Id = 1 }, CdiscDataType = CdiscDataType.Sdtm };

                var dmId = db.Insertable(new Dataset { Name = "DM", Label = "Demographics", ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm }).ExecuteReturnIdentity();
                var varId = db.Insertable(new Variable { DatasetId = dmId, DatasetName = "DM", VariableName = "TESTCD", ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm }).ExecuteReturnIdentity();
                var vlAId = db.Insertable(new ValueLevel { Order = 1, DatasetId = dmId, Dataset = "DM", VariableId = varId, Variable = "TESTCD", WhereClause = "ALPHA", Label = "Alpha", ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm }).ExecuteReturnIdentity();
                var vlBId = db.Insertable(new ValueLevel { Order = 2, DatasetId = dmId, Dataset = "DM", VariableId = varId, Variable = "TESTCD", WhereClause = "BETA", Label = "Beta", ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm }).ExecuteReturnIdentity();

                var clAId = db.Insertable(new CodeList { UniqueId = "CL.ALPHA", Name = "Alpha", Type = "text", ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm }).ExecuteReturnIdentity();
                var clBId = db.Insertable(new CodeList { UniqueId = "CL.BETA", Name = "Beta", Type = "text", ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm }).ExecuteReturnIdentity();

                var termAId = db.Insertable(new Term { Order = 1, CodeListId = clAId, CodeListUniqueId = "CL.ALPHA", Name = "ALPHA_TERM", DecodedValue = "Old A", ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm }).ExecuteReturnIdentity();
                var termBId = db.Insertable(new Term { Order = 2, CodeListId = clBId, CodeListUniqueId = "CL.BETA", Name = "BETA_TERM", DecodedValue = "Old B", ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm }).ExecuteReturnIdentity();

                var mtAId = db.Insertable(new Method { UniqueId = "MT.ALPHA", Name = "Alpha", Type = "Computation", Description = "Old A", ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm }).ExecuteReturnIdentity();
                var mtBId = db.Insertable(new Method { UniqueId = "MT.BETA", Name = "Beta", Type = "Computation", Description = "Old B", ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm }).ExecuteReturnIdentity();

                using var services = BuildServices(db, project);
                using var messages = new MessageService();
                var lookup = services.GetRequiredService<ILookupStore>();

                // ValueLevels: edit Alpha, filter to BETA, edit Beta, save -> both persisted
                var vlVm = new ValueLevelsViewModel(
                    messages, null!, null!, services.GetRequiredService<IValueLevelService>(),
                    services.GetRequiredService<IDatasetService>(), services.GetRequiredService<IVariableService>(),
                    services.GetRequiredService<IDocumentService>(), services.GetRequiredService<ICommentService>(),
                    null!, services.GetRequiredService<ICodeListService>(), services.GetRequiredService<IDictionaryService>(),
                    services.GetRequiredService<IMethodService>(), null!, null!, project, null!,
                    new ValueLevelValidator(), lookup);
                await vlVm.LoadValueLevelsAsync();
                await FlushUiAsync();
                var vlAlpha = Assert.Single(vlVm.ValueLevels, x => x.Id == vlAId);
                var vlBeta = Assert.Single(vlVm.ValueLevels, x => x.Id == vlBId);
                vlAlpha.Label = "Alpha Saved While Hidden";
                vlVm.SearchText = "BETA";
                await Task.Delay(320);
                Dispatcher.UIThread.RunJobs();
                Assert.Single(vlVm.ValueLevels);
                vlBeta.Label = "Beta Saved Visible";
                await vlVm.SaveCommand.ExecuteAsync(null);
                Assert.False(vlVm.HasChanges);
                Assert.False(vlAlpha.HasChanged);
                Assert.False(vlBeta.HasChanged);
                Assert.Equal("Alpha Saved While Hidden", db.Queryable<ValueLevel>().InSingle(vlAId).Label);
                Assert.Equal("Beta Saved Visible", db.Queryable<ValueLevel>().InSingle(vlBId).Label);

                // CodeLists: edit Alpha, filter to BETA, edit Beta, save -> both persisted
                var clVm = new CodeListsViewModel(
                    services.GetRequiredService<ICodeListService>(), services.GetRequiredService<ICommentService>(),
                    null!, null!, null!, messages, null!, project, null!, null!, new CodeListValidator(), lookup);
                await clVm.LoadCodeListsAsync();
                await FlushUiAsync();
                var clAlpha = Assert.Single(clVm.CodeLists, x => x.Id == clAId);
                var clBeta = Assert.Single(clVm.CodeLists, x => x.Id == clBId);
                clAlpha.DeveloperNotes = "Hidden CL Note";
                clVm.SearchText = "BETA";
                await Task.Delay(320);
                Dispatcher.UIThread.RunJobs();
                Assert.Single(clVm.CodeLists);
                clBeta.DeveloperNotes = "Visible CL Note";
                await clVm.SaveCommand.ExecuteAsync(null);
                Assert.False(clVm.HasChanges);
                Assert.False(clAlpha.HasChanged);
                Assert.False(clBeta.HasChanged);
                Assert.Equal("Hidden CL Note", db.Queryable<CodeList>().InSingle(clAId).DeveloperNotes);
                Assert.Equal("Visible CL Note", db.Queryable<CodeList>().InSingle(clBId).DeveloperNotes);

                // Terms: edit Alpha, filter to BETA, edit Beta, save -> both persisted
                var termVm = new TermsViewModel(
                    services.GetRequiredService<ITermService>(), db, services.GetRequiredService<ICodeListService>(),
                    null!, null!, null!, messages, null!, project, new TermValidator(), lookup);
                await termVm.LoadTermsAsync();
                await FlushUiAsync();
                var termAlpha = Assert.Single(termVm.Terms, x => x.Id == termAId);
                var termBeta = Assert.Single(termVm.Terms, x => x.Id == termBId);
                termAlpha.DecodedValue = "Hidden Term Decode";
                termVm.SearchText = "BETA";
                await Task.Delay(320);
                Dispatcher.UIThread.RunJobs();
                Assert.Single(termVm.Terms);
                termBeta.DecodedValue = "Visible Term Decode";
                await termVm.SaveCommand.ExecuteAsync(null);
                Assert.False(termVm.HasChanges);
                Assert.False(termAlpha.HasChanged);
                Assert.False(termBeta.HasChanged);
                Assert.Equal("Hidden Term Decode", db.Queryable<Term>().InSingle(termAId).DecodedValue);
                Assert.Equal("Visible Term Decode", db.Queryable<Term>().InSingle(termBId).DecodedValue);

                // Methods: edit Alpha, filter to BETA, edit Beta, save -> both persisted
                var mtVm = new MethodsViewModel(
                    messages, null!, services.GetRequiredService<IMethodService>(), null!, null!, null!,
                    project, null!, null!, new MethodValidator(), null!, lookup);
                await mtVm.LoadMethodsAsync();
                await FlushUiAsync();
                var mtAlpha = Assert.Single(mtVm.Methods, x => x.Id == mtAId);
                var mtBeta = Assert.Single(mtVm.Methods, x => x.Id == mtBId);
                mtAlpha.Description = "Hidden Method Desc";
                mtVm.SearchText = "BETA";
                await Task.Delay(320);
                Dispatcher.UIThread.RunJobs();
                Assert.Single(mtVm.Methods);
                mtBeta.Description = "Visible Method Desc";
                await mtVm.SaveCommand.ExecuteAsync(null);
                Assert.False(mtVm.HasChanges);
                Assert.False(mtAlpha.HasChanged);
                Assert.False(mtBeta.HasChanged);
                Assert.Equal("Hidden Method Desc", db.Queryable<Method>().InSingle(mtAId).Description);
                Assert.Equal("Visible Method Desc", db.Queryable<Method>().InSingle(mtBId).Description);

                return true;
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }, CancellationToken.None);

    [Fact]
    public Task ValueLevels_AddNewRowAndSaveTwice_AssignsIdInPlaceAndUpdatesWithoutDuplicateInsert() =>
        headless.Session.Dispatch(async () =>
        {
            var directory = Directory.CreateTempSubdirectory("patches-inplace-save-vl-new-");
            try
            {
                using var db = CreateDb(directory.FullName);
                App.EnsureProjectSchema(db.GetConnection("project"));
                var project = new CurrentProjectService { CurrentProject = new Project { Id = 1 }, CdiscDataType = CdiscDataType.Sdtm };

                using var services = BuildServices(db, project);
                using var messages = new MessageService();
                var lookup = services.GetRequiredService<ILookupStore>();

                var vlVm = new ValueLevelsViewModel(
                    messages, null!, null!, services.GetRequiredService<IValueLevelService>(),
                    services.GetRequiredService<IDatasetService>(), services.GetRequiredService<IVariableService>(),
                    services.GetRequiredService<IDocumentService>(), services.GetRequiredService<ICommentService>(),
                    null!, services.GetRequiredService<ICodeListService>(), services.GetRequiredService<IDictionaryService>(),
                    services.GetRequiredService<IMethodService>(), null!, null!, project, null!,
                    new ValueLevelValidator(), lookup);

                await vlVm.AddValueLevelCommand.ExecuteAsync(null);
                await FlushUiAsync();
                var added = Assert.Single(vlVm.ValueLevels);
                Assert.Equal(0, added.Id);
                Assert.True(added.HasChanged);
                Assert.True(vlVm.HasChanges);

                added.Label = "First Insert";
                await vlVm.SaveCommand.ExecuteAsync(null);
                Assert.True(added.Id > 0);
                Assert.False(added.HasChanged);
                Assert.False(vlVm.HasChanges);
                Assert.Same(added, Assert.Single(vlVm.ValueLevels));
                Assert.Equal(1, db.Queryable<ValueLevel>().Count());
                Assert.Equal("First Insert", db.Queryable<ValueLevel>().Single().Label);

                // Second edit & save must UPDATE the same row in place rather than inserting a duplicate
                added.Label = "Second Update";
                Assert.True(added.HasChanged);
                Assert.True(vlVm.HasChanges);
                await vlVm.SaveCommand.ExecuteAsync(null);
                Assert.False(added.HasChanged);
                Assert.False(vlVm.HasChanges);
                Assert.Same(added, Assert.Single(vlVm.ValueLevels));
                Assert.Equal(1, db.Queryable<ValueLevel>().Count());
                Assert.Equal("Second Update", db.Queryable<ValueLevel>().Single().Label);

                return true;
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }, CancellationToken.None);

    [Fact]
    public Task ConcurrentEditDuringAsyncSaveAndSaveFailure_PreserveDirtyStateAndPreventReentrancy() =>
        headless.Session.Dispatch(async () =>
        {
            var directory = Directory.CreateTempSubdirectory("patches-inplace-save-concurrency-");
            try
            {
                using var db = CreateDb(directory.FullName);
                App.EnsureProjectSchema(db.GetConnection("project"));
                var project = new CurrentProjectService { CurrentProject = new Project { Id = 1 }, CdiscDataType = CdiscDataType.Sdtm };

                var dmId = db.Insertable(new Dataset { Name = "DM", Label = "Demographics", ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm }).ExecuteReturnIdentity();
                var varAId = db.Insertable(new Variable { Order = 1, DatasetId = dmId, DatasetName = "DM", VariableName = "USUBJID", DeveloperNotes = "A0", ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm }).ExecuteReturnIdentity();
                var varBId = db.Insertable(new Variable { Order = 2, DatasetId = dmId, DatasetName = "DM", VariableName = "SUBJID", DeveloperNotes = "B0", ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm }).ExecuteReturnIdentity();

                using var services = BuildServices(db, project);
                using var messages = new MessageService();
                var lookup = services.GetRequiredService<ILookupStore>();
                var configs = new ProjectConfigService(db);

                var spy = new SpyVariableService(services.GetRequiredService<IVariableService>());
                var vm = new VariablesViewModel(
                    spy, null!, null!, null!, null!,
                    services.GetRequiredService<ICodeListService>(), services.GetRequiredService<IDictionaryService>(),
                    messages, null!, null!, null!, project, new VariableValidator(), lookup, null!, null!, configs);

                await vm.LoadVariablesAsync();
                await FlushUiAsync();
                var rowA = Assert.Single(vm.Variables, v => v.Id == varAId);
                var rowB = Assert.Single(vm.Variables, v => v.Id == varBId);

                // Gate the first save so we can simulate concurrent edits and re-entrant Save clicks
                var saveStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var releaseSave = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                spy.SaveGate = async () =>
                {
                    saveStarted.TrySetResult();
                    await releaseSave.Task;
                };

                rowA.DeveloperNotes = "A1";
                var firstSaveTask = vm.SaveCommand.ExecuteAsync(null);
                await saveStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.True(vm.IsSaving);

                // Re-entrant save click while first save is in flight must be ignored
                await vm.SaveCommand.ExecuteAsync(null);
                Assert.Equal(1, spy.SaveCallCount);

                // User edits rowA again and edits rowB while first save is still running
                rowA.DeveloperNotes = "A2";
                rowB.DeveloperNotes = "B1";

                releaseSave.SetResult();
                await firstSaveTask.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.False(vm.IsSaving);
                Assert.True(rowA.HasChanged);
                Assert.True(rowB.HasChanged);
                Assert.True(vm.HasChanges);

                // Failure path: exception keeps HasChanged/HasChanges true and clears IsSaving
                spy.SaveGate = () => throw new InvalidOperationException("Simulated DB write failure");
                await Assert.ThrowsAsync<InvalidOperationException>(() => vm.SaveCommand.ExecuteAsync(null));
                Assert.False(vm.IsSaving);
                Assert.True(rowA.HasChanged);
                Assert.True(rowB.HasChanged);
                Assert.True(vm.HasChanges);

                // Clean second save clears both rows in-place
                spy.SaveGate = null;
                await vm.SaveCommand.ExecuteAsync(null);
                Assert.False(rowA.HasChanged);
                Assert.False(rowB.HasChanged);
                Assert.False(vm.HasChanges);
                Assert.Equal(1, spy.GetAllCallCount);
                Assert.Equal("A2", db.Queryable<Variable>().InSingle(varAId).DeveloperNotes);
                Assert.Equal("B1", db.Queryable<Variable>().InSingle(varBId).DeveloperNotes);

                return true;
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }, CancellationToken.None);

    [Fact]
    public Task Dictionaries_AddAndEditDialog_UpdateIncrementallyWithoutClobberingUnsavedEdits() =>
        headless.Session.Dispatch(async () =>
        {
            var directory = Directory.CreateTempSubdirectory("patches-inplace-save-dict-");
            try
            {
                using var db = CreateDb(directory.FullName);
                App.EnsureProjectSchema(db.GetConnection("project"));
                var project = new CurrentProjectService { CurrentProject = new Project { Id = 1 }, CdiscDataType = CdiscDataType.Sdtm };

                var dictAId = db.Insertable(new DictionaryEntity
                {
                    UniqueId = "DICT.A", Name = "MedDRA", DataType = "text", DictionaryName = "MedDRA", Version = "26.0",
                    ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm
                }).ExecuteReturnIdentity();
                var dictBId = db.Insertable(new DictionaryEntity
                {
                    UniqueId = "DICT.B", Name = "WHODrug", DataType = "text", DictionaryName = "WHODrug", Version = "2024",
                    ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm
                }).ExecuteReturnIdentity();

                using var services = BuildServices(db, project);
                using var messages = new MessageService();
                var stubDialog = new StubDictionaryDialogService();
                var vm = new DictionariesViewModel(
                    services.GetRequiredService<IDictionaryService>(), messages, null!, null!, stubDialog,
                    project, new DictionaryValidator(services.GetRequiredService<IDictionaryService>()), null!);

                await vm.LoadDictionariesAsync();
                await FlushUiAsync();

                var rowA = Assert.Single(vm.Dictionaries, d => d.Id == dictAId);
                var rowB = Assert.Single(vm.Dictionaries, d => d.Id == dictBId);

                // Make an unsaved inline edit on rowA
                rowA.Version = "26.1-unsaved";
                Assert.True(rowA.HasChanged);
                Assert.True(vm.HasChanges);

                // Add a new dictionary via dialog -> rowA's unsaved inline edit must survive untouched
                stubDialog.NextAddResult = new DictionaryDto
                {
                    UniqueId = "DICT.C", Name = "LOINC", DataType = "text", DictionaryName = "LOINC", Version = "2.76",
                    ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm
                };
                await vm.AddDictionaryCommand.ExecuteAsync(null);
                Assert.Equal(3, vm.Dictionaries.Count);
                Assert.Same(rowA, Assert.Single(vm.Dictionaries, d => d.Id == dictAId));
                Assert.Equal("26.1-unsaved", rowA.Version);
                Assert.True(rowA.HasChanged);
                Assert.True(vm.HasChanges);

                // Edit rowB via dialog -> rowA's unsaved inline edit still survives untouched
                stubDialog.NextEditResult = new DictionaryDto
                {
                    Id = rowB.Id, UniqueId = "DICT.B", Name = "WHODrug Global", DataType = "text",
                    DictionaryName = "WHODrug", Version = "2025", ProjectId = 1, CdiscDataType = CdiscDataType.Sdtm
                };
                await vm.EditDictionaryCommand.ExecuteAsync(rowB);
                Assert.Same(rowA, Assert.Single(vm.Dictionaries, d => d.Id == dictAId));
                Assert.Equal("26.1-unsaved", rowA.Version);
                Assert.True(rowA.HasChanged);
                Assert.True(vm.HasChanges);
                Assert.Equal("2025", Assert.Single(vm.Dictionaries, d => d.Id == dictBId).Version);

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
        services.AddSingleton<IDatasetService>(sp => new DatasetService(db, sp.GetRequiredService<IIssueService>(), project, sp.GetRequiredService<ILookupStore>()));
        services.AddSingleton<IVariableService>(_ => new VariableService(db, project));
        services.AddSingleton<IValueLevelService>(sp => new ValueLevelService(db, sp.GetRequiredService<IIssueService>(), project));
        services.AddSingleton<ICodeListService>(sp => new CodeListService(db, sp.GetRequiredService<IIssueService>(), project, sp.GetRequiredService<ILookupStore>()));
        services.AddSingleton<ICommentService>(sp => new CommentService(db, sp.GetRequiredService<IIssueService>(), project, sp.GetRequiredService<ILookupStore>()));
        services.AddSingleton<IDictionaryService>(sp => new DictionaryService(db, project, sp.GetRequiredService<IIssueService>(), sp.GetRequiredService<ILookupStore>()));
        services.AddSingleton<IDocumentService>(sp => new DocumentService(db, project, sp.GetRequiredService<ILookupStore>()));
        services.AddSingleton<IMethodService>(sp => new MethodService(db, sp.GetRequiredService<IIssueService>(), project, sp.GetRequiredService<ILookupStore>(), sp.GetRequiredService<IVariableService>()));
        services.AddSingleton<ITermService>(sp => new TermService(db, sp.GetRequiredService<IIssueService>(), project));
        return services.BuildServiceProvider();
    }

    private sealed class SpyVariableService(IVariableService inner) : IVariableService
    {
        public int GetAllCallCount { get; private set; }
        public int SaveCallCount { get; private set; }
        public Func<Task>? SaveGate { get; set; }

        public Task<List<VariableDto>> GetAllVariableDtosAsync()
        {
            GetAllCallCount++;
            return inner.GetAllVariableDtosAsync();
        }

        public async Task<int> SaveVariablesAsync(IReadOnlyList<VariableDto> variableDtos)
        {
            SaveCallCount++;
            if (SaveGate != null)
                await SaveGate();
            return await inner.SaveVariablesAsync(variableDtos);
        }

        public Task<List<VariableDto>> GetAllVariableDtosWithoutErrorAsync() => inner.GetAllVariableDtosWithoutErrorAsync();
        public Task<List<Variable>> GetAllVariablesWithoutErrorAsync() => inner.GetAllVariablesWithoutErrorAsync();
        public Task<List<Variable>> GetAllVariablesByDatasetIdAsync(int datasetId) => inner.GetAllVariablesByDatasetIdAsync(datasetId);
        public Task<List<Variable>> GetAllVariablesByDatasetIdWithoutErrorAsync(int datasetId) => inner.GetAllVariablesByDatasetIdWithoutErrorAsync(datasetId);
        public Task<Variable?> GetVariableByDatasetIdAndVariableNameWithoutError(int datasetId, string? variableName) => inner.GetVariableByDatasetIdAndVariableNameWithoutError(datasetId, variableName);
        public Task<Variable?> GetStandardVariableByDatasetAndVariableNameAsync(string? datasetName, string? variableName, CdiscDataType cdiscDataType) => inner.GetStandardVariableByDatasetAndVariableNameAsync(datasetName, variableName, cdiscDataType);
        public Task<List<VariableDto>> GetAvailableVariablesAsync(string? datasetName) => inner.GetAvailableVariablesAsync(datasetName);
        public Task<List<VariableTemplate>> GetAvailableSettingVariableTemplatesAsync() => inner.GetAvailableSettingVariableTemplatesAsync();
        public Task<IReadOnlyDictionary<TemplateVariableKey, TemplateVariableDefinition>> GetTemplateVariableDefinitionsAsync(CdiscDataType cdiscDataType) => inner.GetTemplateVariableDefinitionsAsync(cdiscDataType);
        public Task<int> ImportSettingVariablesAsync(IReadOnlyList<int> templateVariableIds) => inner.ImportSettingVariablesAsync(templateVariableIds);
        public Task<List<Variable>> LinkMethodToMatchingVariablesAsync(Method method, string matchMode, string matchText) => inner.LinkMethodToMatchingVariablesAsync(method, matchMode, matchText);
        public Task<int> AssignMethodToVariablesAsync(int methodId, string methodUniqueId, IReadOnlyList<int> variableIds) => inner.AssignMethodToVariablesAsync(methodId, methodUniqueId, variableIds);
        public Task<int> AssignCommentToVariablesAsync(int commentId, string commentUniqueId, IReadOnlyList<int> variableIds) => inner.AssignCommentToVariablesAsync(commentId, commentUniqueId, variableIds);
        public Task<VariableDto> InsertVariableAsync(VariableDto variableDto) => inner.InsertVariableAsync(variableDto);
        public Task<int> UpdateVariableAsync(VariableDto variableDto) => inner.UpdateVariableAsync(variableDto);
        public Task<int> DeleteVariableAsync(VariableDto variable) => inner.DeleteVariableAsync(variable);
    }

    private sealed class StubDictionaryDialogService : PatChes.Services.IDialogService
    {
        public DictionaryDto? NextAddResult { get; set; }
        public DictionaryDto? NextEditResult { get; set; }

        public Task<IDialogResult> ShowAddDictionaryModelAsync() =>
            Task.FromResult<IDialogResult>(new DialogResult(
                DialogButtonResult.Yes,
                new DialogParameters { { "Model", NextAddResult! } }));

        public Task<IDialogResult> ShowEditDictionaryModelAsync(DictionaryDto dictionary) =>
            Task.FromResult<IDialogResult>(new DialogResult(
                DialogButtonResult.Yes,
                new DialogParameters { { "Model", NextEditResult! } }));

        public Task<IDialogResult> ShowAddCommentModelAsync(string? defaultId = null) => throw new NotSupportedException();
        public Task<IDialogResult> ShowEditCommentModelAsync(CommentDto comment) => throw new NotSupportedException();
        public Task<IDialogResult> ShowAddDocumentModelAsync(DocumentDto? document = null) => throw new NotSupportedException();
        public Task<IDialogResult> ShowEditDocumentModelAsync(DocumentDto document) => throw new NotSupportedException();
        public Task<IDialogResult> ShowAddMethodModelAsync(MethodDto method) => throw new NotSupportedException();
        public Task<IDialogResult> ShowEditMethodModelAsync(MethodDto method) => throw new NotSupportedException();
    }
}
