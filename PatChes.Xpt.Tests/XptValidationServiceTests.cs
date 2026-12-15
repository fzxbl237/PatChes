using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Xml.Linq;
using LiteDB;
using Microsoft.Data.Sqlite;
using PatChes.Models;
using PatChes.Models.Enums;
using PatChes.Services;
using PatChes.Services.Interface;
using Pinnacle21.Define.Parsers.Xml;
using Pinnacle21.Define.Validator.Resources;
using Pinnacle21.Validator;
using Pinnacle21.Validator.Api;
using Pinnacle21.Validator.Api.Model;
using Pinnacle21.Validator.Data;
using SqlSugar;
using DefineMetadata = Pinnacle21.Define.Models.DefineMetadata;
using DefineValidator = Pinnacle21.Define.Validator.DefineValidator;

namespace PatChes.Xpt.Tests;

public sealed class XptValidationServiceTests
{
    private const string Study = "SYNTHETIC";
    private const string MarchCt = "2026-03-27";
    private const string SeptemberCt = "2026-09-25";
    private const string OlderAdamCt = "2025-12-19";

    [Fact]
    public async Task ValidatesBothEnginesAndReadsTheOriginalUploadedRecord()
    {
        using var project = new TestProject();
        project.AddTrialSummaryMetadata();
        var outsideHref = project.CreateOutOfStagingReference();
        project.AddDocument("acrf", "docs\\acrf.pdf");
        project.AddDocument("protocol", "../protocol.pdf");
        project.AddDocument("missing", "docs/missing.pdf");
        project.AddDocument("outside", outsideHref);
        project.Upload("ACRF.pdf", [1], ProjectFileType.Acrf);
        project.Upload("protocol.pdf", [2], ProjectFileType.Protocol);
        project.Upload("ts.xpt", [3], ProjectFileType.Adam);
        project.Upload("ts.xpt", [4], projectId: project.Project.Id + 1);
        var upload = project.Upload("ts.xpt", TrialSummary([10, 7, 1], badDomainRow: 2));

        string? stagingRoot = null;
        var service = project.CreateService(define: new ObservedDefineValidator((source, config) =>
        {
            var directory = Path.GetDirectoryName(source.Source)!;
            stagingRoot = Path.GetDirectoryName(directory)!;
            Assert.Equal("SDTM-IG 3.4 (FDA).xml", Path.GetFileName(Assert.Single(config.StandardFiles).Value));
            Assert.True(File.Exists(Path.Combine(directory, "define2-1-0.xsl")));
            Assert.Equal(new byte[] { 1 }, File.ReadAllBytes(Path.Combine(directory, "docs", "acrf.pdf")));
            Assert.Equal(new byte[] { 2 }, File.ReadAllBytes(Path.Combine(stagingRoot, "protocol.pdf")));
        }));

        var run = Assert.IsType<XptValidationRun>(await service.ValidateAsync(project.Project, CdiscDataType.Sdtm));
        Assert.Equal("FDA (2508.1)", run.Engine);
        Assert.Equal("SDTM-IG 3.4 (FDA)", run.DataStandard);
        Assert.Equal("Define-XML 2.1 (FDA)", run.DefineStandard);
        Assert.Equal(MarchCt, run.SdtmCtVersion);
        Assert.Null(run.AdamCtVersion);
        Assert.NotNull(stagingRoot);
        Assert.False(Directory.Exists(stagingRoot));

        // Reopen the saved diagnostics before trying to preview any record.
        var connectionString = project.Metadata.CurrentConnectionConfig.ConnectionString;
        project.Metadata.Ado.ExecuteCommand("PRAGMA user_version = 1;");
        App.EnsureProjectSchema(project.Metadata);
        var snapshot = new XptValidationSnapshot(run, DateTimeOffset.UtcNow);
        await new XptValidationStore(connectionString).SaveAsync(project.Project.Id, CdiscDataType.Sdtm, snapshot, default);
        var saved = Assert.IsType<XptValidationSnapshot>(await new XptValidationStore(connectionString)
            .LoadAsync(project.Project.Id, CdiscDataType.Sdtm, default));
        Assert.Equal(snapshot.CompletedAt, saved.CompletedAt);
        Assert.Equal(run.Findings.Count, saved.Run.Findings.Count);
        run = saved.Run;

        var rowFinding = Assert.Single(run.Findings, finding => !finding.IsDefine && finding.RuleId == "SD0004");
        Assert.Equal("ts.xpt", rowFinding.Source);
        Assert.Equal(new XptPhysicalRecord(upload.StorageId, 2), rowFinding.Record);
        Assert.Contains("DOMAIN", rowFinding.Variables);
        var cells = Assert.IsAssignableFrom<IReadOnlyList<XptValidationCell>>(await service.ReadRecordAsync(rowFinding));
        Assert.Equal("row-7", Assert.Single(cells, cell => cell.Variable == "TSVAL").Value);
        Assert.Equal("7", Assert.Single(cells, cell => cell.Variable == "TSSEQ").Value);
        Assert.Contains(new XptValidationCell("DOMAIN", "DM", IsRelated: true), cells);
        Assert.DoesNotContain(cells, cell => cell.Variable.StartsWith("VAR:", StringComparison.Ordinal));

        var metadata = Assert.Single(run.Findings, finding => !finding.IsDefine && finding.RuleId == "SD0054");
        Assert.Contains(metadata.Context, field => field.Value == "TSGRPID");
        Assert.Empty(metadata.Variables);
        Assert.NotEqual(upload.FileName, metadata.Source);
        Assert.Null(metadata.Record);
        Assert.Null(await service.ReadRecordAsync(metadata));
        var missing = run.Findings.Where(finding => finding.IsDefine && finding.RuleId == "DD0084").ToArray();
        Assert.Equal(2, missing.Length);
        var defineFinding = Assert.Single(missing, finding => finding.Context.Any(value => value.Value == "docs/missing.pdf"));
        Assert.Equal("define.xml", defineFinding.Source);
        Assert.Contains(missing, finding => finding.Context.Any(value => value.Value == outsideHref));
        Assert.DoesNotContain(run.Findings, finding => finding.RuleId == "DD0085");
        Assert.All(run.Findings.Where(finding => finding.IsDefine), finding => Assert.Null(finding.Record));
        Assert.Null(await service.ReadRecordAsync(defineFinding));

        Assert.True(project.Files.FileStorage.Delete(upload.StorageId.ToString()));
        project.Upload(upload.FileName, TrialSummary([99, 98, 97]));
        Assert.Null(await service.ReadRecordAsync(rowFinding));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5002)]
    [InlineData(10003)]
    public void ValidationLookupReadsOnlyTheRequestedObservation(int physicalRecord)
    {
        var bytes = LookupXpt();
        using var reference = new SasTransportDataSource(SourceOptions.FromFile("ae.xpt"), new DataEntryFactory(),
            () => new MemoryStream(bytes, writable: false));
        var row = reference.GetRecords(physicalRecord)[^1];
        var expected = reference.GetVariables().Select(name =>
        {
            var value = row.GetValue(name);
            return new XptValidationCell(name, value.HasValue ? value.ToString() : null, name == "AETERM");
        }).ToArray();

        var input = new ReadProbe(bytes);
        using var source = new SasTransportDataSource(SourceOptions.FromFile("ae.xpt"), new DataEntryFactory(), () => input);
        var actual = XptValidationService.ReadRecord(source, physicalRecord, ["aeterm"], default);
        Assert.Equal(expected, actual);
        Assert.Equal(1040 + 64, input.BytesRead); // Two columns; each record starts more than 80 bytes before EOF.
        Assert.Equal(0, source.RecordCount);
        Assert.Equal("00000001", Assert.Single(source.GetRecords(1)).GetValue("ID").ToString());
    }

    [Fact]
    public void ValidationVariableSuggestionsStopAtTheObservationHeader()
    {
        var input = new ReadProbe(LookupXpt());
        var names = XptValidationService.ReadVariables("ae.xpt", new DataEntryFactory(), () => input);
        Assert.Equal(["ID", "AETERM"], names);
        Assert.False(input.CanRead);
        Assert.Equal(1040, input.BytesRead);

        var broken = new ReadProbe([1, 2]);
        Assert.Throws<Pinnacle21.Validator.Data.InvalidDataException>(() =>
            XptValidationService.ReadVariables("bad.xpt", new DataEntryFactory(), () => broken));
        Assert.False(broken.CanRead);
    }

    [Fact]
    public async Task ValidationLookupSeeksAcrossUploadedLiteDbChunks()
    {
        using var project = new TestProject();
        var upload = project.Upload("ae.xpt", LookupXpt());
        var service = project.CreateService();
        var variables = await service.GetUploadedDatasetVariablesAsync(project.Project, CdiscDataType.Sdtm);
        Assert.Equal(["ID", "AETERM"], variables["AE"]);

        // The 64-byte rows at 4064 and 4080 straddle the 255 and 256 KiB boundaries.
        foreach (var number in new[] { 10003, 4064, 4080, 5002, 1 })
        {
            var finding = new XptValidationFinding(false, upload.FileName, "TEST", DiagnosticType.Error,
                "message", null, ["aeterm"], [], new XptPhysicalRecord(upload.StorageId, number));
            var cells = await service.ReadRecordAsync(finding);
            Assert.Equal(new[]
            {
                new XptValidationCell("ID", number.ToString("D8", CultureInfo.InvariantCulture), false),
                new XptValidationCell("AETERM", number == 5002 ? null : new string('x', 56), true)
            }, cells);
        }
    }

    [Fact]
    public void ValidationLookupDistinguishesBlankRecordsFromPaddingAndPreservesCursor()
    {
        var bytes = CharacterXpt("AE", ["ID"], ["first"], [""], ["last"]);
        using var source = new SasTransportDataSource(SourceOptions.FromFile("ae.xpt"), new DataEntryFactory(),
            () => new MemoryStream(bytes, writable: false));
        Assert.Equal("first", Assert.Single(source.GetRecords(1)).GetValue("ID").ToString());
        Assert.Null(source.ReadRecordAt(3));
        var last = source.ReadRecordAt(2);
        Assert.NotNull(last);
        Assert.Equal(3, last.DataDetails.PhysicalRecord);
        Assert.Equal(3, last.DataDetails.Record);
        Assert.Equal("last", last.GetValue("ID").ToString());
        var blank = source.ReadRecordAt(1);
        Assert.NotNull(blank);
        Assert.False(blank.GetValue("ID").HasValue);
        Assert.Equal(1, source.RecordCount);
        Assert.Equal(2, Assert.Single(source.GetRecords(1)).DataDetails.PhysicalRecord);
        Assert.Throws<ArgumentOutOfRangeException>(() => source.ReadRecordAt(-1));
        source.Dispose();
        Assert.Throws<ObjectDisposedException>(() => source.ReadRecordAt(0));
    }

    [Fact]
    public async Task ValidationLookupHandlesPaddingMissingRowsAndTruncatedTails()
    {
        using var project = new TestProject();
        var service = project.CreateService();
        var bytes = CharacterXpt("AE", ["ID"], ["first"], ["last"]);
        var header = bytes.AsSpan().IndexOf("HEADER RECORD*******OBS"u8) + 80;
        var file = project.Upload("Ae.XPT", bytes);
        var empty = project.Upload("empty.xpt", bytes[..header]);
        var truncated = project.Upload("short.xpt", bytes[..(header + 7)]);
        project.Upload("bad.xpt", [1, 2, 3]);
        project.Upload("other.txt", bytes);
        project.Upload("adam.xpt", bytes, ProjectFileType.Adam);
        project.Upload("foreign.xpt", bytes, projectId: project.Project.Id + 1);
        var missing = project.Upload("missing.xpt", bytes);
        project.Files.FileStorage.Delete(missing.StorageId.ToString());
        var variables = await service.GetUploadedDatasetVariablesAsync(project.Project, CdiscDataType.Sdtm);
        Assert.Equal(["AE", "EMPTY", "SHORT"], variables.Keys.OrderBy(name => name));
        Assert.Equal(["ID"], variables["ae"]);

        XptValidationFinding Finding(ProjectFile upload, int number) => new(false, upload.FileName, "TEST", DiagnosticType.Error,
            "message", null, ["id"], [], new XptPhysicalRecord(upload.StorageId, number));
        Assert.Null(await service.ReadRecordAsync(Finding(file, 0)));
        Assert.Null(await service.ReadRecordAsync(Finding(file, -1)));
        Assert.Null(await service.ReadRecordAsync(Finding(file, 3)));
        Assert.Null(await service.ReadRecordAsync(Finding(file, int.MaxValue)));
        Assert.Null(await service.ReadRecordAsync(Finding(empty, 1)));
        Assert.Null(await service.ReadRecordAsync(Finding(missing, 1)));
        Assert.Equal(new XptValidationCell("ID", "last", true), Assert.Single((await service.ReadRecordAsync(Finding(file, 2)))!));
        Assert.Equal("first", Assert.Single((await service.ReadRecordAsync(Finding(truncated, 1)))!).Value);
        await Assert.ThrowsAsync<Pinnacle21.Validator.Data.InvalidDataException>(() => service.ReadRecordAsync(Finding(truncated, 2)));
        await Assert.ThrowsAsync<Pinnacle21.Validator.Data.InvalidDataException>(() => service.ReadRecordAsync(Finding(truncated, 50)));
        var canceled = new CancellationToken(canceled: true);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.ReadRecordAsync(Finding(file, 1), canceled));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.GetUploadedDatasetVariablesAsync(project.Project, CdiscDataType.Sdtm, canceled));
    }

    [Fact]
    public async Task SplitAndSupplementedRecordsKeepThePhysicalSourceAndOrdinal()
    {
        using var project = new TestProject();
        project.AddTrialSummaryMetadata();
        project.Upload("ts1.xpt", TrialSummary([2, 1]));
        var second = project.Upload("TS2.XPT", TrialSummary([99], badDomainRow: 1));
        Diagnostic? diagnostic = null;
        var service = project.CreateService(data: new ObservedDataValidator(validation =>
        {
            validation.DiagnosticReported += finding =>
            {
                if (finding.Rule.Id == "SD0004") diagnostic = finding;
            };
        }));

        var run = Assert.IsType<XptValidationRun>(await service.ValidateAsync(project.Project, CdiscDataType.Sdtm));
        var issue = Assert.Single(run.Findings, finding => finding.RuleId == "SD0004");
        Assert.NotNull(diagnostic?.Data);
        Assert.Equal(3, diagnostic.Data.Record); // Logical ordinal across both split sources.
        Assert.Equal(1, diagnostic.Data.PhysicalRecord);
        Assert.Equal(second.FileName, issue.Source);
        Assert.Equal(new XptPhysicalRecord(second.StorageId, 1), issue.Record);
        var cells = Assert.IsAssignableFrom<IReadOnlyList<XptValidationCell>>(await service.ReadRecordAsync(issue));
        Assert.Contains(new XptValidationCell("DOMAIN", "DM", IsRelated: true), cells);
        Assert.Equal("99", Assert.Single(cells, cell => cell.Variable == "TSSEQ").Value);
    }

    [Theory]
    [InlineData(MarchCt, 1)]
    [InlineData(SeptemberCt, 0)]
    public async Task AppliesSelectedSdtmCtToXptRegardlessOfTheDefineDeclaration(string selectedCt, int expectedFailures)
    {
        const string parameter = "EMAMDCL"; // Introduced in September 2026, in an extensible codelist.
        using var project = new TestProject();
        project.AddTrialSummaryMetadata();
        project.AddCodeList(CdiscDataType.Sdtm, "TS", "TSPARMCD", SeptemberCt, "C66738", (parameter, null));
        project.Upload("ts.xpt", TrialSummary([9], parameter: parameter, label: "EU EMA Medical Device Classification"));
        var metrics = new List<RuleMetrics>();
        var service = project.CreateService(data: new ObservedDataValidator(validation => validation.RuleCompleted += metrics.Add),
            define: new ObservedDefineValidator((_, config) =>
            {
                Assert.Equal(selectedCt, Assert.Single(config.DefaultTerminologies).Version);
                var declared = config.Terminologies[$"STD.SDTM {SeptemberCt}"];
                Assert.Equal(SeptemberCt, declared.Version);
                Assert.Contains(Assert.Single(declared.CodeLists, list => list.Oid == "CL.TSPARMCD").Items,
                    item => item.CodedValue == parameter);
            }));

        var setup = await service.GetSetupAsync(project.Project, CdiscDataType.Sdtm, default);
        Assert.Contains(selectedCt, setup.SdtmCtVersions);
        var selected = setup.SuggestedConfig with { SdtmCtVersion = selectedCt };
        var run = Assert.IsType<XptValidationRun>(await service.ValidateAsync(project.Project, CdiscDataType.Sdtm, selected));
        Assert.Equal(selectedCt, run.SdtmCtVersion);
        var rule = Assert.Single(metrics, metric => metric is { RuleId: "CT2002", Domain: "TS", Context: "TSPARMCD" });
        Assert.Equal(1, rule.Executed);
        Assert.Equal(expectedFailures, rule.Failed);
        var ct2002Findings = run.Findings.Where(finding => !finding.IsDefine && finding.RuleId == "CT2002" &&
            finding.Variables.Contains("TSPARMCD")).ToArray();
        Assert.Equal(expectedFailures, ct2002Findings.Length);
        Assert.All(ct2002Findings, finding =>
        {
            Assert.DoesNotContain("%Variable%", finding.Message, StringComparison.Ordinal);
            Assert.StartsWith("TSPARMCD ", finding.Message, StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task LatestAdamCtOverridesSdtmForSharedCodeLists()
    {
        using var project = new TestProject(syntheticTerminology: true);
        project.AddMetadata("ADSL", "Subject-Level Analysis Dataset", "SUBJECT LEVEL ANALYSIS DATASET", "STUDYID USUBJID",
            ["STUDYID", "USUBJID", "SEX"], CdiscDataType.Adam);
        project.AddCodeList(CdiscDataType.Adam, "ADSL", "SEX", OlderAdamCt, "C66731",
            ("ADAM_OLD", "C100001"), ("ADAM_NEW", "C100002"));
        var upload = project.Upload("adsl.xpt", CharacterXpt("ADSL", ["STUDYID", "USUBJID", "SEX"],
            [Study, "TEST-09", "ADAM_NEW"], [Study, "TEST-06", "ADAM_OLD"], [Study, "TEST-02", "SDTM_ONLY"]), ProjectFileType.Adam);
        var metrics = new List<RuleMetrics>();
        var service = project.CreateService(data: new ObservedDataValidator(validation => validation.RuleCompleted += metrics.Add),
            define: new ObservedDefineValidator((source, config) =>
            {
                Assert.Equal(new[] { ("SDTM", MarchCt), ("ADaM", MarchCt) },
                    config.DefaultTerminologies.Select(ct => (ct.PublishingSet, ct.Version)));
                var lookup = DefineLookup(source, config);
                Assert.Equal("ADAM_NEW", Assert.Single(lookup.DefaultTerminology!.GetCodeListByOid("CL.SEX")!.GetCodelistItems()).CodedValue);
                var declared = lookup.GetTerminology($"ADaM {OlderAdamCt}");
                Assert.Equal("ADAM_OLD", Assert.Single(declared!.GetCodeListByOid("CL.SEX")!.GetCodelistItems()).CodedValue);
            }));

        var run = Assert.IsType<XptValidationRun>(await service.ValidateAsync(project.Project, CdiscDataType.Adam));
        Assert.Equal("ADaM-IG 1.3 (FDA)", run.DataStandard);
        Assert.Equal(MarchCt, run.AdamCtVersion);
        var rule = Assert.Single(metrics, metric => metric is { RuleId: "CT2001", Domain: "ADSL", Context: "SEX" });
        Assert.Equal(3, rule.Executed);
        Assert.Equal(2, rule.Failed);
        var rejected = run.Findings.Where(finding => !finding.IsDefine && finding.RuleId == "CT2001" &&
                finding.Variables.Contains("SEX")).OrderBy(finding => finding.Record!.Number).ToArray();
        Assert.Equal(new[] { new XptPhysicalRecord(upload.StorageId, 2), new XptPhysicalRecord(upload.StorageId, 3) },
            rejected.Select(finding => finding.Record));
        Assert.All(rejected, finding =>
        {
            Assert.DoesNotContain("%Variable%", finding.Message, StringComparison.Ordinal);
            Assert.StartsWith("SEX ", finding.Message, StringComparison.Ordinal);
        });
        Assert.Contains(run.Findings, finding => finding.IsDefine && finding.RuleId == "DD0024" &&
            finding.Context.Any(value => value.Value == "ADAM_NEW"));
        Assert.DoesNotContain(run.Findings, finding => finding.IsDefine && finding.RuleId == "DD0024" &&
            finding.Context.Any(value => value.Value == "ADAM_OLD"));
    }

    [Theory]
    [InlineData("FDA (2508.1)", "SDTM-IG 3.2 (NMPA)", SdtmIgVersion.SDTMIG3_4, "3.2", "3.4", "FDA", "Define-XML 2.1 (FDA)")]
    [InlineData("NMPA (2508.1)", "SDTM-IG 3.2 (FDA)", SdtmIgVersion.SDTMIG3_4, "3.2", "3.4", "NMPA", "Define-XML 2.1 (NMPA)")]
    [InlineData("PMDA (2411.1)", "ADaM-IG 1.3 (FDA)", SdtmIgVersion.SDTMIG3_3, "3.3", "3.3", "PMDA", "Define.xml (PMDA)")]
    public async Task AppliesAgencyAndDataStandardWithoutChangingTheDeclaredDefineStandard(string engine, string selected,
        SdtmIgVersion metadataVersion, string runtimeVersion, string declaredVersion, string agency, string expectedDefine)
    {
        using var project = new TestProject();
        project.Configure(config =>
        {
            config.ValidationEngine = engine;
            config.DataStandardVersion = selected;
            config.SdtmIgVersion = metadataVersion;
        });
        project.AddTrialSummaryMetadata();
        project.AddDocument("missing", "not-uploaded.pdf");
        project.Upload("ts.xpt", TrialSummary([2], badDomainRow: 1));
        var expectedData = $"SDTM-IG {runtimeVersion} ({agency})";
        var service = project.CreateService(
            data: new ObservedDataValidator(_ => { }, onConfig: config =>
                Assert.Equal(expectedData + ".xml", Path.GetFileName(Assert.Single(config.ConfigurationFiles)))),
            define: new ObservedDefineValidator((source, config) =>
            {
                Assert.Equal(new[] { expectedDefine + ".xml", expectedData + ".xml" }, config.ConfigurationFiles.Select(path => Path.GetFileName(path)));
                var oid = $"STD.SDTMIG {declaredVersion}";
                Assert.Equal($"SDTM-IG {declaredVersion} ({agency}).xml", Path.GetFileName(config.StandardFiles[oid]));
                var lookup = DefineLookup(source, config);
                Assert.Equal(runtimeVersion, lookup.DefaultStandard!.StandardVersion);
                Assert.Equal(declaredVersion, lookup.GetStandard($"SDTMIG {declaredVersion}")!.StandardVersion);
            }));

        var run = Assert.IsType<XptValidationRun>(await service.ValidateAsync(project.Project, CdiscDataType.Sdtm));
        Assert.Equal(engine, run.Engine);
        Assert.Equal(expectedData, run.DataStandard);
        Assert.Equal(expectedDefine, run.DefineStandard);
        Assert.Contains(run.Findings, finding => !finding.IsDefine && finding.RuleId == "SD0004" && finding.Record?.Number == 1);
        Assert.Contains(run.Findings, finding => finding.IsDefine && finding.RuleId == "DD0084" &&
            finding.Context.Any(value => value.Value == "not-uploaded.pdf"));
    }

    [Fact]
    public async Task SetupUsesBundledAgencyGuidesAndAvailableCtReleasesForTheRequestedType()
    {
        using var project = new TestProject();
        project.Configure(config =>
        {
            config.ValidationEngine = "NMPA (2508.1)";
            config.DataStandardVersion = "SDTM-IG 3.2 (FDA)";
            config.AdamIgVersion = AdamIgVersion.ADAMIG1_2;
        });
        var service = project.CreateService();
        var sdtm = await service.GetSetupAsync(project.Project, CdiscDataType.Sdtm, default);
        var adam = await service.GetSetupAsync(project.Project, CdiscDataType.Adam, default);
        Assert.Equal(new XptValidationConfig("NMPA (2508.1)", "SDTM-IG 3.2 (NMPA)", MarchCt), sdtm.SuggestedConfig);
        Assert.Equal(new XptValidationConfig("NMPA (2508.1)", "ADaM-IG 1.2 (NMPA)", MarchCt), adam.SuggestedConfig);
        Assert.Equal(SeptemberCt, sdtm.SdtmCtVersions[0]);
        Assert.Contains(MarchCt, sdtm.SdtmCtVersions);
        Assert.Equal(sdtm.SdtmCtVersions, adam.SdtmCtVersions);
        AssertGuides(sdtm, "SDTM-IG ");
        AssertGuides(adam, "ADaM-IG ");

        var saved = new XptValidationConfig("FDA (2508.1)", "SDTM-IG 3.3 (FDA)", SeptemberCt);
        await project.OpenProjectConfig().SaveValidationSettingsAsync(project.Project.Id, saved, default);
        var reopened = project.CreateService();
        Assert.Equal(saved, (await reopened.GetSetupAsync(project.Project, CdiscDataType.Sdtm, default)).SuggestedConfig);
        Assert.Equal(saved with { DataStandard = "ADaM-IG 1.2 (FDA)" },
            (await reopened.GetSetupAsync(project.Project, CdiscDataType.Adam, default)).SuggestedConfig);

        project.Configure(config =>
        {
            config.ValidationEngine = "unavailable";
            config.DataStandardVersion = "SDTM-IG 3.1.2 (PMDA)";
            config.SdtmCtVersion = "1900-01-01";
        });
        Assert.Equal(new XptValidationConfig("FDA (2508.1)", "SDTM-IG 3.4 (FDA)", SeptemberCt),
            (await service.GetSetupAsync(project.Project, CdiscDataType.Sdtm, default)).SuggestedConfig);

        static void AssertGuides(XptValidationSetup setup, string prefix)
        {
            Assert.Contains(setup.Engines, engine => engine.Name == "PMDA (2411.1)");
            Assert.All(setup.Engines, engine =>
            {
                var versionStart = engine.Name.LastIndexOf('(') + 1;
                var version = engine.Name[versionStart..^1];
                var suffix = $" ({engine.Name.Split(' ', 2)[0]})";
                Assert.True(P21ConfigStore.HasConfig(version, $"Define-XML 2.1{suffix}.xml") ||
                            P21ConfigStore.HasConfig(version, $"Define.xml{suffix}.xml"));
                Assert.NotEmpty(engine.DataStandards);
                Assert.All(engine.DataStandards, guide =>
                {
                    Assert.StartsWith(prefix, guide);
                    Assert.EndsWith(suffix, guide);
                    Assert.True(P21ConfigStore.HasConfig(version, guide + ".xml"));
                });
            });
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SelectedConfigurationRunsThroughBothEnginesWithoutChangingDefineDeclarations(bool saveToProject)
    {
        using var project = new TestProject();
        project.AddTrialSummaryMetadata();
        project.AddCodeList(CdiscDataType.Sdtm, "TS", "TSPARMCD", MarchCt, "C66738", ("EMAMDCL", null));
        project.AddDocument("missing", "not-uploaded.pdf");
        var upload = project.Upload("ts.xpt", TrialSummary([2], badDomainRow: 1, parameter: "EMAMDCL",
            label: "EU EMA Medical Device Classification"));
        var choice = new XptValidationConfig("NMPA (2508.1)", "SDTM-IG 3.3 (NMPA)", SeptemberCt);
        var service = project.CreateService(data: new ObservedDataValidator(_ => { }, onConfig: config =>
            {
                Assert.Equal(choice.DataStandard + ".xml", Path.GetFileName(Assert.Single(config.ConfigurationFiles)));
                AssertRuntimeConfig(config);
            }),
            define: new ObservedDefineValidator((source, config) =>
            {
                Assert.Equal(new[] { "Define-XML 2.1 (NMPA).xml", choice.DataStandard + ".xml" },
                    config.ConfigurationFiles.Select(Path.GetFileName));
                AssertRuntimeConfig(config);
                Assert.Equal(MarchCt, config.Terminologies[$"STD.SDTM {MarchCt}"].Version);
                var lookup = DefineLookup(source, config);
                Assert.Equal("3.3", lookup.DefaultStandard!.StandardVersion);
                Assert.Equal("3.4", lookup.GetStandard("SDTMIG 3.4")!.StandardVersion);
                XNamespace def = "http://www.cdisc.org/ns/def/v2.1";
                var standards = XDocument.Load(source.Source).Descendants(def + "Standard").ToArray();
                Assert.Contains(standards, item => (string?)item.Attribute("Name") == "SDTMIG" && (string?)item.Attribute("Version") == "3.4");
                Assert.Contains(standards, item => (string?)item.Attribute("PublishingSet") == "SDTM" && (string?)item.Attribute("Version") == MarchCt);
            }));

        var setup = await service.GetSetupAsync(project.Project, CdiscDataType.Sdtm, default);
        Assert.Equal(new XptValidationConfig("FDA (2508.1)", "SDTM-IG 3.4 (FDA)", MarchCt), setup.SuggestedConfig);
        Assert.Contains(choice.DataStandard, Assert.Single(setup.Engines, engine => engine.Name == choice.Engine).DataStandards);
        Assert.Contains(choice.SdtmCtVersion, setup.SdtmCtVersions);
        if (saveToProject)
            await project.OpenProjectConfig().SaveValidationSettingsAsync(project.Project.Id, choice, default);
        var run = Assert.IsType<XptValidationRun>(await service.ValidateAsync(project.Project, CdiscDataType.Sdtm, choice));
        Assert.Equal(choice, new XptValidationConfig(run.Engine, run.DataStandard, run.SdtmCtVersion));
        Assert.Equal("Define-XML 2.1 (NMPA)", run.DefineStandard);
        Assert.Contains(run.Findings, finding => !finding.IsDefine && finding.RuleId == "SD0004" &&
            finding.Record == new XptPhysicalRecord(upload.StorageId, 1));
        Assert.Contains(run.Findings, finding => finding.IsDefine && finding.RuleId == "DD0084");
        Assert.Equal(saveToProject ? choice : setup.SuggestedConfig,
            (await service.GetSetupAsync(project.Project, CdiscDataType.Sdtm, default)).SuggestedConfig);

        void AssertRuntimeConfig(ConfigOptions config)
        {
            Assert.Equal(choice.Engine, config.GetProperty("Engine"));
            Assert.Equal(choice.DataStandard, config.GetProperty("DataStandard"));
            Assert.Equal(choice.SdtmCtVersion, config.GetProperty("CDISC SDTM CT.Version"));
            Assert.Equal(choice.SdtmCtVersion, Assert.Single(config.DefaultTerminologies).Version);
        }
    }

    [Fact]
    public async Task CancellingAfterTheProjectSettingsStatementRollsBackBeforeCommit()
    {
        using var cancelled = new CancellationTokenSource();
        using var project = new TestProject(configureSql: client =>
        {
            client.GetConnection("project").Aop.OnLogExecuted = (sql, _) =>
            {
                if (sql.Contains("ON CONFLICT ([ProjectId])", StringComparison.Ordinal))
                    cancelled.Cancel();
            };
        });
        var settings = project.OpenProjectConfig();
        var choice = new XptValidationConfig("NMPA (2508.1)", "SDTM-IG 3.3 (NMPA)", SeptemberCt);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            settings.SaveValidationSettingsAsync(project.Project.Id, choice, cancelled.Token));
        Assert.True(cancelled.IsCancellationRequested);
        var saved = await settings.GetDtoByProjectIdAsync(project.Project.Id);
        Assert.Equal((ProjectConfig.DefaultValidationEngine, ProjectConfig.DefaultDataStandardVersion, MarchCt),
            (saved.ValidationEngine, saved.DataStandardVersion, saved.SdtmCtVersion));
    }

    [Fact]
    public async Task ProjectSettingsDoNotCreateARowForADeletedProject()
    {
        using var project = new TestProject();
        project.Metadata.Ado.ExecuteCommand("DELETE FROM [ProjectConfig]; DELETE FROM [Project];");
        var settings = project.OpenProjectConfig();
        var choice = new XptValidationConfig("NMPA (2508.1)", "SDTM-IG 3.3 (NMPA)", SeptemberCt);
        await Assert.ThrowsAsync<InvalidOperationException>(() => settings.SaveValidationSettingsAsync(project.Project.Id, choice, default));
        Assert.Equal(0, project.Metadata.Queryable<ProjectConfig>().Count());
    }

    [Fact]
    public async Task ConfirmedConfigurationDoesNotFallBackForAnUnavailableGuideTypeOrCtRelease()
    {
        using var project = new TestProject();
        project.Upload("ts.xpt", TrialSummary([1]));
        var service = project.CreateService(data: new ObservedDataValidator(_ => { }, onConfig: _ =>
            throw new InvalidOperationException("The data engine must not start with invalid settings.")));
        var config = new XptValidationConfig("NMPA (2508.1)", "SDTM-IG 3.2 (NMPA)", MarchCt);
        var unavailable = await Assert.ThrowsAsync<FileNotFoundException>(() => service.ValidateAsync(project.Project,
            CdiscDataType.Sdtm, config with { DataStandard = "SDTM-IG 3.2 (FDA)" }));
        Assert.Equal("SDTM-IG 3.2 (FDA).xml", unavailable.FileName);
        var wrongType = await Assert.ThrowsAsync<System.IO.InvalidDataException>(() => service.ValidateAsync(project.Project,
            CdiscDataType.Sdtm, config with { DataStandard = "ADaM-IG 1.2 (NMPA)" }));
        Assert.Contains("does not match", wrongType.Message);
        var unavailableCt = await Assert.ThrowsAsync<System.IO.InvalidDataException>(() => service.ValidateAsync(project.Project,
            CdiscDataType.Sdtm, config with { SdtmCtVersion = "1900-01-01" }));
        Assert.Contains("1900-01-01", unavailableCt.Message);
    }

    [Fact]
    public void DoesNotBorrowUnavailableGuideFromAnotherEngine()
    {
        var config = new ProjectConfig { DataStandardVersion = "SDTM-IG 3.1.2 (PMDA)" };
        var error = Assert.Throws<FileNotFoundException>(() => XptValidationService.ResolveProfile(config,
            CdiscDataType.Sdtm, Path.Combine(AppContext.BaseDirectory, "configs")));
        Assert.Equal("SDTM-IG 3.1.2 (FDA).xml", error.FileName);
    }

    [Fact]
    public async Task SupplementalQualifierDiagnosticPointsToTheUploadedSupplementNotTheParent()
    {
        using var project = new TestProject();
        string[] columns = ["STUDYID", "RDOMAIN", "USUBJID", "IDVAR", "IDVARVAL", "QNAM", "QVAL"];
        project.AddMetadata("SUPPAE", "Supplemental Qualifiers for AE", "RELATIONSHIP", "STUDYID RDOMAIN USUBJID IDVAR IDVARVAL QNAM", columns);
        var upload = project.Upload("suppae.xpt", CharacterXpt("SUPPAE", columns,
            [Study, "AE", "TEST-09", "AESEQ", "100", "QOK", "value-a"],
            [Study, "AE", "TEST-03", "AESEQ", "25", "1BAD", "value-b"],
            [Study, "AE", "TEST-01", "AESEQ", "7", "QNEXT", "value-c"]));
        var service = project.CreateService();

        var run = Assert.IsType<XptValidationRun>(await service.ValidateAsync(project.Project, CdiscDataType.Sdtm));
        var issue = Assert.Single(run.Findings, finding => !finding.IsDefine && finding.RuleId == "SD1022");
        Assert.Equal("suppae.xpt", issue.Source);
        Assert.Equal(new XptPhysicalRecord(upload.StorageId, 2), issue.Record);
        var cells = Assert.IsAssignableFrom<IReadOnlyList<XptValidationCell>>(await service.ReadRecordAsync(issue));
        Assert.Equal(columns, cells.Select(cell => cell.Variable));
        Assert.Contains(new XptValidationCell("QNAM", "1BAD", IsRelated: true), cells);
        Assert.Equal("25", Assert.Single(cells, cell => cell.Variable == "IDVARVAL").Value);
    }

    [Fact]
    public void DoesNotInferLocationsFromLogicalMetadataDefineOrCombinedSources()
    {
        var file = new ProjectFile { FileName = "ts.xpt", StorageId = ObjectId.NewObjectId() };
        var path = Path.GetFullPath(file.FileName);
        var staged = new Dictionary<string, ProjectFile>(StringComparer.Ordinal) { [path] = file };
        var source = new SourceDetails { Name = "TS", Location = path };
        var metadata = new SourceDetails { Name = "TS", Location = path, Reference = SourceReference.Metadata };
        var combined = new SourceDetails { Name = "TS", Location = path };
        combined.AddSubentity(source); // Even an exact path cannot make a composite source unambiguous.
        var differentPath = new SourceDetails { Name = "TS", Location = file.FileName };
        var physical = new DataDetails(3) { PhysicalRecord = 2 };
        var diagnostic = new Diagnostic(new RuleInstance("TEST", "TS", "", "Test", DiagnosticType.Error),
            source, physical, new Dictionary<string, string?> { ["Variable"] = "DOMAIN", ["Line Number"] = "2" })
        {
            Locator = new DiagnosticLocation("TS", "DOMAIN", 2)
        };

        foreach (var unlocated in new[]
                 {
                     diagnostic with { Data = null },
                     diagnostic with { Data = new DataDetails(3) },
                     diagnostic with { Data = physical with { Info = DataInfo.Metadata } },
                     diagnostic with { Data = physical with { Info = DataInfo.Variable } },
                     diagnostic with { Source = metadata },
                     diagnostic with { Source = combined },
                     diagnostic with { Source = differentPath }
                 })
        {
            var finding = XptValidationService.MapFinding(unlocated, false, staged);
            Assert.Null(finding.Record);
            Assert.Empty(finding.Variables);
            Assert.Equal(source.Name, finding.Source);
            Assert.Contains(new XptValidationContext("Variable", "DOMAIN"), finding.Context);
        }
        var defineFinding = XptValidationService.MapFinding(diagnostic, true, staged);
        Assert.Null(defineFinding.Record);
        Assert.Empty(defineFinding.Variables);
        Assert.Contains(new XptValidationContext("Line Number", "2"), defineFinding.Context);
    }

    [Fact]
    public async Task ReturnsNoRunWithoutUploadsForTheRequestedType()
    {
        using var project = new TestProject();
        project.Upload("ts.xpt", [1]);
        project.Upload("adsl.xpt", [2], ProjectFileType.Adam, project.Project.Id + 1);

        Assert.Null(await project.CreateService().ValidateAsync(project.Project, CdiscDataType.Adam));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CleansStagingWhenValidationFailsOrIsCancelled(bool cancel)
    {
        using var project = new TestProject();
        project.Upload("ts.xpt", cancel ? TrialSummary([1]) : [1]);
        using var cancellation = new CancellationTokenSource();
        string? stagingRoot = null;
        var service = project.CreateService(data: new ObservedDataValidator(_ => { }, source =>
        {
            stagingRoot = Path.GetDirectoryName(Path.GetDirectoryName(source.Source))!;
            Assert.True(File.Exists(source.Source));
            if (cancel) cancellation.Cancel();
        }));

        var run = service.ValidateAsync(project.Project, CdiscDataType.Sdtm, cancellation.Token);
        if (cancel)
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        else
            await Assert.ThrowsAsync<Pinnacle21.Validator.Data.InvalidDataException>(() => run);
        Assert.NotNull(stagingRoot);
        Assert.False(Directory.Exists(stagingRoot));
    }

    [Fact]
    public async Task CustomRuleKt0001ValidatesToxgrVariablesAndCanBeDisabled()
    {
        using var project = new TestProject();
        var aeUpload = project.Upload("ae.xpt", CharacterXpt("AE",
            ["STUDYID", "DOMAIN", "USUBJID", "AETOXGR", "ATOXGR"],
            [Study, "AE", "SUBJ-01", "1", "Grade 9"],
            [Study, "AE", "SUBJ-02", "5", "invalid"],
            [Study, "AE", "SUBJ-03", "", "0"],
            [Study, "AE", "SUBJ-04", "0", "1"],
            [Study, "AE", "SUBJ-05", "6", "2"],
            [Study, "AE", "SUBJ-06", "Grade 2", "3"]));
        var lbUpload = project.Upload("lb.xpt", CharacterXpt("LB",
            ["STUDYID", "DOMAIN", "USUBJID", "LBTOXGR", "TOXGR"],
            [Study, "LB", "SUBJ-01", "3", "9"],
            [Study, "LB", "SUBJ-02", "1.5", "bad"]));
        var service = project.CreateService();
        var setup = await service.GetSetupAsync(project.Project, CdiscDataType.Sdtm, default);
        Assert.True(setup.SuggestedConfig.IncludeCustomRules);

        var enabledRun = Assert.IsType<XptValidationRun>(
            await service.ValidateAsync(project.Project, CdiscDataType.Sdtm, setup.SuggestedConfig));
        var kt0001 = enabledRun.Findings
            .Where(finding => finding.RuleId == CustomXptValidationRules.ToxgrRuleId)
            .ToArray();

        Assert.Equal(4, kt0001.Length);
        Assert.All(kt0001, finding =>
        {
            Assert.False(finding.IsDefine);
            Assert.Equal("KT0001", finding.RuleId);
            Assert.Equal(DiagnosticType.Error, finding.Severity);
        });

        Assert.Contains(kt0001, f =>
            f.Source == "ae.xpt" &&
            f.Record == new XptPhysicalRecord(aeUpload.StorageId, 4) &&
            f.Variables.SequenceEqual(["AETOXGR"]) &&
            f.Context.SequenceEqual([new XptValidationContext("AETOXGR", "0")]));
        Assert.Contains(kt0001, f =>
            f.Source == "ae.xpt" &&
            f.Record == new XptPhysicalRecord(aeUpload.StorageId, 5) &&
            f.Variables.SequenceEqual(["AETOXGR"]) &&
            f.Context.SequenceEqual([new XptValidationContext("AETOXGR", "6")]));
        var gradeTwo = Assert.Single(kt0001, f =>
            f.Source == "ae.xpt" &&
            f.Record == new XptPhysicalRecord(aeUpload.StorageId, 6) &&
            f.Variables.SequenceEqual(["AETOXGR"]) &&
            f.Context.SequenceEqual([new XptValidationContext("AETOXGR", "Grade 2")]));
        Assert.Contains(kt0001, f =>
            f.Source == "lb.xpt" &&
            f.Record == new XptPhysicalRecord(lbUpload.StorageId, 2) &&
            f.Variables.SequenceEqual(["LBTOXGR"]) &&
            f.Context.SequenceEqual([new XptValidationContext("LBTOXGR", "1.5")]));

        var cells = Assert.IsAssignableFrom<IReadOnlyList<XptValidationCell>>(await service.ReadRecordAsync(gradeTwo));
        Assert.Contains(new XptValidationCell("AETOXGR", "Grade 2", IsRelated: true), cells);

        var disabledRun = Assert.IsType<XptValidationRun>(
            await service.ValidateAsync(project.Project, CdiscDataType.Sdtm,
                setup.SuggestedConfig with { IncludeCustomRules = false }));
        Assert.DoesNotContain(disabledRun.Findings, finding => finding.RuleId == "KT0001");
    }

    [Fact]
    public async Task CustomRulesKt0002AndKt0003WarnWhenFindingsVisitOrVisitNumIsMissing()
    {
        using var project = new TestProject();
        project.AddMetadata("FA", "Findings About", "FINDINGS ABOUT", "STUDYID USUBJID FASEQ",
            ["STUDYID", "DOMAIN", "USUBJID", "FATESTCD"]);
        // Standard Findings domain recognized from IG config even without Define metadata or LBTESTCD
        var lbUpload = project.Upload("lb.xpt", CharacterXpt("LB",
            ["STUDYID", "DOMAIN", "USUBJID", "VISIT", "VISITNUM"],
            [Study, "LB", "SUBJ-01", "SCREENING", "1"],
            [Study, "LB", "SUBJ-02", "", "2"],
            [Study, "LB", "SUBJ-03", "DAY 1", ""],
            [Study, "LB", "SUBJ-04", "   ", ""]));
        // Findings About domain missing VISIT and VISITNUM variables altogether
        project.Upload("fa.xpt", CharacterXpt("FA",
            ["STUDYID", "DOMAIN", "USUBJID", "FATESTCD"],
            [Study, "FA", "SUBJ-01", "OCCUR"]));
        // Custom Findings domain not in IG or Define, detected via --TESTCD
        var zzUpload = project.Upload("zz.xpt", CharacterXpt("ZZ",
            ["STUDYID", "DOMAIN", "USUBJID", "ZZTESTCD", "VISIT", "VISITNUM"],
            [Study, "ZZ", "SUBJ-01", "CUSTOM", "", ""],
            [Study, "ZZ", "SUBJ-02", "CUSTOM", "WEEK 1", "1"]));
        // Non-Findings domains should NOT trigger KT0002/KT0003
        project.Upload("ae.xpt", CharacterXpt("AE",
            ["STUDYID", "DOMAIN", "USUBJID", "AETERM", "VISIT", "VISITNUM"],
            [Study, "AE", "SUBJ-01", "HEADACHE", "", ""],
            [Study, "AE", "SUBJ-02", "NAUSEA", "DAY 1", "1"]));
        project.Upload("dm.xpt", CharacterXpt("DM",
            ["STUDYID", "DOMAIN", "USUBJID"],
            [Study, "DM", "SUBJ-01"]));
        project.Upload("supplb.xpt", CharacterXpt("SUPPLB",
            ["STUDYID", "RDOMAIN", "USUBJID", "IDVAR", "IDVARVAL", "QNAM", "QVAL"],
            [Study, "LB", "SUBJ-01", "LBSEQ", "1", "LBFAST", "Y"]));
        // ADaM dataset should NOT trigger KT0002/KT0003 even with empty VISIT/VISITNUM and a --TESTCD column
        project.Upload("adsl.xpt", CharacterXpt("ADSL",
            ["STUDYID", "USUBJID", "LBTESTCD", "VISIT", "VISITNUM"],
            [Study, "SUBJ-01", "ALT", "", ""],
            [Study, "SUBJ-02", "ALT", "DAY 1", "1"]), ProjectFileType.Adam);

        var service = project.CreateService();
        var sdtmSetup = await service.GetSetupAsync(project.Project, CdiscDataType.Sdtm, default);
        var sdtmRun = Assert.IsType<XptValidationRun>(
            await service.ValidateAsync(project.Project, CdiscDataType.Sdtm, sdtmSetup.SuggestedConfig));

        var kt0002 = sdtmRun.Findings
            .Where(finding => finding.RuleId == CustomXptValidationRules.FindingsVisitRuleId)
            .ToArray();
        var kt0003 = sdtmRun.Findings
            .Where(finding => finding.RuleId == CustomXptValidationRules.FindingsVisitNumRuleId)
            .ToArray();

        Assert.Equal(4, kt0002.Length);
        Assert.Equal(4, kt0003.Length);
        Assert.All(kt0002.Concat(kt0003), finding =>
        {
            Assert.False(finding.IsDefine);
            Assert.Equal(DiagnosticType.Warning, finding.Severity);
        });

        // LB row-level missing VISIT (rows 2, 4) and VISITNUM (rows 3, 4)
        var lbRow2Visit = Assert.Single(kt0002, f => f.Source == "lb.xpt" && f.Record == new XptPhysicalRecord(lbUpload.StorageId, 2));
        Assert.Contains(kt0002, f => f.Source == "lb.xpt" && f.Record == new XptPhysicalRecord(lbUpload.StorageId, 4));
        Assert.Contains(kt0003, f => f.Source == "lb.xpt" && f.Record == new XptPhysicalRecord(lbUpload.StorageId, 3));
        Assert.Contains(kt0003, f => f.Source == "lb.xpt" && f.Record == new XptPhysicalRecord(lbUpload.StorageId, 4));

        // FA dataset-level missing VISIT / VISITNUM columns
        Assert.Single(kt0002, f => f.Source == "fa.xpt" && f.Record is null && f.Variables.SequenceEqual(["VISIT"]));
        Assert.Single(kt0003, f => f.Source == "fa.xpt" && f.Record is null && f.Variables.SequenceEqual(["VISITNUM"]));

        // ZZ custom Findings domain row-level missing VISIT / VISITNUM
        Assert.Single(kt0002, f => f.Source == "zz.xpt" && f.Record == new XptPhysicalRecord(zzUpload.StorageId, 1));
        Assert.Single(kt0003, f => f.Source == "zz.xpt" && f.Record == new XptPhysicalRecord(zzUpload.StorageId, 1));

        // Non-Findings domains excluded
        Assert.DoesNotContain(kt0002.Concat(kt0003), f => f.Source is "ae.xpt" or "dm.xpt" or "supplb.xpt");

        // Record preview works for KT0002 finding
        var cells = Assert.IsAssignableFrom<IReadOnlyList<XptValidationCell>>(await service.ReadRecordAsync(lbRow2Visit));
        Assert.Contains(new XptValidationCell("VISIT", null, IsRelated: true), cells);

        // ADaM run does not trigger SDTM Findings VISIT/VISITNUM rules
        var adamSetup = await service.GetSetupAsync(project.Project, CdiscDataType.Adam, default);
        var adamRun = Assert.IsType<XptValidationRun>(
            await service.ValidateAsync(project.Project, CdiscDataType.Adam, adamSetup.SuggestedConfig));
        Assert.DoesNotContain(adamRun.Findings, f => f.RuleId is "KT0002" or "KT0003");

        // Disabling custom rules skips KT0002 and KT0003
        var disabledRun = Assert.IsType<XptValidationRun>(
            await service.ValidateAsync(project.Project, CdiscDataType.Sdtm,
                sdtmSetup.SuggestedConfig with { IncludeCustomRules = false }));
        Assert.DoesNotContain(disabledRun.Findings, f => f.RuleId is "KT0002" or "KT0003");
    }

    [Fact]
    public async Task UserConfiguredCustomRulesExecuteAcrossCheckKindsConditionsPersistenceAndDryRun()
    {
        using var project = new TestProject();
        var aeUpload = project.Upload("ae.xpt", CharacterXpt("AE",
            ["STUDYID", "DOMAIN", "USUBJID", "AETERM", "AESEV", "AESTDTC", "AEENDTC"],
            [Study, "AE", "SUBJ-01", "HEADACHE", "MILD", "2026-01-10", "2026-01-12"],
            [Study, "AE", "SUBJ-02", "VERY LONG ADVERSE EVENT", "EXTREME", "2026-01-15", "2026-01-10"],
            [Study, "AE", "SUBJ-03", "FEVER", "SEVERE", "2026-01-20", ""]));
        var lbUpload = project.Upload("lb.xpt", CharacterXpt("LB",
            ["STUDYID", "DOMAIN", "USUBJID", "LBTESTCD", "VISIT", "VISITNUM"],
            [Study, "LB", "SUBJ-01", "ALT", "DAY 1", "1"],
            [Study, "LB", "SUBJ-01", "ALT", "DAY 1", "1"],
            [Study, "LB", "SUBJ-02", "ALT", "DAY 1", "1"]));

        var tempRulesPath = Path.Combine(Path.GetTempPath(), $"patches-custom-rules-{Guid.NewGuid():N}.json");
        try
        {
            var store = new CustomXptRuleStore(tempRulesPath);
            var userRules = store.GetRules().ToList();
            Assert.Equal(3, userRules.Count); // KT0001..KT0003 seeded

            var kt0004 = new CustomXptValidationRule(
                Id: "KT0004",
                Name: "AESEV 枚举校验",
                Message: "AESEV must be MILD, MODERATE, or SEVERE",
                Description: "Check AESEV allowed values",
                Severity: CustomXptRuleSeverity.Error,
                DataTypeScope: CustomXptDataTypeScope.Sdtm,
                DatasetScopeKind: CustomXptDatasetScopeKind.Names,
                DatasetNames: "AE",
                VariableMatchKind: CustomXptVariableMatchKind.Exact,
                VariablePattern: "AESEV",
                CheckKind: CustomXptRuleCheckKind.AllowedValues,
                AllowedValues: "MILD, MODERATE, SEVERE");
            var kt0005 = new CustomXptValidationRule(
                Id: "KT0005",
                Name: "AESTDTC <= AEENDTC",
                Message: "AESTDTC must not be after AEENDTC",
                Description: "Compare dates when AEENDTC is present",
                Severity: CustomXptRuleSeverity.Warning,
                DataTypeScope: CustomXptDataTypeScope.Sdtm,
                DatasetScopeKind: CustomXptDatasetScopeKind.Names,
                DatasetNames: "AE",
                VariableMatchKind: CustomXptVariableMatchKind.Exact,
                VariablePattern: "AESTDTC",
                CheckKind: CustomXptRuleCheckKind.Compare,
                CompareOperator: CustomXptConditionOperator.LessThanOrEqual,
                CompareTarget: CustomXptCompareTarget.Variable,
                CompareValue: "AEENDTC",
                Conditions: [new CustomXptRuleCondition("AEENDTC", CustomXptConditionOperator.IsNotMissing)]);
            var kt0006 = new CustomXptValidationRule(
                Id: "KT0006",
                Name: "AETERM 长度限制",
                Message: "AETERM length > 10",
                Description: "Max length check",
                Severity: CustomXptRuleSeverity.Notice,
                DataTypeScope: CustomXptDataTypeScope.Sdtm,
                DatasetScopeKind: CustomXptDatasetScopeKind.Names,
                DatasetNames: "AE",
                VariableMatchKind: CustomXptVariableMatchKind.Exact,
                VariablePattern: "AETERM",
                CheckKind: CustomXptRuleCheckKind.MaxLength,
                MaxLength: 10);
            var kt0007 = new CustomXptValidationRule(
                Id: "KT0007",
                Name: "LB 唯一键校验",
                Message: "Duplicate LB key",
                Description: "Unique composite key check",
                Severity: CustomXptRuleSeverity.Error,
                DataTypeScope: CustomXptDataTypeScope.Sdtm,
                DatasetScopeKind: CustomXptDatasetScopeKind.Classes,
                DatasetClasses: ["FINDINGS"],
                VariableMatchKind: CustomXptVariableMatchKind.Exact,
                VariablePattern: "USUBJID, LBTESTCD, VISITNUM",
                CheckKind: CustomXptRuleCheckKind.Unique);

            userRules.AddRange([kt0004, kt0005, kt0006, kt0007]);
            store.SaveRules(userRules);

            // Reopen from disk to verify JSON persistence
            var reopenedStore = new CustomXptRuleStore(tempRulesPath);
            Assert.Equal(7, reopenedStore.GetRules().Count);

            var service = project.CreateService(customRuleStore: reopenedStore);
            var setup = await service.GetSetupAsync(project.Project, CdiscDataType.Sdtm, default);
            var run = Assert.IsType<XptValidationRun>(
                await service.ValidateAsync(project.Project, CdiscDataType.Sdtm, setup.SuggestedConfig));

            var f4 = Assert.Single(run.Findings, f => f.RuleId == "KT0004");
            Assert.Equal(new XptPhysicalRecord(aeUpload.StorageId, 2), f4.Record);
            Assert.Equal(DiagnosticType.Error, f4.Severity);

            var f5 = Assert.Single(run.Findings, f => f.RuleId == "KT0005");
            Assert.Equal(new XptPhysicalRecord(aeUpload.StorageId, 2), f5.Record);
            Assert.Equal(DiagnosticType.Warning, f5.Severity);

            var f6 = Assert.Single(run.Findings, f => f.RuleId == "KT0006");
            Assert.Equal(new XptPhysicalRecord(aeUpload.StorageId, 2), f6.Record);
            Assert.Equal(DiagnosticType.Notice, f6.Severity);

            var f7 = Assert.Single(run.Findings, f => f.RuleId == "KT0007");
            Assert.Equal(new XptPhysicalRecord(lbUpload.StorageId, 2), f7.Record);
            Assert.Equal(["USUBJID", "LBTESTCD", "VISITNUM"], f7.Variables);

            // Dry-run single rule
            var dryRun = Assert.IsType<CustomXptRuleDryRunResult>(
                await service.TestCustomRuleAsync(project.Project, CdiscDataType.Sdtm, kt0004));
            Assert.Equal(2, dryRun.FilesChecked);
            Assert.Equal(1, dryRun.MatchingDatasets);
            Assert.Single(dryRun.Findings);

            // Uploaded dataset variable discovery
            var uploadedVars = await service.GetUploadedDatasetVariablesAsync(project.Project, CdiscDataType.Sdtm);
            Assert.True(uploadedVars.ContainsKey("AE"));
            Assert.Contains("AESEV", uploadedVars["AE"]);
            Assert.True(uploadedVars.ContainsKey("LB"));
            Assert.Contains("LBTESTCD", uploadedVars["LB"]);
        }
        finally
        {
            if (File.Exists(tempRulesPath))
                File.Delete(tempRulesPath);
        }
    }

    [Fact]
    public async Task Phase2CrossDatasetLookupAndGroupConsistencyCustomRulesValidateAccurately()
    {
        using var project = new TestProject();
        project.Upload("dm.xpt", CharacterXpt("DM",
            ["STUDYID", "DOMAIN", "USUBJID"],
            [Study, "DM", "SUBJ-01"],
            [Study, "DM", "SUBJ-02"]));
        project.Upload("sv.xpt", CharacterXpt("SV",
            ["STUDYID", "DOMAIN", "USUBJID", "VISITNUM", "VISIT"],
            [Study, "SV", "SUBJ-01", "1", "SCREENING"],
            [Study, "SV", "SUBJ-01", "2", "DAY 1"],
            [Study, "SV", "SUBJ-02", "1", "SCREENING"]));
        var lbUpload = project.Upload("lb.xpt", CharacterXpt("LB",
            ["STUDYID", "DOMAIN", "USUBJID", "LBTESTCD", "LBTEST", "VISITNUM", "VISIT"],
            [Study, "LB", "SUBJ-01", "ALT", "Alanine Aminotransferase", "1", "SCREENING"],
            [Study, "LB", "SUBJ-01", "ALT", "Alanine Aminotransferase", "2", "DAY 1"],
            [Study, "LB", "SUBJ-02", "ALT", "ALT Typo", "1", "SCREENING"],
            [Study, "LB", "SUBJ-02", "AST", "Aspartate Aminotransferase", "9", "UNEXPECTED"],
            [Study, "LB", "SUBJ-99", "AST", "Aspartate Aminotransferase", "1", "SCREENING"]));

        var tempRulesPath = Path.Combine(Path.GetTempPath(), $"patches-phase2-rules-{Guid.NewGuid():N}.json");
        try
        {
            var store = new CustomXptRuleStore(tempRulesPath);
            var rules = new List<CustomXptValidationRule>
            {
                // Single-column lookup: USUBJID in all datasets must exist in DM
                new(
                    Id: "KT0010",
                    Name: "USUBJID 必须在 DM 中存在",
                    Message: "{Variable} not found in DM",
                    Description: "Cross-dataset lookup against DM",
                    Severity: CustomXptRuleSeverity.Error,
                    DataTypeScope: CustomXptDataTypeScope.Sdtm,
                    DatasetScopeKind: CustomXptDatasetScopeKind.All,
                    VariableMatchKind: CustomXptVariableMatchKind.Exact,
                    VariablePattern: "USUBJID",
                    CheckKind: CustomXptRuleCheckKind.CrossDatasetLookup,
                    ReferenceDataset: "DM"),
                // Composite multi-column lookup: (USUBJID, VISITNUM) in Findings must exist in SV
                new(
                    Id: "KT0011",
                    Name: "Findings 访视组合必须在 SV 中存在",
                    Message: string.Empty,
                    Description: "Composite lookup against SV",
                    Severity: CustomXptRuleSeverity.Warning,
                    DataTypeScope: CustomXptDataTypeScope.Sdtm,
                    DatasetScopeKind: CustomXptDatasetScopeKind.Classes,
                    DatasetClasses: ["FINDINGS"],
                    VariableMatchKind: CustomXptVariableMatchKind.Exact,
                    VariablePattern: "USUBJID, VISITNUM",
                    CheckKind: CustomXptRuleCheckKind.CrossDatasetLookup,
                    ReferenceDataset: "SV",
                    ReferenceVariables: "USUBJID, VISITNUM"),
                // Group consistency with domain-prefix variables: same --TESTCD -> consistent --TEST
                new(
                    Id: "KT0012",
                    Name: "同一 --TESTCD 对应 --TEST 必须一致",
                    Message: string.Empty,
                    Description: "Group consistency check",
                    Severity: CustomXptRuleSeverity.Warning,
                    DataTypeScope: CustomXptDataTypeScope.Sdtm,
                    DatasetScopeKind: CustomXptDatasetScopeKind.Classes,
                    DatasetClasses: ["FINDINGS"],
                    VariableMatchKind: CustomXptVariableMatchKind.DomainPrefix,
                    VariablePattern: "--TEST",
                    CheckKind: CustomXptRuleCheckKind.GroupConsistency,
                    GroupByVariables: "--TESTCD"),
                // Missing reference dataset should skip cleanly without false positives
                new(
                    Id: "KT0013",
                    Name: "参考表缺失时安全跳过",
                    Message: string.Empty,
                    Description: "Missing reference dataset check",
                    Severity: CustomXptRuleSeverity.Error,
                    DataTypeScope: CustomXptDataTypeScope.Sdtm,
                    DatasetScopeKind: CustomXptDatasetScopeKind.All,
                    VariableMatchKind: CustomXptVariableMatchKind.Exact,
                    VariablePattern: "VISITNUM",
                    CheckKind: CustomXptRuleCheckKind.CrossDatasetLookup,
                    ReferenceDataset: "TV")
            };
            store.SaveRules(rules);

            var reopened = new CustomXptRuleStore(tempRulesPath);
            var service = project.CreateService(customRuleStore: reopened);
            var setup = await service.GetSetupAsync(project.Project, CdiscDataType.Sdtm, default);
            var run = Assert.IsType<XptValidationRun>(
                await service.ValidateAsync(project.Project, CdiscDataType.Sdtm, setup.SuggestedConfig));

            // KT0010: only LB row 5 (SUBJ-99) is missing from DM; DM itself is skipped
            var kt10 = Assert.Single(run.Findings, f => f.RuleId == "KT0010");
            Assert.Equal("lb.xpt", kt10.Source);
            Assert.Equal(new XptPhysicalRecord(lbUpload.StorageId, 5), kt10.Record);
            Assert.Equal(DiagnosticType.Error, kt10.Severity);

            // KT0011: LB rows 4 (SUBJ-02, 9) and 5 (SUBJ-99, 1) are not in SV
            var kt11 = run.Findings.Where(f => f.RuleId == "KT0011").OrderBy(f => f.Record!.Number).ToArray();
            Assert.Equal(2, kt11.Length);
            Assert.Equal(new XptPhysicalRecord(lbUpload.StorageId, 4), kt11[0].Record);
            Assert.Equal(new XptPhysicalRecord(lbUpload.StorageId, 5), kt11[1].Record);
            Assert.Equal(["USUBJID", "VISITNUM"], kt11[0].Variables);

            // KT0012: LB row 3 has "ALT Typo" vs majority "Alanine Aminotransferase" for ALT
            var kt12 = Assert.Single(run.Findings, f => f.RuleId == "KT0012");
            Assert.Equal("lb.xpt", kt12.Source);
            Assert.Equal(new XptPhysicalRecord(lbUpload.StorageId, 3), kt12.Record);
            Assert.Equal(DiagnosticType.Warning, kt12.Severity);
            Assert.Equal(["LBTESTCD", "LBTEST"], kt12.Variables);
            Assert.Contains("ALT Typo", kt12.DisplayMessage);

            // KT0013: TV is not uploaded -> 0 findings
            Assert.DoesNotContain(run.Findings, f => f.RuleId == "KT0013");

            // Dry-run works for GroupConsistency too
            var dryRun = Assert.IsType<CustomXptRuleDryRunResult>(
                await service.TestCustomRuleAsync(project.Project, CdiscDataType.Sdtm, rules[2]));
            Assert.Equal(3, dryRun.FilesChecked);
            Assert.Equal(1, dryRun.MatchingDatasets);
            Assert.Single(dryRun.Findings);
        }
        finally
        {
            if (File.Exists(tempRulesPath))
                File.Delete(tempRulesPath);
        }
    }

    private static IStandardLookup DefineLookup(SourceOptions source, ConfigOptions config)
    {
        var metadata = DefineMetadata.V2_1;
        return DefaultStandardLookup.NewInstance(metadata, config, XPathEvaluator.NewInstance(XDocument.Load(source.Source), metadata));
    }

    private static byte[] LookupXpt() => CharacterXpt("AE", ["ID", "AETERM"],
        Enumerable.Range(1, 10003).Select(i => new[]
        {
            i.ToString("D8", CultureInfo.InvariantCulture), i == 5002 ? "" : new string('x', 56)
        }).ToArray());

    private sealed class ReadProbe(byte[] bytes) : Stream
    {
        private readonly MemoryStream inner = new(bytes, writable: false);
        public long BytesRead { get; private set; }
        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => inner.CanSeek;
        public override bool CanWrite => false;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => inner.Position = value; }
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override int Read(Span<byte> buffer)
        {
            var read = inner.Read(buffer);
            BytesRead += read;
            return read;
        }
        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }
    }

    private static byte[] CharacterXpt(string name, string[] columns, params string[][] rows)
    {
        using var output = new MemoryStream();
        WriteHeader("LIBRARY");
        WriteBlock("SAS     SAS     SASLIB");
        WriteBlock("");
        WriteHeader("MEMBER");
        WriteHeader("DSCRPTR");
        WriteBlock($"SAS     {name,-8}SASDATA");
        WriteBlock("");
        WriteHeader("NAMESTR", columns.Length);

        var widths = columns.Select((_, col) => rows.Max(row => row[col].Length)).ToArray();
        var offset = 0;
        for (var i = 0; i < columns.Length; i++)
        {
            var definition = new byte[140];
            definition.AsSpan(8, 56).Fill((byte)' ');
            BinaryPrimitives.WriteInt16BigEndian(definition, 2); // SAS character type
            BinaryPrimitives.WriteInt16BigEndian(definition.AsSpan(4), (short)widths[i]);
            Encoding.ASCII.GetBytes(columns[i], definition.AsSpan(8, 8));
            BinaryPrimitives.WriteInt32BigEndian(definition.AsSpan(84), offset);
            output.Write(definition);
            offset += widths[i];
        }
        PadToHeaderBoundary();
        WriteHeader("OBS");
        foreach (var row in rows)
            for (var i = 0; i < row.Length; i++)
                output.Write(Encoding.ASCII.GetBytes(row[i].PadRight(widths[i])));
        PadToHeaderBoundary();
        return output.ToArray();

        void WriteBlock(string text) => output.Write(Encoding.ASCII.GetBytes(text.PadRight(80)));
        void WriteHeader(string section, int count = 0)
        {
            var header = Encoding.ASCII.GetBytes("HEADER RECORD*******".PadRight(80));
            Encoding.ASCII.GetBytes(section, header.AsSpan(20));
            Encoding.ASCII.GetBytes(count.ToString("D4", CultureInfo.InvariantCulture), header.AsSpan(54, 4));
            output.Write(header);
        }
        void PadToHeaderBoundary()
        {
            while (output.Position % 80 != 0) output.WriteByte((byte)' ');
        }
    }

    private static byte[] TrialSummary(int[] sequences, int? badDomainRow = null,
        string parameter = "STYPE", string label = "Study Type")
    {
        var bytes = TrialDesignXptWriter.Write(sequences.Select(sequence => new Dictionary<string, string>
        {
            ["STUDYID"] = Study, ["DOMAIN"] = "TS", ["TSSEQ"] = sequence.ToString(CultureInfo.InvariantCulture),
            ["TSPARMCD"] = parameter, ["TSPARM"] = label, ["TSVAL"] = $"row-{sequence}"
        }).ToArray());
        if (badDomainRow is { } row)
        {
            // The production writer rejects invalid DOMAIN values. Change only that cell in the synthetic file.
            using var reader = new SasTransportDataSource(SourceOptions.FromFile("ts.xpt"), new DataEntryFactory(),
                () => new MemoryStream(bytes, writable: false));
            var recordSize = reader.GetVariables().Sum(variable => (int)reader.GetVariableProperty(variable, VariableProperty.Length)!);
            var observations = bytes.AsSpan().IndexOf("HEADER RECORD*******OBS"u8) + 80;
            var offset = observations + (row - 1) * recordSize + Study.Length;
            Assert.True(bytes.AsSpan(offset, 2).SequenceEqual("TS"u8));
            "DM"u8.CopyTo(bytes.AsSpan(offset, 2));
        }
        return bytes;
    }

    private sealed class TestProject : IDisposable
    {
        private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("patches-validation-test-");
        private readonly MemoryStream stream = new();
        private readonly AotSqlSugarScope sql;
        public LiteDatabase Files { get; }
        public Project Project { get; } = new() { Id = 8, ProtocolCode = Study };
        public SqlSugarScopeProvider Metadata => sql.GetConnectionScope("project");

        public TestProject(bool syntheticTerminology = false, Action<SqlSugarClient>? configureSql = null)
        {
            var settings = syntheticTerminology ? CreateSyntheticTerminology() : Path.Combine(AppContext.BaseDirectory, "Assets", "cdisc_setting.db");
            sql = new AotSqlSugarScope([
                new ConnectionConfig { ConfigId = "project", DbType = DbType.Sqlite, IsAutoCloseConnection = true,
                    ConnectionString = $"Data Source={Path.Combine(root.FullName, "project.db")};Pooling=False" },
                new ConnectionConfig { ConfigId = "setting", DbType = DbType.Sqlite, IsAutoCloseConnection = true,
                    ConnectionString = $"Data Source={settings};Mode=ReadOnly;Pooling=False" }
            ], configureSql);
            Metadata.CodeFirst.InitTables(typeof(ProjectConfig), typeof(Dataset), typeof(Variable), typeof(ValueLevel),
                typeof(WhereClause), typeof(CodeList), typeof(Term), typeof(Models.Dictionary), typeof(Method),
                typeof(Comment), typeof(Document));
            Metadata.Ado.ExecuteCommand("""
                CREATE TABLE [Project] ([Id] INTEGER PRIMARY KEY);
                CREATE UNIQUE INDEX [IX_ProjectConfig_ProjectId] ON [ProjectConfig] ([ProjectId]);
                """);
            Metadata.Ado.ExecuteCommand("INSERT INTO [Project] VALUES (@id);", new SugarParameter("@id", Project.Id));
            Metadata.Insertable(new ProjectConfig { ProjectId = Project.Id, SdtmCtVersion = MarchCt }).ExecuteCommand();
            Files = new LiteDatabase(stream);
        }

        public ProjectConfigService OpenProjectConfig() => new(sql);

        public void Configure(Action<ProjectConfig> change)
        {
            var config = Metadata.Queryable<ProjectConfig>().Single(item => item.ProjectId == Project.Id);
            change(config);
            Metadata.Updateable(config).ExecuteCommand();
        }

        public void AddTrialSummaryMetadata() => AddMetadata("TS", "Trial Summary", "TRIAL DESIGN", "STUDYID TSPARMCD TSSEQ",
            ["STUDYID", "DOMAIN", "TSSEQ", "TSGRPID", "TSPARMCD", "TSPARM", "TSVAL"]);

        public void AddMetadata(string dataset, string label, string datasetClass, string keys, string[] columns,
            CdiscDataType type = CdiscDataType.Sdtm)
        {
            Metadata.Insertable(new Dataset
            {
                ProjectId = Project.Id, Name = dataset, Label = label, Class = datasetClass, KeyVariables = keys, CdiscDataType = type
            }).ExecuteCommand();
            Metadata.Insertable(columns.Select((name, i) => new Variable
            {
                ProjectId = Project.Id, CdiscDataType = type, DatasetName = dataset, VariableName = name, Order = i + 1,
                DataType = name == "TSSEQ" ? "integer" : "text", Mandatory = "No"
            }).ToArray()).ExecuteCommand();
        }

        public void AddCodeList(CdiscDataType type, string dataset, string variable, string version, string listCode,
            params (string Value, string? Code)[] terms)
        {
            var listId = Metadata.Insertable(new CodeList
            {
                ProjectId = Project.Id, CdiscDataType = type, UniqueId = variable, Name = variable,
                Type = "text", Code = listCode, Terminology = version
            }).ExecuteReturnIdentity();
            Metadata.Insertable(terms.Select((term, i) => new Term
            {
                ProjectId = Project.Id, CdiscDataType = type, CodeListId = listId, CodeListUniqueId = variable,
                Order = i + 1, Name = term.Value, Code = term.Code
            }).ToArray()).ExecuteCommand();
            Metadata.Updateable<Variable>().SetColumns(item => item.CodeListUniqueId == variable)
                .Where(item => item.ProjectId == Project.Id && item.CdiscDataType == type && item.DatasetName == dataset &&
                               item.VariableName == variable).ExecuteCommand();
        }

        public string CreateOutOfStagingReference()
        {
            const string filename = "outside.pdf";
            File.WriteAllBytes(Path.Combine(root.FullName, filename), [1]);
            return $"../../{root.Name}/{filename}";
        }

        private string CreateSyntheticTerminology()
        {
            var path = Path.Combine(root.FullName, "setting.db");
            using var db = new SqliteConnection($"Data Source={path};Pooling=False");
            db.Open();
            using var command = db.CreateCommand();
            foreach (var prefix in new[] { "sdtm", "adam" })
            {
                command.CommandText = $"""
                    CREATE TABLE {prefix}_ct_version (bit_index INTEGER, version_date TEXT, is_latest INTEGER);
                    CREATE TABLE {prefix}_ct_code_list (code_list_ref TEXT, code_list_code TEXT, code_list_name TEXT,
                      extensible TEXT, version_mask_lo INTEGER, version_mask_hi INTEGER);
                    CREATE TABLE {prefix}_ct_term (code_list_ref TEXT, code_value TEXT, code TEXT, decoded_value TEXT,
                      version_mask_lo INTEGER, version_mask_hi INTEGER);
                    """;
                command.ExecuteNonQuery();
            }
            command.CommandText = $"""
                INSERT INTO sdtm_ct_version VALUES (0, '{MarchCt}', 1);
                INSERT INTO adam_ct_version VALUES (0, '{OlderAdamCt}', 0), (1, '{MarchCt}', 1);
                INSERT INTO sdtm_ct_code_list VALUES ('CL.SEX', 'C66731', 'Sex', 'No', 1, 0);
                INSERT INTO adam_ct_code_list VALUES ('CL.C66731.SEX', 'C66731', 'Sex', 'No', 3, 0);
                INSERT INTO sdtm_ct_term VALUES ('CL.SEX', 'SDTM_ONLY', 'C100003', 'SDTM only', 1, 0);
                INSERT INTO adam_ct_term VALUES ('CL.C66731.SEX', 'ADAM_OLD', 'C100001', 'Old ADaM', 1, 0),
                                                ('CL.C66731.SEX', 'ADAM_NEW', 'C100002', 'Latest ADaM', 2, 0);
                """;
            command.ExecuteNonQuery();
            return path;
        }

        public void AddDocument(string id, string href) => Metadata.Insertable(new Document
        {
            ProjectId = Project.Id, UniqueId = id, Title = id, Href = href
        }).ExecuteCommand();

        public ProjectFile Upload(string name, byte[] bytes, ProjectFileType type = ProjectFileType.Sdtm, int? projectId = null)
        {
            var file = new ProjectFile
            {
                FileName = name, FileType = type, ProjectId = projectId ?? Project.Id,
                StorageId = ObjectId.NewObjectId(), Size = bytes.Length
            };
            using var contents = new MemoryStream(bytes, writable: false);
            Files.FileStorage.Upload(file.StorageId.ToString(), name, contents);
            Files.GetCollection<ProjectFile>("project_files").Insert(file);
            return file;
        }

        public XptValidationService CreateService(IDataValidator? data = null, IDefineValidator? define = null,
            ICustomXptRuleStore? customRuleStore = null) =>
            new(Files, sql, new ProjectConfigService(sql), new DefineXmlExportService(sql, new CurrentProjectService()),
                data ?? new ValidatorImpl(), define ?? new DefineValidator(), customRuleStore);

        public void Dispose()
        {
            Files.Dispose();
            stream.Dispose();
            sql.Dispose();
            root.Delete(recursive: true);
        }
    }

    private sealed class ObservedDataValidator(Action<IValidation> observe, Action<SourceOptions>? onPrepare = null,
        Action<ConfigOptions>? onConfig = null) : IDataValidator
    {
        private readonly IDataValidator validator = new ValidatorImpl();
        public IValidation Prepare(IEnumerable<SourceOptions> sources, ConfigOptions config, ValidationOptions? options = null)
        {
            var input = sources.ToArray();
            if (onPrepare is not null) onPrepare(Assert.Single(input));
            onConfig?.Invoke(config);
            var validation = validator.Prepare(input, config, options);
            observe(validation);
            return validation;
        }
        public bool SupportsFeature(string feature) => validator.SupportsFeature(feature);
    }

    private sealed class ObservedDefineValidator(Action<SourceOptions, ConfigOptions> onPrepare) : IDefineValidator
    {
        private readonly IDefineValidator validator = new DefineValidator();
        public IValidation Prepare(SourceOptions source, ConfigOptions config, ValidationOptions? options = null)
        {
            onPrepare(source, config);
            return validator.Prepare(source, config, options);
        }
        public bool SupportsFeature(string feature) => validator.SupportsFeature(feature);
    }
}
