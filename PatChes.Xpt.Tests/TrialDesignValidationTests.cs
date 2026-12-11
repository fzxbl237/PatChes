using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LiteDB;
using PatChes.Controls.DataGrid;
using PatChes.Models;
using PatChes.Models.Enums;
using PatChes.Models.Settings;
using PatChes.Services;
using PatChes.Services.Interface;
using PatChes.Validations;
using PatChes.ViewModels;
using PatChes.Views;
using SqlSugar;
using DataGrid = PatChes.Controls.DataGrid.DataGrid;
using DataGridCell = PatChes.Controls.DataGrid.DataGridCell;
using Window = AtomUI.Desktop.Controls.Window;

namespace PatChes.Xpt.Tests;

[Collection(HeadlessUiCollection.Name)]
public sealed class TrialDesignValidationTests(TrialDesignHeadlessFixture headless)
{
    [Fact]
    public async Task ValidatesRequiredVariablesLengthsAsciiAndUnexpectedCharacters()
    {
        using var db = OpenCatalogDb();
        var catalog = await new TrialDesignCatalogService(db).LoadAsync(101, []);

        var invalidRow = Row(catalog, new Dictionary<string, string>
        {
            ["STUDYID"] = "",
            ["TSSEQ"] = "0",
            ["TSPARMCD"] = "TOOLONGCD\u00E9",
            ["TSPARM"] = new string('A', 41),
            ["TSVAL"] = " leading",
            ["TSGRPID"] = "...",
            ["TSVCDREF"] = "Line1\nLine2"
        });

        var report = TrialDesignValidator.Validate([invalidRow], catalog, "STDY1");
        var errors = report.RowErrors[invalidRow];

        AssertHasRule(errors, nameof(TrialDesignRow.StudyId), "SD0002", DataGridValidationSeverity.Error);
        AssertHasRule(errors, nameof(TrialDesignRow.Seq), "SD0055", DataGridValidationSeverity.Error);
        AssertHasRule(errors, nameof(TrialDesignRow.ParmCode), "SD0020", DataGridValidationSeverity.Error);
        AssertHasRule(errors, nameof(TrialDesignRow.ParmCode), "SD1029", DataGridValidationSeverity.Error);
        AssertHasRule(errors, nameof(TrialDesignRow.Parm), "SD0019", DataGridValidationSeverity.Error);
        AssertHasRule(errors, nameof(TrialDesignRow.Val), "SD1021", DataGridValidationSeverity.Warning);
        AssertHasRule(errors, nameof(TrialDesignRow.GroupId), "SD1021", DataGridValidationSeverity.Warning);
        AssertHasRule(errors, nameof(TrialDesignRow.Ref), "SD1021", DataGridValidationSeverity.Warning);
    }

