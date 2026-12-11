using System.Globalization;
using AsyncNavigation.Abstractions;
using AsyncNavigation.Core;
using AtomUI;
using AtomUI.Controls;
using AtomUI.Controls.Data;
using AtomUI.DesignLanguages.AntDesign;
using AtomUI.Desktop.Controls;
using AtomUI.Desktop.Controls.Themes.AntDesign;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LiteDB;
using PatChes.Controls;
using PatChes.Controls.DataGrid;
using PatChes.Models;
using PatChes.Models.AutoCompleteOption;
using PatChes.Models.Enums;
using PatChes.Models.Settings;
using PatChes.Services;
using PatChes.Services.Interface;
using PatChes.ViewModels;
using PatChes.ViewModels.Dialogs;
using PatChes.Views;
using PatChes.Views.Dialogs;
using SqlSugar;
using AtomComboBox = AtomUI.Desktop.Controls.ComboBox;
using AtomIconButton = AtomUI.Desktop.Controls.IconButton;
using DataGrid = PatChes.Controls.DataGrid.DataGrid;
using DataGridCell = PatChes.Controls.DataGrid.DataGridCell;
using DataGridTextColumn = PatChes.Controls.DataGrid.DataGridTextColumn;
using TextBox = Avalonia.Controls.TextBox;
using Window = AtomUI.Desktop.Controls.Window;
using AtomLineEdit = AtomUI.Desktop.Controls.LineEdit;
using AtomNumericUpDown = AtomUI.Desktop.Controls.NumericUpDown;

namespace PatChes.Xpt.Tests;

public sealed class TrialDesignHeadlessFixture : IDisposable
{
    public HeadlessUnitTestSession Session { get; } = HeadlessUnitTestSession.StartNew(typeof(TrialDesignTestApp));
    public void Dispose() => Session.Dispose();
}

// Headless sessions use process-wide Avalonia and AtomUI state.
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class HeadlessUiCollection : ICollectionFixture<TrialDesignHeadlessFixture>
{
    public const string Name = "Headless UI";
}

[Collection(HeadlessUiCollection.Name)]
public sealed class TrialDesignStoreTests(TrialDesignHeadlessFixture headless)
{
    [Fact]
    public void DraftsAreIsolatedByProjectAndAnEmptyDraftRemainsSaved()
    {
        using var databaseStream = new MemoryStream();
        using var database = new LiteDatabase(databaseStream);
        var store = new TrialDesignStore(database, reader: null!);
        IReadOnlyDictionary<string, string>[] rows =
        [
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["TSPARMCD"] = "STYPE",
                ["TSVAL"] = "INTERVENTIONAL"
            }
        ];

        store.SaveDraft(101, rows);

        Assert.Null(store.ReadDraft(102));
        var restored = Assert.Single(store.ReadDraft(101)!);
        Assert.Equal("STYPE", restored["TSPARMCD"]);
        Assert.Equal("INTERVENTIONAL", restored["TSVAL"]);

        store.SaveDraft(101, []);

