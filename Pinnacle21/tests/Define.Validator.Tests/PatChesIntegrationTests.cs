using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LiteDB;
using PatChes.Models;
using PatChes.Models.Enums;
using PatChes.Services;
using PatChes.Services.Interface;
using Pinnacle21.Define.Validator;
using Pinnacle21.Define.Validator.Content;
using Pinnacle21.Define.Validator.Content.Rules;
using Pinnacle21.Validator.Api;
using Pinnacle21.Validator.Api.Model;
using SqlSugar;

namespace Define.Validator.Tests;

public sealed class PatChesIntegrationTests
{
    [Theory]
    [InlineData(typeof(XPathRules))]
    [InlineData(typeof(ModelRules))]
    public void RuleDeclarationOrderMatchesLegacyMetadataOrder(Type ruleType)
    {
        var checks = ruleType.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
            .Select(method => (Method: method, Rule: method.GetCustomAttribute<ValidationRuleAttribute>()))
            .Where(check => check.Rule is not null)
            .ToArray();

        Assert.NotEmpty(checks);
        Assert.All(checks, check => Assert.True(check.Rule!.DeclarationOrder > 0, check.Method.Name));
        Assert.Equal(checks.Length, checks.Select(check => check.Rule!.DeclarationOrder).Distinct().Count());
        Assert.Equal(checks.OrderBy(check => check.Method.MetadataToken).Select(check => check.Method.Name),
            checks.OrderBy(check => check.Rule!.DeclarationOrder).Select(check => check.Method.Name));
    }

    [Theory]
    [InlineData("Sdtm", "SDTMIG3_2", "SDTMIG", "3.2", "SDTM-IG 3.2 (FDA).xml")]
    [InlineData("Sdtm", "SDTMIG3_3", "SDTMIG", "3.3", "SDTM-IG 3.3 (FDA).xml")]
    [InlineData("Sdtm", "SDTMIG3_4", "SDTMIG", "3.4", "SDTM-IG 3.4 (FDA).xml")]
    [InlineData("Adam", "ADAMIG1_1", "ADaMIG", "1.1", "ADaM-IG 1.1 (FDA).xml")]
    [InlineData("Adam", "ADAMIG1_2", "ADaMIG", "1.2", "ADaM-IG 1.2 (FDA).xml")]
    [InlineData("Adam", "ADAMIG1_3", "ADaMIG", "1.3", "ADaM-IG 1.3 (FDA).xml")]
    public async Task CapturesProjectImplementationGuideAndOidMappedTerminologyConfiguration(
        string dataType,
        string projectVersion,
        string standardName,
        string standardVersion,
        string expectedImplementationGuide)
    {
        using var context = new TestContext(BuildDefineXml(standardName, standardVersion));
        context.Current.CdiscDataType = ParseDataType(dataType);
        context.Current.CurrentProject = new Project { Id = 101 };
        var projectConfig = new ProjectConfig
        {
            ProjectId = 101,
            SdtmIgVersion = dataType == "Sdtm" ? Enum.Parse<SdtmIgVersion>(projectVersion) : default,
            AdamIgVersion = dataType == "Adam" ? Enum.Parse<AdamIgVersion>(projectVersion) : default,
            DataStandardVersion = Path.GetFileNameWithoutExtension(expectedImplementationGuide)
        };
        context.Database.GetConnectionScope("project").Insertable(projectConfig).ExecuteCommand();
        Assert.Equal(standardVersion, ProjectVersion(projectConfig, context.Current.CdiscDataType));

        var validator = new RecordingDefineValidator(_ => new RecordingValidation(() => CompletedResult()));
        await context.CreateService(validator).ValidateAsync();

        var configuration = Assert.IsType<ConfigOptions>(validator.Configuration);
        Assert.Equal(expectedImplementationGuide, Path.GetFileName(configuration.ConfigurationFiles[1]));
        Assert.Equal(Path.Combine(AppContext.BaseDirectory, "configs", "2508.1", expectedImplementationGuide), configuration.ConfigurationFiles[1]);
        Assert.True(File.Exists(configuration.ConfigurationFiles[1]));
        Assert.False(Directory.Exists(Path.Combine(AppContext.BaseDirectory, "configs", "data", "CDISC", "SDTM")));

        Assert.Empty(configuration.TerminologyFiles);
        Assert.Equal(new[] { "STD.CT.2025", "STD.CT.2026" }, configuration.Terminologies.Keys.OrderBy(key => key, StringComparer.Ordinal));
        Assert.Equal("SDTM", configuration.Terminologies["STD.CT.2025"].PublishingSet);
        Assert.Equal("2025-09-26", configuration.Terminologies["STD.CT.2025"].Version);
        Assert.NotEmpty(configuration.Terminologies["STD.CT.2025"].CodeLists);
        Assert.Equal("SDTM", configuration.Terminologies["STD.CT.2026"].PublishingSet);
        Assert.Equal("2026-03-27", configuration.Terminologies["STD.CT.2026"].Version);
        Assert.NotEmpty(configuration.Terminologies["STD.CT.2026"].CodeLists);
        var defaultTerminology = Assert.Single(configuration.DefaultTerminologies);
        Assert.Equal("SDTM", defaultTerminology.PublishingSet);
        Assert.Equal(ProjectConfig.DefaultSdtmCtVersion, defaultTerminology.Version);
        Assert.NotEmpty(defaultTerminology.CodeLists);

        var defineTerminology = configuration.GetProperty("DefineXMLTerminology")
            ?? throw new InvalidOperationException("DefineXMLTerminology was not captured.");
        Assert.Equal(Path.Combine(AppContext.BaseDirectory, "configs", "data", "CDISC", "Define-XML", "2.1.0", "Define-XML Terminology.odm.xml"), defineTerminology);
        Assert.True(File.Exists(defineTerminology));
    }