    [Fact]
    public async Task ValidatesCrossRowUniquenessConsistencyAndSingleRecordParameters()
    {
        using var db = OpenCatalogDb();
        var catalog = await new TrialDesignCatalogService(db).LoadAsync(101, []);

        var addon1 = Row(catalog, Base("STUDY1", "1", "ADDON", "Added on to Existing Treatments", "Y"));
        var addon2 = Row(catalog, Base("STUDY1", "1.0", "ADDON", "Added on to Existing Treatments", "N"));
        var dupParm1 = Row(catalog, Base("STUDY1", "1", "CUSTOM1", "First Name", "ValA", valCode: "C1", reference: "REF1"));
        var dupParm2 = Row(catalog, Base("STUDY1", "2", "CUSTOM1", "Second Name", "ValA", valCode: "C2", reference: "REF1"));
        var dupCode = Row(catalog, Base("STUDY1", "1", "CUSTOM2", "First Name", "ValB"));
        var stop1 = Row(catalog, Base("STUDY1", "1", "STOPRULE", "Study Stop Rules", "Same Text", valCode: "C1", reference: "REF1"));
        var stop2 = Row(catalog, Base("STUDY1", "2", "STOPRULE", "Study Stop Rules", "Same Text", valCode: "C2", reference: "REF1"));

        var report = TrialDesignValidator.Validate([addon1, addon2, dupParm1, dupParm2, dupCode, stop1, stop2], catalog, "STUDY1");

        // SD1038 (duplicate numeric sequence 1 vs 1.0 within STUDY1 + ADDON) and SD1214 (multiple ADDON)
        AssertHasRule(report.RowErrors[addon1], nameof(TrialDesignRow.Seq), "SD1038", DataGridValidationSeverity.Error);
        AssertHasRule(report.RowErrors[addon2], nameof(TrialDesignRow.Seq), "SD1038", DataGridValidationSeverity.Error);
        AssertHasRule(report.RowErrors[addon1], nameof(TrialDesignRow.ParmCode), "SD1214", DataGridValidationSeverity.Error);
        AssertHasRule(report.RowErrors[addon2], nameof(TrialDesignRow.ParmCode), "SD1214", DataGridValidationSeverity.Error);

        // SD1069 (inconsistent TSPARM within TSPARMCD) & SD1070 (inconsistent TSPARMCD within TSPARM)
        AssertHasRule(report.RowErrors[dupParm1], nameof(TrialDesignRow.Parm), "SD1069", DataGridValidationSeverity.Error);
        AssertHasRule(report.RowErrors[dupParm2], nameof(TrialDesignRow.Parm), "SD1069", DataGridValidationSeverity.Error);
        AssertHasRule(report.RowErrors[dupParm1], nameof(TrialDesignRow.ParmCode), "SD1070", DataGridValidationSeverity.Error);
        AssertHasRule(report.RowErrors[dupCode], nameof(TrialDesignRow.ParmCode), "SD1070", DataGridValidationSeverity.Error);

        // SD1278 (inconsistent TSVALCD within TSVAL/TSVCDREF/TSPARMCD), exempt for STOPRULE
        AssertHasRule(report.RowErrors[dupParm1], nameof(TrialDesignRow.ValCode), "SD1278", DataGridValidationSeverity.Warning);
        AssertHasRule(report.RowErrors[dupParm2], nameof(TrialDesignRow.ValCode), "SD1278", DataGridValidationSeverity.Warning);
        Assert.False(report.RowErrors.TryGetValue(stop1, out var stop1Errs) &&
            stop1Errs.TryGetValue(nameof(TrialDesignRow.ValCode), out var stop1Codes) &&
            stop1Codes.Any(e => e.Message.Contains("SD1278")));
    }

    [Fact]
    public async Task ValidatesTsvalAndTsvalnfMutualExclusionAndIso21090Rules()
    {
        using var db = OpenCatalogDb();
        var catalog = await new TrialDesignCatalogService(db).LoadAsync(101, []);

        var missingBoth = Row(catalog, Base("STUDY1", "1", "TITLE", "Trial Title", ""));
        var unfilledOptional = Row(catalog, Base("STUDY1", "1", "KEYWORD", "Protocol Keyword", ""), isOptionalPreset: true);
        var brokenOptional = Row(catalog, Base("", "0", "BADOPTCODE", "Protocol Keyword", ""), isOptionalPreset: true);
        var populatedBoth = Row(catalog, Base("STUDY1", "2", "TITLE", "Trial Title", "A Study", valNf: "UNK"));
        var badNullFlavor = Row(catalog, Base("STUDY1", "3", "TITLE", "Trial Title", "", valNf: "INVALID_NF"));
        var nullFlavorInVal = Row(catalog, Base("STUDY1", "4", "TITLE", "Trial Title", "Not applicable"));
        var validNullFlavor = Row(catalog, Base("STUDY1", "5", "TITLE", "Trial Title", "", valNf: "NA"));

        var report = TrialDesignValidator.Validate(
            [missingBoth, unfilledOptional, brokenOptional, populatedBoth, badNullFlavor, nullFlavorInVal, validNullFlavor], catalog, "STUDY1");

        AssertHasRule(report.RowErrors[missingBoth], nameof(TrialDesignRow.Val), "SD2017", DataGridValidationSeverity.Error);
        AssertHasRule(report.RowErrors[unfilledOptional], nameof(TrialDesignRow.Val), "SD2017", DataGridValidationSeverity.Warning);
        AssertHasRule(report.RowErrors[brokenOptional], nameof(TrialDesignRow.StudyId), "SD0002", DataGridValidationSeverity.Error);
        AssertHasRule(report.RowErrors[brokenOptional], nameof(TrialDesignRow.Seq), "SD0055", DataGridValidationSeverity.Error);
        AssertHasRule(report.RowErrors[brokenOptional], nameof(TrialDesignRow.ParmCode), "SD0020", DataGridValidationSeverity.Error);
        AssertHasRule(report.RowErrors[brokenOptional], nameof(TrialDesignRow.Val), "SD2017", DataGridValidationSeverity.Warning);
        AssertHasRule(report.RowErrors[populatedBoth], nameof(TrialDesignRow.ValNF), "SD2018", DataGridValidationSeverity.Error);
        AssertHasRule(report.RowErrors[badNullFlavor], nameof(TrialDesignRow.ValNF), "SD2283", DataGridValidationSeverity.Error);
        AssertHasRule(report.RowErrors[nullFlavorInVal], nameof(TrialDesignRow.Val), "SD1297", DataGridValidationSeverity.Error);
        Assert.False(report.RowErrors.ContainsKey(validNullFlavor));
    }

