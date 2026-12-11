using System.Buffers.Binary;
using System.Text;
using CommunityToolkit.Mvvm.Messaging;
using LiteDB;
using Microsoft.Extensions.DependencyInjection;
using PatChes.Controls.DataGrid;
using PatChes.Messages;
using PatChes.Models;
using PatChes.Models.Dto;
using PatChes.Models.Enums;
using PatChes.Models.Settings;
using PatChes.Services;
using PatChes.Services.Interface;
using SqlSugar;

namespace PatChes.Xpt.Tests;

public sealed class SdtmXptImportTests
{
    [Theory]
    [InlineData("datetime", "2025-03-14", "2025-03-14T09:30", "2025-03-14T09:30:00")]
    [InlineData("datetime", "2025-03-14", "invalid date", "")]
    [InlineData("datetime", "invalid date")]
    [InlineData("partialDatetime", "2025", "2025-03-14")]
    [InlineData("partialDatetime", "2025-03", "2025-03-14")]
    [InlineData("partialDatetime", "2025-03-14T09", "2025-03-14T09:30")]
    [InlineData("incompleteDatetime", "2025-03--", "2025-03")]
    [InlineData("incompleteDatetime", "2025-03", "2025-03--")]
    [InlineData("incompleteDatetime", "2025-03-14T09:-", "2025-03-14T09")]
    public async Task InfersCharacterDtcAcrossRecords(string expected, params string[] dates)
    {
        var imported = await ImportAeAsync(dates);
        var dtc = imported.Variables["AESTDTC"];

        Assert.Equal(dates.Length, imported.RecordCount);
        Assert.Equal(expected, dtc.DataType);
        Assert.True(dtc.HasValue);
        Assert.Null(dtc.Length);
        Assert.Null(dtc.SignificantDigits);
        Assert.Equal(dates.Where(date => !string.IsNullOrWhiteSpace(date)).Distinct(), dtc.DistinctValues);
        Assert.Equal("text", imported.Variables["AETERM"].DataType);
        Assert.Equal("integer", imported.Variables["AESEQ"].DataType);
    }