        Assert.NotNull(store.ReadDraft(101));
        Assert.Empty(store.ReadDraft(101)!);
    }

    [Fact]
    public async Task SourceUsesNewestTsAttachmentOnlyForTheCurrentProject()
    {
        using var databaseStream = new MemoryStream();
        using var database = new LiteDatabase(databaseStream);
        using var sql = new SqlSugarClient(new ConnectionConfig { DbType = DbType.Sqlite, ConnectionString = "Data Source=:memory:" });
        var store = new TrialDesignStore(database, new SdtmXptImportService(database, sql));
        AddAttachment(101, "ts.xpt", 0, "Old");
        AddAttachment(101, "TS.XPT", 1, "Latest");
        AddAttachment(101, "dm.xpt", 2, "Other domain");
        AddAttachment(102, "ts.xpt", 2, "Other project");
        Assert.Equal("Latest", Assert.Single((await store.ReadSourceAsync(101, default))!)["TSVAL"]);
        Assert.Equal("Other project", Assert.Single((await store.ReadSourceAsync(102, default))!)["TSVAL"]);
        Assert.Null(await store.ReadSourceAsync(103, default));
        using var catalogDb = OpenCatalogDb();
        var editor = CreateEditor(101, store, catalogDb);
        await editor.OnNavigatedToAsync(null!);
        Assert.Equal(39, editor.Rows.Count);
        Assert.Equal("Continuation", Assert.Single(editor.Rows, row => !row.IsRequired).Val1);
        Assert.All(editor.Rows, row => Assert.Equal("TEST", row.StudyId));
        await editor.OnNavigatedFromAsync(null!);

        void AddAttachment(int projectId, string name, int day, string value)
        {
            using var payload = new MemoryStream(TrialDesignXptWriter.Write([new Dictionary<string, string>
            {
                ["STUDYID"] = "TEST", ["DOMAIN"] = "TS", ["TSSEQ"] = "1", ["TSPARMCD"] = "TEST",
                ["TSPARM"] = "Trial parameter", ["TSVAL"] = value, ["TSVAL1"] = "Continuation"
            }]));
            var file = new ProjectFile
            {
                ProjectId = projectId, FileName = name, FileType = ProjectFileType.Sdtm,
                UploadedAt = new DateTime(2025, 1, 1).AddDays(day), StorageId = ObjectId.NewObjectId(), Size = payload.Length
            };
            database.FileStorage.Upload(file.StorageId.ToString(), name, payload);
            database.GetCollection<ProjectFile>("project_files").Insert(file);
        }
    }

    [Fact]
    public async Task CatalogUsesProjectValueLevelsAndFiltersByTheCompleteTerminologyTuple()
    {
        using var db = OpenCatalogDb();
        var project = db.GetConnectionScope("project");
        var setting = db.GetConnectionScope("setting");
        setting.Insertable(new VariableCodeList { VariableName = "TS.TSVAL.TSPARMCD.EQ.TEST", CodeListRef = "CL.DEFAULT" }).ExecuteCommand();
        setting.Insertable(new CodeListTerm { CodeListRef = "CL.DEFAULT", CodeValue = "Default term", Code = "C100" }).ExecuteCommand();
        var listId = project.Insertable(new CodeList
        {
            ProjectId = 101, CdiscDataType = CdiscDataType.Sdtm, UniqueId = "CL.TEST", Terminology = "CDISC SDTM 2024-03-29"
        }).ExecuteReturnIdentity();
        project.Insertable(new[]
        {
            new Term { ProjectId = 101, CdiscDataType = CdiscDataType.Sdtm, CodeListId = listId, Name = "Same", Code = "C101" },
            new Term { ProjectId = 101, CdiscDataType = CdiscDataType.Sdtm, CodeListId = listId, Name = "Same", Code = "C102" },
            new Term { ProjectId = 102, CdiscDataType = CdiscDataType.Sdtm, CodeListId = listId, Name = "Private", Code = "C103" }
        }).ExecuteCommand();
        var levelId = project.Insertable(new ValueLevel
        {
            ProjectId = 101, CdiscDataType = CdiscDataType.Sdtm, Dataset = "TS", Variable = "TSVAL",
            CodeListUniqueId = "CL.TEST", WhereClause = "TSPARMCD EQ IGNORED"
        }).ExecuteReturnIdentity();
        project.Insertable(new[]
        {
            new WhereClause { ValueLevelId = levelId, Variable = "TSPARMCD", Comparator = "IN", Values = "'TEST', 'ALT'" },
            new WhereClause { ValueLevelId = levelId, Variable = "TSGRPID", Comparator = "EQ", Values = "ONE" }
        }).ExecuteCommand();
        var catalogService = new TrialDesignCatalogService(db);
        var catalog = await catalogService.LoadAsync(101,
        [new Dictionary<string, string> { ["TSPARMCD"] = "TEST", ["TSVAL"] = "Same", ["TSVALCD"] = "C101", ["TSVCDREF"] = "CDISC", ["TSVCDVER"] = "2023-12-15" }]);
        var row = new TrialDesignRow(catalog, new Dictionary<string, string> { ["TSPARMCD"] = "TEST" });

        Assert.Equal("Default term", Assert.Single(row.ValueOptions).Value);
        Assert.DoesNotContain("IGNORED", catalog.ParameterCodes);
        row.GroupId = "ONE";
        Assert.Contains("ALT", catalog.ParameterCodes);
        Assert.Equal(3, row.ValueOptions.Count);
        Assert.Equal(3, row.ValueOptions.Select(term => term.Label).Distinct().Count());
        var c102 = Assert.Single(row.ValueOptions, term => term.Code == "C102");
        row.SelectedValue = c102;
        Assert.Equal(("Same", "C102", "CDISC CT", "2024-03-29"), (row.Val, row.ValCode, row.Ref, row.Version));
        Assert.Equal(["C101", "C102"], row.ValueOptions.Select(term => term.Code).ToArray());
        var c101 = Assert.Single(row.ValueOptions, term => term.Code == "C101");
        row.SelectedValue = c101;
        Assert.Equal(("Same", "C101", "CDISC CT", "2024-03-29"), (row.Val, row.ValCode, row.Ref, row.Version));
        row.Ref = "Other";
        Assert.Empty(row.ValueOptions);
        row.Ref = "CDISC";
        row.Version = "2023-12-15";
        var observedOnly = Assert.Single(row.ValueOptions); // The observed release applies to C101 only.
        Assert.Equal(("C101", "2023-12-15"), (observedOnly.Code, observedOnly.Version));

        var second = new TrialDesignRow(await catalogService.LoadAsync(102, []), row.Snapshot());
        second.ValCode = second.Ref = second.Version = "";
        var builtIn = Assert.Single(second.ValueOptions);
        Assert.Equal("Default term", builtIn.Value);
        Assert.Equal("CDISC CT", builtIn.Reference);
        Assert.Empty(builtIn.Version);
    }

    [Fact]
    public async Task ExternalDictionaryOptionsPreserveUnmatchedInputAndFillOnlyObservedVersions()
    {
        using var db = OpenCatalogDb();
        var project = db.GetConnectionScope("project");
        var dictionaryId = project.Insertable(new PatChes.Models.Dictionary
        {
            ProjectId = 101, CdiscDataType = CdiscDataType.Sdtm, Name = "Example Dictionary", DictionaryName = "EXD", Version = "Different release"
        }).ExecuteReturnIdentity();
        project.Insertable(new ValueLevel
        {
            ProjectId = 101, CdiscDataType = CdiscDataType.Sdtm, Dataset = "TS", Variable = "TSVAL",
            DictionaryId = dictionaryId, WhereClause = "TSPARMCD EQ 'EXTERNAL'"
        }).ExecuteCommand();
        var catalog = await new TrialDesignCatalogService(db).LoadAsync(101,
        [Reference("Known", "K-001", "EXD", "1.2"), Reference("Other", "K-002", "OTHER", "2.3")]);
        var values = Reference("Known", "", "", "");
        values["TSVAL2"] = "Continuation";
        values["TSVAL3"] = "Unexposed continuation";
        var row = new TrialDesignRow(catalog, values);
        var term = Assert.Single(row.ValueOptions);
        Assert.Null(row.SelectedValue); // A matching label alone does not establish terminology.
        Assert.False(row.UseValueList);
        row.ToggleValueEditorCommand.Execute(null);
        Assert.True(row.UseValueList);
        Assert.Equal(values.OrderBy(cell => cell.Key), row.Snapshot().OrderBy(cell => cell.Key));
        row.ToggleValueEditorCommand.Execute(null);
        row.Val = "Manually entered";
        row.SelectedValue = null;
        Assert.Equal("Manually entered", row.Val);
        row.Val = "";
        row.ValNF = "UNK";
        Assert.False(row.UseValueList);
        row.SelectedValue = term;
        Assert.Equal(("Known", "K-001", "EXD", "1.2", ""), (row.Val, row.ValCode, row.Ref, row.Version, row.ValNF));
        Assert.Equal("Continuation", row.Val2);
        Assert.Equal("Unexposed continuation", row.Snapshot()["TSVAL3"]);

        static Dictionary<string, string> Reference(string value, string code, string reference, string version) => new()
        { ["TSPARMCD"] = "EXTERNAL", ["TSVAL"] = value, ["TSVALCD"] = code, ["TSVCDREF"] = reference, ["TSVCDVER"] = version };
    }

    [Fact]
    public async Task NewEditorProtectsRequiredPresetsAndExportsOnlyCompletedOptionalPresets()
    {
        using var files = new LiteDatabase(new MemoryStream());
        using var db = OpenCatalogDb();
        var store = new TrialDesignStore(files, reader: null!);
        var editor = CreateEditor(101, store, db);
        await editor.OnNavigatedToAsync(null!);

        Assert.True(editor.IsReady);
        Assert.Contains("129", editor.StatusText);
        Assert.Equal(129, editor.Rows.Count);
        Assert.Equal(129, editor.Rows.Select(row => row.ParmCode).Distinct().Count());
        Assert.Equal(38, editor.Rows.Count(row => row.IsRequired));
        Assert.Equal(91, editor.Rows.Count(row => !row.IsRequired));
        Assert.All(editor.Rows, row => Assert.Equal("1", row.Seq));
        Assert.All(editor.Rows, row => Assert.False(string.IsNullOrWhiteSpace(row.Parm)));
        var applcnt = Assert.Single(editor.Rows, row => row.ParmCode == "APPLCNT");
        editor.AddRowCommand.Execute(null);
        var added = editor.Rows[^1];
        Assert.Equal("1", added.Seq);
        Assert.Equal("", added.Parm); // TSPARM is read-only in the grid and follows TSPARMCD.
        added.ParmCode = "APPLCNT";
        Assert.Equal("2", added.Seq);
        Assert.Equal(applcnt.Parm, added.Parm);
        added.ParmCode = "BRDNAIND";
        Assert.Equal("2", added.Seq);
        added.ParmCode = "CUSTOM";
        Assert.Equal("1", added.Seq);
        editor.RemoveRowCommand.Execute(added);

        var required = Assert.Single(editor.Rows, row => row.ParmCode == "STYPE");
        Assert.True(required.IsRequired);
        Assert.False(editor.RemoveRowCommand.CanExecute(required));
        editor.RemoveRowCommand.Execute(required);
        required.ParmCode = "INDIC";
        Assert.Contains(required, editor.Rows);
        Assert.Equal("STYPE", required.ParmCode);
        var optional = Assert.Single(editor.Rows, row => row.ParmCode == "INDIC");
        Assert.DoesNotContain("STYPE", optional.ParameterCodes);
        optional.ParmCode = "STYPE";
        Assert.Equal("INDIC", optional.ParmCode);
        Assert.True(editor.RemoveRowCommand.CanExecute(optional));
        editor.RemoveRowCommand.Execute(optional);
        Assert.Throws<InvalidOperationException>(editor.GetExportRows);

        foreach (var row in editor.Rows.Where(row => row.IsRequired)) row.ValNF = "UNK";
        var filled = editor.Rows.First(row => !row.IsRequired);
        filled.Val = "Synthetic test value";
        var export = editor.GetExportRows();
        Assert.Equal(39, export.Length);
        Assert.Contains(export, row => row["TSPARMCD"] == filled.ParmCode && row["TSVAL"] == "Synthetic test value");
        Assert.NotEmpty(TrialDesignXptWriter.Write(export));
        await editor.OnNavigatedFromAsync(null!); // Autosave preserves the optional-preset markers.
        Assert.Null(store.ReadDraft(102));
        await editor.OnNavigatedToAsync(null!);
        Assert.Equal(128, editor.Rows.Count);
        Assert.DoesNotContain(editor.Rows, row => row.ParmCode == "INDIC");
        Assert.Equal(39, editor.GetExportRows().Length);
        await editor.OnNavigatedFromAsync(null!);
    }

    [Fact]
    public async Task SavingAndLeavingFlushThePendingCellEditBeforeTakingTheDraftSnapshot()
    {
        using var files = new LiteDatabase(new MemoryStream());
        using var db = OpenCatalogDb();
        var store = new TrialDesignStore(files, reader: null!);
        var editor = CreateEditor(101, store, db);
        await editor.OnNavigatedToAsync(null!);
        var row = Assert.Single(editor.Rows, row => row.ParmCode == "TITLE");
        var pendingText = "Pending when saving";
        editor.CommittingCellEdit += () => row.Val = pendingText;

        editor.SaveCommand.Execute(null);

        Assert.Equal("Pending when saving", Assert.Single(store.ReadDraft(101)!, record => record["TSPARMCD"] == "TITLE")["TSVAL"]);
        pendingText = "Pending when leaving";

        await editor.OnNavigatedFromAsync(null!);

        Assert.Equal("Pending when leaving", Assert.Single(store.ReadDraft(101)!, record => record["TSPARMCD"] == "TITLE")["TSVAL"]);
    }

    [Fact]
    public async Task CopyingOptionalRowPreservesAllFieldsAndAllocatesTheNextGroupSequence()
    {
        using var files = new LiteDatabase(new MemoryStream());
        using var db = OpenCatalogDb();
        var store = new TrialDesignStore(files, reader: null!);
        var fields = new Dictionary<string, string>
        {
            ["STUDYID"] = "STUDY-A", ["DOMAIN"] = "TS", ["TSSEQ"] = "4", ["TSPARMCD"] = "INDIC",
            ["TSPARM"] = "Indicator", ["TSGRPID"] = "GROUP-1", ["TSVAL"] = "Y", ["TSVAL1"] = "Continuation",
            ["TSVAL3"] = "Unexposed continuation", ["TSVALCD"] = "C123", ["TSVCDREF"] = "Example", ["TSVCDVER"] = "1.0"
        };
        store.SaveDraft(101, [fields,
            new Dictionary<string, string>(fields) { ["STUDYID"] = "STUDY-B", ["TSSEQ"] = "100" },
            new Dictionary<string, string>(fields) { ["TSPARMCD"] = "APPLCNT", ["TSSEQ"] = "200" }]);
        var editor = CreateEditor(101, store, db);
        await editor.OnNavigatedToAsync(null!);
        var source = Assert.Single(editor.Rows, row => row.StudyId == "STUDY-A" && row.ParmCode == "INDIC");
        var sourceIndex = editor.Rows.IndexOf(source);
        void Commit() => source.Val1 = "Committed continuation";
        editor.CommittingCellEdit += Commit;

        Assert.True(editor.CopyRowCommand.CanExecute(source));
        editor.CopyRowCommand.Execute(source);
        editor.CommittingCellEdit -= Commit;

        var copy = editor.Rows[sourceIndex + 1];
        Assert.NotSame(source, copy);
        fields["TSSEQ"] = "5";
        fields["TSVAL1"] = "Committed continuation";
        Assert.Equal(fields.OrderBy(cell => cell.Key), copy.Snapshot().OrderBy(cell => cell.Key));
        Assert.Equal("4", source.Seq);
        Assert.True(editor.RemoveRowCommand.CanExecute(copy));
        var countBeforeBlockedCopy = editor.Rows.Count;
        var required = editor.Rows.First(row => row.IsRequired);
        Assert.False(editor.CopyRowCommand.CanExecute(required));
        editor.CopyRowCommand.Execute(required);
        Assert.Equal(countBeforeBlockedCopy, editor.Rows.Count);
        copy.Val = "N";
        Assert.Equal("Y", source.Val);
        await editor.OnNavigatedFromAsync(null!);
        var saved = Assert.Single(store.ReadDraft(101)!, row => row["STUDYID"] == "STUDY-A" && row["TSSEQ"] == "5");
        Assert.Equal("N", saved["TSVAL"]);
        Assert.Equal("Unexposed continuation", saved["TSVAL3"]);
    }

    [Fact]
    public async Task LegacyDraftCompletesEachStudyWithoutRecreatingOptionalRowsOrRemovingRepeats()
    {
        using var files = new LiteDatabase(new MemoryStream());
        using var db = OpenCatalogDb();
        var store = new TrialDesignStore(files, reader: null!);
        var draftRows = new[] { Row("FIRST", "7", "TITLE"), Row("FIRST ", "8", "TITLE"), Row("SECOND", "1", "INDIC") };
        var oldRows = new BsonArray();
        foreach (var row in draftRows)
        {
            var document = new BsonDocument();
            foreach (var (name, value) in row) document[name] = value;
            oldRows.Add(document);
        }
        files.GetCollection(TrialDesignStore.CollectionName).Insert(new BsonDocument { ["_id"] = 101, ["rows"] = oldRows });
        var editor = CreateEditor(101, store, db);
        await editor.OnNavigatedToAsync(null!);

        Assert.Equal(78, editor.Rows.Count);
        var titles = editor.Rows.Where(row => row.ParmCode == "TITLE").ToArray();
        Assert.Equal(["1", "7", "8"], titles.Select(row => row.Seq).ToArray());
        Assert.Equal("FIRST ", titles[2].StudyId);
        Assert.Single(editor.Rows, row => !row.IsRequired);
        Assert.Equal("1", editor.Rows[0].Seq);
        Assert.All(editor.Rows.Where(row => row.StudyId.TrimEnd() == "SECOND" && row.IsRequired), row => Assert.Equal("1", row.Seq));
        Assert.All(editor.Rows.GroupBy(row => row.StudyId.TrimEnd()), study =>
            Assert.Equal(38, study.Where(row => row.IsRequired).Select(row => row.ParmCode).Distinct().Count()));

        foreach (var row in editor.Rows.Where(row => string.IsNullOrEmpty(row.Val))) row.ValNF = "UNK";
        Assert.Equal(78, editor.GetExportRows().Length);
        editor.Rows[0].StudyId = "THIRD";
        Assert.Contains("THIRD: STYPE", Assert.Throws<InvalidOperationException>(editor.GetExportRows).Message);
        var messages = new RecordingMessages();
        var empty = new TrialDesignViewModel(new CurrentProjectService { CurrentProject = new Project { Id = 102, ProjectCode = "OTHER" } },
            store, new TrialDesignCatalogService(db), messages);
        await empty.OnNavigatedToAsync(null!);
        Assert.Equal(129, empty.Rows.Count);
        Assert.All(empty.Rows, row => Assert.Equal("OTHER", row.StudyId));
        await empty.ExportCommand.ExecuteAsync(null);
        Assert.Contains("TSVALNF", Assert.Single(messages.Errors));
        await empty.OnNavigatedFromAsync(null!);
        await editor.OnNavigatedFromAsync(null!);

        static Dictionary<string, string> Row(string study, string seq, string code) => new()
        { ["STUDYID"] = study, ["DOMAIN"] = "TS", ["TSSEQ"] = seq, ["TSPARMCD"] = code, ["TSPARM"] = code, ["TSVAL"] = "Fixture" };
    }

    private static void AssertTsvalEditorTypes(TrialDesignCatalog catalog)
    {
        var column = new TrialDesignChoiceColumn { IsValue = true };
        var cell = new DataGridCell { Width = 270 };
        Grid Editor(string code, string value = "") => Assert.IsAssignableFrom<Grid>(column.GenerateEditingElement(cell,
            new TrialDesignRow(catalog, new Dictionary<string, string> { ["TSPARMCD"] = code, ["TSVAL"] = value })));

        var countEditor = Editor("ACTSUB", "120");
        var count = Assert.Single(countEditor.Children.OfType<AtomNumericUpDown>());
        Assert.Equal(AtomUI.Controls.InputControlStyleVariant.Borderless, count.StyleVariant);
        Assert.Equal(NumberStyles.Integer, count.ParsingNumberStyle);
        Assert.Equal("120", count.Text);
        count.Text = "125";
        Assert.Equal("125", column.CommitCellEdit(countEditor));
        count.Text = "1.5";
        Assert.Equal("120", column.CommitCellEdit(countEditor));
        count.Text = "";
        Assert.Equal("", column.CommitCellEdit(countEditor));
        Assert.True(string.IsNullOrEmpty(Assert.Single(Editor("PLANSUB").Children.OfType<AtomNumericUpDown>()).Text));

        var ratioEditor = Editor("RANDQT", "2.5");
        var ratio = Assert.Single(ratioEditor.Children.OfType<AtomNumericUpDown>());
        Assert.Equal(NumberStyles.Float, ratio.ParsingNumberStyle);
        ratio.Text = "1.25";
        Assert.Equal("1.25", column.CommitCellEdit(ratioEditor));

        foreach (var (code, value) in new[] { ("AGEMIN", "P18Y"), ("AGEMAX", "P65Y"), ("LENGTH", "P12W") })
        {
            var editor = Editor(code, value);
            var duration = Assert.Single(editor.Children.OfType<Iso8601DurationEditor>());
            Assert.Equal(AtomUI.Controls.InputControlStyleVariant.Borderless, duration.InlineInput.StyleVariant);
            Assert.Equal(value, duration.Text);
            Assert.Equal(value, column.CommitCellEdit(editor));
            duration.Text = "p24m";
            Assert.Equal("P24M", column.CommitCellEdit(editor));
            duration.Text = "not-a-duration";
            Assert.Equal(value, column.CommitCellEdit(editor));
            duration.Text = "";
            Assert.Equal("", column.CommitCellEdit(editor));
        }

        foreach (var (code, value) in new[] { ("SSTDTC", "2026-01"), ("SENDTC", "2026---01"), ("DCUTDTC", "2026-01-15") })
        {
            var editor = Editor(code, value);
            var date = Assert.Single(editor.Children.OfType<Iso8601DateEditor>());
            Assert.Equal(AtomUI.Controls.InputControlStyleVariant.Borderless, date.InlineInput.StyleVariant);
            Assert.Equal(value, date.Text);
            Assert.Equal(value, column.CommitCellEdit(editor));
            date.Text = "2026---01";
            Assert.Equal("2026---01", column.CommitCellEdit(editor));
            date.Text = "2026-02-30";
            Assert.Equal(value, column.CommitCellEdit(editor));
            date.Text = "";
            Assert.Equal("", column.CommitCellEdit(editor));
        }

        var phoneEditor = Editor("CONPHONE", "+86 010-12345678");
        var phoneLineEdit = Assert.Single(phoneEditor.Children.OfType<AtomLineEdit>());
        Assert.Equal(AtomUI.Controls.InputControlStyleVariant.Borderless, phoneLineEdit.StyleVariant);
        Assert.Equal("+86 010-12345678", phoneLineEdit.Text);
        Assert.Equal("+86 010-12345678", column.CommitCellEdit(phoneEditor));

        var textEditor = Assert.IsType<AtomLineEdit>(new DataGridTextColumn { Binding = new Binding(nameof(TrialDesignRow.Val)) }
            .GenerateEditingElement(cell, new TrialDesignRow(catalog, new Dictionary<string, string> { ["TSPARMCD"] = "TITLE", ["TSVAL"] = "Demo" })));
        Assert.Equal(AtomUI.Controls.InputControlStyleVariant.Borderless, textEditor.StyleVariant);

        var numericColumnEditor = Assert.IsType<AtomNumericUpDown>(new DataGridNumericUpDownColumn()
            .GenerateEditingElement(cell, new TrialDesignRow(catalog, new Dictionary<string, string>())));
        Assert.Equal(AtomUI.Controls.InputControlStyleVariant.Borderless, numericColumnEditor.StyleVariant);

    }

    [Fact]
    public async Task TrialDesignGridCommitsNumericTextWithKeyboardAndCellClicks()
    {
        using var db = OpenCatalogDb();
        var setting = db.GetConnectionScope("setting");
        setting.Insertable(new VariableCodeList { VariableName = "TS.TSVAL.TSPARMCD.EQ.ADDON", CodeListRef = "CL.NY" }).ExecuteCommand();
        setting.Insertable(new CodeListTerm { CodeListRef = "CL.NY", CodeValue = "Y", Code = "C49488" }).ExecuteCommand();
        var catalog = await new TrialDesignCatalogService(db).LoadAsync(101, []);
        await headless.Session.Dispatch(() =>
        {
            AssertTsvalEditorTypes(catalog);
            TrialDesignRow Row(string code, string value) => new(catalog,
                new Dictionary<string, string> { ["TSPARMCD"] = code, ["TSVAL"] = value });
            var ratio = Row("RANDQT", "2.5");
            var count = Row("ACTSUB", "120");
            var choice = Row("ADDON", "");
            var column = new TrialDesignChoiceColumn { IsValue = true, Width = new GridLength(270), Binding = new Binding(nameof(TrialDesignRow.Val)) };
            var grid = new DataGrid { SelectionUnit = DataGridSelectionUnit.Cell, ItemsSource = new[] { ratio, count, choice } };
            grid.Columns.Add(column);
            grid.Columns.Add(new DataGridTextColumn { Width = new GridLength(100), Binding = new Binding(nameof(TrialDesignRow.Parm)) });
            var outside = new Avalonia.Controls.Button { Content = "Outside the grid" };
            var panel = new DockPanel();
            DockPanel.SetDock(outside, Dock.Top);
            panel.Children.Add(outside);
            panel.Children.Add(grid);
            var window = new Window { Width = 500, Height = 300, Content = panel };
            window.Show();
            try
            {
                RefreshLayout();
                DataGridCell Cell(TrialDesignRow row) => Assert.Single(grid.GetVisualDescendants().OfType<DataGridCell>(),
                    cell => ReferenceEquals(cell.Column, column) && ReferenceEquals(cell.DataItem, row));
                TextBox ReplaceNumericText(TrialDesignRow row, string text)
                {
                    var cell = Cell(row);
                    grid.BeginEdit(cell);
                    RefreshLayout();
                    var numeric = Assert.Single(cell.GetVisualDescendants().OfType<AtomNumericUpDown>());
                    var input = Assert.Single(numeric.GetVisualDescendants().OfType<TextBox>(), child => child.Name == "PART_TextBox");
                    Assert.True(input.IsFocused);
                    Assert.Equal(row.Val, input.Text);
                    input.SelectAll();
                    if (text.Length == 0)
                        Press(Key.Back);
                    else
                        window.KeyTextInput(text);
                    Assert.Equal(text, input.Text);
                    return input;
                }

                ReplaceNumericText(ratio, "1e-29");
                Press(Key.Enter);
                Assert.Equal("1e-29", ratio.Val);
                Assert.False(Cell(ratio).IsEditing);

                ReplaceNumericText(ratio, "1e100");
                Press(Key.Tab);
                Assert.Equal("1e100", ratio.Val);
                Assert.False(Cell(ratio).IsEditing);

                var input = ReplaceNumericText(ratio, "1.25");
                Assert.True(outside.Focus());
                Assert.Equal("1.25", input.Text);
                PressOtherCell(Cell(count));
                Assert.False(Cell(ratio).IsEditing);
                Assert.Equal("1.25", ratio.Val);

                const string largeInteger = "+000100000000000000000000000000000";
                ReplaceNumericText(count, largeInteger);
                Press(Key.Enter);
                Assert.Equal(largeInteger, count.Val);
                Assert.False(Cell(count).IsEditing);

                ReplaceNumericText(count, "1.5"); // Also checks the large integer is displayed unchanged on reopen.
                Press(Key.Enter);
                Assert.Equal(largeInteger, count.Val);
                Assert.False(Cell(count).IsEditing);

                ReplaceNumericText(count, "");
                Press(Key.Tab);
                Assert.Empty(count.Val);

                var choiceCell = Cell(choice);
                grid.BeginEdit(choiceCell);
                RefreshLayout();
                var editor = Assert.IsAssignableFrom<Grid>(choiceCell.ContentControl);
                var combo = Assert.Single(editor.Children.OfType<AtomComboBox>());
                Assert.Empty(editor.Children.OfType<AtomIconButton>());
                Assert.True(combo.IsDropDownOpen);
                foreach (var width in new[] { 270d, 200d })
                {
                    column.Width = new GridLength(width);
                    RefreshLayout();
                    Assert.True(choiceCell.IsEditing);
                    Assert.Equal(width, choiceCell.Bounds.Width);
                    Assert.Equal(width, combo.Bounds.Width);
                }
            }
            finally
            {
                window.Close();
            }

            void RefreshLayout()
            {
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
            }
            void Press(Key key) => window.KeyPress(key, RawInputModifiers.None, PhysicalKey.None, null);
            void PressOtherCell(DataGridCell cell)
            {
                // Dispatch at the cell because headless hit testing skips custom grid rows.
                var position = cell.TranslatePoint(new Point(10, 10), window)!.Value;
                var pointer = new Pointer(1, PointerType.Mouse, true);
                var properties = new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed);
                cell.RaiseEvent(new PointerPressedEventArgs(cell, pointer, window, position, 0, properties, KeyModifiers.None));
                pointer.Capture(null);
            }
        }, CancellationToken.None);
    }

    [Fact]
    public async Task TrialDesignGridSpinnerButtonsCommitAndPersistToDatabase()
    {
        using var files = new LiteDatabase(new MemoryStream());
        using var db = OpenCatalogDb();
        var store = new TrialDesignStore(files, reader: null!);
        store.SaveDraft(101,
        [
            new Dictionary<string, string>
            {
                ["STUDYID"] = "STUDY-1", ["DOMAIN"] = "TS", ["TSSEQ"] = "1",
                ["TSPARMCD"] = "ACTSUB", ["TSPARM"] = "Actual Number of Subjects", ["TSVAL"] = "12"
            },
            new Dictionary<string, string>
            {
                ["STUDYID"] = "STUDY-1", ["DOMAIN"] = "TS", ["TSSEQ"] = "1",
                ["TSPARMCD"] = "PLANSUB", ["TSPARM"] = "Planned Number of Subjects", ["TSVAL"] = ""
            },
            new Dictionary<string, string>
            {
                ["STUDYID"] = "STUDY-1", ["DOMAIN"] = "TS", ["TSSEQ"] = "1",
                ["TSPARMCD"] = "RANDQT", ["TSPARM"] = "Randomization Quotient", ["TSVAL"] = "2.5"
            }
        ]);

        var editor = CreateEditor(101, store, db);
        await editor.OnNavigatedToAsync(null!);

        await headless.Session.Dispatch(() =>
        {
            var view = new TrialDesignView { DataContext = editor };
            var window = new Window { Width = 900, Height = 500, Content = view };
            window.Show();
            try
            {
                RefreshLayout();
                var grid = view.FindControl<DataGrid>("TrialDesignGrid")!;
                var valColumn = Assert.Single(grid.Columns, col => col.Header as string == "TSVAL");
                var actSub = Assert.Single(editor.Rows, row => row.ParmCode == "ACTSUB");
                var planSub = Assert.Single(editor.Rows, row => row.ParmCode == "PLANSUB");
                var randQt = Assert.Single(editor.Rows, row => row.ParmCode == "RANDQT");

                DataGridCell Cell(TrialDesignRow row)
                {
                    grid.ScrollIntoView(row);
                    RefreshLayout();
                    return Assert.Single(grid.GetVisualDescendants().OfType<DataGridCell>(),
                        cell => cell.IsVisible && cell.OwningRow?.IsVisible == true &&
                            ReferenceEquals(cell.Column, valColumn) && ReferenceEquals(cell.DataItem, row));
                }

                (AtomNumericUpDown Numeric, Avalonia.Controls.Button Increase, Avalonia.Controls.Button Decrease) OpenNumeric(TrialDesignRow row)
                {
                    var cell = Cell(row);
                    grid.BeginEdit(cell);
                    RefreshLayout();
                    var numeric = Assert.Single(cell.GetVisualDescendants().OfType<AtomNumericUpDown>());
                    var buttons = numeric.GetVisualDescendants().OfType<Avalonia.Controls.Button>().ToArray();
                    var increase = Assert.Single(buttons, button => button.Name == "PART_IncreaseButton");
                    var decrease = Assert.Single(buttons, button => button.Name == "PART_DecreaseButton");
                    return (numeric, increase, decrease);
                }

                void Click(Avalonia.Controls.Button button)
                {
                    button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
                    RefreshLayout();
                }

                // Increment integer ACTSUB via spinner button and save directly while still editing.
                var (actNumeric, actInc, _) = OpenNumeric(actSub);
                var actBorder = Assert.IsType<Border>(Cell(actSub).GetVisualChildren().First());
                var actHairline = DataGridHairline.GetThickness(actBorder);
                Assert.Equal(new Thickness(0, 0, actHairline, actHairline), actBorder.BorderThickness);
                Click(actInc);
                Assert.Equal("13", actNumeric.Text);
                editor.SaveCommand.Execute(null);
                RefreshLayout();
                Assert.Equal("13", actSub.Val);
                Assert.Equal("13", Assert.Single(store.ReadDraft(101)!, r => r["TSPARMCD"] == "ACTSUB")["TSVAL"]);

                // Decrement integer ACTSUB via spinner button and commit with Enter.
                var (actNumeric2, _, actDec) = OpenNumeric(actSub);
                Click(actDec);
                Assert.Equal("12", actNumeric2.Text);
                window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.None, null);
                RefreshLayout();
                Assert.Equal("12", actSub.Val);
                editor.SaveCommand.Execute(null);
                Assert.Equal("12", Assert.Single(store.ReadDraft(101)!, r => r["TSPARMCD"] == "ACTSUB")["TSVAL"]);

                // Empty integer PLANSUB: two clicks produce 0 then 1 (not 1.0).
                var (planNumeric, planInc, _) = OpenNumeric(planSub);
                Click(planInc);
                Assert.Equal("0", planNumeric.Text);
                Click(planInc);
                Assert.Equal("1", planNumeric.Text);
                editor.SaveCommand.Execute(null);
                Assert.Equal("1", planSub.Val);
                Assert.Equal("1", Assert.Single(store.ReadDraft(101)!, r => r["TSPARMCD"] == "PLANSUB")["TSVAL"]);

                // Decimal RANDQT: spinner preserves decimal precision and does not append ".0" to whole numbers.
                var (randNumeric, randInc, _) = OpenNumeric(randQt);
                Click(randInc);
                Assert.Equal("3.5", randNumeric.Text);
                editor.SaveCommand.Execute(null);
                Assert.Equal("3.5", randQt.Val);
                Assert.Equal("3.5", Assert.Single(store.ReadDraft(101)!, r => r["TSPARMCD"] == "RANDQT")["TSVAL"]);

                randQt.Val = "12";
                var (randWholeNumeric, randWholeInc, _) = OpenNumeric(randQt);
                Click(randWholeInc);
                Assert.Equal("13", randWholeNumeric.Text);
                editor.SaveCommand.Execute(null);
                Assert.Equal("13", randQt.Val);
                Assert.Equal("13", Assert.Single(store.ReadDraft(101)!, r => r["TSPARMCD"] == "RANDQT")["TSVAL"]);
            }
            finally
            {
                view.DataContext = null;
                window.Close();
            }

            void RefreshLayout()
            {
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
            }
        }, CancellationToken.None);

        await editor.OnNavigatedFromAsync(null!);
    }

    [Fact]
    public void Iso8601DurationParsesValidatesAndFormatsStandardsCompliantStrings()
    {
        Assert.True(Iso8601Duration.TryParse("P18Y", out var ageMin));
        Assert.Equal(new Iso8601Duration(Years: 18), ageMin);
        Assert.Equal("P18Y", ageMin.ToIsoString());

        Assert.True(Iso8601Duration.TryParse("P0D", out var newborn));
        Assert.Equal(new Iso8601Duration(Days: 0), newborn);
        Assert.Equal("P0D", newborn.ToIsoString());

        Assert.True(Iso8601Duration.TryParse("p1y6m15dt2h30m5s", out var compound));
        Assert.Equal(new Iso8601Duration(Years: 1, Months: 6, Days: 15, Hours: 2, Minutes: 30, Seconds: 5), compound);
        Assert.Equal("P1Y6M15DT2H30M5S", compound.ToIsoString());

        Assert.True(Iso8601Duration.TryParse("P12W", out var weeks));
        Assert.Equal(new Iso8601Duration(Weeks: 12), weeks);
        Assert.Equal("P12W", weeks.ToIsoString());

        Assert.True(Iso8601Duration.IsValid("P1.5Y"));
        Assert.True(Iso8601Duration.IsValid("PT2.5H"));
        Assert.True(Iso8601Duration.IsValid("-P1Y"));

        Assert.False(Iso8601Duration.IsValid(""));
        Assert.False(Iso8601Duration.IsValid("P"));
        Assert.False(Iso8601Duration.IsValid("PT"));
        Assert.False(Iso8601Duration.IsValid("18Y"));
        Assert.False(Iso8601Duration.IsValid("P1Y2W"));
        Assert.False(Iso8601Duration.IsValid("P1.5Y2M"));
        Assert.False(Iso8601Duration.TryParse("P1Y2W", out _));
    }

    [Fact]
    public async Task TrialDesignAgeRowsAndDurationColumnSupportIso8601DurationPickerAndPersist()
    {
        using var files = new LiteDatabase(new MemoryStream());
        using var db = OpenCatalogDb();
        var store = new TrialDesignStore(files, reader: null!);
        store.SaveDraft(101,
        [
            new Dictionary<string, string>
            {
                ["STUDYID"] = "STUDY-1", ["DOMAIN"] = "TS", ["TSSEQ"] = "1",
                ["TSPARMCD"] = "AGEMIN", ["TSPARM"] = "Planned Minimum Age of Subjects", ["TSVAL"] = "P18Y"
            },
            new Dictionary<string, string>
            {
                ["STUDYID"] = "STUDY-1", ["DOMAIN"] = "TS", ["TSSEQ"] = "1",
                ["TSPARMCD"] = "AGEMAX", ["TSPARM"] = "Planned Maximum Age of Subjects", ["TSVAL"] = ""
            }
        ]);

        var editor = CreateEditor(101, store, db);
        await editor.OnNavigatedToAsync(null!);

        await headless.Session.Dispatch(() =>
        {
            var view = new TrialDesignView { DataContext = editor };
            var window = new Window { Width = 900, Height = 500, Content = view };
            window.Show();
            try
            {
                RefreshLayout();
                var grid = view.FindControl<DataGrid>("TrialDesignGrid")!;
                var valColumn = Assert.Single(grid.Columns, col => col.Header as string == "TSVAL");
                var ageMin = Assert.Single(editor.Rows, row => row.ParmCode == "AGEMIN");
                var ageMax = Assert.Single(editor.Rows, row => row.ParmCode == "AGEMAX");
                Assert.True(ageMin.IsDurationValue);
                Assert.True(ageMax.IsDurationValue);

                DataGridCell Cell(TrialDesignRow row)
                {
                    grid.ScrollIntoView(row);
                    RefreshLayout();
                    return Assert.Single(grid.GetVisualDescendants().OfType<DataGridCell>(),
                        cell => cell.IsVisible && cell.OwningRow?.IsVisible == true &&
                            ReferenceEquals(cell.Column, valColumn) && ReferenceEquals(cell.DataItem, row));
                }

                // Edit AGEMIN: flyout opens pre-populated with Years = 18; change to 18Y6M and confirm.
                var minCell = Cell(ageMin);
                grid.BeginEdit(minCell);
                RefreshLayout();
                var minEditor = Assert.Single(minCell.GetVisualDescendants().OfType<Iso8601DurationEditor>());
                Assert.True(minEditor.IsPickerOpen);
                var minFlyoutRoot = Assert.IsAssignableFrom<Control>(minEditor.ActiveFlyout!.Content);
                var minYears = Assert.Single(minFlyoutRoot.GetVisualDescendants().OfType<AtomNumericUpDown>(), n => n.Name == "PART_Years");
                var minMonths = Assert.Single(minFlyoutRoot.GetVisualDescendants().OfType<AtomNumericUpDown>(), n => n.Name == "PART_Months");
                var minConfirm = Assert.Single(minFlyoutRoot.GetVisualDescendants().OfType<Avalonia.Controls.Button>(), b => b.Name == "PART_ConfirmDurationButton");
                Assert.Equal(18m, minYears.Value);
                minMonths.Value = 6m;
                RefreshLayout();
                Assert.Equal("P18Y6M", minEditor.Text);
                minConfirm.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
                RefreshLayout();
                Assert.False(minCell.IsEditing);
                Assert.Equal("P18Y6M", ageMin.Val);

                // Edit AGEMAX: set Weeks = 24 (clears non-week fields), then set Years = 65 (clears weeks), save directly while open.
                var maxCell = Cell(ageMax);
                grid.BeginEdit(maxCell);
                RefreshLayout();
                var maxEditor = Assert.Single(maxCell.GetVisualDescendants().OfType<Iso8601DurationEditor>());
                var maxFlyoutRoot = Assert.IsAssignableFrom<Control>(maxEditor.ActiveFlyout!.Content);
                var maxYears = Assert.Single(maxFlyoutRoot.GetVisualDescendants().OfType<AtomNumericUpDown>(), n => n.Name == "PART_Years");
                var maxWeeks = Assert.Single(maxFlyoutRoot.GetVisualDescendants().OfType<AtomNumericUpDown>(), n => n.Name == "PART_Weeks");
                maxWeeks.Value = 24m;
                RefreshLayout();
                Assert.Equal("P24W", maxEditor.Text);
                maxYears.Value = 65m;
                RefreshLayout();
                Assert.Null(maxWeeks.Value);
                Assert.Equal("P65Y", maxEditor.Text);
                editor.SaveCommand.Execute(null);
                RefreshLayout();
                Assert.False(maxCell.IsEditing);
                Assert.False(maxEditor.IsPickerOpen);
                Assert.Equal("P65Y", ageMax.Val);

                var persisted = store.ReadDraft(101)!;
                Assert.Equal("P18Y6M", Assert.Single(persisted, r => r["TSPARMCD"] == "AGEMIN")["TSVAL"]);
                Assert.Equal("P65Y", Assert.Single(persisted, r => r["TSPARMCD"] == "AGEMAX")["TSVAL"]);

                // Standalone DataGridIso8601DurationColumn test.
                var standaloneColumn = new DataGridIso8601DurationColumn { Binding = new Binding(nameof(TrialDesignRow.Val)), Width = new GridLength(200) };
                var standaloneGrid = new DataGrid { SelectionUnit = DataGridSelectionUnit.Cell, ItemsSource = new[] { ageMax } };
                standaloneGrid.Columns.Add(standaloneColumn);
                window.Content = standaloneGrid;
                RefreshLayout();
                var standaloneCell = Assert.Single(standaloneGrid.GetVisualDescendants().OfType<DataGridCell>(),
                    cell => ReferenceEquals(cell.Column, standaloneColumn) && ReferenceEquals(cell.DataItem, ageMax));
                standaloneGrid.BeginEdit(standaloneCell);
                RefreshLayout();
                var standaloneEditor = Assert.Single(standaloneCell.GetVisualDescendants().OfType<Iso8601DurationEditor>());
                Assert.True(standaloneEditor.IsPickerOpen);
                var standaloneRoot = Assert.IsAssignableFrom<Control>(standaloneEditor.ActiveFlyout!.Content);
                var clearBtn = Assert.Single(standaloneRoot.GetVisualDescendants().OfType<Avalonia.Controls.Button>(), b => b.Name == "PART_ClearDurationButton");
                var confirmBtn = Assert.Single(standaloneRoot.GetVisualDescendants().OfType<Avalonia.Controls.Button>(), b => b.Name == "PART_ConfirmDurationButton");
                clearBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
                RefreshLayout();
                Assert.Equal("", standaloneEditor.Text);
                confirmBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
                RefreshLayout();
                Assert.Equal("", ageMax.Val);

                // Dismissing the duration flyout externally (e.g. clicking outside) must exit cell edit mode.
                standaloneGrid.BeginEdit(standaloneCell);
                RefreshLayout();
                var dismissDurationEditor = Assert.Single(standaloneCell.GetVisualDescendants().OfType<Iso8601DurationEditor>());
                Assert.True(dismissDurationEditor.IsPickerOpen);
                dismissDurationEditor.ActiveFlyout!.Hide();
                RefreshLayout();
                Assert.False(standaloneCell.IsEditing);
                Assert.False(dismissDurationEditor.IsPickerOpen);
            }
            finally
            {
                view.DataContext = null;
                window.Close();
            }

            void RefreshLayout()
            {
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
            }
        }, CancellationToken.None);

        await editor.OnNavigatedFromAsync(null!);
    }

    [Fact]
    public void Iso8601DateParsesValidatesAndFormatsFullAndPartialDates()
    {
        Assert.True(Iso8601Date.TryParse("2026-01-15", out var full));
        Assert.Equal(new Iso8601Date(2026, 1, 15), full);
        Assert.Equal("2026-01-15", full.ToIsoString());

        Assert.True(Iso8601Date.TryParse("2026-01", out var yearMonth));
        Assert.Equal(new Iso8601Date(2026, 1, null), yearMonth);
        Assert.Equal("2026-01", yearMonth.ToIsoString());

        Assert.True(Iso8601Date.TryParse("2026---01", out var missingMonth));
        Assert.Equal(new Iso8601Date(2026, null, 1), missingMonth);
        Assert.Equal("2026---01", missingMonth.ToIsoString());

        Assert.True(Iso8601Date.TryParse("2026", out var yearOnly));
        Assert.Equal(new Iso8601Date(2026, null, null), yearOnly);
        Assert.Equal("2026", yearOnly.ToIsoString());

        Assert.True(Iso8601Date.TryParse("--01-15", out var missingYear));
        Assert.Equal(new Iso8601Date(null, 1, 15), missingYear);
        Assert.Equal("--01-15", missingYear.ToIsoString());

        Assert.True(Iso8601Date.TryParse("--01", out var monthOnly));
        Assert.Equal(new Iso8601Date(null, 1, null), monthOnly);
        Assert.Equal("--01", monthOnly.ToIsoString());

        Assert.True(Iso8601Date.TryParse("----01", out var dayOnly));
        Assert.Equal(new Iso8601Date(null, null, 1), dayOnly);
        Assert.Equal("----01", dayOnly.ToIsoString());

        Assert.True(Iso8601Date.TryParse("2024-02-29", out _));
        Assert.True(Iso8601Date.TryParse("--02-29", out _));
        Assert.True(Iso8601Date.IsValid("2026-01-15T08:30:00"));

        Assert.False(Iso8601Date.IsValid(""));
        Assert.False(Iso8601Date.IsValid("-"));
        Assert.False(Iso8601Date.IsValid("---"));
        Assert.False(Iso8601Date.IsValid("2026--"));
        Assert.False(Iso8601Date.IsValid("2026-01--"));
        Assert.False(Iso8601Date.IsValid("2026-02-29"));
        Assert.False(Iso8601Date.IsValid("2026-02-30"));
        Assert.False(Iso8601Date.IsValid("2026-13-01"));
        Assert.False(Iso8601Date.IsValid("2026/01/01"));
    }

    [Fact]
    public async Task TrialDesignDateRowsAndDateColumnSupportPartialIso8601DatesAndPersist()
    {
        using var files = new LiteDatabase(new MemoryStream());
        using var db = OpenCatalogDb();
        var store = new TrialDesignStore(files, reader: null!);
        store.SaveDraft(101,
        [
            new Dictionary<string, string>
            {
                ["STUDYID"] = "STUDY-1", ["DOMAIN"] = "TS", ["TSSEQ"] = "1",
                ["TSPARMCD"] = "SSTDTC", ["TSPARM"] = "Study Start Date", ["TSVAL"] = "2026-01-01"
            },
            new Dictionary<string, string>
            {
                ["STUDYID"] = "STUDY-1", ["DOMAIN"] = "TS", ["TSSEQ"] = "1",
                ["TSPARMCD"] = "SENDTC", ["TSPARM"] = "Study End Date", ["TSVAL"] = ""
            },
            new Dictionary<string, string>
            {
                ["STUDYID"] = "STUDY-1", ["DOMAIN"] = "TS", ["TSSEQ"] = "1",
                ["TSPARMCD"] = "DCUTDTC", ["TSPARM"] = "Data Cutoff Date", ["TSVAL"] = "2026-01-31"
            }
        ]);

        var editor = CreateEditor(101, store, db);
        await editor.OnNavigatedToAsync(null!);

        await headless.Session.Dispatch(() =>
        {
            var view = new TrialDesignView { DataContext = editor };
            var window = new Window { Width = 900, Height = 500, Content = view };
            window.Show();
            try
            {
                RefreshLayout();
                var grid = view.FindControl<DataGrid>("TrialDesignGrid")!;
                var valColumn = Assert.Single(grid.Columns, col => col.Header as string == "TSVAL");
                var startRow = Assert.Single(editor.Rows, row => row.ParmCode == "SSTDTC");
                var endRow = Assert.Single(editor.Rows, row => row.ParmCode == "SENDTC");
                var cutoffRow = Assert.Single(editor.Rows, row => row.ParmCode == "DCUTDTC");
                Assert.True(startRow.IsDateValue);
                Assert.True(endRow.IsDateValue);
                Assert.True(cutoffRow.IsDateValue);

                DataGridCell Cell(TrialDesignRow row)
                {
                    grid.ScrollIntoView(row);
                    RefreshLayout();
                    return Assert.Single(grid.GetVisualDescendants().OfType<DataGridCell>(),
                        cell => cell.IsVisible && cell.OwningRow?.IsVisible == true &&
                            ReferenceEquals(cell.Column, valColumn) && ReferenceEquals(cell.DataItem, row));
                }

                // SSTDTC: clear month from 2026-01-01 -> produces 2026---01 and commits.
                var startCell = Cell(startRow);
                grid.BeginEdit(startCell);
                RefreshLayout();
                var startEditor = Assert.Single(startCell.GetVisualDescendants().OfType<Iso8601DateEditor>());
                Assert.True(startEditor.IsPickerOpen);
                var startRoot = Assert.IsAssignableFrom<Control>(startEditor.ActiveFlyout!.Content);
                var startYear = Assert.Single(startRoot.GetVisualDescendants().OfType<AtomNumericUpDown>(), n => n.Name == "PART_Year");
                var startMonth = Assert.Single(startRoot.GetVisualDescendants().OfType<AtomNumericUpDown>(), n => n.Name == "PART_Month");
                var startDay = Assert.Single(startRoot.GetVisualDescendants().OfType<AtomNumericUpDown>(), n => n.Name == "PART_Day");
                var startConfirm = Assert.Single(startRoot.GetVisualDescendants().OfType<Avalonia.Controls.Button>(), b => b.Name == "PART_ConfirmDateButton");
                Assert.Equal((2026m, 1m, 1m), (startYear.Value, startMonth.Value, startDay.Value));
                startMonth.Value = null;
                RefreshLayout();
                Assert.Equal("2026---01", startEditor.Text);
                startConfirm.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
                RefreshLayout();
                Assert.False(startCell.IsEditing);
                Assert.Equal("2026---01", startRow.Val);

                // SENDTC: set year & month only -> produces 2026-01 and persists on Save while open.
                var endCell = Cell(endRow);
                grid.BeginEdit(endCell);
                RefreshLayout();
                var endEditor = Assert.Single(endCell.GetVisualDescendants().OfType<Iso8601DateEditor>());
                var endRoot = Assert.IsAssignableFrom<Control>(endEditor.ActiveFlyout!.Content);
                var endYear = Assert.Single(endRoot.GetVisualDescendants().OfType<AtomNumericUpDown>(), n => n.Name == "PART_Year");
                var endMonth = Assert.Single(endRoot.GetVisualDescendants().OfType<AtomNumericUpDown>(), n => n.Name == "PART_Month");
                endYear.Value = 2026m;
                endMonth.Value = 1m;
                RefreshLayout();
                Assert.Equal("2026-01", endEditor.Text);
                editor.SaveCommand.Execute(null);
                RefreshLayout();
                Assert.False(endCell.IsEditing);
                Assert.False(endEditor.IsPickerOpen);
                Assert.Equal("2026-01", endRow.Val);

                // DCUTDTC: switching 2026-01-31 to February clamps Day to 28 -> 2026-02-28.
                var cutoffCell = Cell(cutoffRow);
                grid.BeginEdit(cutoffCell);
                RefreshLayout();
                var cutoffEditor = Assert.Single(cutoffCell.GetVisualDescendants().OfType<Iso8601DateEditor>());
                var cutoffRoot = Assert.IsAssignableFrom<Control>(cutoffEditor.ActiveFlyout!.Content);
                var cutoffMonth = Assert.Single(cutoffRoot.GetVisualDescendants().OfType<AtomNumericUpDown>(), n => n.Name == "PART_Month");
                cutoffMonth.Value = 2m;
                RefreshLayout();
                Assert.Equal("2026-02-28", cutoffEditor.Text);
                editor.SaveCommand.Execute(null);
                RefreshLayout();
                Assert.Equal("2026-02-28", cutoffRow.Val);

                var persisted = store.ReadDraft(101)!;
                Assert.Equal("2026---01", Assert.Single(persisted, r => r["TSPARMCD"] == "SSTDTC")["TSVAL"]);
                Assert.Equal("2026-01", Assert.Single(persisted, r => r["TSPARMCD"] == "SENDTC")["TSVAL"]);
                Assert.Equal("2026-02-28", Assert.Single(persisted, r => r["TSPARMCD"] == "DCUTDTC")["TSVAL"]);

                // Standalone DataGridIso8601DateColumn test with calendar day selection.
                var standaloneColumn = new DataGridIso8601DateColumn { Binding = new Binding(nameof(TrialDesignRow.Val)), Width = new GridLength(200) };
                var standaloneGrid = new DataGrid { SelectionUnit = DataGridSelectionUnit.Cell, ItemsSource = new[] { endRow } };
                standaloneGrid.Columns.Add(standaloneColumn);
                window.Content = standaloneGrid;
                RefreshLayout();
                var standaloneCell = Assert.Single(standaloneGrid.GetVisualDescendants().OfType<DataGridCell>(),
                    cell => ReferenceEquals(cell.Column, standaloneColumn) && ReferenceEquals(cell.DataItem, endRow));
                standaloneGrid.BeginEdit(standaloneCell);
                RefreshLayout();
                var standaloneEditor = Assert.Single(standaloneCell.GetVisualDescendants().OfType<Iso8601DateEditor>());
                Assert.True(standaloneEditor.IsPickerOpen);
                var standaloneRoot = Assert.IsAssignableFrom<Control>(standaloneEditor.ActiveFlyout!.Content);
                var day15 = Assert.Single(standaloneRoot.GetVisualDescendants().OfType<Avalonia.Controls.Button>(), b => b.Name == "PART_Day_15");
                var confirmBtn = Assert.Single(standaloneRoot.GetVisualDescendants().OfType<Avalonia.Controls.Button>(), b => b.Name == "PART_ConfirmDateButton");
                day15.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
                RefreshLayout();
                Assert.Equal("2026-01-15", standaloneEditor.Text);
                confirmBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
                RefreshLayout();
                Assert.Equal("2026-01-15", endRow.Val);

                // Dismissing the date flyout externally (e.g. clicking outside) must exit cell edit mode.
                standaloneGrid.BeginEdit(standaloneCell);
                RefreshLayout();
                var dismissDateEditor = Assert.Single(standaloneCell.GetVisualDescendants().OfType<Iso8601DateEditor>());
                Assert.True(dismissDateEditor.IsPickerOpen);
                dismissDateEditor.ActiveFlyout!.Hide();
                RefreshLayout();
                Assert.False(standaloneCell.IsEditing);
                Assert.False(dismissDateEditor.IsPickerOpen);
            }
            finally
            {
                view.DataContext = null;
                window.Close();
            }

            void RefreshLayout()
            {
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
            }
        }, CancellationToken.None);

        await editor.OnNavigatedFromAsync(null!);
    }

    [Fact]
    public async Task PresetCodeListRowsUseComboBoxWhenNonExtensibleAndAutoCompleteWhenExtensible()
    {
        using var files = new LiteDatabase(new MemoryStream());
        using var db = OpenCatalogDb();
        var setting = db.GetConnectionScope("setting");
        setting.CodeFirst.InitTables<SdtmCtVersion, SdtmCtCodeList, SdtmCtTerm>();
        setting.Insertable(new[]
        {
            new SdtmCtVersion { BitIndex = 0, VersionDate = "2026-09-25", IsLatest = 1 }
        }).ExecuteCommand();
        setting.Insertable(new[]
        {
            new VariableCodeList { VariableName = "TS.TSVAL.TSPARMCD.EQ.CMSPSTAT", CodeListRef = "CL.CMSPSTAT" },
            new VariableCodeList { VariableName = "TS.TSVAL.TSPARMCD.EQ.ROUTE", CodeListRef = "CL.ROUTE" }
        }).ExecuteCommand();
        setting.Insertable(new[]
        {
            new SdtmCtCodeList { CodeListRef = "CL.CMSPSTAT", CodeListCode = "C187696", CodeListName = "Commercial Status", Extensible = "No", VersionMaskLo = 0b1, VersionMaskHi = 0 },
            new SdtmCtCodeList { CodeListRef = "CL.ROUTE", CodeListCode = "C66729", CodeListName = "Route of Administration", Extensible = "Yes", VersionMaskLo = 0b1, VersionMaskHi = 0 }
        }).ExecuteCommand();
        setting.Insertable(new[]
        {
            new SdtmCtTerm { CodeListRef = "CL.CMSPSTAT", CodeValue = "COMMERCIAL", Code = "C187708", DecodedValue = "Commercial Clinical Trial Sponsor", VersionMaskLo = 0b1, VersionMaskHi = 0 },
            new SdtmCtTerm { CodeListRef = "CL.CMSPSTAT", CodeValue = "NON-COMMERCIAL", Code = "C187709", DecodedValue = "Non-commercial Clinical Trial Sponsor", VersionMaskLo = 0b1, VersionMaskHi = 0 },
            new SdtmCtTerm { CodeListRef = "CL.ROUTE", CodeValue = "ORAL", Code = "C38288", DecodedValue = "Oral Route of Administration", VersionMaskLo = 0b1, VersionMaskHi = 0 },
            new SdtmCtTerm { CodeListRef = "CL.ROUTE", CodeValue = "INTRAVENOUS", Code = "C38276", DecodedValue = "Intravenous Route of Administration", VersionMaskLo = 0b1, VersionMaskHi = 0 }
        }).ExecuteCommand();

        var store = new TrialDesignStore(files, reader: null!);
        store.SaveDraft(101,
        [
            new Dictionary<string, string>
            {
                ["STUDYID"] = "STUDY-1", ["DOMAIN"] = "TS", ["TSSEQ"] = "1",
                ["TSPARMCD"] = "CMSPSTAT", ["TSPARM"] = "Commercial Status", ["TSVAL"] = ""
            },
            new Dictionary<string, string>
            {
                ["STUDYID"] = "STUDY-1", ["DOMAIN"] = "TS", ["TSSEQ"] = "1",
                ["TSPARMCD"] = "ROUTE", ["TSPARM"] = "Route of Administration", ["TSVAL"] = ""
            }
        ]);

        var editor = CreateEditor(101, store, db);
        await editor.OnNavigatedToAsync(null!);

        await headless.Session.Dispatch(() =>
        {
            var view = new TrialDesignView { DataContext = editor };
            var window = new Window { Width = 900, Height = 500, Content = view };
            window.Show();
            try
            {
                RefreshLayout();
                var grid = view.FindControl<DataGrid>("TrialDesignGrid")!;
                var valColumn = Assert.Single(grid.Columns, col => col.Header as string == "TSVAL");
                var cmspstat = Assert.Single(editor.Rows, row => row.ParmCode == "CMSPSTAT");
                var route = Assert.Single(editor.Rows, row => row.ParmCode == "ROUTE");

                Assert.True(cmspstat.HasValueOptions);
                Assert.False(cmspstat.IsValueExtensible);
                Assert.True(route.HasValueOptions);
                Assert.True(route.IsValueExtensible);

                DataGridCell Cell(TrialDesignRow row)
                {
                    grid.ScrollIntoView(row);
                    RefreshLayout();
                    return Assert.Single(grid.GetVisualDescendants().OfType<DataGridCell>(),
                        cell => cell.IsVisible && cell.OwningRow?.IsVisible == true &&
                            ReferenceEquals(cell.Column, valColumn) && ReferenceEquals(cell.DataItem, row));
                }

                // Non-extensible CMSPSTAT uses ComboBox only (no AutoComplete, no manual toggle button).
                var statusCell = Cell(cmspstat);
                grid.BeginEdit(statusCell);
                RefreshLayout();
                var statusEditor = Assert.IsAssignableFrom<Grid>(statusCell.ContentControl);
                var statusCombo = Assert.Single(statusEditor.Children.OfType<AtomComboBox>());
                Assert.Empty(statusEditor.Children.OfType<AtomUI.Desktop.Controls.AutoComplete>());
                Assert.Empty(statusEditor.Children.OfType<AtomIconButton>());
                Assert.Equal(AtomUI.Controls.InputControlStyleVariant.Borderless, statusCombo.StyleVariant);
                var commercial = Assert.Single(cmspstat.ValueOptions, t => t.Value == "COMMERCIAL");
                Assert.Contains("Commercial Clinical Trial Sponsor", commercial.Detail);
                var statusItemVisual = Assert.IsType<StackPanel>(statusCombo.ItemTemplate!.Build(commercial));
                Assert.Equal(2, statusItemVisual.Children.Count);
                Assert.True(statusCombo.IsDropDownOpen);
                var comboItem = Assert.IsType<AtomUI.Desktop.Controls.ComboBoxItem>(statusCombo.ContainerFromIndex(0));
                Assert.True(double.IsNaN(comboItem.Height));
                Assert.True(comboItem.Bounds.Height > 32, $"Expected multi-line ComboBoxItem height > 32, actual {comboItem.Bounds.Height}");
                statusCombo.SelectedItem = commercial;
                grid.CommitEdit();
                RefreshLayout();
                Assert.Equal(("COMMERCIAL", "C187708", "CDISC CT", "2026-09-25"),
                    (cmspstat.Val, cmspstat.ValCode, cmspstat.Ref, cmspstat.Version));

                // Extensible ROUTE uses AutoComplete (no ComboBox, no toggle button) and accepts custom values.
                var routeCell = Cell(route);
                grid.BeginEdit(routeCell);
                RefreshLayout();
                var routeEditor = Assert.IsAssignableFrom<Grid>(routeCell.ContentControl);
                var routeAutoComplete = Assert.Single(routeEditor.Children.OfType<AtomUI.Desktop.Controls.AutoComplete>());
                Assert.Empty(routeEditor.Children.OfType<AtomComboBox>());
                Assert.Empty(routeEditor.Children.OfType<AtomIconButton>());
                Assert.Equal(AtomUI.Controls.InputControlStyleVariant.Borderless, routeAutoComplete.StyleVariant);
                routeAutoComplete.Value = "CUSTOM ROUTE";
                editor.SaveCommand.Execute(null);
                RefreshLayout();
                Assert.Equal("CUSTOM ROUTE", route.Val);
                Assert.Equal("", route.ValCode);

                // Picking a preset term from AutoComplete populates TSVALCD/TSVCDREF/TSVCDVER.
                grid.BeginEdit(Cell(route));
                RefreshLayout();
                var routeEditor2 = Assert.IsAssignableFrom<Grid>(Cell(route).ContentControl);
                var routeAutoComplete2 = Assert.Single(routeEditor2.Children.OfType<AtomUI.Desktop.Controls.AutoComplete>());
                var loaded = routeAutoComplete2.OptionsAsyncLoader!.LoadAsync("ora", CancellationToken.None).GetAwaiter().GetResult();
                var oralOption = Assert.Single(loaded.Data!);
                var routeItemVisual = Assert.IsType<StackPanel>(routeAutoComplete2.OptionTemplate!.Build(oralOption));
                Assert.Equal(2, routeItemVisual.Children.Count);
                routeAutoComplete2.SelectedOption = oralOption;
                routeAutoComplete2.Value = oralOption.Content?.ToString();
                editor.SaveCommand.Execute(null);
                RefreshLayout();
                Assert.Equal(("ORAL", "C38288", "CDISC CT", "2026-09-25"),
                    (route.Val, route.ValCode, route.Ref, route.Version));

                var persisted = store.ReadDraft(101)!;
                Assert.Equal("COMMERCIAL", Assert.Single(persisted, r => r["TSPARMCD"] == "CMSPSTAT")["TSVAL"]);
                Assert.Equal("ORAL", Assert.Single(persisted, r => r["TSPARMCD"] == "ROUTE")["TSVAL"]);
                Assert.Equal("C38288", Assert.Single(persisted, r => r["TSPARMCD"] == "ROUTE")["TSVALCD"]);
            }
            finally
            {
                view.DataContext = null;
                window.Close();
            }

            void RefreshLayout()
            {
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
            }
        }, CancellationToken.None);

        await editor.OnNavigatedFromAsync(null!);
    }

    [Fact]
    public async Task VersionOptionsFollowParameterCodeAndUseConfigSdtmCtDates()
    {
        using var db = OpenCatalogDb();
        var setting = db.GetConnectionScope("setting");
        setting.Insertable(new VariableCodeList { VariableName = "TS.TSVAL.TSPARMCD.EQ.CUSTOM_CT", CodeListRef = "CL.NY" }).ExecuteCommand();
        setting.Insertable(new CodeListTerm { CodeListRef = "CL.NY", CodeValue = "Y", Code = "C49488" }).ExecuteCommand();

        var catalog = await new TrialDesignCatalogService(db).LoadAsync(101, []);
        var row = new TrialDesignRow(catalog, new Dictionary<string, string> { ["TSPARMCD"] = "CUSTOM_TEXT" });

        Assert.Empty(row.VersionOptions);
        Assert.False(row.HasVersionOptions);

        row.ParmCode = "CUSTOM_CT";
        Assert.True(row.HasVersionOptions);
        Assert.Contains("2026-03-27", row.VersionOptions);
        Assert.True(string.CompareOrdinal(row.VersionOptions[0], row.VersionOptions[^1]) > 0);

        row.ParmCode = "CUSTOM_TEXT";
        Assert.Empty(row.VersionOptions);
        Assert.False(row.HasVersionOptions);

        row.ParmCode = "PCLASS";
        Assert.True(row.HasVersionOptions);
        Assert.Contains("2026-06-01", row.VersionOptions);
    }

    [Fact]
    public async Task VersionOptionsPreferSdtmCtVersionsFromSettingDatabase()
    {
        using var db = OpenCatalogDb();
        var setting = db.GetConnectionScope("setting");
        setting.CodeFirst.InitTables<SdtmCtVersion>();
        setting.Insertable(new[]
        {
            new SdtmCtVersion { BitIndex = 0, VersionDate = "2024-03-29", IsLatest = 0 },
            new SdtmCtVersion { BitIndex = 1, VersionDate = "2025-09-26", IsLatest = 1 }
        }).ExecuteCommand();
        setting.Insertable(new VariableCodeList { VariableName = "TS.TSVAL.TSPARMCD.EQ.CUSTOM_CT", CodeListRef = "CL.NY" }).ExecuteCommand();
        setting.Insertable(new CodeListTerm { CodeListRef = "CL.NY", CodeValue = "Y", Code = "C49488" }).ExecuteCommand();

        var catalog = await new TrialDesignCatalogService(db).LoadAsync(101, []);
        var row = new TrialDesignRow(catalog, new Dictionary<string, string> { ["TSPARMCD"] = "CUSTOM_CT" });

        Assert.Equal(["2025-09-26", "2024-03-29"], row.VersionOptions);
    }

    [Fact]
    public async Task ValueOptionsWaitForVersionAndQueryVersionSpecificTermsFromDatabase()
    {
        using var db = OpenCatalogDb();
        var setting = db.GetConnectionScope("setting");
        setting.CodeFirst.InitTables<SdtmCtVersion, SdtmCtTerm>();
        setting.Insertable(new[]
        {
            new SdtmCtVersion { BitIndex = 0, VersionDate = "2011-06-10", IsLatest = 0 },
            new SdtmCtVersion { BitIndex = 1, VersionDate = "2026-09-25", IsLatest = 1 }
        }).ExecuteCommand();
        setting.Insertable(new VariableCodeList { VariableName = "TS.TSVAL.TSPARMCD.EQ.TPHASE", CodeListRef = "CL.TPHASE" }).ExecuteCommand();
        setting.Insertable(new[]
        {
            new SdtmCtTerm { CodeListRef = "CL.TPHASE", CodeValue = "PHASE I TRIAL", Code = "C15600", VersionMaskLo = 0b11, VersionMaskHi = 0 },
            new SdtmCtTerm { CodeListRef = "CL.TPHASE", CodeValue = "PHASE 0 TRIAL", Code = "C54721", VersionMaskLo = 0b10, VersionMaskHi = 0 },
            new SdtmCtTerm { CodeListRef = "CL.TPHASE", CodeValue = "LEGACY PHASE", Code = "C99999", VersionMaskLo = 0b01, VersionMaskHi = 0 }
        }).ExecuteCommand();

        var catalog = await new TrialDesignCatalogService(db).LoadAsync(101, []);
        var row = new TrialDesignRow(catalog, new Dictionary<string, string> { ["TSPARMCD"] = "TPHASE" });

        // Before TSVCDVER is set, TSVAL defaults to the latest (or project-configured) SDTM CT version so the combo box is immediately usable.
        Assert.Equal(["2026-09-25", "2011-06-10"], row.VersionOptions);
        Assert.True(row.HasValueOptions);
        Assert.True(row.UseValueList);
        Assert.Equal(["PHASE 0 TRIAL", "PHASE I TRIAL"], row.ValueOptions.Select(t => t.Value).ToArray());
        Assert.All(row.ValueOptions, term => Assert.Equal("2026-09-25", term.Version));

        // An existing coded row without TSVCDVER (e.g. ADAPT with N/C49487/CDISC) still resolves to combo box mode.
        var existingNoVersion = new TrialDesignRow(catalog, new Dictionary<string, string>
        {
            ["TSPARMCD"] = "TPHASE", ["TSVAL"] = "PHASE I TRIAL", ["TSVALCD"] = "C15600", ["TSVCDREF"] = "CDISC"
        });
        Assert.True(existingNoVersion.HasValueOptions);
        Assert.True(existingNoVersion.UseValueList);
        Assert.Equal("C15600", existingNoVersion.SelectedValue?.Code);

        // Selecting 2011-06-10 loads only terms valid in 2011-06-10.
        row.Version = "2011-06-10";
        Assert.Equal(["LEGACY PHASE", "PHASE I TRIAL"], row.ValueOptions.Select(t => t.Value).ToArray());
        Assert.All(row.ValueOptions, term => Assert.Equal("2011-06-10", term.Version));

        // Switching to 2026-09-25 loads only terms valid in 2026-09-25.
        row.Version = "2026-09-25";
        Assert.Equal(["PHASE 0 TRIAL", "PHASE I TRIAL"], row.ValueOptions.Select(t => t.Value).ToArray());
        Assert.All(row.ValueOptions, term => Assert.Equal("2026-09-25", term.Version));

        // Selecting a TSVAL item populates TSVALCD/TSVCDREF/TSVCDVER without hiding sibling options.
        var phase0 = Assert.Single(row.ValueOptions, term => term.Value == "PHASE 0 TRIAL");
        row.SelectedValue = phase0;
        Assert.Equal(("PHASE 0 TRIAL", "C54721", "CDISC CT", "2026-09-25"), (row.Val, row.ValCode, row.Ref, row.Version));
        Assert.Equal(["PHASE 0 TRIAL", "PHASE I TRIAL"], row.ValueOptions.Select(t => t.Value).ToArray());

        // Switching to another TSVAL item updates both TSVAL and TSVALCD and keeps options intact.
        var phase1 = Assert.Single(row.ValueOptions, term => term.Value == "PHASE I TRIAL");
        row.SelectedValue = phase1;
        Assert.Equal(("PHASE I TRIAL", "C15600", "CDISC CT", "2026-09-25"), (row.Val, row.ValCode, row.Ref, row.Version));
        Assert.Equal(["PHASE 0 TRIAL", "PHASE I TRIAL"], row.ValueOptions.Select(t => t.Value).ToArray());

        // Switching TSVCDVER after selecting a term loads all terms for the new version even when TSVALCD differs.
        row.SelectedValue = phase0;
        row.Version = "2011-06-10";
        Assert.Equal(["LEGACY PHASE", "PHASE I TRIAL"], row.ValueOptions.Select(t => t.Value).ToArray());

        // Clearing TSVCDVER falls back to the default SDTM CT version so TSVAL stays selectable.
        row.Version = "";
        Assert.Equal(["PHASE 0 TRIAL", "PHASE I TRIAL"], row.ValueOptions.Select(t => t.Value).ToArray());

        // ProjectConfig.SdtmCtVersion overrides the default version when TSVCDVER is empty.
        var project = db.GetConnectionScope("project");
        project.CodeFirst.InitTables<ProjectConfig>();
        project.Insertable(new ProjectConfig { ProjectId = 101, SdtmCtVersion = "2011-06-10" }).ExecuteCommand();
        var configuredCatalog = await new TrialDesignCatalogService(db).LoadAsync(101, []);
        var configuredRow = new TrialDesignRow(configuredCatalog, new Dictionary<string, string> { ["TSPARMCD"] = "TPHASE" });
        Assert.Equal(["LEGACY PHASE", "PHASE I TRIAL"], configuredRow.ValueOptions.Select(t => t.Value).ToArray());
        Assert.All(configuredRow.ValueOptions, term => Assert.Equal("2011-06-10", term.Version));

        // ACTSUB (Actual Number of Subjects) is numeric, not UNII.
        var actSubRow = new TrialDesignRow(catalog, new Dictionary<string, string> { ["TSPARMCD"] = "ACTSUB" });
        Assert.Empty(actSubRow.VersionOptions);
    }

    [Fact]
    public async Task ReferenceOptionsLoaderLoadsDictNamAndMigratesLegacyCdiscDraftReferences()
    {
        using var files = new LiteDatabase(new MemoryStream());
        using var db = OpenCatalogDb();
        var setting = db.GetConnectionScope("setting");
        setting.Insertable(new[]
        {
            new CodeListTerm
            {
                CodeListRef = "CL.DICTNAM",
                CodeValue = "CDISC CT",
                Code = "C163415",
                DecodedValue = "Clinical Data Interchange Standards Consortium Controlled Terminology"
            },
            new CodeListTerm
            {
                CodeListRef = "CL.DICTNAM",
                CodeValue = "MED-RT",
                Code = "C163416",
                DecodedValue = "Medication Reference Terminology"
            },
            new CodeListTerm
            {
                CodeListRef = "CL.DICTNAM",
                CodeValue = "UNII",
                Code = "C163417",
                DecodedValue = "Substance Registration System-Unique Ingredient Identifier"
            }
        }).ExecuteCommand();

        var store = new TrialDesignStore(files, reader: null!);
        store.SaveDraft(101, [new Dictionary<string, string>
        {
            ["STUDYID"] = "STUDY-A", ["DOMAIN"] = "TS", ["TSSEQ"] = "1",
            ["TSPARMCD"] = "ADDON", ["TSVAL"] = "Y", ["TSVALCD"] = "C49488",
            ["TSVCDREF"] = "CDISC", ["TSVCDVER"] = "2026-09-25"
        }]);

        var editor = CreateEditor(101, store, db);
        await editor.OnNavigatedToAsync(null!);

        var addon = Assert.Single(editor.Rows, r => r.ParmCode == "ADDON");
        Assert.Equal("CDISC CT", addon.Ref);

        var all = await editor.ReferenceOptionsLoader.LoadAsync(null, CancellationToken.None);
        Assert.Equal(["CDISC CT", "MED-RT", "UNII"], all.Data!.Select(x => x.Content).ToArray());
        var cdiscOption = Assert.IsType<TermCompleteOption>(all.Data![0]);
        Assert.Equal("Clinical Data Interchange Standards Consortium Controlled Terminology", cdiscOption.Synonyms);

        // Reopening a cell that already holds an exact CL.DICTNAM code still presents all dictionary options.
        var reopened = await editor.ReferenceOptionsLoader.LoadAsync("CDISC CT", CancellationToken.None);
        Assert.Equal(["CDISC CT", "MED-RT", "UNII"], reopened.Data!.Select(x => x.Content).ToArray());

        // Typing a partial query filters by code value or decoded description.
        var filtered = await editor.ReferenceOptionsLoader.LoadAsync("uni", CancellationToken.None);
        Assert.Equal(["UNII"], filtered.Data!.Select(x => x.Content).ToArray());

        await editor.OnNavigatedFromAsync(null!);
        Assert.Equal("CDISC CT", Assert.Single(store.ReadDraft(101)!, r => r["TSPARMCD"] == "ADDON")["TSVCDREF"]);
    }

    [Fact]
    public async Task RowsInsertCopiesOnTheNextLineAndSortByParmCodeAndNumericSequenceInRealTime()
    {
        using var files = new LiteDatabase(new MemoryStream());
        using var db = OpenCatalogDb();
        var store = new TrialDesignStore(files, reader: null!);
        var editor = CreateEditor(101, store, db);
        await editor.OnNavigatedToAsync(null!);

        // Copying an optional row places the duplicate on the immediately following row.
        var applcnt1 = Assert.Single(editor.Rows, r => r.ParmCode == "APPLCNT");
        applcnt1.Val = "First";
        var firstIndex = editor.Rows.IndexOf(applcnt1);

        editor.CopyRowCommand.Execute(applcnt1);
        var applcnt2 = editor.Rows[firstIndex + 1];
        Assert.Equal(("APPLCNT", "2", "First"), (applcnt2.ParmCode, applcnt2.Seq, applcnt2.Val));
        applcnt2.Val = "Second";

        // Copying the first APPLCNT row again inserts right below it (TSSEQ=2) and shifts the old TSSEQ=2 to TSSEQ=3.
        editor.CopyRowCommand.Execute(applcnt1);
        var insertedMiddle = editor.Rows[firstIndex + 1];
        Assert.Equal(("APPLCNT", "2", "First"), (insertedMiddle.ParmCode, insertedMiddle.Seq, insertedMiddle.Val));
        Assert.Equal(("APPLCNT", "3", "Second"), (editor.Rows[firstIndex + 2].ParmCode, editor.Rows[firstIndex + 2].Seq, editor.Rows[firstIndex + 2].Val));

        // Real-time numeric TSSEQ sorting: 10 sorts after 3, not between 1 and 2.
        insertedMiddle.Seq = "10";
        var applcntGroup = editor.Rows.Where(r => r.ParmCode == "APPLCNT").ToArray();
        Assert.Equal(["1", "3", "10"], applcntGroup.Select(r => r.Seq).ToArray());

        // Real-time TSPARMCD sorting: adding a blank row starts at the bottom and jumps into place once TSPARMCD is chosen.
        editor.AddRowCommand.Execute(null);
        var added = editor.Rows[^1];
        Assert.Equal("", added.ParmCode);
        added.ParmCode = "APPLCNT";
        Assert.Equal("11", added.Seq);
        Assert.Equal(editor.Rows.IndexOf(insertedMiddle) + 1, editor.Rows.IndexOf(added));

        await editor.OnNavigatedFromAsync(null!);
    }

    [Fact]
    public async Task ReorderingRowsByDragUpdatesTsSeqInRealTimeAndPreservesParmCodeOrder()
    {
        using var files = new LiteDatabase(new MemoryStream());
        using var db = OpenCatalogDb();
        var store = new TrialDesignStore(files, reader: null!);
        var editor = CreateEditor(101, store, db);
        await editor.OnNavigatedToAsync(null!);

        var first = Assert.Single(editor.Rows, r => r.ParmCode == "APPLCNT");
        first.Val = "A";
        editor.CopyRowCommand.Execute(first);
        var second = editor.Rows[editor.Rows.IndexOf(first) + 1];
        second.Val = "B";
        editor.CopyRowCommand.Execute(second);
        var third = editor.Rows[editor.Rows.IndexOf(second) + 1];
        third.Val = "C";

        // Simulate dragging C (TSSEQ=3) above A (TSSEQ=1) within APPLCNT.
        var groupStart = editor.Rows.IndexOf(first);
        editor.Rows.RemoveAt(editor.Rows.IndexOf(third));
        editor.Rows.Insert(groupStart, third);
        editor.HandleRowReordered(third);

        var reordered = editor.Rows.Where(r => r.ParmCode == "APPLCNT").ToArray();
        Assert.Equal([("C", "1"), ("A", "2"), ("B", "3")], reordered.Select(r => (r.Val, r.Seq)).ToArray());

        // Simulate dragging B (TSSEQ=3) past the top of the table (index 0, above ACTSUB).
        editor.Rows.RemoveAt(editor.Rows.IndexOf(second));
        editor.Rows.Insert(0, second);
        editor.HandleRowReordered(second);

        // B becomes TSSEQ=1 and snaps back to the start of the APPLCNT group.
        Assert.Equal("ACTSUB", editor.Rows[0].ParmCode);
        var snapped = editor.Rows.Where(r => r.ParmCode == "APPLCNT").ToArray();
        Assert.Equal([("B", "1"), ("C", "2"), ("A", "3")], snapped.Select(r => (r.Val, r.Seq)).ToArray());
        Assert.Equal(groupStart, editor.Rows.IndexOf(second));

        await editor.OnNavigatedFromAsync(null!);
    }

    [Fact]
    public async Task ValueAndVersionColumnShowAtMostOneMatchingIconWithoutReflectionBinding()
    {
        using var db = OpenCatalogDb();
        var setting = db.GetConnectionScope("setting");
        setting.Insertable(new VariableCodeList { VariableName = "TS.TSVAL.TSPARMCD.EQ.CUSTOM_CT", CodeListRef = "CL.NY" }).ExecuteCommand();
        setting.Insertable(new CodeListTerm { CodeListRef = "CL.NY", CodeValue = "Y", Code = "C49488" }).ExecuteCommand();
        var catalog = await new TrialDesignCatalogService(db).LoadAsync(101, []);

        await headless.Session.Dispatch(() =>
        {
            var textRow = new TrialDesignRow(catalog, new Dictionary<string, string> { ["TSPARMCD"] = "TITLE", ["TSVAL"] = "My Study" });
            var choiceRow = new TrialDesignRow(catalog, new Dictionary<string, string> { ["TSPARMCD"] = "CUSTOM_CT", ["TSVAL"] = "Y" });
            var durationRow = new TrialDesignRow(catalog, new Dictionary<string, string> { ["TSPARMCD"] = "AGEMIN", ["TSVAL"] = "P18Y" });
            var dateRow = new TrialDesignRow(catalog, new Dictionary<string, string> { ["TSPARMCD"] = "SSTDTC", ["TSVAL"] = "2026-05-29" });
            var dynamicRow = new TrialDesignRow(catalog, new Dictionary<string, string> { ["TSPARMCD"] = "CUSTOM_TEXT", ["TSVAL"] = "" });

            var valueColumn = new TrialDesignChoiceColumn { IsValue = true };
            var versionColumn = new TrialDesignVersionColumn();

            static (bool Arrow, bool Duration, bool Date) InspectValueIcons(Grid panel)
            {
                var icon = Assert.Single(panel.Children.OfType<DataGridCellIcon>());
                return (
                    icon.IsVisible && icon.Kind == DataGridCellIconKind.ChevronDown,
                    icon.IsVisible && icon.Kind == DataGridCellIconKind.Clock,
                    icon.IsVisible && icon.Kind == DataGridCellIconKind.Calendar);
            }

            Assert.Equal((false, false, false), InspectValueIcons((Grid)valueColumn.GenerateElement(new DataGridCell(), textRow)));
            Assert.Equal((true, false, false), InspectValueIcons((Grid)valueColumn.GenerateElement(new DataGridCell(), choiceRow)));
            Assert.Equal((false, true, false), InspectValueIcons((Grid)valueColumn.GenerateElement(new DataGridCell(), durationRow)));
            Assert.Equal((false, false, true), InspectValueIcons((Grid)valueColumn.GenerateElement(new DataGridCell(), dateRow)));

            // Verify dynamic ParmCode changes and DataContext recycling update icon visibility.
            var dynamicPanel = (Grid)valueColumn.GenerateElement(new DataGridCell(), dynamicRow);
            dynamicPanel.DataContext = dynamicRow;
            Assert.Equal((false, false, false), InspectValueIcons(dynamicPanel));
            dynamicRow.ParmCode = "CUSTOM_CT";
            Assert.Equal((true, false, false), InspectValueIcons(dynamicPanel));
            dynamicPanel.DataContext = dateRow;
            Assert.Equal((false, false, true), InspectValueIcons(dynamicPanel));

            // Verify TrialDesignVersionColumn arrow visibility follows HasVersionOptions.
            var versionPanel = (Grid)versionColumn.GenerateElement(new DataGridCell(), textRow);
            var versionArrow = Assert.Single(versionPanel.Children.OfType<DataGridCellIcon>());
            Assert.False(versionArrow.IsVisible);
            versionPanel.DataContext = choiceRow;
            Assert.True(versionArrow.IsVisible);
        }, CancellationToken.None);
    }

    [Fact]
    public async Task AddRowOpensTransferDialogToRestoreDeletedParametersAndSupportsBlankRows()
    {
        using var files = new LiteDatabase(new MemoryStream());
        using var db = OpenCatalogDb();
        var store = new TrialDesignStore(files, reader: null!);
        var dialogs = new StubDialogHostService();
        var editor = CreateEditor(101, store, db, dialogs);
        await editor.OnNavigatedToAsync(null!);

        // When no preset TSPARM is deleted, clicking Add directly appends a blank row without opening the Transfer dialog.
        Assert.Empty(editor.GetRestorableParameters());
        await editor.AddRowCommand.ExecuteAsync(null);
        Assert.Equal(0, dialogs.CallCount);
        var blankBeforeDelete = editor.Rows[^1];
        Assert.Equal("", blankBeforeDelete.ParmCode);
        editor.RemoveRowCommand.Execute(blankBeforeDelete);

        // Delete two optional preset parameters (one with data, one blank).
        var indic = Assert.Single(editor.Rows, row => row.ParmCode == "INDIC");
        indic.Val = "Melanoma";
        var applcnt = Assert.Single(editor.Rows, row => row.ParmCode == "APPLCNT");
        Assert.False(indic.IsRequired);
        Assert.False(applcnt.IsRequired);
        editor.RemoveRowCommand.Execute(indic);
        editor.RemoveRowCommand.Execute(applcnt);

        var restorable = editor.GetRestorableParameters();
        Assert.Equal(["APPLCNT", "INDIC"], restorable.Select(p => p.Code).ToArray());

        // Restore INDIC through the Transfer dialog; its deleted value should be preserved in the same session.
        dialogs.NextResult = new DialogHostResult
        {
            Result = DialogButtonResult.Yes,
            Parameters = new DialogParameters { { "ParameterCodes", new List<string> { "INDIC" } } }
        };
        await editor.AddRowCommand.ExecuteAsync(null);
        Assert.Equal(1, dialogs.CallCount);
        Assert.Equal("RestoreTrialDesignParametersDialog", dialogs.LastDialogName);
        var offered = Assert.IsAssignableFrom<IReadOnlyList<TrialDesignParameter>>(dialogs.LastParameters!.GetValue<IReadOnlyList<TrialDesignParameter>>("Items"));
        Assert.Equal(["APPLCNT", "INDIC"], offered.Select(p => p.Code).ToArray());

        var restoredIndic = Assert.Single(editor.Rows, row => row.ParmCode == "INDIC");
        Assert.Equal("Melanoma", restoredIndic.Val);
        Assert.Equal(["APPLCNT"], editor.GetRestorableParameters().Select(p => p.Code).ToArray());

        // Choosing "Add Blank Row" in the dialog inserts a blank row while keeping APPLCNT restorable.
        dialogs.NextResult = new DialogHostResult
        {
            Result = DialogButtonResult.Yes,
            Parameters = new DialogParameters { { "AddBlankRow", true } }
        };
        var countBeforeBlank = editor.Rows.Count;
        await editor.AddRowCommand.ExecuteAsync(null);
        Assert.Equal(countBeforeBlank + 1, editor.Rows.Count);
        Assert.Equal("", editor.Rows[^1].ParmCode);
        editor.RemoveRowCommand.Execute(editor.Rows[^1]);

        // After saving and reloading the editor, APPLCNT is still missing and remains restorable from presets.
        await editor.OnNavigatedFromAsync(null!);
        await editor.OnNavigatedToAsync(null!);
        Assert.DoesNotContain(editor.Rows, row => row.ParmCode == "APPLCNT");
        Assert.Equal(["APPLCNT"], editor.GetRestorableParameters().Select(p => p.Code).ToArray());

        dialogs.NextResult = new DialogHostResult
        {
            Result = DialogButtonResult.Yes,
            Parameters = new DialogParameters { { "ParameterCodes", new List<string> { "APPLCNT" } } }
        };
        await editor.AddRowCommand.ExecuteAsync(null);
        var restoredApplcnt = Assert.Single(editor.Rows, row => row.ParmCode == "APPLCNT");
        Assert.True(restoredApplcnt.IsOptionalPreset);
        Assert.False(string.IsNullOrWhiteSpace(restoredApplcnt.Parm));
        Assert.Empty(editor.GetRestorableParameters());
        await editor.OnNavigatedFromAsync(null!);
    }

    [Fact]
    public async Task RestoreTrialDesignParametersDialogBindsListTransferAndReturnsSelectedCodes()
    {
        await headless.Session.Dispatch(async () =>
        {
            var vm = new RestoreTrialDesignParametersViewModel();
            var items = new TrialDesignParameter[]
            {
                new("INDIC", "Trial Disease/Condition Indication", false),
                new("AGEMIN", "Planned Minimum Age of Subjects", false)
            };
            await vm.OnDialogOpenedAsync(new DialogParameters { { "Items", (IReadOnlyList<TrialDesignParameter>)items } }, CancellationToken.None);

            Assert.Equal(2, vm.Parameters.Count);
            Assert.Equal("AGEMIN", vm.Parameters[0].ItemKey?.Value);
            Assert.Equal("AGEMIN - Planned Minimum Age of Subjects", vm.Parameters[0].Content);
            Assert.Equal("INDIC", vm.Parameters[1].ItemKey?.Value);
            Assert.False(vm.ConfirmCommand.CanExecute(null));
            Assert.Equal("AGEMIN - Planned Minimum Age of Subjects", vm.ParameterFilterValueSelector(vm.Parameters[0]));

            var dialogView = new RestoreTrialDesignParametersDialog { DataContext = vm };
            var window = new Window { Width = 920, Height = 560, Content = dialogView };
            window.Show();
            try
            {
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();

                var transfer = Assert.Single(dialogView.GetVisualDescendants().OfType<ListTransfer>());
                Assert.True(transfer.IsFilterEnabled);
                vm.TargetKeys.Add(new EntityKey("AGEMIN"));
                Assert.True(vm.ConfirmCommand.CanExecute(null));
            }
            finally
            {
                window.Close();
            }
        }, CancellationToken.None);
    }

    [Fact]
    public async Task ExcelExportRowsSkipUnfilledOptionalPresetsAndAllowInProgressDrafts()
    {
        using var files = new LiteDatabase(new MemoryStream());
        using var db = OpenCatalogDb();
        var store = new TrialDesignStore(files, reader: null!);
        var editor = CreateEditor(101, store, db);
        await editor.OnNavigatedToAsync(null!);

        Assert.True(editor.ExportExcelCommand.CanExecute(null));
        var indic = Assert.Single(editor.Rows, row => row.ParmCode == "INDIC");
        indic.Val = "晚期实体瘤";

        // XPT export rejects unfilled required rows, while Excel export allows in-progress drafts
        // and omits unfilled optional presets.
        Assert.Throws<InvalidOperationException>(editor.GetExportRows);
        var excelRows = editor.GetExcelExportRows();
        Assert.Equal(39, excelRows.Length);
        Assert.Contains(excelRows, row => row["TSPARMCD"] == "INDIC" && row["TSVAL"] == "晚期实体瘤");
        Assert.NotEmpty(TrialDesignExcelWriter.Write(excelRows));

        await editor.OnNavigatedFromAsync(null!);
    }

    [Fact]
    public async Task NavigationPopulatesRowsWithSingleCollectionResetNotification()
    {
        using var files = new LiteDatabase(new MemoryStream());
        using var db = OpenCatalogDb();
        var store = new TrialDesignStore(files, reader: null!);
        var editor = CreateEditor(101, store, db);
        var events = new List<System.Collections.Specialized.NotifyCollectionChangedAction>();
        editor.Rows.CollectionChanged += (_, e) => events.Add(e.Action);

        await editor.OnNavigatedToAsync(null!);

        Assert.Equal(129, editor.Rows.Count);
        // LeaveProject clears once (if any) and ReplaceAll fires a single Reset instead of 129 Add events.
        Assert.DoesNotContain(System.Collections.Specialized.NotifyCollectionChangedAction.Add, events);
        Assert.Contains(System.Collections.Specialized.NotifyCollectionChangedAction.Reset, events);
        Assert.True(events.Count <= 2);

        await editor.OnNavigatedFromAsync(null!);
    }

    [Fact]
    public async Task AutoCompleteColumnReplacesExistingValueWhenClickingPopupItem()
    {
        using var db = OpenCatalogDb();
        var catalog = await new TrialDesignCatalogService(db).LoadAsync(101, []);
        // Use a loader that allocates fresh record instances on every load to exercise the AtomUI
        // `_skipSelectedOptionTextUpdate` record-equality bug directly.
        var freshRecordLoader = new FreshRecordOptionsLoader(["CDISC CT", "ClinicalTrials.gov", "UNII"]);

        await headless.Session.Dispatch(() =>
        {
            var row = new TrialDesignRow(catalog, new Dictionary<string, string>
            {
                ["TSPARMCD"] = "INDIC",
                ["TSVCDREF"] = "CDISC CT"
            });
            var column = new DataGridAutoCompleteColumn
            {
                Header = "TSVCDREF",
                Width = new GridLength(160),
                Binding = new Binding(nameof(TrialDesignRow.Ref)),
                OptionsAsyncLoader = freshRecordLoader
            };
            var grid = new DataGrid { SelectionUnit = DataGridSelectionUnit.Cell, ItemsSource = new[] { row } };
            grid.Columns.Add(column);
            var window = new Window { Width = 600, Height = 400, Content = grid };
            window.Show();
            try
            {
                void Pump()
                {
                    window.UpdateLayout();
                    Dispatcher.UIThread.RunJobs();
                    window.UpdateLayout();
                }

                Pump();
                var cell = Assert.Single(grid.GetVisualDescendants().OfType<DataGridCell>(),
                    c => ReferenceEquals(c.Column, column) && ReferenceEquals(c.DataItem, row));
                grid.BeginEdit(cell);
                Pump();

                var autoComplete = Assert.Single(cell.GetVisualDescendants().OfType<AtomUI.Desktop.Controls.AutoComplete>());
                Assert.Equal("CDISC CT", autoComplete.Value);
                Assert.True(autoComplete.IsDropDownOpen);

                // Reproduce the screenshot state where part of the existing text ("CT") is selected.
                var textBox = Assert.Single(autoComplete.GetVisualDescendants().OfType<TextBox>(), tb => tb.Name == "PART_TextBox");
                textBox.SelectionStart = 6;
                textBox.SelectionEnd = 8;

                var popup = Assert.Single(autoComplete.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.Popup>());
                var candidateList = Assert.Single(
                    ((popup.Child as Visual)?.GetVisualDescendants() ?? [])
                        .OfType<AtomUI.Desktop.Controls.Primitives.CandidateList>());
                var targetOption = Assert.Single(candidateList.Items.OfType<TermCompleteOption>(),
                    o => string.Equals(o.Content?.ToString(), "ClinicalTrials.gov", StringComparison.Ordinal));
                var targetItem = Assert.IsType<AtomUI.Desktop.Controls.Primitives.CandidateListItem>(
                    candidateList.ContainerFromItem(targetOption));
                var pointer = new Pointer(1, PointerType.Mouse, true);
                var pressedProps = new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed);
                targetItem.RaiseEvent(new PointerPressedEventArgs(targetItem, pointer, targetItem, new Point(10, 10), 0, pressedProps, KeyModifiers.None));
                var releasedProps = new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased);
                targetItem.RaiseEvent(new PointerReleasedEventArgs(targetItem, pointer, targetItem, new Point(10, 10), 1, releasedProps, KeyModifiers.None, MouseButton.Left));
                Pump();

                Assert.Equal("ClinicalTrials.gov", autoComplete.Value);
                Assert.Equal("ClinicalTrials.gov", textBox.Text);
                Assert.False(autoComplete.IsDropDownOpen);

                grid.CommitEdit();
                Pump();
                Assert.Equal("ClinicalTrials.gov", row.Ref);
            }
            finally
            {
                window.Close();
            }
        }, CancellationToken.None);
    }

    private sealed class FreshRecordOptionsLoader(string[] values) : AtomUI.Desktop.Controls.ICompleteOptionsAsyncLoader
    {
        public Task<AtomUI.Desktop.Controls.CompleteOptionsLoadResult> LoadAsync(string? context, CancellationToken token)
        {
            List<AtomUI.Desktop.Controls.IAutoCompleteOption> data = values
                .Select(v => (AtomUI.Desktop.Controls.IAutoCompleteOption)new TermCompleteOption
                {
                    Header = v,
                    Content = v,
                    Synonyms = v,
                    SynonymsIsEmpty = false
                })
                .ToList();
            return Task.FromResult(new AtomUI.Desktop.Controls.CompleteOptionsLoadResult { Data = data });
        }
    }

    [Fact]
    public async Task DefaultCodeListParametersPopulateDefaultReferenceAndProjectConfigCtVersion()
    {
        using var files = new LiteDatabase(new MemoryStream());
        using var db = OpenCatalogDb();
        var project = db.GetConnectionScope("project");
        var setting = db.GetConnectionScope("setting");

        project.CodeFirst.InitTables<ProjectConfig>();
        project.Insertable(new ProjectConfig
        {
            ProjectId = 101,
            SdtmCtVersion = "2025-09-26"
        }).ExecuteCommand();

        setting.CodeFirst.InitTables<SdtmCtVersion, SdtmCtCodeList, SdtmCtTerm>();
        setting.Insertable(new[]
        {
            new SdtmCtVersion { BitIndex = 0, VersionDate = "2025-09-26", IsLatest = 0 },
            new SdtmCtVersion { BitIndex = 1, VersionDate = "2026-09-25", IsLatest = 1 }
        }).ExecuteCommand();
        setting.Insertable(new[]
        {
            new VariableCodeList { VariableName = "TS.TSVAL.TSPARMCD.EQ.ADAPT", CodeListRef = "CL.NY" },
            new VariableCodeList { VariableName = "TS.TSVAL.TSPARMCD.EQ.ADDON", CodeListRef = "CL.NY" },
            new VariableCodeList { VariableName = "TS.TSVAL.TSPARMCD.EQ.ROUTE", CodeListRef = "CL.ROUTE" }
        }).ExecuteCommand();
        setting.Insertable(new[]
        {
            new SdtmCtCodeList { CodeListRef = "CL.NY", CodeListCode = "C66742", CodeListName = "No Yes Response", Extensible = "No", VersionMaskLo = 0b11, VersionMaskHi = 0 },
            new SdtmCtCodeList { CodeListRef = "CL.ROUTE", CodeListCode = "C66729", CodeListName = "Route of Administration", Extensible = "Yes", VersionMaskLo = 0b11, VersionMaskHi = 0 }
        }).ExecuteCommand();
        setting.Insertable(new[]
        {
            new SdtmCtTerm { CodeListRef = "CL.NY", CodeValue = "Y", Code = "C49488", DecodedValue = "Yes", VersionMaskLo = 0b11, VersionMaskHi = 0 },
            new SdtmCtTerm { CodeListRef = "CL.NY", CodeValue = "N", Code = "C49487", DecodedValue = "No", VersionMaskLo = 0b11, VersionMaskHi = 0 },
            new SdtmCtTerm { CodeListRef = "CL.ROUTE", CodeValue = "ORAL", Code = "C38288", DecodedValue = "Oral", VersionMaskLo = 0b11, VersionMaskHi = 0 }
        }).ExecuteCommand();

        var store = new TrialDesignStore(files, reader: null!);
        var editor = CreateEditor(101, store, db);
        await editor.OnNavigatedToAsync(null!);

        var adapt = Assert.Single(editor.Rows, r => r.ParmCode == "ADAPT");
        var addon = Assert.Single(editor.Rows, r => r.ParmCode == "ADDON");
        var route = Assert.Single(editor.Rows, r => r.ParmCode == "ROUTE");
        var actsub = Assert.Single(editor.Rows, r => r.ParmCode == "ACTSUB");
        var agemin = Assert.Single(editor.Rows, r => r.ParmCode == "AGEMIN");

        Assert.Equal(("CDISC CT", "2025-09-26"), (adapt.Ref, adapt.Version));
        Assert.Equal(("CDISC CT", "2025-09-26"), (addon.Ref, addon.Version));
        Assert.Equal(("CDISC CT", "2025-09-26"), (route.Ref, route.Version));
        Assert.Equal(("", ""), (actsub.Ref, actsub.Version));
        Assert.Equal(("", ""), (agemin.Ref, agemin.Version));

        // Optional preset with only default TSVCDREF/TSVCDVER remains unfilled and is not exported.
        Assert.True(route.IsUnfilledOptionalPreset);
        Assert.Equal(["N", "Y"], adapt.ValueOptions.Select(t => t.Value).ToArray());
        Assert.All(adapt.ValueOptions, t => Assert.Equal("2025-09-26", t.Version));

        // Blank row switches to a codelist TSPARM and then to a custom TSPARM.
        await editor.AddRowCommand.ExecuteAsync(null);
        var blank = editor.Rows[^1];
        blank.ParmCode = "ROUTE";
        Assert.Equal(("CDISC CT", "2025-09-26"), (blank.Ref, blank.Version));
        blank.ParmCode = "CUSTOM";
        Assert.Equal(("", ""), (blank.Ref, blank.Version));
        editor.RemoveRowCommand.Execute(blank);

        // Existing saved draft rows with blank TSVCDREF/TSVCDVER also hydrate defaults on load.
        store.SaveDraft(102,
        [
            new Dictionary<string, string>
            {
                ["STUDYID"] = "STUDY-2", ["DOMAIN"] = "TS", ["TSSEQ"] = "1",
                ["TSPARMCD"] = "ADAPT", ["TSPARM"] = "Adaptive Design", ["TSVAL"] = ""
            }
        ]);
        project.Insertable(new ProjectConfig
        {
            ProjectId = 102,
            SdtmCtVersion = "2025-09-26"
        }).ExecuteCommand();
        var draftEditor = CreateEditor(102, store, db);
        await draftEditor.OnNavigatedToAsync(null!);
        var draftAdapt = Assert.Single(draftEditor.Rows, r => r.ParmCode == "ADAPT");
        Assert.Equal(("CDISC CT", "2025-09-26"), (draftAdapt.Ref, draftAdapt.Version));

        await draftEditor.OnNavigatedFromAsync(null!);
        await editor.OnNavigatedFromAsync(null!);
    }

    [Fact]
    public async Task UniiReferenceEnablesTsvalAutoCompleteFromSettingDatabaseAndPopulatesCodeAndVersion()
    {
        using var db = OpenCatalogDb();
        var setting = db.GetConnectionScope("setting");
        setting.CodeFirst.InitTables<UniiVersion, UniiTerm>();
        setting.Insertable(new[]
        {
            new UniiVersion { BitIndex = 0, Version = "2020-01-01", IsLatest = 0 },
            new UniiVersion { BitIndex = 1, Version = "2026-08-04", IsLatest = 1 }
        }).ExecuteCommand();
        setting.Insertable(new[]
        {
            new UniiTerm { Code = "R16CO5Y76E", Name = "ASPIRIN", VersionMaskLo = 0b11, VersionMaskHi = 0 },
            new UniiTerm { Code = "639R3FM6GZ", Name = "VUSTANACICLIB", VersionMaskLo = 0b10, VersionMaskHi = 0 },
            new UniiTerm { Code = "WK2XYI10QM", Name = "IBUPROFEN", VersionMaskLo = 0b10, VersionMaskHi = 0 },
            new UniiTerm { Code = "0001H6R5H1", Name = "CEROUS SALICYLATE", VersionMaskLo = 0b01, VersionMaskHi = 0 }
        }).ExecuteCommand();

        var catalog = await new TrialDesignCatalogService(db).LoadAsync(101, []);
        var row = new TrialDesignRow(catalog, new Dictionary<string, string>
        {
            ["TSPARMCD"] = "TRT",
            ["TSPARM"] = "Investigational Therapy or Treatment",
            ["TSVAL"] = ""
        });

        Assert.False(row.HasValueOptions);
        row.Ref = "UNII";
        Assert.True(row.HasAsyncValueOptions);
        Assert.True(row.HasValueOptions);
        Assert.True(row.IsValueExtensible);

        // Default UNII version is latest ("2026-08-04") -> name-ordered for TSVAL, code-ordered for TSVALCD.
        var latestSuggestions = await row.SearchAsyncValueOptionsAsync("", CancellationToken.None);
        Assert.Equal(["ASPIRIN", "IBUPROFEN", "VUSTANACICLIB"], latestSuggestions.Select(t => t.Value).ToArray());
        Assert.All(latestSuggestions, t => Assert.Equal(("UNII", "2026-08-04"), (t.Reference, t.Version)));

        var latestCodeSuggestions = await row.SearchAsyncValueOptionsAsync("", CancellationToken.None, prioritizeCode: true);
        Assert.Equal(["639R3FM6GZ", "R16CO5Y76E", "WK2XYI10QM"], latestCodeSuggestions.Select(t => t.Code).ToArray());

        // Prefix search by name and code, plus substring search.
        var byName = await row.SearchAsyncValueOptionsAsync("aspir", CancellationToken.None);
        Assert.Equal("R16CO5Y76E", Assert.Single(byName).Code);
        var byCode = await row.SearchAsyncValueOptionsAsync("639r", CancellationToken.None, prioritizeCode: true);
        Assert.Equal(("VUSTANACICLIB", "639R3FM6GZ"), (Assert.Single(byCode).Value, byCode[0].Code));
        var bySubstring = await row.SearchAsyncValueOptionsAsync("profen", CancellationToken.None);
        Assert.Equal("IBUPROFEN", Assert.Single(bySubstring).Value);

        // Explicit TSVCDVER filters UNII recommendations to that version.
        row.Version = "2020-01-01";
        var oldVersionSuggestions = await row.SearchAsyncValueOptionsAsync("", CancellationToken.None);
        Assert.Equal(["ASPIRIN", "CEROUS SALICYLATE"], oldVersionSuggestions.Select(t => t.Value).ToArray());
        Assert.All(oldVersionSuggestions, t => Assert.Equal("2020-01-01", t.Version));
        row.Version = "";

        // Headless UI: both TSVAL (substance name) and TSVALCD (10-char UNII code) open AutoComplete and cross-populate all fields.
        await headless.Session.Dispatch(() =>
        {
            var valColumn = new TrialDesignChoiceColumn
            {
                IsValue = true,
                Width = new GridLength(270),
                Binding = new Binding(nameof(TrialDesignRow.Val))
            };
            var codeColumn = new TrialDesignValueCodeColumn
            {
                Width = new GridLength(130),
                Binding = new Binding(nameof(TrialDesignRow.ValCode))
            };
            var grid = new DataGrid { SelectionUnit = DataGridSelectionUnit.Cell, ItemsSource = new[] { row } };
            grid.Columns.Add(valColumn);
            grid.Columns.Add(codeColumn);
            var window = new Window { Width = 600, Height = 400, Content = grid };
            window.Show();
            try
            {
                void Pump()
                {
                    window.UpdateLayout();
                    Dispatcher.UIThread.RunJobs();
                    window.UpdateLayout();
                }

                void ClickOption(DataGridCell targetCell, string expectedContent)
                {
                    grid.BeginEdit(targetCell);
                    Pump();
                    var autoComplete = Assert.Single(targetCell.GetVisualDescendants().OfType<AtomUI.Desktop.Controls.AutoComplete>());
                    Assert.True(autoComplete.IsDropDownOpen);

                    var popup = Assert.Single(autoComplete.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.Popup>());
                    var candidateList = Assert.Single(
                        ((popup.Child as Visual)?.GetVisualDescendants() ?? [])
                            .OfType<AtomUI.Desktop.Controls.Primitives.CandidateList>());
                    var option = Assert.Single(candidateList.Items.OfType<AtomUI.Desktop.Controls.IAutoCompleteOption>(),
                        o => string.Equals(o.Content?.ToString(), expectedContent, StringComparison.Ordinal));
                    var item = Assert.IsType<AtomUI.Desktop.Controls.Primitives.CandidateListItem>(
                        candidateList.ContainerFromItem(option));
                    var pointer = new Pointer(1, PointerType.Mouse, true);
                    var pressedProps = new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed);
                    item.RaiseEvent(new PointerPressedEventArgs(item, pointer, item, new Point(10, 10), 0, pressedProps, KeyModifiers.None));
                    var releasedProps = new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased);
                    item.RaiseEvent(new PointerReleasedEventArgs(item, pointer, item, new Point(10, 10), 1, releasedProps, KeyModifiers.None, MouseButton.Left));
                    Pump();
                }

                Pump();
                var valCell = Assert.Single(grid.GetVisualDescendants().OfType<DataGridCell>(),
                    c => ReferenceEquals(c.Column, valColumn) && ReferenceEquals(c.DataItem, row));
                ClickOption(valCell, "ASPIRIN");
                Assert.Equal(("ASPIRIN", "R16CO5Y76E", "UNII", "2026-08-04"), (row.Val, row.ValCode, row.Ref, row.Version));

                // Now clear TSVALCD/TSVAL and pick 639R3FM6GZ from TSVALCD -> populates both TSVALCD and TSVAL.
                row.Val = "";
                row.ValCode = "";
                Pump();
                var codeCell = Assert.Single(grid.GetVisualDescendants().OfType<DataGridCell>(),
                    c => ReferenceEquals(c.Column, codeColumn) && ReferenceEquals(c.DataItem, row));
                ClickOption(codeCell, "639R3FM6GZ");
                Assert.Equal(("VUSTANACICLIB", "639R3FM6GZ", "UNII", "2026-08-04"), (row.Val, row.ValCode, row.Ref, row.Version));

                // Re-selecting an existing TSVAL when TSVALCD is missing still commits and syncs TSVALCD/TSVCDVER.
                row.Val = "VUSTANACICLIB";
                row.ValCode = "";
                row.Version = "";
                Pump();
                ClickOption(valCell, "VUSTANACICLIB");
                Assert.Equal(("VUSTANACICLIB", "639R3FM6GZ", "UNII", "2026-08-04"), (row.Val, row.ValCode, row.Ref, row.Version));
            }
            finally
            {
                window.Close();
            }
        }, CancellationToken.None);
    }

    [Fact]
    public async Task UniiPopupPrioritizesCleanSubstanceNamesOverIupacChemicalStrings()
    {
        using var db = OpenCatalogDb();
        var setting = db.GetConnectionScope("setting");
        setting.CodeFirst.InitTables<UniiVersion, UniiTerm>();
        setting.Insertable(new[]
        {
            new UniiVersion { BitIndex = 0, Version = "2026-02-26", IsLatest = 0 },
            new UniiVersion { BitIndex = 1, Version = "2026-08-04", IsLatest = 1 }
        }).ExecuteCommand();
        setting.Insertable(new[]
        {
            new UniiTerm
            {
                Code = "8N5C9L9PDH",
                Name = "((((3E)-20-OXOPREGN-4-EN-3-YLIDENE)AMINO)OXY)ACETIC ACID",
                VersionMaskLo = 0b11,
                VersionMaskHi = 0
            },
            new UniiTerm
            {
                Code = "LHW5PQ8XBY",
                Name = "(25R,52S)-52-((((9H-FLUOREN-9-YL)METHOXY)CARBONYL)AMINO)-25-(TERT-BUTOXYCARBONYL)-2,2-DIMETHYL-4,23,28,37,46-PENTAOXO-3,32,35,41,44-PENTAOXA-24,29,38,47-TETRAAZATRIPENTACONTAN-53-OIC ACID",
                VersionMaskLo = 0b10,
                VersionMaskHi = 0
            },
            new UniiTerm { Code = "DMA9PH4XE3", Name = "2-AMINOETHYL-AMINO PALBOCICLIB", VersionMaskLo = 0b11, VersionMaskHi = 0 },
            new UniiTerm { Code = "VU00000001", Name = "VU-0238429", VersionMaskLo = 0b11, VersionMaskHi = 0 },
            new UniiTerm { Code = "639R3FM6GZ", Name = "VUSTANACICLIB", VersionMaskLo = 0b11, VersionMaskHi = 0 },
            new UniiTerm { Code = "R16CO5Y76E", Name = "ASPIRIN", VersionMaskLo = 0b11, VersionMaskHi = 0 }
        }).ExecuteCommand();

        var catalog = await new TrialDesignCatalogService(db).LoadAsync(101, []);
        var row = new TrialDesignRow(catalog, new Dictionary<string, string>
        {
            ["TSPARMCD"] = "TRT",
            ["TSPARM"] = "Investigational Therapy or Treatment",
            ["TSVCDREF"] = "UNII",
            ["TSVCDVER"] = "2026-08-04"
        });

        // Empty query puts clean A-Z substance names first, ahead of IUPAC formulas like (25R,52S)-... or ((((3E)-...
        var emptyNameSuggestions = await row.SearchAsyncValueOptionsAsync("", CancellationToken.None);
        Assert.Equal(["ASPIRIN", "VUSTANACICLIB"], emptyNameSuggestions.Take(2).Select(t => t.Value).ToArray());

        // Empty code query also prioritizes codes whose names are clean substance names.
        var emptyCodeSuggestions = await row.SearchAsyncValueOptionsAsync("", CancellationToken.None, prioritizeCode: true);
        Assert.Equal(["639R3FM6GZ", "R16CO5Y76E"], emptyCodeSuggestions.Take(2).Select(t => t.Code).ToArray());

        // Alphabetic prefix query prioritizes clean drug names over hyphenated lab codes.
        var vuSuggestions = await row.SearchAsyncValueOptionsAsync("vu", CancellationToken.None);
        Assert.Equal("VUSTANACICLIB", vuSuggestions[0].Value);

        // Substring query prioritizes clean A-Z drug names ahead of digit/IUPAC prefixed derivatives.
        var ciclibSuggestions = await row.SearchAsyncValueOptionsAsync("ciclib", CancellationToken.None);
        Assert.Equal("VUSTANACICLIB", ciclibSuggestions[0].Value);

        // Explicit lookup by UNII code or IUPAC prefix still finds the exact chemical entry when requested.
        var byExplicitCode = await row.SearchAsyncValueOptionsAsync("LHW5PQ8XBY", CancellationToken.None, prioritizeCode: true);
        Assert.Equal("LHW5PQ8XBY", Assert.Single(byExplicitCode).Code);
        var byExplicitIupac = await row.SearchAsyncValueOptionsAsync("(25R", CancellationToken.None);
        Assert.Equal("LHW5PQ8XBY", Assert.Single(byExplicitIupac).Code);

        // CURTRT (SD2241) exposes UNII versions when TSVCDREF is blank.
        var curtrtRow = new TrialDesignRow(catalog, new Dictionary<string, string> { ["TSPARMCD"] = "CURTRT" });
        Assert.Equal(["2026-08-04", "2026-02-26"], curtrtRow.VersionOptions);
    }

    [Fact]
    public async Task UniiPopupShowsBrowseOptionsWhenReopenedAndClearButtonClearsValue()
    {
        using var db = OpenCatalogDb();
        var setting = db.GetConnectionScope("setting");
        setting.CodeFirst.InitTables<UniiVersion, UniiTerm>();
        setting.Insertable(new[]
        {
            new UniiVersion { BitIndex = 0, Version = "2026-08-04", IsLatest = 1 }
        }).ExecuteCommand();
        setting.Insertable(new[]
        {
            new UniiTerm { Code = "R16CO5Y76E", Name = "ASPIRIN", VersionMaskLo = 1, VersionMaskHi = 0 },
            new UniiTerm { Code = "WK2XYI10QM", Name = "IBUPROFEN", VersionMaskLo = 1, VersionMaskHi = 0 },
            new UniiTerm { Code = "639R3FM6GZ", Name = "VUSTANACICLIB", VersionMaskLo = 1, VersionMaskHi = 0 }
        }).ExecuteCommand();

        setting.CodeFirst.InitTables<SdtmCtVersion, SdtmCtCodeList, SdtmCtTerm>();
        setting.Insertable(new[]
        {
            new SdtmCtVersion { BitIndex = 0, VersionDate = "2026-09-25", IsLatest = 1 }
        }).ExecuteCommand();
        setting.Insertable(new[]
        {
            new VariableCodeList { VariableName = "TS.TSVAL.TSPARMCD.EQ.ROUTE", CodeListRef = "CL.ROUTE" }
        }).ExecuteCommand();
        setting.Insertable(new[]
        {
            new SdtmCtCodeList { CodeListRef = "CL.ROUTE", CodeListCode = "C66729", CodeListName = "Route of Administration", Extensible = "Yes", VersionMaskLo = 1, VersionMaskHi = 0 }
        }).ExecuteCommand();
        setting.Insertable(new[]
        {
            new SdtmCtTerm { CodeListRef = "CL.ROUTE", CodeValue = "INTRAVENOUS", Code = "C38276", DecodedValue = "Intravenous", VersionMaskLo = 1, VersionMaskHi = 0 },
            new SdtmCtTerm { CodeListRef = "CL.ROUTE", CodeValue = "ORAL", Code = "C38288", DecodedValue = "Oral", VersionMaskLo = 1, VersionMaskHi = 0 }
        }).ExecuteCommand();

        var catalog = await new TrialDesignCatalogService(db).LoadAsync(101, []);
        var row = new TrialDesignRow(catalog, new Dictionary<string, string>
        {
            ["TSPARMCD"] = "TRT",
            ["TSPARM"] = "Investigational Therapy or Treatment",
            ["TSVAL"] = "VUSTANACICLIB",
            ["TSVALCD"] = "639R3FM6GZ",
            ["TSVCDREF"] = "UNII",
            ["TSVCDVER"] = "2026-08-04"
        });
        var ctRow = new TrialDesignRow(catalog, new Dictionary<string, string>
        {
            ["TSPARMCD"] = "ROUTE",
            ["TSPARM"] = "Route of Administration",
            ["TSVAL"] = "ORAL",
            ["TSVALCD"] = "C38288",
            ["TSVCDREF"] = "CDISC CT",
            ["TSVCDVER"] = "2026-09-25"
        });

        await headless.Session.Dispatch(() =>
        {
            var valColumn = new TrialDesignChoiceColumn
            {
                IsValue = true,
                Width = new GridLength(270),
                Binding = new Binding(nameof(TrialDesignRow.Val))
            };
            var codeColumn = new TrialDesignValueCodeColumn
            {
                Width = new GridLength(130),
                Binding = new Binding(nameof(TrialDesignRow.ValCode))
            };
            var grid = new DataGrid { SelectionUnit = DataGridSelectionUnit.Cell, CornerRadius = default, ItemsSource = new[] { row, ctRow } };
            grid.Columns.Add(valColumn);
            grid.Columns.Add(codeColumn);
            var window = new Window { Width = 600, Height = 400, CornerRadius = default, Content = grid };
            window.Show();
            try
            {
                void Pump()
                {
                    window.UpdateLayout();
                    Dispatcher.UIThread.RunJobs();
                    window.UpdateLayout();
                }

                string[] ReadPopupOptions(AtomUI.Desktop.Controls.AutoComplete ac)
                {
                    var popup = Assert.Single(ac.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.Popup>());
                    var candidateList = Assert.Single(
                        ((popup.Child as Visual)?.GetVisualDescendants() ?? [])
                            .OfType<AtomUI.Desktop.Controls.Primitives.CandidateList>());
                    return candidateList.Items.OfType<AtomUI.Desktop.Controls.IAutoCompleteOption>()
                        .Select(o => o.Content?.ToString() ?? string.Empty).ToArray();
                }

                void ClickPopupOption(AtomUI.Desktop.Controls.AutoComplete ac, string expectedContent)
                {
                    var popup = Assert.Single(ac.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.Popup>());
                    var candidateList = Assert.Single(
                        ((popup.Child as Visual)?.GetVisualDescendants() ?? [])
                            .OfType<AtomUI.Desktop.Controls.Primitives.CandidateList>());
                    var option = Assert.Single(candidateList.Items.OfType<AtomUI.Desktop.Controls.IAutoCompleteOption>(),
                        o => string.Equals(o.Content?.ToString(), expectedContent, StringComparison.Ordinal));
                    var item = Assert.IsType<AtomUI.Desktop.Controls.Primitives.CandidateListItem>(
                        candidateList.ContainerFromItem(option));
                    var pointer = new Pointer(1, PointerType.Mouse, true);
                    var pressedProps = new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed);
                    item.RaiseEvent(new PointerPressedEventArgs(item, pointer, item, new Point(10, 10), 0, pressedProps, KeyModifiers.None));
                    var releasedProps = new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased);
                    item.RaiseEvent(new PointerReleasedEventArgs(item, pointer, item, new Point(10, 10), 1, releasedProps, KeyModifiers.None, MouseButton.Left));
                    Pump();
                }

                void ClickClearButton(AtomUI.Desktop.Controls.AutoComplete ac)
                {
                    foreach (var v in window.GetVisualDescendants())
                    {
                        if (v.GetType().Name == "WindowVisualLayerClip")
                            v.Clip = null;
                    }
                    var clearButton = Assert.Single(ac.GetVisualDescendants().OfType<Avalonia.Controls.Button>(),
                        b => b.Name == "PART_ClearButton");
                    Assert.True(clearButton.IsVisible);
                    var clearCenter = Assert.NotNull(clearButton.TranslatePoint(
                        new Point(clearButton.Bounds.Width / 2, clearButton.Bounds.Height / 2), window));
                    window.MouseDown(clearCenter, MouseButton.Left);
                    Pump();
                    window.MouseUp(clearCenter, MouseButton.Left);
                    Pump();
                }

                Pump();

                // 1. Reopening a UNII TSVAL cell with an existing value shows current + browseable options.
                var valCell = Assert.Single(grid.GetVisualDescendants().OfType<DataGridCell>(),
                    c => ReferenceEquals(c.Column, valColumn) && ReferenceEquals(c.DataItem, row));
                grid.BeginEdit(valCell);
                Pump();

                var autoComplete = Assert.Single(valCell.GetVisualDescendants().OfType<AtomUI.Desktop.Controls.AutoComplete>());
                Assert.True(autoComplete.IsDropDownOpen);
                Assert.Equal(["VUSTANACICLIB", "ASPIRIN", "IBUPROFEN"], ReadPopupOptions(autoComplete));

                // Clicking the clear icon clears both textbox and Value, keeps edit mode open, and refreshes browseable options.
                var textBox = Assert.Single(autoComplete.GetVisualDescendants().OfType<TextBox>(), tb => tb.Name == "PART_TextBox");
                ClickClearButton(autoComplete);
                Assert.True(valCell.IsEditing);
                Assert.Equal(string.Empty, textBox.Text ?? string.Empty);
                Assert.Equal(string.Empty, autoComplete.Value ?? string.Empty);
                Assert.True(autoComplete.IsDropDownOpen);
                Assert.Equal(["ASPIRIN", "IBUPROFEN", "VUSTANACICLIB"], ReadPopupOptions(autoComplete));

                // Picking another option from the refreshed list commits and syncs all UNII fields.
                ClickPopupOption(autoComplete, "ASPIRIN");
                Assert.False(valCell.IsEditing);
                Assert.Equal(("ASPIRIN", "R16CO5Y76E", "UNII", "2026-08-04"), (row.Val, row.ValCode, row.Ref, row.Version));

                // 2. Reopening UNII TSVALCD also shows current + browseable codes and clear button clears + commits empty.
                var codeCell = Assert.Single(grid.GetVisualDescendants().OfType<DataGridCell>(),
                    c => ReferenceEquals(c.Column, codeColumn) && ReferenceEquals(c.DataItem, row));
                grid.BeginEdit(codeCell);
                Pump();

                var codeAutoComplete = Assert.Single(codeCell.GetVisualDescendants().OfType<AtomUI.Desktop.Controls.AutoComplete>());
                Assert.True(codeAutoComplete.IsDropDownOpen);
                Assert.Equal(["R16CO5Y76E", "639R3FM6GZ", "WK2XYI10QM"], ReadPopupOptions(codeAutoComplete));

                var codeTextBox = Assert.Single(codeAutoComplete.GetVisualDescendants().OfType<TextBox>(), tb => tb.Name == "PART_TextBox");
                ClickClearButton(codeAutoComplete);
                Assert.True(codeCell.IsEditing);
                Assert.Equal(string.Empty, codeTextBox.Text ?? string.Empty);
                Assert.Equal(string.Empty, codeAutoComplete.Value ?? string.Empty);
                grid.CommitEdit();
                Pump();
                Assert.Equal(string.Empty, row.ValCode);

                // 3. CDISC CT TSVAL behaves identically: reopening shows all options and clear icon clears while staying in edit mode.
                var ctValCell = Assert.Single(grid.GetVisualDescendants().OfType<DataGridCell>(),
                    c => ReferenceEquals(c.Column, valColumn) && ReferenceEquals(c.DataItem, ctRow));
                grid.BeginEdit(ctValCell);
                Pump();

                var ctAutoComplete = Assert.Single(ctValCell.GetVisualDescendants().OfType<AtomUI.Desktop.Controls.AutoComplete>());
                Assert.True(ctAutoComplete.IsDropDownOpen);
                Assert.Equal(["INTRAVENOUS", "ORAL"], ReadPopupOptions(ctAutoComplete));

                var ctTextBox = Assert.Single(ctAutoComplete.GetVisualDescendants().OfType<TextBox>(), tb => tb.Name == "PART_TextBox");
                ClickClearButton(ctAutoComplete);
                Assert.True(ctValCell.IsEditing);
                Assert.Equal(string.Empty, ctTextBox.Text ?? string.Empty);
                Assert.Equal(string.Empty, ctAutoComplete.Value ?? string.Empty);
                Assert.True(ctAutoComplete.IsDropDownOpen);
                Assert.Equal(["INTRAVENOUS", "ORAL"], ReadPopupOptions(ctAutoComplete));
                grid.CommitEdit();
                Pump();
                Assert.Equal(string.Empty, ctRow.Val);
            }
            finally
            {
                window.Close();
            }
        }, CancellationToken.None);
    }

    private static TrialDesignViewModel CreateEditor(int projectId, TrialDesignStore store, ISqlSugarClient db, IDialogHostService? dialogHostService = null) => new(
        new CurrentProjectService { CurrentProject = new Project { Id = projectId, ProjectCode = "NEW-STUDY" } },
        store, new TrialDesignCatalogService(db), new RecordingMessages(), dialogHostService);

    private sealed class StubDialogHostService : IDialogHostService
    {
        public int CallCount { get; private set; }
        public string? LastDialogName { get; private set; }
        public IDialogParameters? LastParameters { get; private set; }
        public IDialogResult NextResult { get; set; } = new DialogHostResult { Result = DialogButtonResult.Cancel };

        public Task<IDialogResult> ShowDialogAsync(string name, IDialogParameters? parameters, string dialogHostName = "Root")
        {
            CallCount++;
            LastDialogName = name;
            LastParameters = parameters;
            return Task.FromResult(NextResult);
        }
    }

    private sealed class RecordingMessages : IMessageService
    {
        public List<string> Errors { get; } = [];
        public void Info(string message, Action? onClose = null) => onClose?.Invoke();
        public void Success(string message, Action? onClose = null) => onClose?.Invoke();
        public void Warning(string message, Action? onClose = null) => onClose?.Invoke();
        public void Error(string message, Action? onClose = null)
        {
            Errors.Add(message);
            onClose?.Invoke();
        }

        public ILoadingMessageHandle Loading(string message, Action? onClose = null, TimeSpan? expiration = null) =>
            new RecordingLoadingHandle(onClose);
    }

    private sealed class RecordingLoadingHandle(Action? initialOnClose) : ILoadingMessageHandle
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

    private static SqlSugarScope OpenCatalogDb()
    {
        var db = new SqlSugarScope([
            new ConnectionConfig { ConfigId = "project", DbType = DbType.Sqlite, ConnectionString = "Data Source=:memory:" },
            new ConnectionConfig { ConfigId = "setting", DbType = DbType.Sqlite, ConnectionString = "Data Source=:memory:" }
        ]);
        db.GetConnectionScope("project").CodeFirst.InitTables(typeof(ValueLevel), typeof(WhereClause), typeof(Dataset), typeof(Variable),
            typeof(CodeList), typeof(Term), typeof(PatChes.Models.Dictionary));
        db.GetConnectionScope("setting").CodeFirst.InitTables<VariableCodeList, CodeListReference, CodeListTerm>();
        return db;
    }
}