    [Fact]
    public async Task ValidatesParameterSpecificFormatsDatesDurationsNumbersRangesAndGenc()
    {
        using var db = OpenCatalogDb();
        var catalog = await new TrialDesignCatalogService(db).LoadAsync(101, []);

        var badAgeMin = Row(catalog, Base("STUDY1", "1", "AGEMIN", "Planned Minimum Age of Subjects", "18Y"));
        var badAgeMax = Row(catalog, Base("STUDY1", "1", "AGEMAX", "Planned Maximum Age of Subjects", "P"));
        var goodLength = Row(catalog, Base("STUDY1", "1", "LENGTH", "Trial Length", "P12W"));
        var badStartDate = Row(catalog, Base("STUDY1", "1", "SSTDTC", "Study Start Date", "not-a-date"));
        var partialStartDate = Row(catalog, Base("STUDY1", "2", "SSTDTC", "Study Start Date", "2025-03"));
        var fullStartDate = Row(catalog, Base("STUDY1", "3", "SSTDTC", "Study Start Date", "2025-03-15"));
        var partialEndDate = Row(catalog, Base("STUDY1", "1", "SENDTC", "Study End Date", "2026-06"));
        var badDcutDate = Row(catalog, Base("STUDY1", "1", "DCUTDTC", "Data Cutoff Date", "2026-02-30"));
        var badPlanSub = Row(catalog, Base("STUDY1", "1", "PLANSUB", "Planned Number of Subjects", "12.5"));
        var badNarms = Row(catalog, Base("STUDY1", "1", "NARMS", "Planned Number of Arms", "-2"));
        var goodActSub = Row(catalog, Base("STUDY1", "1", "ACTSUB", "Actual Number of Subjects", "120"));
        var badRandQtZero = Row(catalog, Base("STUDY1", "1", "RANDQT", "Randomization Quotient", "0"));
        var badRandQtOver = Row(catalog, Base("STUDY1", "2", "RANDQT", "Randomization Quotient", "1.5"));
        var goodRandQt = Row(catalog, Base("STUDY1", "3", "RANDQT", "Randomization Quotient", "0.5"));
        var badRandom = Row(catalog, Base("STUDY1", "1", "RANDOM", "Trial is Randomized", "YES"));
        var badAddon = Row(catalog, Base("STUDY1", "1", "ADDON", "Added on to Existing Treatments", "y"));
        var badAdapt = Row(catalog, Base("STUDY1", "1", "ADAPT", "Adaptive Design", "TRUE"));
        var badCountry = Row(catalog, Base("STUDY1", "1", "FCNTRY", "Planned Country of Investigational Sites", "US"));
        var goodCountry = Row(catalog, Base("STUDY1", "2", "FCNTRY", "Planned Country of Investigational Sites", "USA"));

        var report = TrialDesignValidator.Validate(
            [
                badAgeMin, badAgeMax, goodLength, badStartDate, partialStartDate, fullStartDate,
                partialEndDate, badDcutDate, badPlanSub, badNarms, goodActSub, badRandQtZero,
                badRandQtOver, goodRandQt, badRandom, badAddon, badAdapt, badCountry, goodCountry
            ], catalog, "STUDY1");

        AssertHasRule(report.RowErrors[badAgeMin], nameof(TrialDesignRow.Val), "SD1217", DataGridValidationSeverity.Error);
        AssertHasRule(report.RowErrors[badAgeMax], nameof(TrialDesignRow.Val), "SD1215", DataGridValidationSeverity.Error);
        Assert.False(report.RowErrors.ContainsKey(goodLength));
        AssertHasRule(report.RowErrors[badStartDate], nameof(TrialDesignRow.Val), "SD2247", DataGridValidationSeverity.Error);
        AssertHasRule(report.RowErrors[partialStartDate], nameof(TrialDesignRow.Val), "SD2247A", DataGridValidationSeverity.Error);
        Assert.False(report.RowErrors.ContainsKey(fullStartDate));
        Assert.False(report.RowErrors.ContainsKey(partialEndDate));
        AssertHasRule(report.RowErrors[badDcutDate], nameof(TrialDesignRow.Val), "SD2245", DataGridValidationSeverity.Error);
        AssertHasRule(report.RowErrors[badPlanSub], nameof(TrialDesignRow.Val), "SD1221", DataGridValidationSeverity.Error);
        AssertHasRule(report.RowErrors[badNarms], nameof(TrialDesignRow.Val), "SD2246", DataGridValidationSeverity.Error);
        Assert.False(report.RowErrors.ContainsKey(goodActSub));
        AssertHasRule(report.RowErrors[badRandQtZero], nameof(TrialDesignRow.Val), "SD1269", DataGridValidationSeverity.Error);
        AssertHasRule(report.RowErrors[badRandQtOver], nameof(TrialDesignRow.Val), "SD1269", DataGridValidationSeverity.Error);
        Assert.False(report.RowErrors.ContainsKey(goodRandQt));
        AssertHasRule(report.RowErrors[badRandom], nameof(TrialDesignRow.Val), "SD1223", DataGridValidationSeverity.Error);
        AssertHasRule(report.RowErrors[badAddon], nameof(TrialDesignRow.Val), "SD1295", DataGridValidationSeverity.Error);
        AssertHasRule(report.RowErrors[badAdapt], nameof(TrialDesignRow.Val), "SD1296", DataGridValidationSeverity.Error);
        AssertHasRule(report.RowErrors[badCountry], nameof(TrialDesignRow.Val), "SD1323", DataGridValidationSeverity.Error);
        Assert.False(report.RowErrors.ContainsKey(goodCountry));
    }