    [Fact]
    public async Task IncompleteValueInLaterBatchOverridesEarlierPartialValue()
    {
        var dates = Enumerable.Repeat("2025-03", 256).Concat(["2025-03--", "2025-03-14"]).ToArray();
        var imported = await ImportAeAsync(dates);
        var dtc = imported.Variables["AESTDTC"];

        Assert.Equal(258, imported.RecordCount);
        Assert.Equal("incompleteDatetime", dtc.DataType);
        Assert.Equal(new[] { "2025-03", "2025-03--", "2025-03-14" }, dtc.DistinctValues);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DefaultsToDatetimeWithoutDtcValues(bool hasBlankRecord)
    {
        var imported = await ImportAeAsync(hasBlankRecord ? [" "] : []);
        var dtc = imported.Variables["AESTDTC"];

        Assert.Equal(hasBlankRecord ? 1 : 0, imported.RecordCount);
        Assert.Equal("datetime", dtc.DataType);
        Assert.False(dtc.HasValue);
        Assert.Empty(dtc.DistinctValues);
    }

    [Fact]
    public async Task InfersValueLevelDtcTypesFromEachWhereGroup()
    {
        await WithAeXptAsync(["2025-03-14", "2025-03", "2025-03--"], async (service, file) =>
        {
            var dimensions = await service.ReadValueLevelDimensionsAsync(file,
            [
                Request("complete", "2025-03-14"),
                Request("partial", "2025-03-14", "2025-03"),
                Request("incomplete", "2025-03-14", "2025-03", "2025-03--")
            ]);

            Assert.NotNull(dimensions);
            Assert.Equal(new SdtmXptValueLevelDimension("datetime", null, null), dimensions["complete"]);
            Assert.Equal(new SdtmXptValueLevelDimension("partialDatetime", null, null), dimensions["partial"]);
            Assert.Equal(new SdtmXptValueLevelDimension("incompleteDatetime", null, null), dimensions["incomplete"]);
            return true;
        });

        static SdtmXptValueLevelDimensionRequest Request(string key, params string[] dates) =>
            new(key, "AESTDTC", [[new SdtmXptWhereClauseComparison("AESTDTC", "IN", dates)]]);
    }

    private static Task<SdtmXptImportResult> ImportAeAsync(string[] dates) =>
        WithAeXptAsync(dates, async (service, file) =>
        {
            var imported = await service.ImportAsync(file, new SdtmXptImportOptions(DistinctVariableNames: ["AESTDTC"]));
            return Assert.IsType<SdtmXptImportResult>(imported);
        });

    private static async Task<T> WithAeXptAsync<T>(string[] dates, Func<SdtmXptImportService, ProjectFile, Task<T>> test)
    {
        using var databaseStream = new MemoryStream();
        using var liteDatabase = new LiteDatabase(databaseStream);
        using var sqlSugar = new SqlSugarClient(new ConnectionConfig
        {
            DbType = DbType.Sqlite,
            ConnectionString = "Data Source=:memory:"
        });
        using var xpt = CreateAeXpt(dates);
        var file = new ProjectFile
        {
            FileName = "ae.xpt",
            FileType = ProjectFileType.Sdtm,
            StorageId = ObjectId.NewObjectId(),
            Size = xpt.Length
        };
        liteDatabase.FileStorage.Upload(file.StorageId.ToString(), file.FileName, xpt);

        var service = new SdtmXptImportService(liteDatabase, sqlSugar);
        return await test(service, file);
    }

    private static MemoryStream CreateAeXpt(string[] dates)
    {
        const int characterWidth = 32;
        const int numericWidth = 8;
        var xpt = new MemoryStream();
        WriteHeader("LIBRARY");
        WriteHeader("NAMESTR", "0003", 54);
        WriteVariable("aestdtc", 2, characterWidth, 0);
        WriteVariable("AETERM", 2, characterWidth, characterWidth);
        WriteVariable("AESEQ", 1, numericWidth, characterWidth * 2);
        PadToHeaderBoundary();
        WriteHeader("OBS");

        // A nonblank value in another column distinguishes a blank DTC row from XPT padding.
        byte[] ibmNumberOne = [0x41, 0x10, 0, 0, 0, 0, 0, 0];
        foreach (var date in dates)
        {
            xpt.Write(Encoding.ASCII.GetBytes(date.PadRight(characterWidth)));
            xpt.Write(Encoding.ASCII.GetBytes("2025-03".PadRight(characterWidth)));
            xpt.Write(ibmNumberOne);
        }
        PadToHeaderBoundary();
        xpt.Position = 0;
        return xpt;

        void WriteHeader(string name, string? field = null, int offset = 0)
        {
            var header = Encoding.ASCII.GetBytes("HEADER RECORD*******".PadRight(80));
            Encoding.ASCII.GetBytes(name, header.AsSpan(20));
            if (field is not null)
                Encoding.ASCII.GetBytes(field, header.AsSpan(offset));
            xpt.Write(header);
        }

        void WriteVariable(string name, short physicalType, short length, int offset)
        {
            var definition = new byte[140];
            definition.AsSpan(8, 56).Fill((byte)' ');
            BinaryPrimitives.WriteInt16BigEndian(definition, physicalType);
            BinaryPrimitives.WriteInt16BigEndian(definition.AsSpan(4), length);
            Encoding.ASCII.GetBytes(name, definition.AsSpan(8, 8));
            BinaryPrimitives.WriteInt32BigEndian(definition.AsSpan(84), offset);
            xpt.Write(definition);
        }

        void PadToHeaderBoundary()
        {
            while (xpt.Position % 80 != 0)
                xpt.WriteByte((byte)' ');
        }
    }
}

public sealed class DefineIssueQueryTests
{
    [Fact]
    public async Task ProjectIssuesKeepStoredFieldsAndProjectScope()
    {
        using var db = new SqlSugarScope([
            new ConnectionConfig { ConfigId = "setting", DbType = DbType.Sqlite, ConnectionString = "Data Source=:memory:" },
            new ConnectionConfig { ConfigId = "project", DbType = DbType.Sqlite, ConnectionString = "Data Source=:memory:" }
        ]);
        var projectDb = db.GetConnectionScope("project");
        projectDb.CodeFirst.InitTables<DefineIssue>();
        var createdAt = new DateTime(2025, 2, 3, 4, 5, 6);
        var updatedAt = createdAt.AddDays(1);
        var warning = new DefineIssue
        {
            ProjectId = 18, CdiscDataType = CdiscDataType.Sdtm, Domain = "DEFINE", Record = "1", Count = "2",
            Variables = "Variable", Values = "AEDECOD", Pinnacle21Id = "DD0001", Message = "Warning details",
            Severity = "Warning", CreatedAt = createdAt, UpdatedAt = updatedAt
        };
        warning.Id = projectDb.Insertable(warning).ExecuteReturnIdentity();
        var errorId = InsertIssue(18, CdiscDataType.Sdtm);
        var secondErrorId = InsertIssue(18, CdiscDataType.Sdtm);
        var otherProjectId = InsertIssue(5, CdiscDataType.Sdtm);
        var adamId = InsertIssue(18, CdiscDataType.Adam);

        var service = new DefineIssueService(db);
        var issues = await service.GetProjectIssuesAsync(18, CdiscDataType.Sdtm);
        Assert.Equal(new[] { errorId, secondErrorId, warning.Id }, issues.Select(issue => issue.Id));
        Assert.All(issues, issue =>
        {
            Assert.Equal(18, issue.ProjectId);
            Assert.Equal(CdiscDataType.Sdtm, issue.CdiscDataType);
            Assert.Equal("DEFINE", issue.Domain);
            Assert.False(issue.IsSelected);
            Assert.Equal(createdAt, issue.CreatedAt);
            Assert.Equal(updatedAt, issue.UpdatedAt);
        });
        Assert.Null(issues[0].Record);
        Assert.Null(issues[0].Count);
        Assert.Null(issues[0].Variables);
        Assert.Null(issues[0].Values);
        Assert.Equal("Error", issues[0].Severity);
        var mappedWarning = issues[2];
        Assert.Equal(warning.Record, mappedWarning.Record);
        Assert.Equal(warning.Count, mappedWarning.Count);
        Assert.Equal(warning.Variables, mappedWarning.Variables);
        Assert.Equal(warning.Values, mappedWarning.Values);
        Assert.Equal(warning.Pinnacle21Id, mappedWarning.Pinnacle21Id);
        Assert.Equal(warning.Message, mappedWarning.Message);
        Assert.Equal(warning.Severity, mappedWarning.Severity);

        Assert.Equal(1, await service.DeleteIssuesAsync(18, CdiscDataType.Sdtm, [errorId, otherProjectId, adamId]));
        Assert.Equal(new[] { secondErrorId, warning.Id },
            (await service.GetProjectIssuesAsync(18, CdiscDataType.Sdtm)).Select(issue => issue.Id));
        Assert.Equal(otherProjectId, Assert.Single(await service.GetProjectIssuesAsync(5, CdiscDataType.Sdtm)).Id);
        Assert.Equal(adamId, Assert.Single(await service.GetProjectIssuesAsync(18, CdiscDataType.Adam)).Id);
        Assert.Empty(await service.GetProjectIssuesAsync(999, CdiscDataType.Sdtm));

        int InsertIssue(int projectId, CdiscDataType type) => projectDb.Insertable(new DefineIssue
        {
            ProjectId = projectId, CdiscDataType = type, Domain = "DEFINE", Pinnacle21Id = "DD0002",
            Message = "Error details", Severity = "Error", CreatedAt = createdAt, UpdatedAt = updatedAt
        }).ExecuteReturnIdentity();
    }
}

public sealed class DefineNavigationQueryTests
{
    [Fact]
    public async Task MetadataReadsKeepAssociationsErrorsAndProjectTypeScopes()
    {
        using var db = new SqlSugarScope([
            new ConnectionConfig { ConfigId = "project", DbType = DbType.Sqlite, ConnectionString = "Data Source=:memory:" },
            new ConnectionConfig { ConfigId = "setting", DbType = DbType.Sqlite, ConnectionString = "Data Source=:memory:" }
        ]);
        var projectDb = db.GetConnectionScope("project");
        projectDb.CodeFirst.InitTables(typeof(Document), typeof(Comment), typeof(Method), typeof(CodeList),
            typeof(Term), typeof(Dataset), typeof(PatChes.Models.Dictionary), typeof(Issue));
        var context = new CurrentProjectService { CurrentProject = new Project { Id = 8 } };
        var issueService = new IssueService(db);
        var documents = new DocumentService(db, context, null!);
        var comments = new CommentService(db, issueService, context, null!);
        var methods = new MethodService(db, issueService, context, null!, null!);
        var codeLists = new CodeListService(db, issueService, context, null!);
        var terms = new TermService(db, issueService, context);
        var datasets = new DatasetService(db, issueService, context, null!);
        var dictionaries = new DictionaryService(db, context, issueService, null!);

        var documentId = projectDb.Insertable(new Document { ProjectId = 8, UniqueId = "leaf", Title = "Annotated CRF", Href = "crf.pdf" }).ExecuteReturnIdentity();
        var adamDocument = projectDb.Insertable(new Document { ProjectId = 8, CdiscDataType = CdiscDataType.Adam, UniqueId = "adam", Title = "ADaM", Href = "adam.pdf" }).ExecuteReturnIdentity();
        var otherProjectDocument = projectDb.Insertable(new Document { ProjectId = 12, UniqueId = "other", Title = "Other study", Href = "other.pdf" }).ExecuteReturnIdentity();
        var commentId = projectDb.Insertable(new Comment { ProjectId = 8, UniqueId = "note", DocumentId = documentId, Pages = "3" }).ExecuteReturnIdentity();
        var methodId = projectDb.Insertable(new Method
        {
            ProjectId = 8, DocumentId = documentId, Pages = "4", ExpressionCode = "test", IsUniqueIdDuplicate = true
        }).ExecuteReturnIdentity();
        projectDb.Insertable(new Method { ProjectId = 8, DocumentId = 999 }).ExecuteCommand();
        var listId = projectDb.Insertable(new CodeList
        {
            ProjectId = 8, UniqueId = "CL.TEST", CommentId = commentId, CommentUniqueId = "note", DeveloperNotes = "list notes"
        }).ExecuteReturnIdentity();
        projectDb.Insertable(new CodeList { ProjectId = 8, UniqueId = "CL.EMPTY" }).ExecuteCommand();
        var firstTermId = projectDb.Insertable(new Term
        {
            ProjectId = 8, CodeListId = listId, Order = 1.5f, Name = "FIRST", DecodedValueConsistent = false, IsNameDuplicate = true
        }).ExecuteReturnIdentity();
        var secondTermId = projectDb.Insertable(new Term { ProjectId = 8, CodeListId = listId, Name = "SECOND" }).ExecuteReturnIdentity();
        projectDb.Insertable(new Term { ProjectId = 8, CodeListId = 999 }).ExecuteCommand();
        var datasetId = projectDb.Insertable(new Dataset
        {
            ProjectId = 8, Name = "AE", KeyVariables = "USUBJID", CommentId = commentId, HasErrors = true, IsTemplate = true
        }).ExecuteReturnIdentity();
        projectDb.Insertable(new Dataset { ProjectId = 8, Name = "DS" }).ExecuteCommand();
        projectDb.Ado.ExecuteCommand("UPDATE [Dataset] SET CommentId = NULL WHERE Name = 'DS'");
        var dictionaryId = projectDb.Insertable(new PatChes.Models.Dictionary
        {
            ProjectId = 8, UniqueId = "DICT", Name = "MedDRA dictionary", DataType = "text", DictionaryName = "MedDRA", Version = "24.0"
        }).ExecuteReturnIdentity();
        projectDb.Insertable(new[]
        {
            Failure(nameof(MethodDto), methodId, "method error"), Failure(nameof(CodeListDto), listId, "list error"),
            Failure(nameof(TermDto), firstTermId, "term error"), Failure(nameof(DictionaryDto), dictionaryId, "dictionary error"),
            Failure(nameof(TermDto), firstTermId, "other project", project: 12),
            Failure(nameof(TermDto), firstTermId, "other type", type: CdiscDataType.Adam)
        }).ExecuteCommand();

        var document = Assert.Single(await documents.GetAllDocumentDtosAsync());
        Assert.Equal("crf.pdf", document.Href);
        Assert.Equal("Annotated CRF", document.Title);
        var comment = Assert.Single(await comments.GetAllCommentDtosAsync());
        Assert.Equal(documentId, comment.Document?.Id);
        Assert.Equal("3", comment.Pages);
        var loadedMethods = await methods.GetAllMethodDtosAsync();
        Assert.Equal("test", loadedMethods[0].ExpressionCode);
        Assert.True(loadedMethods[0].IsUniqueIdDuplicate);
        Assert.Equal(documentId, loadedMethods[0].Document?.Id);
        Assert.Null(loadedMethods[1].Document);
        VerifyFailure(loadedMethods[0], "method error");
        var loadedLists = await codeLists.GetAllCodeListDtosAsync();
        Assert.Equal(commentId, loadedLists[0].Comment?.Id);
        Assert.Equal("list notes", loadedLists[0].DeveloperNotes);
        Assert.Equal(new[] { firstTermId, secondTermId }, loadedLists[0].Terms!.Select(term => term.Id));
        Assert.Empty(loadedLists[1].Terms!);
        VerifyFailure(loadedLists[0], "list error");
        var loadedTerms = await terms.GetAllTermDtosAsync();
        Assert.Equal(1.5f, loadedTerms[0].Order);
        Assert.False(loadedTerms[0].DecodedValueConsistent);
        Assert.True(loadedTerms[0].IsNameDuplicate);
        Assert.Equal(listId, loadedTerms[0].CodeList?.Id);
        Assert.Same(loadedTerms[0].CodeList, loadedTerms[1].CodeList);
        Assert.Null(loadedTerms[2].CodeList);
        VerifyFailure(loadedTerms[0], "term error");
        var loadedDatasets = await datasets.GetAllDatasetsAsync();
        Assert.Equal(datasetId, loadedDatasets[0].Id);
        Assert.True(loadedDatasets[0].IsTemplate);
        Assert.Equal(commentId, loadedDatasets[0].Comment?.Id);
        Assert.Null(loadedDatasets[1].Comment);
        Assert.Equal(0, loadedDatasets[1].CommentId);
        Assert.Equal("DS", Assert.Single(await datasets.GetAllDatasetDtosWithoutErrorAsync()).Name);
        var dictionary = Assert.Single(await dictionaries.GetAllDictionaryDtosAsync());
        Assert.Equal("24.0", dictionary.Version);
        VerifyFailure(dictionary, "dictionary error");

        // Read from the caller's open project transaction and see edits on the next refresh.
        projectDb.Ado.BeginTran();
        try
        {
            projectDb.Updateable<Document>().SetColumns(row => row.Href == "new.pdf").Where(row => row.Id == documentId).ExecuteCommand();
            Assert.Equal("new.pdf", Assert.Single(await documents.GetAllDocumentDtosAsync()).Href);
            Assert.Equal("new.pdf", Assert.Single(await comments.GetAllCommentDtosAsync()).Document?.Href);
        }
        finally
        {
            projectDb.Ado.RollbackTran();
        }
        Assert.Equal("crf.pdf", Assert.Single(await documents.GetAllDocumentDtosAsync()).Href);

        context.CdiscDataType = CdiscDataType.Adam;
        Assert.Equal(adamDocument, Assert.Single(await documents.GetAllDocumentDtosAsync()).Id);
        await AssertEmptyMetadataAsync();
        context.CdiscDataType = CdiscDataType.Sdtm;
        context.CurrentProject = new Project { Id = 12 };
        Assert.Equal(otherProjectDocument, Assert.Single(await documents.GetAllDocumentDtosAsync()).Id);
        await AssertEmptyMetadataAsync();

        async Task AssertEmptyMetadataAsync()
        {
            Assert.Empty(await comments.GetAllCommentDtosAsync());
            Assert.Empty(await methods.GetAllMethodDtosAsync());
            Assert.Empty(await codeLists.GetAllCodeListDtosAsync());
            Assert.Empty(await terms.GetAllTermDtosAsync());
            Assert.Empty(await datasets.GetAllDatasetsAsync());
            Assert.Empty(await dictionaries.GetAllDictionaryDtosAsync());
        }

        static Issue Failure(string typeName, int id, string message, int project = 8, CdiscDataType type = CdiscDataType.Sdtm) => new()
        {
            ProjectId = project, CdiscDataType = type, EntityType = typeName, EntityId = id,
            PropertyName = "Name", ErrorMessage = message, Severity = "Error"
        };

        static void VerifyFailure(BaseDto dto, string message) =>
            Assert.Equal(message, Assert.Single(dto.Errors["Name"]).Message);
    }