public sealed partial class TrialDesignTestApp : Application
{
    public override void Initialize()
    {
        base.Initialize();
        Resources.MergedDictionaries.Add(new Avalonia.Markup.Xaml.Styling.ResourceInclude(new Uri("avares://PatChes/"))
        {
            Source = new Uri("avares://PatChes/Controls/ToastStack/Themes/ToastStackTheme.axaml")
        });
        Resources.MergedDictionaries.Add(new Avalonia.Markup.Xaml.Styling.ResourceInclude(new Uri("avares://PatChes/"))
        {
            Source = new Uri("avares://PatChes/Controls/Sidebar/Themes/SidebarTheme.axaml")
        });
        Resources.MergedDictionaries.Add(new Avalonia.Markup.Xaml.Styling.ResourceInclude(new Uri("avares://PatChes/"))
        {
            Source = new Uri("avares://PatChes/Controls/Tooltip/Themes/TooltipTheme.axaml")
        });
        Hairline.Register(Resources);
        ThemeBrushes.Register(Resources);
        ThemeBrushes.Apply(false);
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<TrialDesignTestApp>()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions())
        .WithAtomUIDefaultOptions()
        .UseAtomUI(builder =>
        {
            builder.UseDesktopControls();
            builder.UseAntDesign(language => language.AddDesktopControls());
            UiText.Register(builder.Localization);
        });
}