    [Fact]
    public async Task ValidatesTerminologyReferencesAndControlledTerminologyRules()
    {
        using var db = OpenCatalogDb();
        var setting = db.GetConnectionScope("setting");
        setting.Insertable(new VariableCodeList { VariableName = "TS.TSVAL.TSPARMCD.EQ.SEXPOP", CodeListRef = "CL.SEXPOP" }).ExecuteCommand();
        setting.Insertable(new CodeListReference { CodeListRef = "CL.SEXPOP", Extensible = "No" }).ExecuteCommand();
        setting.Insertable(new[]
        {
            new CodeListTerm { CodeListRef = "CL.SEXPOP", CodeValue = "BOTH", Code = "C49636" },
            new CodeListTerm { CodeListRef = "CL.SEXPOP", CodeValue = "F", Code = "C16576" },
            new CodeListTerm { CodeListRef = "CL.SEXPOP", CodeValue = "M", Code = "C20197" }
        }).ExecuteCommand();
        setting.Insertable(new VariableCodeList { VariableName = "TS.TSVAL.TSPARMCD.EQ.TTYPE", CodeListRef = "CL.TTYPE" }).ExecuteCommand();
        setting.Insertable(new CodeListReference { CodeListRef = "CL.TTYPE", Extensible = "Yes" }).ExecuteCommand();
        setting.Insertable(new CodeListTerm { CodeListRef = "CL.TTYPE", CodeValue = "SAFETY", Code = "C49667" }).ExecuteCommand();

        var catalog = await new TrialDesignCatalogService(db).LoadAsync(101, []);

        var verWithoutRef = Row(catalog, Base("STUDY1", "1", "TITLE", "Trial Title", "Demo", version: "2025-03-28"));
        var refWithoutVer = Row(catalog, Base("STUDY1", "1", "SEXPOP", "Sex of Participants", "BOTH", valCode: "C49636", reference: "CDISC CT"));
        var badIndicRef = Row(catalog, Base("STUDY1", "1", "INDIC", "Trial Disease/Condition Indication", "Asthma", reference: "MedDRA", version: "27.0"));
        var badTrtRef = Row(catalog, Base("STUDY1", "1", "TRT", "Investigational Therapy or Treatment", "Drug X", reference: "CDISC CT", version: "2025-03-28"));
        var oldPclasNdfrt = Row(catalog, Base("STUDY1", "1", "PCLAS", "Pharmacologic Class", "Analgesic", reference: "NDF-RT", version: "2018-02-05"));
        var newPclasNdfrt = Row(catalog, Base("STUDY1", "2", "PCLAS", "Pharmacologic Class", "Analgesic", reference: "NDF-RT", version: "2024-01-01"));
        var badNonExtensible = Row(catalog, Base("STUDY1", "2", "SEXPOP", "Sex of Participants", "ALL", reference: "CDISC CT", version: "2025-03-28"));
        var badExtensible = Row(catalog, Base("STUDY1", "1", "TTYPE", "Trial Type", "CUSTOM TYPE", reference: "CDISC CT", version: "2025-03-28"));
        var mismatchedValCode = Row(catalog, Base("STUDY1", "2", "TTYPE", "Trial Type", "SAFETY", valCode: "C99999", reference: "CDISC CT", version: "2025-03-28"));
        var wrongParmName = Row(catalog, Base("STUDY1", "1", "SPONSOR", "Wrong Sponsor Label", "Acme Corp"));
        var unknownParmCode = Row(catalog, Base("STUDY1", "1", "MYPARM", "Sponsor Custom Parameter", "Custom"));

        var report = TrialDesignValidator.Validate(
            [
                verWithoutRef, refWithoutVer, badIndicRef, badTrtRef, oldPclasNdfrt, newPclasNdfrt,
                badNonExtensible, badExtensible, mismatchedValCode, wrongParmName, unknownParmCode
            ], catalog, "STUDY1");

        AssertHasRule(report.RowErrors[verWithoutRef], nameof(TrialDesignRow.Ref), "SD1268", DataGridValidationSeverity.Error);
        AssertHasRule(report.RowErrors[refWithoutVer], nameof(TrialDesignRow.Version), "SD1260", DataGridValidationSeverity.Warning);
        AssertHasRule(report.RowErrors[badIndicRef], nameof(TrialDesignRow.Ref), "SD2240", DataGridValidationSeverity.Error);
        AssertHasRule(report.RowErrors[badTrtRef], nameof(TrialDesignRow.Ref), "SD2242", DataGridValidationSeverity.Error);
        Assert.False(report.RowErrors.ContainsKey(oldPclasNdfrt));
        AssertHasRule(report.RowErrors[newPclasNdfrt], nameof(TrialDesignRow.Ref), "SD2243", DataGridValidationSeverity.Error);
        AssertHasRule(report.RowErrors[badNonExtensible], nameof(TrialDesignRow.Val), "CT2004", DataGridValidationSeverity.Error);
        AssertHasRule(report.RowErrors[badExtensible], nameof(TrialDesignRow.Val), "CT2005", DataGridValidationSeverity.Warning);
        AssertHasRule(report.RowErrors[mismatchedValCode], nameof(TrialDesignRow.ValCode), "CT2006", DataGridValidationSeverity.Warning);
        AssertHasRule(report.RowErrors[wrongParmName], nameof(TrialDesignRow.Parm), "CT2003", DataGridValidationSeverity.Error);
        AssertHasRule(report.RowErrors[unknownParmCode], nameof(TrialDesignRow.ParmCode), "CT2002", DataGridValidationSeverity.Warning);
    }