    [Fact]
    public async Task TermsAndCodeListsSaveEditsAndReplaceOrClearPersistedIssues()
    {
        using var db = new AotSqlSugarScope([new ConnectionConfig
        {
            ConfigId = "project", DbType = DbType.Sqlite, ConnectionString = "Data Source=:memory:"
        }]);
        var projectDb = db.GetConnectionScope("project");
        projectDb.CodeFirst.InitTables<CodeList, Term, Comment, Issue>();
        var context = new CurrentProjectService { CurrentProject = new Project { Id = 8 } };
        var issueService = new IssueService(db);
        using var services = new ServiceCollection()
            .AddSingleton<ILookupStore>(provider => new LookupStore(provider, context))
            .AddSingleton<ICodeListService>(provider => new CodeListService(db, issueService, context, provider.GetRequiredService<ILookupStore>()))
            .BuildServiceProvider();
        var codeLists = services.GetRequiredService<ICodeListService>();
        var terms = new TermService(db, issueService, context);
        var codeListId = projectDb.Insertable(new CodeList { ProjectId = 8, UniqueId = "CL.TEST", Name = "Before" }).ExecuteReturnIdentity();
        var termId = projectDb.Insertable(new Term { ProjectId = 8, CodeListId = codeListId, Name = "Before" }).ExecuteReturnIdentity();
        projectDb.Insertable(new[] { OldIssue(codeListId, nameof(CodeListDto)), OldIssue(termId) }).ExecuteCommand();

        var term = Assert.Single(await terms.GetAllTermDtosAsync());
        var codeList = Assert.Single(await codeLists.GetAllCodeListDtosAsync());
        Assert.Equal("old", Assert.Single(term.Errors["Name"]).Message);
        Assert.Equal("old", Assert.Single(codeList.Errors["Name"]).Message);
        term.Name = "Edited term";
        codeList.Name = "Edited list";
        term.SetError("Name", new DataGridValidationResult("term warning", DataGridValidationSeverity.Warning));
        codeList.SetError("Name", new DataGridValidationResult("list error", DataGridValidationSeverity.Error));
        Assert.Equal(1, await terms.SaveTermsAsync([term]));
        Assert.Equal(1, await codeLists.SaveCodeListsAsync([codeList]));

        term = Assert.Single(await terms.GetAllTermDtosAsync());
        codeList = Assert.Single(await codeLists.GetAllCodeListDtosAsync());
        Assert.Equal("Edited term", term.Name);
        Assert.Equal(codeList.Id, term.CodeList?.Id);
        Assert.Equal("Edited list", codeList.Name);
        AssertIssue(term, "term warning", DataGridValidationSeverity.Warning);
        AssertIssue(codeList, "list error", DataGridValidationSeverity.Error);

        term.ClearErrors();
        codeList.ClearErrors();
        Assert.Equal(1, await terms.SaveTermsAsync([term]));
        Assert.Equal(1, await codeLists.SaveCodeListsAsync([codeList]));
        Assert.False(Assert.Single(await terms.GetAllTermDtosAsync()).HasErrors);
        Assert.False(Assert.Single(await codeLists.GetAllCodeListDtosAsync()).HasErrors);
        Assert.Empty(await issueService.GetProjectIssuesAsync(8, CdiscDataType.Sdtm));
        Assert.True(services.GetRequiredService<ILookupStore>().CodeListsByUniqueId.ContainsKey("CL.TEST"));

        static void AssertIssue(BaseDto dto, string message, DataGridValidationSeverity severity)
        {
            var issue = Assert.Single(Assert.Single(dto.Errors).Value);
            Assert.Equal(message, issue.Message);
            Assert.Equal(severity, issue.Severity);
        }
    }