    [Fact]
    public async Task MapsAllDiagnosticSeveritiesAndReplacesOnlyCurrentProjectDataType()
    {
        using var context = new TestContext(BuildDefineXml("SDTMIG", "3.4"));
        context.Current.CdiscDataType = CdiscDataType.Sdtm;
        context.Current.CurrentProject = new Project { Id = 7 };
        SqlSugarAssertions.InsertIssues(context.Database,
            Issue(7, CdiscDataType.Sdtm, "old-current"),
            Issue(7, CdiscDataType.Adam, "keep-other-type"),
            Issue(8, CdiscDataType.Sdtm, "keep-other-project"));

        var diagnostics = new[]
        {
            Diagnostic("P21-REJECT", "reject message", DiagnosticType.Reject, "Variable", "AGE"),
            Diagnostic("P21-ERROR", "error message", DiagnosticType.Error, "Dataset", "DM"),
            Diagnostic("P21-WARNING", "warning message", DiagnosticType.Warning, "Term", "A"),
            Diagnostic("P21-NOTICE", "notice message", DiagnosticType.Notice, "Code", "C123"),
            Diagnostic("P21-INFO", "info message", DiagnosticType.Info, "Note", "informational")
        };
        var validator = new RecordingDefineValidator(_ => new RecordingValidation(() => CompletedResult(diagnostics)));

        var result = await context.CreateService(validator).ValidateAsync();

        Assert.Equal(2, result.ErrorCount);
        Assert.Equal(3, result.WarningCount);
        var issues = SqlSugarAssertions.ReadIssues(context.Database);
        Assert.Equal(7, issues.Count);
        Assert.DoesNotContain(issues, issue => issue.Pinnacle21Id == "old-current");
        Assert.Contains(issues, issue => issue.Pinnacle21Id == "keep-other-type");
        Assert.Contains(issues, issue => issue.Pinnacle21Id == "keep-other-project");
        foreach (var diagnostic in diagnostics)
        {
            var issue = Assert.Single(issues, candidate => candidate.Pinnacle21Id == diagnostic.Rule.Id);
            Assert.Equal(diagnostic.Rule.Message, issue.Message);
            Assert.Equal(diagnostic.Rule.Type is DiagnosticType.Reject or DiagnosticType.Error ? "Error" : "Warning", issue.Severity);
            var value = diagnostic.Values.Single(pair => pair.Key != "Line Number");
            Assert.Equal(value.Key, issue.Variables);
            Assert.Equal(value.Value, issue.Values);
        }
    }

    [Fact]
    public async Task RollsBackReportReplacementWhenInsertFails()
    {
        using var context = new TestContext(BuildDefineXml("SDTMIG", "3.4"));
        context.Current.CdiscDataType = CdiscDataType.Sdtm;
        context.Current.CurrentProject = new Project { Id = 7 };
        SqlSugarAssertions.InsertIssues(context.Database,
            Issue(7, CdiscDataType.Sdtm, "existing"),
            Issue(7, CdiscDataType.Adam, "keep-other-type"),
            Issue(8, CdiscDataType.Sdtm, "keep-other-project"));
        var before = SqlSugarAssertions.ReadIssues(context.Database).OrderBy(issue => issue.Id)
            .Select(issue => (issue.Id, issue.ProjectId, issue.CdiscDataType, issue.Pinnacle21Id)).ToArray();
        // ABORT fails the INSERT statement; it does not roll back an earlier DELETE on its own.
        context.Database.GetConnectionScope("project").Ado.ExecuteCommand("""
            CREATE TRIGGER RejectDefineIssue BEFORE INSERT ON DefineIssue
            WHEN NEW.Pinnacle21Id = 'REJECTED'
            BEGIN SELECT RAISE(ABORT, 'fixture report insert failure'); END;
            """);
        var validator = new RecordingDefineValidator(_ => new RecordingValidation(() =>
            CompletedResult(Diagnostic("REJECTED", "rejected", DiagnosticType.Warning, "Variable", "AGE"))));

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => context.CreateService(validator).ValidateAsync());