    [Fact]
    public async Task ValidatesCrossParameterDependenciesAndDatasetRequiredParameters()
    {
        using var db = OpenCatalogDb();
        var catalog = await new TrialDesignCatalogService(db).LoadAsync(101, []);

        // Study 1: HLTSUBJI = Y with populated TDIGRP -> SD1306
        var healthy = Row(catalog, Base("STUDY1", "1", "HLTSUBJI", "Healthy Subject Indicator", "Y"));
        var tdigrpForbidden = Row(catalog, Base("STUDY1", "1", "TDIGRP", "Diagnosis Group", "Diabetes", reference: "SNOMED", version: "2024"));

        // Study 2: HLTSUBJI = N, ADDON = Y, STYPE = INTERVENTIONAL, INTTYPE = DRUG, with blank optional presets for TDIGRP/CURTRT/TRT/PCLAS
        var unhealthy = Row(catalog, Base("STUDY2", "1", "HLTSUBJI", "Healthy Subject Indicator", "N"));
        var addonYes = Row(catalog, Base("STUDY2", "1", "ADDON", "Added on to Existing Treatments", "Y"));
        var interventional = Row(catalog, Base("STUDY2", "1", "STYPE", "Study Type", "INTERVENTIONAL"));
        var drug = Row(catalog, Base("STUDY2", "1", "INTTYPE", "Intervention Type", "DRUG"));
        var tdigrpBlankPreset = Row(catalog, Base("STUDY2", "1", "TDIGRP", "Diagnosis Group", ""), isOptionalPreset: true);
        var curtrtBlankPreset = Row(catalog, Base("STUDY2", "1", "CURTRT", "Current Therapy or Treatment", ""), isOptionalPreset: true);
        var trtBlankPreset = Row(catalog, Base("STUDY2", "1", "TRT", "Investigational Therapy or Treatment", ""), isOptionalPreset: true);
        var pclasBlankPreset = Row(catalog, Base("STUDY2", "1", "PCLAS", "Pharmacologic Class", ""), isOptionalPreset: true);

        var report = TrialDesignValidator.Validate(
            [healthy, tdigrpForbidden, unhealthy, addonYes, interventional, drug, tdigrpBlankPreset, curtrtBlankPreset, trtBlankPreset, pclasBlankPreset],
            catalog, "STUDY1");

        AssertHasRule(report.RowErrors[tdigrpForbidden], nameof(TrialDesignRow.Val), "SD1306", DataGridValidationSeverity.Error);
        AssertHasRule(report.RowErrors[tdigrpBlankPreset], nameof(TrialDesignRow.Val), "SD2211", DataGridValidationSeverity.Error);
        AssertHasRule(report.RowErrors[curtrtBlankPreset], nameof(TrialDesignRow.Val), "SD2216", DataGridValidationSeverity.Error);
        AssertHasRule(report.RowErrors[trtBlankPreset], nameof(TrialDesignRow.Val), "SD2219", DataGridValidationSeverity.Error);
        AssertHasRule(report.RowErrors[pclasBlankPreset], nameof(TrialDesignRow.Val), "SD2223", DataGridValidationSeverity.Error);

        // Missing INTMODEL (SD2228), TINDTP (SD2212), SSTDTC (SD2232 FDA Reject) reported at dataset level for STUDY2
        Assert.Contains(report.DatasetIssues, i => i.StudyId == "STUDY2" && i.RuleId == "SD2228" && i.IsError);
        Assert.Contains(report.DatasetIssues, i => i.StudyId == "STUDY2" && i.RuleId == "SD2212" && i.IsError);
        Assert.Contains(report.DatasetIssues, i => i.StudyId == "STUDY2" && i.RuleId == "SD2232" && i.IsError);
        Assert.Contains(report.DatasetIssues, i => i.StudyId == "STUDY2" && i.RuleId == "SD2273" && i.IsWarning);
    }