    [Fact]
    public async Task BatchIssueSyncChunksIdsAndPreservesOtherScopes()
    {
        using var db = new AotSqlSugarScope([new ConnectionConfig
        {
            ConfigId = "project", DbType = DbType.Sqlite, ConnectionString = "Data Source=:memory:"
        }]);
        var projectDb = db.GetConnectionScope("project");
        projectDb.CodeFirst.InitTables<Issue>();
        projectDb.Insertable(new[]
        {
            OldIssue(1), OldIssue(500), OldIssue(501),
            OldIssue(1, nameof(CodeListDto), message: "other entity type"),
            OldIssue(1, projectId: 9, message: "other project"),
            OldIssue(1, dataType: CdiscDataType.Adam, message: "other data type"),
            OldIssue(502, message: "other id"),
            OldIssue(0, message: "nonpersistent id")
        }).ExecuteCommand();

        var items = Enumerable.Range(0, 502).Select(id => (Dto: (BaseDto)new TermDto { Id = id, ProjectId = 8 }, EntityId: id)).ToArray();
        items[501].Dto.SetError("Name", new DataGridValidationResult("new", DataGridValidationSeverity.Error));
        var deletes = new List<int>();
        projectDb.Aop.OnLogExecuting = (sql, parameters) =>
        {
            if (sql.StartsWith("DELETE FROM [Issue]", StringComparison.Ordinal))
                deletes.Add(parameters.Length);
        };

        await new IssueService(db).SyncErrorDictionariesAsync(items, nameof(TermDto));

        Assert.Equal(new[] { 503, 4 }, deletes); // Entity type, project, data type, plus at most 500 IDs.
        var remaining = projectDb.Queryable<Issue>().ToList();
        Assert.Equal(new[] { "new", "nonpersistent id", "other data type", "other entity type", "other id", "other project" },
            remaining.Select(issue => issue.ErrorMessage).OrderBy(message => message, StringComparer.Ordinal));
        Assert.Equal(501, Assert.Single(remaining, issue => issue.ErrorMessage == "new").EntityId);
    }

    [Fact]
    public async Task BatchIssueSyncRollsBackAllDeletesWhenInsertFails()
    {
        using var db = new AotSqlSugarScope([new ConnectionConfig
        {
            ConfigId = "project", DbType = DbType.Sqlite, ConnectionString = "Data Source=:memory:"
        }]);
        var projectDb = db.GetConnectionScope("project");
        projectDb.CodeFirst.InitTables<Issue>();
        projectDb.Insertable(new[] { OldIssue(1), OldIssue(501) }).ExecuteCommand();
        projectDb.Ado.ExecuteCommand("""
            CREATE TRIGGER reject_new_issue BEFORE INSERT ON [Issue]
            BEGIN SELECT RAISE(ABORT, 'forced issue insert failure'); END
            """);
        var items = Enumerable.Range(1, 501).Select(id => (Dto: (BaseDto)new TermDto { Id = id, ProjectId = 8 }, EntityId: id)).ToArray();
        items[0].Dto.SetError("Name", new DataGridValidationResult("new", DataGridValidationSeverity.Error));

        var error = await Assert.ThrowsAnyAsync<Exception>(() => new IssueService(db).SyncErrorDictionariesAsync(items, nameof(TermDto)));

        Assert.Contains("forced issue insert failure", error.ToString());
        Assert.Null(projectDb.Ado.Transaction);
        var remaining = projectDb.Queryable<Issue>().ToList();
        Assert.Equal(new[] { 1, 501 }, remaining.Select(issue => issue.EntityId).Order());
        Assert.All(remaining, issue => Assert.Equal("old", issue.ErrorMessage));
    }