        Assert.Equal("Failed to save Define XML validation issues.", exception.Message);
        Assert.Contains("fixture report insert failure", exception.InnerException?.Message);
        Assert.Equal(before, SqlSugarAssertions.ReadIssues(context.Database).OrderBy(issue => issue.Id)
            .Select(issue => (issue.Id, issue.ProjectId, issue.CdiscDataType, issue.Pinnacle21Id)));
    }

    [Fact]
    public async Task EmptyReportClearsOnlyCurrentProjectDataType()
    {
        using var context = new TestContext(BuildDefineXml("SDTMIG", "3.4"));
        context.Current.CdiscDataType = CdiscDataType.Sdtm;
        context.Current.CurrentProject = new Project { Id = 7 };
        SqlSugarAssertions.InsertIssues(context.Database,
            Issue(7, CdiscDataType.Sdtm, "old-current"),
            Issue(7, CdiscDataType.Adam, "keep-other-type"),
            Issue(8, CdiscDataType.Sdtm, "keep-other-project"));
        var validator = new RecordingDefineValidator(_ => new RecordingValidation(() => CompletedResult()));

        var result = await context.CreateService(validator).ValidateAsync();

        Assert.Empty(result.Issues);
        Assert.Equal(0, result.ErrorCount);
        Assert.Equal(0, result.WarningCount);
        Assert.Equal(new[] { "keep-other-project", "keep-other-type" }, SqlSugarAssertions.ReadIssues(context.Database)
            .Select(issue => issue.Pinnacle21Id).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task ReturnsControlToCallerDuringSynchronousExportAndKeepsReportScope()
    {
        using var context = new TestContext(BuildDefineXml("SDTMIG", "3.4"));
        var project = new Project { Id = 19 };
        context.Current.CurrentProject = project;
        context.Current.CdiscDataType = CdiscDataType.Sdtm;
        SqlSugarAssertions.InsertIssues(context.Database,
            Issue(19, CdiscDataType.Sdtm, "old-sdtm"),
            Issue(20, CdiscDataType.Adam, "keep-other"));
        var exportStarted = new TaskCompletionSource<(Project Project, CdiscDataType Type)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var resumeExport = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        context.Export.BeforeGenerate = (exportProject, exportType) =>
        {
            exportStarted.SetResult((exportProject, exportType));
            // Simulate a synchronous SQLite/LiteDB operation before the exporter can yield.
            resumeExport.Task.GetAwaiter().GetResult();
        };
        var validator = new RecordingDefineValidator(_ => new RecordingValidation(() =>
            CompletedResult(Diagnostic("BACKGROUND", "background", DiagnosticType.Warning, "Variable", "AGE"))));
        var service = context.CreateService(validator);
        // Keep the outer task separate so the test can observe when the call returns.
        var caller = Task.Run<Task<DefineXmlValidationResult>>(service.ValidateAsync);
        DefineXmlValidationResult result;
        try
        {
            var deadline = TimeSpan.FromSeconds(5);
            var selection = await exportStarted.Task.WaitAsync(deadline);
            var validation = await caller.WaitAsync(deadline);
            Assert.False(validation.IsCompleted);
            Assert.Same(project, selection.Project);
            Assert.Equal(CdiscDataType.Sdtm, selection.Type);
            context.Current.CurrentProject = new Project { Id = 20 };
            context.Current.CdiscDataType = CdiscDataType.Adam;
        }
        finally
        {
            resumeExport.TrySetResult();
            result = await (await caller);
        }

        Assert.Equal(1, result.WarningCount);
        var issues = SqlSugarAssertions.ReadIssues(context.Database);
        var inserted = Assert.Single(issues, issue => issue.Pinnacle21Id == "BACKGROUND");
        Assert.Equal(19, inserted.ProjectId);
        Assert.Equal(CdiscDataType.Sdtm, inserted.CdiscDataType);
        Assert.DoesNotContain(issues, issue => issue.Pinnacle21Id == "old-sdtm");
        Assert.Contains(issues, issue => issue.Pinnacle21Id == "keep-other");
    }

    [Fact]
    public async Task UsesTypeCapturedAtValidationStartWhenCurrentProjectChangesDuringValidation()
    {
        using var context = new TestContext(BuildDefineXml("SDTMIG", "3.4"));
        context.Current.CdiscDataType = CdiscDataType.Sdtm;
        context.Current.CurrentProject = new Project { Id = 19 };
        SqlSugarAssertions.InsertIssues(context.Database,
            Issue(19, CdiscDataType.Sdtm, "old-sdtm"),
            Issue(19, CdiscDataType.Adam, "keep-adam"));
        var validator = new RecordingDefineValidator(_ => new RecordingValidation(() =>
        {
            context.Current.CdiscDataType = CdiscDataType.Adam;
            return CompletedResult(Diagnostic("CAPTURED", "captured type", DiagnosticType.Warning, "Variable", "AGE"));
        }));

        await context.CreateService(validator).ValidateAsync();

        var issues = SqlSugarAssertions.ReadIssues(context.Database);
        Assert.DoesNotContain(issues, issue => issue.Pinnacle21Id == "old-sdtm");
        Assert.Contains(issues, issue => issue.Pinnacle21Id == "keep-adam");
        var inserted = Assert.Single(issues, issue => issue.Pinnacle21Id == "CAPTURED");
        Assert.Equal(CdiscDataType.Sdtm, inserted.CdiscDataType);
        Assert.Equal(CdiscDataType.Adam, context.Current.CdiscDataType);
    }

    [Fact]
    public async Task FailedValidationPreservesIssuesAndDeletesTemporaryXml()
    {
        using var context = new TestContext(BuildDefineXml("SDTMIG", "3.4"));
        context.Current.CdiscDataType = CdiscDataType.Sdtm;
        context.Current.CurrentProject = new Project { Id = 23 };
        SqlSugarAssertions.InsertIssues(context.Database, Issue(23, CdiscDataType.Sdtm, "existing"));
        var cause = new InvalidOperationException("fixture validation failure");
        var validator = new RecordingDefineValidator(_ => new RecordingValidation(() => CompletedResult(cause)));

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => context.CreateService(validator).ValidateAsync());

        Assert.Same(cause, exception.InnerException);
        Assert.Equal("existing", Assert.Single(SqlSugarAssertions.ReadIssues(context.Database)).Pinnacle21Id);
        Assert.NotNull(validator.Source);
        Assert.False(File.Exists(validator.Source!.Source));
        Assert.False(Directory.Exists(Directory.GetParent(Path.GetDirectoryName(validator.Source.Source)!)!.FullName));
    }

    [Fact]
    public async Task MissingTerminologyDateFailsBeforeValidatorAndPreservesIssues()
    {
        using var context = new TestContext(BuildDefineXml("SDTMIG", "3.4", "2099-01-01"));
        context.Current.CdiscDataType = CdiscDataType.Sdtm;
        context.Current.CurrentProject = new Project { Id = 29 };
        SqlSugarAssertions.InsertIssues(context.Database, Issue(29, CdiscDataType.Sdtm, "existing"));
        var validator = new RecordingDefineValidator(_ => new RecordingValidation(() => CompletedResult()));

        await Assert.ThrowsAsync<InvalidDataException>(() => context.CreateService(validator).ValidateAsync());

        Assert.Equal(0, validator.PrepareCallCount);
        Assert.Equal("existing", Assert.Single(SqlSugarAssertions.ReadIssues(context.Database)).Pinnacle21Id);
    }

    [Fact]
    public async Task StagesStylesheetAndUploadedResourcesBesideTheTemporaryDefineXml()
    {
        var xml = BuildDefineXml("SDTMIG", "3.4")
            .Replace("?>\n<ODM", "?>\n<?xml-stylesheet type=\"text/xsl\" href=\"define2-1-0.xsl\"?>\n<ODM", StringComparison.Ordinal)
            .Replace("</MetaDataVersion>", """
                <def:leaf ID="LF.ACRF" xlink:href="acrf.pdf"><def:title>Annotated CRF</def:title></def:leaf>
                <def:leaf ID="LF.DM" xlink:href="dm.xpt"><def:title>dm.xpt</def:title></def:leaf>
                </MetaDataVersion>
                """, StringComparison.Ordinal);
        using var context = new TestContext(xml);
        context.Current.CdiscDataType = CdiscDataType.Sdtm;
        context.Current.CurrentProject = new Project { Id = 31 };

        Upload(context, ProjectFileType.Acrf, "acrf.pdf", "pdf content");
        Upload(context, ProjectFileType.Sdtm, "DM.XPT", "xpt content");
        string? validationRoot = null;
        var validator = new RecordingDefineValidator(source =>
        {
            var sourceDirectory = Path.GetDirectoryName(source.Source)!;
            validationRoot = Directory.GetParent(sourceDirectory)!.FullName;
            Assert.True(File.Exists(Path.Combine(sourceDirectory, "define2-1-0.xsl")));
            Assert.Equal("pdf content", File.ReadAllText(Path.Combine(sourceDirectory, "acrf.pdf")));
            Assert.Equal("xpt content", File.ReadAllText(Path.Combine(sourceDirectory, "dm.xpt")));
            return new RecordingValidation(() => CompletedResult());
        });

        await context.CreateService(validator).ValidateAsync();

        Assert.NotNull(validationRoot);
        Assert.False(Directory.Exists(validationRoot));
    }

    [Fact]
    public async Task DuplicateUploadedResourceNamesFailBeforeValidationAndPreserveIssues()
    {
        var xml = BuildDefineXml("SDTMIG", "3.4").Replace("</MetaDataVersion>", """
            <def:leaf ID="LF.DOC" xlink:href="study.pdf"><def:title>Study document</def:title></def:leaf>
            </MetaDataVersion>
            """, StringComparison.Ordinal);
        using var context = new TestContext(xml);
        context.Current.CdiscDataType = CdiscDataType.Sdtm;
        context.Current.CurrentProject = new Project { Id = 32 };
        SqlSugarAssertions.InsertIssues(context.Database, Issue(32, CdiscDataType.Sdtm, "existing"));
        Upload(context, ProjectFileType.Acrf, "study.pdf", "acrf content");
        Upload(context, ProjectFileType.Protocol, "STUDY.PDF", "protocol content");
        var validator = new RecordingDefineValidator(_ => new RecordingValidation(() => CompletedResult()));

        var exception = await Assert.ThrowsAsync<InvalidDataException>(() => context.CreateService(validator).ValidateAsync());

        Assert.Contains("study.pdf", exception.Message);
        Assert.Equal(0, validator.PrepareCallCount);
        Assert.Equal("existing", Assert.Single(SqlSugarAssertions.ReadIssues(context.Database)).Pinnacle21Id);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RealResourceChecksReportOnlyMissingUploadsAndFindTheBundledStylesheet(bool uploadResources)
    {
        var xml = RealValidationFixture()
            .Replace("<ODM", "<?xml-stylesheet type=\"text/xsl\" href=\"define2-1-0.xsl\"?>\n<ODM", StringComparison.Ordinal)
            .Replace("</MetaDataVersion>", """
                <def:leaf ID="LF.ACRF" xlink:href="documents/acrf.pdf"><def:title>Annotated CRF</def:title></def:leaf>
                <def:leaf ID="LF.DM" xlink:href="../datasets/dm.xpt"><def:title>dm.xpt</def:title></def:leaf>
                </MetaDataVersion>
                """, StringComparison.Ordinal);
        using var context = new TestContext(xml);
        context.Current.CdiscDataType = CdiscDataType.Sdtm;
        context.Current.CurrentProject = new Project { Id = 33 };
        if (uploadResources)
        {
            Upload(context, ProjectFileType.Acrf, "acrf.pdf", "pdf content");
            Upload(context, ProjectFileType.Sdtm, "DM.XPT", "xpt content");
        }
        var validator = new RecordingRealDefineValidator();

        await context.CreateService(validator).ValidateAsync();

        Assert.NotNull(validator.Result);
        Assert.True(validator.Result!.CompletedSuccessfully, validator.Result.Cause?.ToString());
        Assert.DoesNotContain(validator.Result.Diagnostics, diagnostic => diagnostic.Rule.Id == "DD0085");
        Assert.Equal(uploadResources ? 0 : 2, validator.Result.Diagnostics.Count(diagnostic => diagnostic.Rule.Id == "DD0084"));
    }

    [Fact]
    public async Task RunsRealDefineValidatorWithMigratedConfigsAndPersistsDdAndOdDiagnostics()
    {
        using var context = new TestContext(RealValidationFixture());
        context.Current.CdiscDataType = CdiscDataType.Sdtm;
        context.Current.CurrentProject = new Project { Id = 37 };
        var validator = new RecordingRealDefineValidator();
        var result = await context.CreateService(validator).ValidateAsync();

        Assert.NotNull(validator.Result);
        Assert.True(validator.Result!.CompletedSuccessfully);
        Assert.NotEmpty(result.Issues);
        Assert.Contains(result.Issues, issue => issue.IssueCode.StartsWith("DD", StringComparison.Ordinal));
        Assert.Contains(result.Issues, issue => issue.IssueCode.StartsWith("OD", StringComparison.Ordinal));
        var stored = SqlSugarAssertions.ReadIssues(context.Database);
        Assert.NotEmpty(stored);
        Assert.Contains(stored, issue => issue.Pinnacle21Id.StartsWith("DD", StringComparison.Ordinal));
        Assert.Contains(stored, issue => issue.Pinnacle21Id.StartsWith("OD", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ValidatesSdtmControlledTerminologyRulesFromSettingDatabaseWithoutConfigXmlFiles()
    {
        Assert.False(Directory.Exists(Path.Combine(AppContext.BaseDirectory, "configs", "data", "CDISC", "SDTM")));

        const string xml = """
            <?xml version="1.0" encoding="UTF-8"?>
            <ODM xmlns="http://www.cdisc.org/ns/odm/v1.3"
                 xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance"
                 xmlns:xlink="http://www.w3.org/1999/xlink"
                 xmlns:def="http://www.cdisc.org/ns/def/v2.1"
                 FileType="Snapshot" FileOID="OID.CT.DB" CreationDateTime="2026-01-01T00:00:00Z" ODMVersion="1.3.2" def:Context="Submission">
              <Study OID="STUDY.CT.DB">
                <GlobalVariables>
                  <StudyName>SDTM CT DB validation fixture</StudyName>
                  <StudyDescription>Exercises SDTM CT rules loaded from cdisc_setting.db</StudyDescription>
                  <ProtocolName>CTDB</ProtocolName>
                </GlobalVariables>
                <MetaDataVersion OID="MDV.CT.DB" Name="SDTM CT DB metadata" def:DefineVersion="2.1.0">
                  <def:Standards>
                    <def:Standard OID="STD.IG" Name="SDTMIG" Type="IG" Version="3.4" Status="Final" />
                    <def:Standard OID="STD.CT.2026" Name="CDISC/NCI" Type="CT" PublishingSet="SDTM" Version="2026-03-27" Status="Final" />
                  </def:Standards>
                  <ItemGroupDef OID="IG.DM" Name="DM" Domain="DM" Repeating="No" IsReferenceData="No"
                                SASDatasetName="DM" Purpose="Tabulation" def:Structure="One record per subject"
                                def:StandardOID="STD.IG" def:HasNoData="Yes">
                    <Description><TranslatedText xml:lang="en">Demographics</TranslatedText></Description>
                    <ItemRef ItemOID="IT.DM.SEX" OrderNumber="1" Mandatory="Yes" KeySequence="1" />
                    <def:Class Name="SPECIAL PURPOSE" />
                  </ItemGroupDef>
                  <ItemGroupDef OID="IG.FA" Name="FA" Domain="FA" Repeating="Yes" IsReferenceData="No"
                                SASDatasetName="FA" Purpose="Tabulation" def:Structure="One record per finding about per subject"
                                def:StandardOID="STD.IG" def:HasNoData="Yes">
                    <Description><TranslatedText xml:lang="en">Findings About Events or Interventions</TranslatedText></Description>
                    <ItemRef ItemOID="IT.FA.FATESTCD" OrderNumber="1" Mandatory="Yes" KeySequence="1" />
                    <def:Class Name="FINDINGS ABOUT" />
                  </ItemGroupDef>
                  <ItemDef OID="IT.DM.SEX" Name="SEX" DataType="text" Length="20" SASFieldName="SEX">
                    <Description><TranslatedText xml:lang="en">Sex</TranslatedText></Description>
                    <CodeListRef CodeListOID="CL.SEX" />
                    <def:Origin Type="Collected" Source="Investigator" />
                  </ItemDef>
                  <ItemDef OID="IT.FA.FATESTCD" Name="FATESTCD" DataType="text" Length="8" SASFieldName="FATESTCD">
                    <Description><TranslatedText xml:lang="en">Findings About Test Short Name</TranslatedText></Description>
                    <CodeListRef CodeListOID="CL.FATESTCD" />
                    <def:Origin Type="Assigned" />
                  </ItemDef>
                  <CodeList OID="CL.SEX" Name="Sex" DataType="text" def:StandardOID="STD.CT.2026">
                    <CodeListItem CodedValue="F">
                      <Decode><TranslatedText xml:lang="en">Female</TranslatedText></Decode>
                      <Alias Context="nci:ExtCodeID" Name="C16576" />
                    </CodeListItem>
                    <CodeListItem CodedValue="U">
                      <Decode><TranslatedText xml:lang="en">Unknown</TranslatedText></Decode>
                      <Alias Context="nci:ExtCodeID" Name="C20197" />
                    </CodeListItem>
                    <CodeListItem CodedValue="M">
                      <Decode><TranslatedText xml:lang="en">Male</TranslatedText></Decode>
                      <Alias Context="nci:ExtCodeID" Name="C9999999" />
                    </CodeListItem>
                    <CodeListItem CodedValue="INVALID_SEX">
                      <Decode><TranslatedText xml:lang="en">Invalid Sex</TranslatedText></Decode>
                      <Alias Context="nci:ExtCodeID" Name="C8888888" />
                    </CodeListItem>
                    <Alias Context="nci:ExtCodeID" Name="C66731" />
                  </CodeList>
                  <CodeList OID="CL.FATESTCD" Name="Findings About Test Code" DataType="text" def:StandardOID="STD.CT.2026">
                    <CodeListItem CodedValue="CUSTOM_FA">
                      <Decode><TranslatedText xml:lang="en">Custom FA Test</TranslatedText></Decode>
                    </CodeListItem>
                    <Alias Context="nci:ExtCodeID" Name="C101832" />
                  </CodeList>
                </MetaDataVersion>
              </Study>
            </ODM>
            """;

        using var context = new TestContext(xml);
        context.Current.CdiscDataType = CdiscDataType.Sdtm;
        context.Current.CurrentProject = new Project { Id = 41 };
        var validator = new RecordingRealDefineValidator();

        await context.CreateService(validator).ValidateAsync();

        Assert.NotNull(validator.Result);
        Assert.True(validator.Result!.CompletedSuccessfully, validator.Result.Cause?.ToString());
        var diagnostics = validator.Result.Diagnostics;
        // Exercise SDTM CT rules powered by cdisc_setting.db:
        // DD0024 (invalid term in non-extensible CL.SEX), DD0028 (term/NCI code mismatch),
        // DD0034 (unknown NCI code), and DD0029 (missing ExtendedValue on custom term in extensible CL.FATESTCD).
        Assert.Contains(diagnostics, d => d.Rule.Id == "DD0024" && d.Values.Values.Contains("INVALID_SEX"));
        Assert.Contains(diagnostics, d => d.Rule.Id == "DD0028" && d.Values.Values.Contains("U") && d.Values.Values.Contains("C20197"));
        Assert.Contains(diagnostics, d => d.Rule.Id == "DD0034" && d.Values.Values.Contains("C9999999"));
        Assert.Contains(diagnostics, d => d.Rule.Id == "DD0029" && d.Values.Values.Contains("CUSTOM_FA"));
        // Valid term 'F' / 'C16576' in CL.SEX must not raise term/code mismatch errors.
        Assert.DoesNotContain(diagnostics, d => d.Rule.Id is "DD0024" or "DD0028" or "DD0032" or "DD0034"
            && d.Values.Values.Contains("F"));
    }

    [Fact]
    public async Task ResolvesVersionSpecificSdtmTerminologyAndDefaultTerminologyFromSettingDatabase()
    {
        using var context = new TestContext(BuildDefineXml("SDTMIG", "3.4", "2011-06-10"));
        context.Current.CdiscDataType = CdiscDataType.Sdtm;
        context.Current.CurrentProject = new Project { Id = 42 };
        var validator = new RecordingDefineValidator(_ => new RecordingValidation(() => CompletedResult()));

        await context.CreateService(validator).ValidateAsync();

        var configuration = Assert.IsType<ConfigOptions>(validator.Configuration);
        var ct2011 = Pinnacle21.Define.Validator.Resources.DefaultTerminology.FromTerminologySet(configuration.Terminologies["STD.CT.2025"]);
        var ct2026 = Pinnacle21.Define.Validator.Resources.DefaultTerminology.FromTerminologySet(configuration.Terminologies["STD.CT.2026"]);
        Assert.NotNull(ct2011);
        Assert.NotNull(ct2026);
        Assert.NotNull(ct2011!.GetCodeListByOid("CL.AGESPAN"));
        Assert.Null(ct2026!.GetCodeListByOid("CL.AGESPAN"));
        Assert.True(ct2026.HasNciCode("C66731"));

        var defaultStandard = Pinnacle21.Define.Validator.Resources.DefaultStandardLookup.GetDefaultStandard(
            Pinnacle21.Define.Models.DefineMetadata.V2,
            configuration);
        var defaultTerminology = Pinnacle21.Define.Validator.Resources.DefaultStandardLookup.GetDefaultTerminology(
            configuration,
            defaultStandard);
        Assert.NotNull(defaultTerminology);
        Assert.NotNull(defaultTerminology!.GetCodeListByOid("CL.SEX"));
        Assert.NotNull(defaultTerminology.GetCodeListItemByCodedValueAndCodeListOid("CL.NY", "Y"));
    }

    [Fact]
    public async Task ReadsXptFromLiteDbForImportPreviewCodesAndValueLevels()
    {
        using var lite = new LiteDatabase(":memory:");
        using var settings = new SqlSugarScope(new ConnectionConfig
        {
            ConfigId = "setting",
            ConnectionString = "Data Source=:memory:;Pooling=False",
            DbType = DbType.Sqlite,
            InitKeyType = InitKeyType.Attribute
        });
        settings.CodeFirst.InitTables<PatChes.Models.Settings.VariableCodeList>();
        settings.Insertable(new PatChes.Models.Settings.VariableCodeList { VariableName = "lbtestcd" }).ExecuteCommand();
        var file = UploadXpt(lite);
        var service = new SdtmXptImportService(lite, settings);
        var reports = new List<SdtmXptImportProgress>();

        var imported = await service.ImportAsync(file,
            new SdtmXptImportOptions(["subjid"], IncludeCodeListVariables: true, CollectValueLevelKeys: true),
            new InlineProgress(reports.Add));
        Assert.NotNull(imported);
        Assert.Equal("LB", imported.Name);
        Assert.Equal("Laboratory Tests", imported.Label);
        Assert.Equal(300, imported.RecordCount);
        var subject = imported.Variables["SUBJID"];
        Assert.Equal("SUBJID", subject.Name);
        Assert.Equal("text", subject.DataType);
        Assert.Equal(5, subject.Length);
        Assert.Equal("01001", Assert.Single(subject.DistinctValues));
        Assert.Equal(new[] { "GLUC", "CHOL" }, imported.Variables["LBTESTCD"].DistinctValues);
        Assert.Equal("Standard Result", imported.Variables["LBSTRESN"].Label);
        Assert.Contains(imported.ValueLevelKeys, key => key.VariableName == "LBSTRESN" && key.WhereClause == "LBTESTCD EQ GLUC");
        Assert.Equal(0, reports[0].RecordsProcessed);
        Assert.InRange(reports[0].BytesRead, 1, file.Size - 1);
        Assert.Contains(reports, report => report.RecordsProcessed == 256);
        Assert.Equal(reports.Select(report => report.BytesRead).Order(), reports.Select(report => report.BytesRead));
        Assert.All(reports, report => Assert.InRange(report.BytesRead, 0, file.Size));
        Assert.Equal(new SdtmXptImportProgress(file.FileName, 300, file.Size, file.Size), reports[^1]);

        var preview = await service.ReadDataAsync(file);
        Assert.NotNull(preview);
        Assert.Equal(new[] { "LBTESTCD", "LBTEST", "LBSTRESN", "SUBJID" }, preview.Columns);
        Assert.Equal(300, preview.Rows.Count);
        Assert.Equal(new[] { "GLUC", "Glucose ≤", "1.5", "01001" }, preview.Rows[0]);
        Assert.Null(preview.Rows[1][2]);
        Assert.Equal(new[] { "1.5", "2" }, await service.ReadDistinctValuesAsync(file, "lbstresn"));
        var decoded = await service.ReadDistinctValuesWithDecodedValuesAsync(file, "lbtestcd", "LBTEST");
        Assert.Equal("Glucose ≤", decoded["GLUC"]);
        Assert.Equal("Cholé", decoded["CHOL"]);

        var dimensions = await service.ReadValueLevelDimensionsAsync(file,
            [new("glucose-result", "lbstresn", [[new("lbtestcd", "EQ", ["gluc"])]])]);
        Assert.NotNull(dimensions);
        Assert.Equal(new SdtmXptValueLevelDimension("float", 2, 1), dimensions["glucose-result"]);
    }

    [Fact]
    public async Task CancelsXptImportBetweenBatchesAndCanReopenTheUpload()
    {
        using var lite = new LiteDatabase(":memory:");
        using var cancellation = new CancellationTokenSource();
        var file = UploadXpt(lite);
        var service = new SdtmXptImportService(lite, null!);
        var reports = new List<SdtmXptImportProgress>();
        var progress = new InlineProgress(report =>
        {
            reports.Add(report);
            if (report.RecordsProcessed == 256)
                cancellation.Cancel();
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.ImportAsync(file, new SdtmXptImportOptions(), progress, cancellation.Token));
        Assert.Equal(256, reports[^1].RecordsProcessed);
        Assert.True(reports[^1].BytesRead < file.Size);
        Assert.Equal("01001", Assert.Single(await service.ReadDistinctValuesAsync(file, "subjid")));
    }

    [Fact]
    public void XptStreamReplicasReadIndependentlyAndOwnTheirStreams()
    {
        var bytes = CreateXpt();
        var streams = new List<MemoryStream>();
        using var source = new Pinnacle21.Validator.Data.SasTransportDataSource(
            SourceOptions.FromFile("lb.xpt"), new Pinnacle21.Validator.Data.DataEntryFactory(), () =>
            {
                var stream = new MemoryStream(bytes, writable: false);
                streams.Add(stream);
                return stream;
            });
        Assert.True(source.Test());
        Assert.Equal("1.5", Assert.Single(source.GetRecords(1)).GetValue("LBSTRESN").ToString());
        using (var copy = source.Replicate())
        {
            Assert.Equal("1.5", Assert.Single(copy.GetRecords(1)).GetValue("LBSTRESN").ToString());
            Assert.NotSame(streams[0], streams[1]);
        }
        Assert.False(streams[1].CanRead);
        Assert.False(Assert.Single(source.GetRecords(1)).GetValue("LBSTRESN").HasValue);
        source.Dispose();
        Assert.False(streams[0].CanRead);
    }

    private sealed class InlineProgress(Action<SdtmXptImportProgress> report) : IProgress<SdtmXptImportProgress>
    {
        public void Report(SdtmXptImportProgress value) => report(value);
    }

    private static ProjectFile UploadXpt(ILiteDatabase lite)
    {
        var bytes = CreateXpt();
        using var stream = new MemoryStream(bytes, writable: false);
        var id = ObjectId.NewObjectId();
        lite.FileStorage.Upload(id.ToString(), "lb.xpt", stream);
        return new ProjectFile { StorageId = id, FileName = "lb.xpt", FileType = ProjectFileType.Sdtm, Size = bytes.Length };
    }

    private static byte[] CreateXpt()
    {
        using var stream = new MemoryStream();
        WriteHeader("LIBRARY");
        WriteBlock("SAS     SAS     SASLIB");
        WriteBlock("01JAN26:00:00:00");
        WriteHeader("MEMBER");
        WriteHeader("DSCRPTR");
        WriteBlock("SAS     LB      SASDATA");
        WriteBlock("01JAN26:00:00:00" + new string(' ', 16) + "Laboratory Tests");
        WriteHeader("NAMESTR", "000000000400000000000000000000");
        WriteVariable("lbtestcd", "Test Code", 2, 8, 0, 1);
        WriteVariable("lbtest", "Test Name", 2, 16, 8, 2);
        WriteVariable("lbstresn", "Standard Result", 1, 8, 24, 3);
        WriteVariable("subjid", "Subject Identifier", 2, 5, 32, 4);
        PadToBlock();
        WriteHeader("OBS");
        var row = new byte[37];
        for (var i = 0; i < 300; i++)
        {
            Array.Fill(row, (byte)' ');
            var cholesterol = i % 3 == 1;
            Encoding.ASCII.GetBytes(cholesterol ? "CHOL" : "GLUC", row.AsSpan());
            (cholesterol ? Encoding.Latin1 : Encoding.UTF8).GetBytes(cholesterol ? "Cholé" : "Glucose ≤", row.AsSpan(8, 16));
            row.AsSpan(24, 8).Clear();
            row[24] = cholesterol ? (byte)'.' : (byte)0x41;
            row[25] = (i % 3) switch { 0 => 0x18, 1 => 0, _ => 0x20 }; // IBM 1.5, missing, 2
            Encoding.ASCII.GetBytes("01001", row.AsSpan(32));
            stream.Write(row);
        }
        PadToBlock();
        return stream.ToArray();

        void WriteHeader(string name, string suffix = "000000000000000000000000000000") =>
            WriteBlock($"HEADER RECORD*******{name,-8}HEADER RECORD!!!!!!!{suffix}");

        void WriteBlock(string text) => stream.Write(Encoding.ASCII.GetBytes(text.PadRight(80)));

        void PadToBlock()
        {
            while (stream.Position % 80 != 0)
                stream.WriteByte((byte)' ');
        }

        void WriteVariable(string name, string label, short type, short length, int offset, short order)
        {
            var entry = new byte[140];
            BinaryPrimitives.WriteInt16BigEndian(entry, type);
            BinaryPrimitives.WriteInt16BigEndian(entry.AsSpan(4), length);
            BinaryPrimitives.WriteInt16BigEndian(entry.AsSpan(6), order);
            Encoding.ASCII.GetBytes(name.PadRight(8), entry.AsSpan(8, 8));
            Encoding.ASCII.GetBytes(label.PadRight(40), entry.AsSpan(16, 40));
            entry.AsSpan(56, 8).Fill((byte)' ');
            BinaryPrimitives.WriteInt32BigEndian(entry.AsSpan(84), offset);
            stream.Write(entry);
        }
    }

    private static void Upload(TestContext context, ProjectFileType type, string filename, string contents)
    {
        var storageId = ObjectId.NewObjectId();
        var bytes = System.Text.Encoding.UTF8.GetBytes(contents);
        using var stream = new MemoryStream(bytes);
        context.LiteDatabase.FileStorage.Upload(storageId.ToString(), filename, stream);
        context.Files.Insert(new ProjectFile
        {
            ProjectId = context.Current.CurrentProject!.Id,
            FileType = type,
            FileName = filename,
            Size = bytes.Length,
            StorageId = storageId
        });
    }

    private static CdiscDataType ParseDataType(string value) => value == "Sdtm" ? CdiscDataType.Sdtm : CdiscDataType.Adam;

    private static string ProjectVersion(ProjectConfig projectConfig, CdiscDataType dataType) => dataType switch
    {
        CdiscDataType.Sdtm => projectConfig.SdtmIgVersion switch
        {
            SdtmIgVersion.SDTMIG3_2 => "3.2",
            SdtmIgVersion.SDTMIG3_3 => "3.3",
            SdtmIgVersion.SDTMIG3_4 => "3.4",
            _ => throw new ArgumentOutOfRangeException(nameof(projectConfig))
        },
        CdiscDataType.Adam => projectConfig.AdamIgVersion switch
        {
            AdamIgVersion.ADAMIG1_1 => "1.1",
            AdamIgVersion.ADAMIG1_2 => "1.2",
            AdamIgVersion.ADAMIG1_3 => "1.3",
            _ => throw new ArgumentOutOfRangeException(nameof(projectConfig))
        },
        _ => throw new ArgumentOutOfRangeException(nameof(dataType))
    };

    private static DefineIssue Issue(int projectId, CdiscDataType dataType, string id) => new()
    {
        ProjectId = projectId,
        CdiscDataType = dataType,
        Domain = "DEFINE",
        Pinnacle21Id = id,
        Message = id,
        Severity = "Warning",
        CreatedAt = DateTime.UtcNow,
        UpdatedAt = DateTime.UtcNow
    };

    private static Diagnostic Diagnostic(string id, string message, DiagnosticType type, string key, string value) =>
        new(new RuleInstance(id, "DEFINE", "context", message, type),
            new SourceDetails { Name = "DEFINE", Location = "fixture.xml" },
            null,
            new Dictionary<string, string?> { ["Line Number"] = "7", [key] = value });

    private static ValidationResult CompletedResult(params Diagnostic[] diagnostics) =>
        new(diagnostics, [], [], TimeSpan.Zero);

    private static ValidationResult CompletedResult(Exception cause) =>
        new([], [], [], TimeSpan.Zero) { CompletedSuccessfully = false, Cause = cause };

    private static string BuildDefineXml(string standardName, string standardVersion, string sdtmTerminologyVersion = "2025-09-26") => $"""
        <?xml version="1.0" encoding="UTF-8"?>
        <ODM xmlns="http://www.cdisc.org/ns/odm/v1.3"
             xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance"
             xmlns:xlink="http://www.w3.org/1999/xlink"
             xmlns:def="http://www.cdisc.org/ns/def/v2.1"
             FileType="Snapshot" FileOID="OID.TEST" CreationDateTime="2026-01-01T00:00:00Z" ODMVersion="1.3">
          <Study OID="STUDY.TEST">
            <GlobalVariables>
              <StudyName>PatChes integration fixture</StudyName>
              <StudyDescription>Minimal Define-XML 2.1 fixture</StudyDescription>
              <ProtocolName>TEST</ProtocolName>
            </GlobalVariables>
            <MetaDataVersion OID="MDV.TEST" Name="Test metadata" def:DefineVersion="2.1.0">
              <def:Standards>
                <def:Standard OID="STD.IG" Name="{standardName}" Type="IG" Version="{standardVersion}" Status="Final" />
                <def:Standard OID="STD.CT.2025" Name="CDISC CT" Type="CT" PublishingSet="SDTM" Version="{sdtmTerminologyVersion}" Status="Final" />
                <def:Standard OID="STD.CT.2026" Name="CDISC CT" Type="CT" PublishingSet="SDTM" Version="2026-03-27" Status="Final" />
              </def:Standards>
            </MetaDataVersion>
          </Study>
        </ODM>
        """;

    private static string RealValidationFixture() => """
        <?xml version="1.0" encoding="UTF-8"?>
        <ODM xmlns="http://www.cdisc.org/ns/odm/v1.3"
             xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance"
             xmlns:xlink="http://www.w3.org/1999/xlink"
             xmlns:def="http://www.cdisc.org/ns/def/v2.1"
             FileType="Snapshot" FileOID="OID.REAL" CreationDateTime="2026-01-01T00:00:00Z" ODMVersion="1.3.2" def:Context="Submission">
          <Study OID="STUDY.REAL">
            <GlobalVariables>
              <StudyName>PatChes real validator fixture</StudyName>
              <StudyDescription>Float without significant digits and dataset without keys</StudyDescription>
              <ProtocolName>TEST</ProtocolName>
            </GlobalVariables>
            <MetaDataVersion OID="MDV.REAL" Name="Real validator metadata" def:DefineVersion="2.1.0">
              <def:Standards>
                <def:Standard OID="STD.REAL.IG" Name="SDTMIG" Type="IG" Version="3.4" Status="Final" />
                <def:Standard OID="STD.REAL.CT" Name="CDISC/NCI" Type="CT" PublishingSet="SDTM" Version="2025-09-26" Status="Final" />
              </def:Standards>
              <ItemGroupDef OID="IG.DM" Name="DM" Domain="DM" Repeating="No" IsReferenceData="No"
                            SASDatasetName="DM" Purpose="Tabulation" def:Structure="One record per subject"
                            def:StandardOID="STD.REAL.IG" def:HasNoData="Yes">
                <Description><TranslatedText xml:lang="en">Demographics</TranslatedText></Description>
                <ItemRef ItemOID="IT.DM.AGE" OrderNumber="1" Mandatory="No" />
                <def:Class Name="SPECIAL PURPOSE" />
              </ItemGroupDef>
              <ItemDef OID="IT.DM.AGE" Name="AGE" DataType="float" Length="8" SASFieldName="AGE">
                <Description><TranslatedText xml:lang="en">Age</TranslatedText></Description>
                <def:Origin Type="Collected" Source="Investigator" />
              </ItemDef>
            </MetaDataVersion>
          </Study>
        </ODM>
        """;

    private sealed class TestContext : IDisposable
    {
        private readonly string databasePath;

        public TestContext(string xml)
        {
            databasePath = Path.Combine(Path.GetTempPath(), $"patches-define-tests-{Guid.NewGuid():N}.db");
            var settingDbPath = Path.Combine(AppContext.BaseDirectory, "Assets", "cdisc_setting.db");
            Database = new SqlSugarScope([
                new ConnectionConfig
                {
                    ConfigId = "project",
                    ConnectionString = $"Data Source={databasePath};Pooling=False",
                    DbType = DbType.Sqlite,
                    IsAutoCloseConnection = true,
                    InitKeyType = InitKeyType.Attribute
                },
                new ConnectionConfig
                {
                    ConfigId = "setting",
                    ConnectionString = $"Data Source={settingDbPath};Mode=ReadOnly;Pooling=False",
                    DbType = DbType.Sqlite,
                    IsAutoCloseConnection = true
                }
            ]);
            var projectDb = Database.GetConnectionScope("project");
            projectDb.Ado.ExecuteCommand("PRAGMA journal_mode=WAL");
            projectDb.CodeFirst.InitTables<ProjectConfig, DefineIssue>();
            LiteDatabase = new LiteDatabase(":memory:");
            Files = LiteDatabase.GetCollection<ProjectFile>("project_files");
            Current = new StubCurrentProjectService();
            Export = new StubDefineXmlExportService(xml);
        }

        public SqlSugarScope Database { get; }
        public LiteDatabase LiteDatabase { get; }
        public ILiteCollection<ProjectFile> Files { get; }
        public StubCurrentProjectService Current { get; }
        public StubDefineXmlExportService Export { get; }

        public DefineXmlValidationService CreateService(IDefineValidator validator) =>
            new(Export, Current, Database, LiteDatabase, validator);

        public void Dispose()
        {
            LiteDatabase.Dispose();
            Database.Dispose();
            File.Delete(databasePath);
            File.Delete(databasePath + "-wal");
            File.Delete(databasePath + "-shm");
        }
    }

    private sealed class StubDefineXmlExportService(string xml) : IDefineXmlExportService
    {
        public Action<Project, CdiscDataType>? BeforeGenerate { get; set; }

        public Task ExportAsync(Stream outputStream) => throw new NotSupportedException();
        public Task ExportAsync(Stream outputStream, Project project, CdiscDataType dataType) => throw new NotSupportedException();
        public Task<string> GenerateXmlAsync() => Task.FromResult(xml);
        public Task<string> GenerateXmlAsync(Project project, CdiscDataType dataType)
        {
            BeforeGenerate?.Invoke(project, dataType);
            return Task.FromResult(xml);
        }
    }

    private sealed class StubCurrentProjectService : ICurrentProjectService
    {
        public Project? CurrentProject { get; set; }
        public CdiscDataType CdiscDataType { get; set; }
        public event Action? Changed
        {
            add { }
            remove { }
        }
    }

    private sealed class RecordingDefineValidator(Func<SourceOptions, IValidation> validationFactory) : IDefineValidator
    {
        public SourceOptions? Source { get; private set; }
        public ConfigOptions? Configuration { get; private set; }
        public int PrepareCallCount { get; private set; }

        public IValidation Prepare(SourceOptions source, ConfigOptions config, ValidationOptions? options = null)
        {
            Source = source;
            Configuration = config;
            PrepareCallCount++;
            return validationFactory(source);
        }

        public bool SupportsFeature(string feature) => false;
    }

    private sealed class RecordingRealDefineValidator : IDefineValidator
    {
        private readonly DefineValidator inner = new();
        public ValidationResult? Result { get; private set; }

        public IValidation Prepare(SourceOptions source, ConfigOptions config, ValidationOptions? options = null) =>
            new RealValidation(inner.Prepare(source, config, options), result => Result = result);

        public bool SupportsFeature(string feature) => inner.SupportsFeature(feature);
    }

    private sealed class RecordingValidation(Func<ValidationResult> resultFactory) : IValidation
    {
        public event Action<Diagnostic>? DiagnosticReported
        {
            add { }
            remove { }
        }

        public event Action<RuleMetrics>? RuleCompleted
        {
            add { }
            remove { }
        }

        public ValidationResult Run(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return resultFactory();
        }

        public Task<ValidationResult> RunAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(resultFactory());
        }

        public void Dispose() { }
    }

    private sealed class RealValidation(IValidation inner, Action<ValidationResult> capture) : IValidation
    {
        public event Action<Diagnostic>? DiagnosticReported
        {
            add { }
            remove { }
        }

        public event Action<RuleMetrics>? RuleCompleted
        {
            add { }
            remove { }
        }

        public ValidationResult Run(CancellationToken cancellationToken = default)
        {
            var result = inner.Run(cancellationToken);
            capture(result);
            return result;
        }

        public async Task<ValidationResult> RunAsync(CancellationToken cancellationToken = default)
        {
            var result = await inner.RunAsync(cancellationToken);
            capture(result);
            return result;
        }

        public void Dispose() => inner.Dispose();
    }

    private static class SqlSugarAssertions
    {
        public static void InsertIssues(SqlSugarScope database, params DefineIssue[] issues) =>
            database.GetConnectionScope("project").Insertable(issues).ExecuteCommand();

        public static List<DefineIssue> ReadIssues(SqlSugarScope database) =>
            database.GetConnectionScope("project").Queryable<DefineIssue>().ToList();
    }
}