    [Fact]
    public async Task TrialDesignViewModelAndGridRenderLiveValidationErrorsAndFilterRows()
    {
        using var files = new LiteDatabase(new MemoryStream());
        using var db = OpenCatalogDb();
        var store = new TrialDesignStore(files, reader: null!);
        var editor = new TrialDesignViewModel(
            new CurrentProjectService { CurrentProject = new Project { Id = 101, ProjectCode = "STUDY-VAL" } },
            store,
            new TrialDesignCatalogService(db),
            new RecordingMessages());

        await editor.OnNavigatedToAsync(null!);

        // New project has 38 unfilled required presets (SD2017 errors) and 91 unfilled optional presets (SD2017 warnings + RANDOM SD2206)
        Assert.True(editor.HasValidationErrors);
        Assert.True(editor.ErrorCount >= 38);
        Assert.True(editor.WarningCount >= 91);
        Assert.Equal(editor.Rows, editor.DisplayedRows);
        Assert.True(editor.CanReorderRows);

        var optionalRow = Assert.Single(editor.Rows, row => row.ParmCode == "RANDQT");
        Assert.False(optionalRow.IsRequired);
        Assert.True(optionalRow.HasWarnings);
        Assert.False(optionalRow.HasErrors);

        // Fill one row validly so IsErrorOnly excludes clean rows while keeping both Error and Warning rows
        var validRow = Assert.Single(editor.Rows, row => row.ParmCode == "ACTSUB");
        validRow.Val = "120";
        Assert.False(validRow.HasIssues);

        // Toggle issue filter: DisplayedRows keeps both Error and Warning rows, excludes clean rows, Rows remains 129, reorder disabled
        editor.IsErrorOnly = true;
        Assert.Equal(129, editor.Rows.Count);
        Assert.Equal(128, editor.DisplayedRows.Count);
        Assert.All(editor.DisplayedRows, row => Assert.True(row.HasIssues));
        Assert.Contains(optionalRow, editor.DisplayedRows);
        Assert.DoesNotContain(validRow, editor.DisplayedRows);
        Assert.False(editor.CanReorderRows);
        editor.IsErrorOnly = false;

        // Populate SSTDTC with an incomplete date to trigger SD2247A and verify cell rendering in headless UI
        var sstdtc = Assert.Single(editor.Rows, row => row.ParmCode == "SSTDTC");
        sstdtc.Val = "2026-04";

        await headless.Session.Dispatch(() =>
        {
            var view = new TrialDesignView { DataContext = editor };
            var window = new Window { Width = 1000, Height = 560, Content = view };
            window.Show();
            try
            {
                RefreshLayout();
                var grid = view.FindControl<DataGrid>("TrialDesignGrid")!;
                var valColumn = Assert.Single(grid.Columns, col => col.Header as string == "TSVAL");

                // Optional preset row displays Warning severity on TSVAL cell, upgrades to Error on bad value, and clears when valid
                grid.ScrollIntoView(optionalRow);
                RefreshLayout();
                var optionalCell = Assert.Single(grid.GetVisualDescendants().OfType<DataGridCell>(),
                    cell => cell.IsVisible && cell.OwningRow?.IsVisible == true &&
                        ReferenceEquals(cell.Column, valColumn) && ReferenceEquals(cell.DataItem, optionalRow));
                Assert.Equal(DataGridValidationSeverity.Warning, optionalCell.ValidationSeverity);

                optionalRow.Val = "5";
                RefreshLayout();
                Assert.Equal(DataGridValidationSeverity.Error, optionalCell.ValidationSeverity);
                Assert.False(optionalCell.IsValid);

                optionalRow.Val = "0.5";
                RefreshLayout();
                Assert.Equal(DataGridValidationSeverity.None, optionalCell.ValidationSeverity);
                Assert.True(optionalCell.IsValid);

                grid.ScrollIntoView(sstdtc);
                RefreshLayout();
                var sstdtcCell = Assert.Single(grid.GetVisualDescendants().OfType<DataGridCell>(),
                    cell => cell.IsVisible && cell.OwningRow?.IsVisible == true &&
                        ReferenceEquals(cell.Column, valColumn) && ReferenceEquals(cell.DataItem, sstdtc));

                Assert.Equal(DataGridValidationSeverity.Error, sstdtcCell.ValidationSeverity);
                Assert.False(sstdtcCell.IsValid);
                // Validation cards are not created during grid render.
                Assert.Null(grid.ValidationCardPopup);
                grid.ShowValidationCard(sstdtcCell, immediate: true);
                RefreshLayout();
                var card = grid.ValidationCardPopup;
                Assert.NotNull(card);
                Assert.True(card.IsOpen);
                Assert.Contains(Assert.IsType<Border>(card.Surface).GetVisualDescendants().OfType<SelectableTextBlock>(),
                    text => text.Text == "SD2247A");

                // Entering and canceling (or committing unchanged) edit mode must keep validation visuals available.
                void AssertErrorVisualsPreserved(DataGridCell targetCell)
                {
                    Assert.Equal(DataGridValidationSeverity.Error, targetCell.ValidationSeverity);
                    Assert.False(targetCell.IsValid);
                    Assert.True(targetCell.CanShowValidationCard);
                    var cellBorder = Assert.IsType<Border>(targetCell.GetVisualChildren().First());
                    Assert.Equal(ThemeBrushes.ErrorFill, cellBorder.Background);
                    Assert.Contains(targetCell.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>(), p => p.IsVisible);
                }

                grid.BeginEdit(sstdtcCell);
                RefreshLayout();
                Assert.False(card.IsOpen);
                grid.CancelEdit();
                RefreshLayout();
                AssertErrorVisualsPreserved(sstdtcCell);

                grid.BeginEdit(sstdtcCell);
                RefreshLayout();
                grid.CommitEdit();
                RefreshLayout();
                AssertErrorVisualsPreserved(sstdtcCell);

                // Fix SSTDTC to full ISO 8601 date -> cell becomes valid live!
                sstdtc.Val = "2026-04-15";
                RefreshLayout();
                Assert.Equal(DataGridValidationSeverity.None, sstdtcCell.ValidationSeverity);
                Assert.True(sstdtcCell.IsValid);
                Assert.False(sstdtcCell.CanShowValidationCard);

                // Toggling IsErrorOnly changes CanUserReorderRows dynamically; header and all visible rows must stay aligned.
                var studyIdColumn = Assert.Single(grid.Columns, col => col.Header as string == "STUDYID");

                void AssertHeaderAndRowsAligned(bool expectDragHandle)
                {
                    var expectedX = expectDragHandle ? grid.RowDragHandleOffset : 0d;
                    Assert.Equal(expectDragHandle, grid.CanUserReorderRows);
                    var header = Assert.Single(grid.GetVisualDescendants().OfType<DataGridColumnHeader>(),
                        h => ReferenceEquals(h.OwningColumn, studyIdColumn));
                    Assert.Equal(expectedX, header.Bounds.X, precision: 1);

                    var visibleStudyCells = grid.GetVisualDescendants().OfType<DataGridCell>()
                        .Where(cell => cell.IsVisible && cell.OwningRow?.IsVisible == true &&
                            ReferenceEquals(cell.Column, studyIdColumn))
                        .ToArray();
                    Assert.NotEmpty(visibleStudyCells);
                    foreach (var cell in visibleStudyCells)
                        Assert.Equal(expectedX, cell.Bounds.X, precision: 1);
                }

                AssertHeaderAndRowsAligned(expectDragHandle: true);
                editor.IsErrorOnly = true;
                RefreshLayout();
                AssertHeaderAndRowsAligned(expectDragHandle: false);
                editor.IsErrorOnly = false;
                RefreshLayout();
                AssertHeaderAndRowsAligned(expectDragHandle: true);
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

    private static TrialDesignRow Row(TrialDesignCatalog catalog, IReadOnlyDictionary<string, string> values, bool isOptionalPreset = false) =>
        new(catalog, values, isOptionalPreset);

    private static Dictionary<string, string> Base(
        string studyId,
        string seq,
        string parmCode,
        string parm,
        string val,
        string valNf = "",
        string valCode = "",
        string reference = "",
        string version = "") => new(StringComparer.OrdinalIgnoreCase)
    {
        ["STUDYID"] = studyId,
        ["DOMAIN"] = "TS",
        ["TSSEQ"] = seq,
        ["TSPARMCD"] = parmCode,
        ["TSPARM"] = parm,
        ["TSVAL"] = val,
        ["TSVALNF"] = valNf,
        ["TSVALCD"] = valCode,
        ["TSVCDREF"] = reference,
        ["TSVCDVER"] = version
    };

    private static void AssertHasRule(
        Dictionary<string, List<DataGridValidationResult>> errors,
        string propertyName,
        string ruleId,
        DataGridValidationSeverity severity)
    {
        Assert.True(errors.TryGetValue(propertyName, out var list), $"Expected validation error on '{propertyName}' for rule {ruleId}.");
        Assert.Contains(list, item => item.Severity == severity && item.Message.Contains($"[{ruleId}]", StringComparison.Ordinal));
    }

    private static SqlSugarClient OpenCatalogDb()
    {
        var db = new SqlSugarClient(new List<ConnectionConfig>
        {
            new() { ConfigId = "project", DbType = DbType.Sqlite, ConnectionString = "Data Source=:memory:", IsAutoCloseConnection = false },
            new() { ConfigId = "setting", DbType = DbType.Sqlite, ConnectionString = "Data Source=:memory:", IsAutoCloseConnection = false }
        });
        db.GetConnectionScope("project").CodeFirst.InitTables(typeof(Dataset), typeof(Variable), typeof(ValueLevel),
            typeof(WhereClause), typeof(CodeList), typeof(Term), typeof(PatChes.Models.Dictionary));
        db.GetConnectionScope("setting").CodeFirst.InitTables(typeof(VariableCodeList), typeof(CodeListReference), typeof(CodeListTerm));
        return db;
    }

    private sealed class RecordingMessages : IMessageService
    {
        public List<string> Errors { get; } = [];
        public void Info(string message, Action? onClose = null) { }
        public void Success(string message, Action? onClose = null) { }
        public void Warning(string message, Action? onClose = null) { }
        public void Error(string message, Action? onClose = null) => Errors.Add(message);
        public ILoadingMessageHandle Loading(string message, Action? onClose = null, TimeSpan? expiration = null) =>
            throw new NotSupportedException();
    }
}