    private static Issue OldIssue(int entityId, string entityType = nameof(TermDto), int projectId = 8,
        CdiscDataType dataType = CdiscDataType.Sdtm, string message = "old") => new()
    {
        ProjectId = projectId, CdiscDataType = dataType, EntityType = entityType, EntityId = entityId,
        PropertyName = "Name", ErrorMessage = message, Severity = "Error"
    };

    [Fact]
    public async Task DatasetNavigationAndSavePathsPreserveTemplateFlag()
    {
        using var db = new SqlSugarScope(new ConnectionConfig
        {
            ConfigId = "project", DbType = DbType.Sqlite, ConnectionString = "Data Source=:memory:"
        });
        db.GetConnectionScope("project").CodeFirst.InitTables<Dataset, Comment>();
        var context = new CurrentProjectService { CurrentProject = new Project { Id = 8 } };
        using var services = new ServiceCollection()
            .AddSingleton<IDatasetService>(provider => new DatasetService(db, null!, context, new LookupStore(provider, context)))
            .BuildServiceProvider();
        var service = services.GetRequiredService<IDatasetService>();

        var inserted = await service.InsertDatasetAsync(new DatasetDto
        {
            ProjectId = 8, Name = "AE", Label = "Adverse Events", IsTemplate = true
        });
        Assert.True(inserted.IsTemplate);
        var loaded = Assert.Single(await service.GetAllDatasetsAsync());
        Assert.Equal(inserted.Id, loaded.Id);
        Assert.True(loaded.IsTemplate);

        loaded.Label = "Updated label";
        Assert.Equal(1, await service.UpdateDatasetAsync(loaded));
        loaded = Assert.Single(await service.GetAllDatasetsAsync());
        Assert.Equal("Updated label", loaded.Label);
        Assert.True(loaded.IsTemplate);

        loaded.Label = "Batch updated label";
        await service.SaveDatasetsAsync([loaded, new DatasetDto { ProjectId = 8, Name = "DM", IsTemplate = true }]);
        var saved = await service.GetAllDatasetsAsync();
        Assert.Equal(2, saved.Count);
        Assert.Equal("Batch updated label", Assert.Single(saved, row => row.Id == loaded.Id).Label);
        Assert.All(saved, row => Assert.True(row.IsTemplate));
    }

    [Fact]
    public async Task DatasetNavigationValidationUsesOneVariableReadAndRefreshesAfterEdits()
    {
        using var db = new SqlSugarScope([
            new ConnectionConfig { ConfigId = "project", DbType = DbType.Sqlite, ConnectionString = "Data Source=:memory:" },
            new ConnectionConfig { ConfigId = "setting", DbType = DbType.Sqlite, ConnectionString = "Data Source=:memory:" }
        ]);
        var projectDb = db.GetConnectionScope("project");
        projectDb.CodeFirst.InitTables<Dataset, Variable, Comment>();
        db.GetConnectionScope("setting").CodeFirst.InitTables<DatasetTemplate>();
        projectDb.Insertable(new[]
        {
            new Dataset { ProjectId = 8, Name = "AE", KeyVariables = "USUBJID" },
            new Dataset { ProjectId = 8, Name = "SUPPAE", KeyVariables = "USUBJID" },
            new Dataset { ProjectId = 8, Name = "SUPPVS", KeyVariables = "USUBJID" },
            new Dataset { ProjectId = 9, Name = "VS" }
        }).ExecuteCommand();
        projectDb.Insertable(new[]
        {
            new Variable { ProjectId = 8, DatasetName = "AE", VariableName = "USUBJID" },
            new Variable { ProjectId = 8, DatasetName = "SUPPAE", VariableName = "USUBJID" },
            new Variable { ProjectId = 9, DatasetName = "SUPPVS", VariableName = "USUBJID" }
        }).ExecuteCommand();

        var context = new CurrentProjectService { CurrentProject = new Project { Id = 8 } };
        var datasets = await new DatasetService(db, null!, context, null!).GetAllDatasetsAsync();
        var validator = new PatChes.Validations.DatasetValidator(db);
        var queries = new List<string>();
        projectDb.Aop.OnLogExecuting = (sql, _) => queries.Add(sql);
        await validator.ValidateNavigationRowsAsync(datasets, CancellationToken.None);
        Assert.Contains("FROM [Variable]", Assert.Single(queries), StringComparison.Ordinal);
        Assert.False(datasets[0].Errors.ContainsKey(nameof(DatasetDto.KeyVariables)));
        Assert.False(datasets[1].Errors.ContainsKey(nameof(DatasetDto.Name)));
        Assert.Contains(datasets[2].Errors[nameof(DatasetDto.Name)], error => error.Message.Contains("VS is not in this project"));
        Assert.Contains(datasets[2].Errors[nameof(DatasetDto.KeyVariables)], error => error.Message.Contains("USUBJID"));

        projectDb.Insertable(new Variable { ProjectId = 8, DatasetName = "SUPPVS", VariableName = "USUBJID" }).ExecuteCommand();
        await validator.ValidateNavigationRowsAsync(datasets, CancellationToken.None);
        Assert.False(datasets[2].Errors.ContainsKey(nameof(DatasetDto.KeyVariables)));
    }

    [Fact]
    public async Task ScheduledLookupsReadCommittedDataFromLatestProjectAndType()
    {
        var path = Path.GetTempFileName();
        try
        {
            using var db = new AotSqlSugarScope([
                new ConnectionConfig
                {
                    ConfigId = "project", DbType = DbType.Sqlite, IsAutoCloseConnection = true,
                    ConnectionString = $"Data Source={path};Pooling=False"
                }
            ]);
            var projectDb = db.GetConnectionScope("project");
            projectDb.CodeFirst.InitTables(typeof(Comment), typeof(Method), typeof(CodeList), typeof(Term),
                typeof(PatChes.Models.Dictionary), typeof(Dataset), typeof(Document));
            projectDb.Insertable(new[]
            {
                new Comment { ProjectId = 8, UniqueId = "old-project" },
                new Comment { ProjectId = 12, UniqueId = "old-type" },
                new Comment { ProjectId = 12, CdiscDataType = CdiscDataType.Adam, UniqueId = "target", Description = "committed" }
            }).ExecuteCommand();

            var context = new CurrentProjectService();
            using var services = new ServiceCollection()
                .AddSingleton<ICommentService>(new CommentService(db, null!, context, null!))
                .AddSingleton<IMethodService>(new MethodService(db, null!, context, null!, null!))
                .AddSingleton<ICodeListService>(new CodeListService(db, null!, context, null!))
                .AddSingleton<IDictionaryService>(new DictionaryService(db, context, null!, null!))
                .AddSingleton<IDatasetService>(new DatasetService(db, null!, context, null!))
                .AddSingleton<IDocumentService>(new DocumentService(db, context, null!))
                .BuildServiceProvider();
            var store = new LookupStore(services, context);
            var received = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            WeakReferenceMessenger.Default.Register<DefineDataChangedMessage>(received, (_, message) =>
            {
                if (message.Reason == DefineDataChangeReason.LookupRefreshed && store.CommentsByUniqueId.TryGetValue("target", out var comment))
                    received.TrySetResult(comment.Description);
            });

            projectDb.Ado.BeginTran();
            try
            {
                projectDb.Updateable<Comment>().SetColumns(row => row.Description == "uncommitted")
                    .Where(row => row.UniqueId == "target").ExecuteCommand();
                context.CurrentProject = new Project { Id = 8 };
                context.CurrentProject = new Project { Id = 12 };
                context.CdiscDataType = CdiscDataType.Adam;

                Assert.Equal("committed", await received.Task.WaitAsync(TimeSpan.FromSeconds(10)));
                Assert.Equal("target", Assert.Single(store.CommentsByUniqueId).Key);
                Assert.Equal("uncommitted", projectDb.Queryable<Comment>().Where(row => row.UniqueId == "target").Single().Description);
            }
            finally
            {
                projectDb.Ado.RollbackTran();
                WeakReferenceMessenger.Default.UnregisterAll(received);
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task IssuesAreScopedAndOrderedBySeverityThenMostRecentlyUpdated()
    {
        using var db = new SqlSugarScope(new ConnectionConfig
        {
            ConfigId = "project", DbType = DbType.Sqlite, ConnectionString = "Data Source=:memory:"
        });
        var projectDb = db.GetConnectionScope("project");
        projectDb.CodeFirst.InitTables<Issue>();
        var date = new DateTime(2026, 4, 3, 12, 0, 0, DateTimeKind.Utc);
        Insert("Warning", 4);
        Insert("Error", 1);
        Insert("Error", 2);
        Insert(null, 3);
        Insert("Error", 8, project: 10);
        Insert("Error", 9, type: CdiscDataType.Adam);
        var rows = await new IssueService(db).GetProjectIssuesAsync(8, CdiscDataType.Sdtm);
        Assert.Equal(new[] { 2, 1, 4, 3 }, rows.Select(row => row.EntityId));
        Assert.Equal(date.AddDays(2), rows[0].UpdatedAt);
        Assert.Equal(date, rows[0].CreatedAt);
        Assert.Equal("E2", rows[0].IssueCode);
        Assert.Null(rows[^1].Severity);

        void Insert(string? severity, int day, int project = 8, CdiscDataType type = CdiscDataType.Sdtm) =>
            projectDb.Insertable(new Issue
            {
                ProjectId = project, CdiscDataType = type, EntityId = day, EntityType = nameof(DocumentDto), PropertyName = "Title",
                ErrorMessage = "Example issue", IssueCode = $"E{day}", Severity = severity, CreatedAt = date, UpdatedAt = date.AddDays(day)
            }).ExecuteCommand();
    }
}

public sealed class ValueLevelQueryTests
{
    [Fact]
    public async Task ValueLevelDtosMatchIncludesWithOptionalAssociationsAndStoredClauses()
    {
        using var db = new SqlSugarScope([
            new ConnectionConfig { ConfigId = "project", DbType = DbType.Sqlite, ConnectionString = "Data Source=:memory:" },
            new ConnectionConfig { ConfigId = "setting", DbType = DbType.Sqlite, ConnectionString = "Data Source=:memory:" }
        ]);
        var projectDb = db.GetConnectionScope("project");
        projectDb.CodeFirst.InitTables(typeof(ValueLevel), typeof(WhereClause), typeof(PatChes.Models.Dataset),
            typeof(Variable), typeof(Comment), typeof(Method), typeof(CodeList), typeof(PatChes.Models.Dictionary));
        var datasetId = projectDb.Insertable(new PatChes.Models.Dataset
        {
            Name = "DS", Label = "Disposition", HasErrors = true, ProjectId = 8
        }).ExecuteReturnIdentity();
        var listId = projectDb.Insertable(new CodeList
        {
            UniqueId = "list", Code = "C123", Name = "Terminology", ProjectId = 8
        }).ExecuteReturnIdentity();
        var methodId = projectDb.Insertable(new Method
        {
            UniqueId = "method", ExpressionCode = "code", IsUniqueIdDuplicate = true, ProjectId = 8
        }).ExecuteReturnIdentity();
        var commentId = projectDb.Insertable(new Comment
        {
            UniqueId = "comment", Description = "note", Pages = "10", ProjectId = 12, CdiscDataType = CdiscDataType.Adam
        }).ExecuteReturnIdentity();
        var dictionaryId = projectDb.Insertable(new PatChes.Models.Dictionary
        {
            UniqueId = "dictionary", DictionaryName = "Dictionary", Version = "2.0", ProjectId = 8
        }).ExecuteReturnIdentity();
        var variableId = projectDb.Insertable(new Variable
        {
            DatasetId = datasetId, DatasetName = "DS", VariableName = "DSDECOD", Origin = "Assigned",
            CodeListId = listId, CodeListUniqueId = "list", Label = "Term", Length = 40,
            DeveloperNotes = "variable notes", ProjectId = 8
        }).ExecuteReturnIdentity();

        int Insert(ValueLevel row) => projectDb.Insertable(row).ExecuteReturnIdentity();
        var linkedId = Insert(new ValueLevel
        {
            ProjectId = 8, Order = 2, Dataset = "DS", DatasetId = datasetId, Variable = "DSDECOD", VariableId = variableId,
            WhereClause = "DSDECOD IN ('ONE', 'TWO') OR DSCAT EQ 'THREE'", Label = "Level", Type = "text",
            Length = 40, Digits = 0, Format = "fmt", Mandatory = "No", CodeListId = listId, CodeListUniqueId = "raw-list",
            DictionaryId = dictionaryId, DictionaryUniqueId = "raw-dict", Origin = "Assigned", Source = "Sponsor",
            Pages = "1 2", MethodId = methodId, MethodUniqueId = "raw-method", Predecessor = "from",
            CommentId = commentId, CommentUniqueId = "raw-comment", DeveloperNotes = "notes"
        });
        var errorId = Insert(new ValueLevel
        {
            ProjectId = 8, DatasetId = datasetId, VariableId = variableId, CodeListId = listId,
            DictionaryId = dictionaryId, MethodId = methodId, CommentId = commentId, HasErrors = true
        });
        var missingId = Insert(new ValueLevel { ProjectId = 8, Label = "", VariableId = 999, MethodId = 999 });
        var otherTypeId = Insert(new ValueLevel { ProjectId = 8, CdiscDataType = CdiscDataType.Adam });
        var otherProjectId = Insert(new ValueLevel { ProjectId = 12 });
        projectDb.Ado.ExecuteCommand("UPDATE [ValueLevel] SET CommentId = NULL WHERE Id = @id", new SugarParameter("@id", missingId));
        projectDb.Insertable(new[]
        {
            new WhereClause { ValueLevelId = linkedId, Variable = "DSDECOD", VariableId = variableId, Comparator = "IN", Values = "ONE, TWO" },
            new WhereClause { ValueLevelId = linkedId, Variable = "DSCAT", VariableId = 999, Comparator = "EQ", Values = "THREE" },
            new WhereClause { ValueLevelId = errorId, Variable = "DSDECOD", VariableId = variableId, Comparator = "EQ", Values = "FOUR" },
            new WhereClause { ValueLevelId = otherProjectId, Comparator = "EQ", Values = "other project" },
            new WhereClause { ValueLevelId = otherTypeId, Comparator = "EQ", Values = "other type" }
        }).ExecuteCommand();

        var context = new CurrentProjectService { CurrentProject = new Project { Id = 8 } };
        var service = new ValueLevelService(db, null!, context);
        var expected = await projectDb.Queryable<ValueLevel>().Includes(x => x.CodeList).Includes(x => x.Dictionary)
            .Includes(x => x.Method).Includes(x => x.Comment).Includes(x => x.DatasetEntity).Includes(x => x.VariableEntity)
            .Includes(x => x.WhereClauses, x => x.VariableEntity, x => x.CodeList)
            .Where(x => x.ProjectId == 8 && x.CdiscDataType == CdiscDataType.Sdtm).ToListAsync();
        var actual = (await service.GetAllValueLevelDtosAsync()).ToDictionary(row => row.Id);
        Assert.Equal(expected.Select(row => row.Id).Order(), actual.Keys.Order());
        foreach (var entity in expected)
        {
            var dto = actual[entity.Id];
            foreach (var property in typeof(ValueLevel).GetProperties().Where(p => p.Name != nameof(ValueLevel.WhereClauses)))
            {
                var value = typeof(ValueLevelDto).GetProperty(property.Name)!.GetValue(dto);
                Assert.Equivalent(property.GetValue(entity), value, strict: true);
            }

            if (entity.WhereClauses is null)
            {
                Assert.Null(dto.WhereClauses);
                continue;
            }

            Assert.NotNull(dto.WhereClauses);
            Assert.Equal(entity.WhereClauses.Select(clause => clause.Id), dto.WhereClauses.Select(clause => clause.Id));
            foreach (var (clause, clauseDto) in entity.WhereClauses.Zip(dto.WhereClauses))
            {
                foreach (var property in typeof(WhereClause).GetProperties())
                    Assert.Equivalent(property.GetValue(clause), typeof(WhereClauseDto).GetProperty(property.Name)!.GetValue(clauseDto), strict: true);
            }
        }

        var linked = actual[linkedId];
        var withError = actual[errorId];
        Assert.Same(linked.DatasetEntity, withError.DatasetEntity);
        Assert.Same(linked.VariableEntity, withError.VariableEntity);
        Assert.Same(linked.CodeList, withError.CodeList);
        Assert.Same(linked.Dictionary, withError.Dictionary);
        Assert.Same(linked.Method, withError.Method);
        Assert.Same(linked.Comment, withError.Comment);
        Assert.Null(linked.VariableEntity?.CodeList);
        Assert.Same(linked.WhereClauses![0].VariableEntity, withError.WhereClauses![0].VariableEntity);
        Assert.Equal(listId, linked.WhereClauses[0].VariableEntity?.CodeList?.Id);
        Assert.Null(linked.WhereClauses[1].VariableEntity);
        Assert.Equal(0, actual[missingId].CommentId);
        Assert.Null(actual[missingId].Method);
        Assert.Null(actual[missingId].VariableEntity);

        var withoutErrors = (await service.GetAllValueLevelDtosWithoutErrorAsync()).OrderBy(row => row.Id).ToArray();
        Assert.Equal(new[] { linkedId, missingId }, withoutErrors.Select(row => row.Id));
        Assert.Null(withoutErrors[0].DatasetEntity);
        Assert.Null(withoutErrors[0].VariableEntity);
        Assert.Equal(2, withoutErrors[0].WhereClauses?.Count);
        Assert.All(withoutErrors[0].WhereClauses!, clause => Assert.Null(clause.VariableEntity));
        Assert.Equal(listId, withoutErrors[0].CodeList?.Id);

        context.CdiscDataType = CdiscDataType.Adam;
        Assert.Equal(otherTypeId, Assert.Single(await service.GetAllValueLevelDtosAsync()).Id);
        context.CdiscDataType = CdiscDataType.Sdtm;
        context.CurrentProject = new Project { Id = 12 };
        Assert.Equal(otherProjectId, Assert.Single(await service.GetAllValueLevelDtosAsync()).Id);
        context.CurrentProject = null;
        Assert.Empty(await service.GetAllValueLevelDtosAsync());
    }
}

public sealed class VariableQueryTests
{
    [Fact]
    public async Task VariableDtosMatchEntityQueryWithOptionalAssociationsAndFilters()
    {
        using var db = new SqlSugarScope(new ConnectionConfig
        {
            ConfigId = "project", DbType = DbType.Sqlite, ConnectionString = "Data Source=:memory:"
        });
        var projectDb = db.GetConnectionScope("project");
        projectDb.CodeFirst.InitTables<Variable, Comment, Method, CodeList, PatChes.Models.Dictionary>();
        var commentId = projectDb.Insertable(new Comment
        {
            ProjectId = 12, CdiscDataType = CdiscDataType.Adam, UniqueId = "comment", Description = "Explanatory note",
            DocumentId = 41, DocumentUniqueId = "document", Pages = "4-5", HasErrors = true
        }).ExecuteReturnIdentity();
        var methodId = projectDb.Insertable(new Method
        {
            ProjectId = 8, CdiscDataType = CdiscDataType.Adam, UniqueId = "method", Name = "algorithm", Type = "Computation",
            Description = "description", ExpressionContext = "context", ExpressionCode = "code", Pages = "8",
            DocumentId = 42, DocumentUniqueId = "method-document", HasErrors = true, IsUniqueIdDuplicate = true
        }).ExecuteReturnIdentity();
        var codeListId = projectDb.Insertable(new CodeList
        {
            ProjectId = 8, CdiscDataType = CdiscDataType.Adam, UniqueId = "list", Name = "Terms", Code = "C123",
            CodeListRef = "ref", Type = "text", Terminology = "ct", CommentId = commentId,
            CommentUniqueId = "list-comment", DeveloperNotes = "internal", HasErrors = true
        }).ExecuteReturnIdentity();
        var dictionaryId = projectDb.Insertable(new PatChes.Models.Dictionary
        {
            ProjectId = 8, CdiscDataType = CdiscDataType.Adam, UniqueId = "dict", Name = "name", DataType = "text",
            DictionaryName = "dictionary name", Version = "2.0", HasErrors = true
        }).ExecuteReturnIdentity();
        int Insert(Variable row) => projectDb.Insertable(row).ExecuteReturnIdentity();

        var linkedId = Insert(new Variable
        {
            ProjectId = 8, DatasetId = 17, Order = 3, DatasetName = "AE", VariableName = "AETERM", Label = "label",
            DataType = "text", Length = 200, SignificantDigits = 0, Format = "format", Mandatory = "Yes",
            AssignedValue = "assigned", CodeListId = codeListId, CodeListUniqueId = "raw-list", Common = "common",
            Origin = "Assigned", Source = "Sponsor", Pages = "7", MethodId = methodId, MethodUniqueId = "raw-method",
            DictionaryId = dictionaryId, DictionaryUniqueId = "raw-dict", Predecessor = "predecessor", Role = "role",
            HasNoData = "No", CommentId = commentId, CommentUniqueId = "raw-comment", Core = "Required",
            DefaultCodeList = "default", DeveloperNotes = "notes"
        });
        Insert(new Variable
        {
            ProjectId = 8, VariableName = "AEDECOD", CommentId = commentId, MethodId = methodId,
            CodeListId = codeListId, DictionaryId = dictionaryId, HasErrors = true
        });
        var unlinkedId = Insert(new Variable { ProjectId = 8, Label = "", MethodId = 999, DictionaryId = 999, CodeListId = 999 });
        var otherTypeId = Insert(new Variable { ProjectId = 8, CdiscDataType = CdiscDataType.Adam });
        var otherProjectId = Insert(new Variable { ProjectId = 12 });
        projectDb.Ado.ExecuteCommand("UPDATE [Variable] SET CommentId = NULL WHERE Id = @id", new SugarParameter("@id", unlinkedId));

        var context = new CurrentProjectService { CurrentProject = new Project { Id = 8 } };
        var service = new VariableService(db, context);
        var expected = await projectDb.Queryable<Variable>().Includes(x => x.Comment).Includes(x => x.Method)
            .Includes(x => x.CodeList).Includes(x => x.Dictionary)
            .Where(x => x.ProjectId == 8 && x.CdiscDataType == CdiscDataType.Sdtm).ToListAsync();
        var actual = (await service.GetAllVariableDtosAsync()).OrderBy(row => row.Id).ToArray();
        Assert.Equal(expected.OrderBy(row => row.Id).Select(row => row.Id), actual.Select(row => row.Id));
        foreach (var entity in expected)
        {
            var dto = Assert.Single(actual, row => row.Id == entity.Id);
            foreach (var property in typeof(Variable).GetProperties().Where(p => p.Name != nameof(Variable.IsPremVariable)))
            {
                var value = typeof(VariableDto).GetProperty(property.Name)!.GetValue(dto);
                Assert.Equivalent(property.GetValue(entity), value, strict: true);
            }
        }

        Assert.Equal(linkedId, actual[0].Id);
        Assert.True(actual[0].Method?.IsUniqueIdDuplicate);
        Assert.Same(actual[0].Method, actual[1].Method);
        Assert.Same(actual[0].Comment, actual[1].Comment);
        Assert.Same(actual[0].CodeList, actual[1].CodeList);
        Assert.Same(actual[0].Dictionary, actual[1].Dictionary);
        Assert.Null(actual[0].CodeList?.Terms);
        Assert.Null(actual[0].Comment?.Document);
        Assert.True(actual[2].CodeListOrDictionaryEmpty);
        Assert.Null(actual[2].Method);
        Assert.Null(actual[2].Comment);
        Assert.Equal(0, actual[2].CommentId);
        Assert.Equal(999, actual[2].MethodId);
        Assert.Null(actual[2].Length);
        Assert.Equal("", actual[2].Label);
        Assert.Equal(new[] { linkedId, unlinkedId }, (await service.GetAllVariableDtosWithoutErrorAsync()).Select(row => row.Id).Order());

        context.CdiscDataType = CdiscDataType.Adam;
        Assert.Equal(otherTypeId, Assert.Single(await service.GetAllVariableDtosAsync()).Id);
        context.CdiscDataType = CdiscDataType.Sdtm;
        context.CurrentProject = new Project { Id = 12 };
        Assert.Equal(otherProjectId, Assert.Single(await service.GetAllVariableDtosAsync()).Id);
        context.CurrentProject = null;
        Assert.Empty(await service.GetAllVariableDtosAsync());
    }

    [Fact]
    public async Task TemplateDefinitionsPreserveNormalizedKeysAndDuplicateRules()
    {
        using var db = new SqlSugarScope([
            new ConnectionConfig { ConfigId = "project", DbType = DbType.Sqlite, ConnectionString = "Data Source=:memory:" },
            new ConnectionConfig { ConfigId = "setting", DbType = DbType.Sqlite, ConnectionString = "Data Source=:memory:" }
        ]);
        var settingDb = db.GetConnectionScope("setting");
        settingDb.CodeFirst.InitTables<VariableTemplate>();
        settingDb.Insertable(new[]
        {
            Template(" ae ", " Aeterm ", " Zebra ", " Required "),
            Template("AE", "aeterm", " Alpha ", "required"),
            Template("AE", "AETERM", "\t", "Expected"),
            Template("AE", "AETERM", null, null),
            Template("AE", "AETERM", "", "   "),
            Template("LB", "LBORRES", "\t", null),
            Template(" ", "AETERM", "Invalid", null),
            Template(null, "AETERM", "Invalid", null),
            Template("AE", "\t", "Invalid", null),
            Template("AE", null, "Invalid", null),
            Template("AE", "AETERM", "ADaM", "Permissible", CdiscDataType.Adam)
        }).ExecuteCommand();

        var service = new VariableService(db, new CurrentProjectService());
        var definitions = await service.GetTemplateVariableDefinitionsAsync(CdiscDataType.Sdtm);
        var ae = new TemplateVariableKey("AE", "AETERM");
        Assert.Equal(2, definitions.Count);
        Assert.Equal("Alpha", definitions[ae].Label);
        Assert.Equal(new[] { "", "Expected", "Required" }, definitions[ae].Cores);
        Assert.Null(definitions[new TemplateVariableKey("LB", "LBORRES")].Label);
        var adam = await service.GetTemplateVariableDefinitionsAsync(CdiscDataType.Adam);
        Assert.Single(adam);
        Assert.Equal("ADaM", adam[ae].Label);
        Assert.Equal(new[] { "Permissible" }, adam[ae].Cores);

        settingDb.Insertable(Template("AE", "AETERM", " AAA ", "Permissible")).ExecuteCommand();
        Assert.Equal("AAA", (await service.GetTemplateVariableDefinitionsAsync(CdiscDataType.Sdtm))[ae].Label);

        static VariableTemplate Template(string? dataset, string? variable, string? label, string? core,
            CdiscDataType type = CdiscDataType.Sdtm) => new()
            { DatasetName = dataset, VariableName = variable, Label = label, Core = core, CdiscDataType = type };
    }
}
