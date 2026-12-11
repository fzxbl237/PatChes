using Pinnacle21.Validator.Api.Model;
using Pinnacle21.Validator.Data;

namespace Validator.Core.Tests;

public sealed class ConfigurationAndValidationTests
{
    [Fact]
    public void XmlConfigurationBindsRequiredRuleAndReportsDiagnostic()
    {
        var directory = CreateTemporaryDirectory();
        var dataPath = Path.Combine(directory, "DM.csv");
        var configPath = Path.Combine(directory, "configuration.xml");
        File.WriteAllText(dataPath, "NAME\n\n");
        File.WriteAllText(configPath, ConfigurationXml("Required", "Variable=\"NAME\""));

        try
        {
            var validator = new Pinnacle21.Validator.ValidatorImpl();
            using var validation = validator.Prepare(
                [SourceOptions.FromFile(dataPath, "DM")],
                new ConfigOptions { ConfigurationFiles = [configPath] });
            var reported = new List<Pinnacle21.Validator.Api.Model.Diagnostic>();
            validation.DiagnosticReported += reported.Add;

            var result = validation.Run();

            Assert.False(result.IsValid);
            Assert.Single(result.Diagnostics);
            Assert.Single(reported);
            Assert.Equal("R001", result.Diagnostics[0].Rule.Id);
            Assert.Equal("DM", result.Diagnostics[0].Source.Name);
            Assert.Equal(1, result.Metrics.Single(x => x.RuleId == "R001").Failed);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task AsyncValidationReturnsValidResultAndReportsMetrics()
    {
        var directory = CreateTemporaryDirectory();
        var dataPath = Path.Combine(directory, "DM.csv");
        var configPath = Path.Combine(directory, "configuration.xml");
        File.WriteAllText(dataPath, "NAME\nAlice\n");
        File.WriteAllText(configPath, ConfigurationXml("Regex", "Variable=\"NAME\" Test=\"[A-Za-z]+\""));

        try
        {
            var validator = new Pinnacle21.Validator.ValidatorImpl();
            using var validation = validator.Prepare(
                [SourceOptions.FromFile(dataPath, "DM")],
                new ConfigOptions { ConfigurationFiles = [configPath] });
            var completed = new List<RuleMetrics>();
            validation.RuleCompleted += completed.Add;

            var result = await validation.RunAsync();

            Assert.True(result.IsValid);
            Assert.Empty(result.Diagnostics);
            Assert.Single(completed);
            Assert.Equal(1, completed[0].Executed);
            Assert.Equal(0, completed[0].Failed);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void LookupRuleUsesConfiguredReferenceSource()
    {
        var directory = CreateTemporaryDirectory();
        var dataPath = Path.Combine(directory, "DM.csv");
        var referencePath = Path.Combine(directory, "reference.csv");
        var configPath = Path.Combine(directory, "configuration.xml");
        File.WriteAllText(dataPath, "USUBJID\n01\n02\n");
        File.WriteAllText(referencePath, "USUBJID\n01\n");
        File.WriteAllText(configPath, ConfigurationXml("Lookup", "From=\"REF\" Search=\"`USUBJID` == [USUBJID]\""));

        try
        {
            var config = new ConfigOptions { ConfigurationFiles = [configPath] };
            config.SetProperty("reference=REF", referencePath);
            using var validation = new Pinnacle21.Validator.ValidatorImpl().Prepare(
                [SourceOptions.FromFile(dataPath, "DM")], config);

            var result = validation.Run();

            Assert.False(result.IsValid);
            Assert.Single(result.Diagnostics);
            Assert.Equal(2, result.Metrics.Single(x => x.RuleId == "R001").Invoked);
            Assert.Equal(1, result.Metrics.Single(x => x.RuleId == "R001").Failed);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void DefineXmlAndConfigurationXmlAreMerged()
    {
        var directory = CreateTemporaryDirectory();
        var definePath = Path.Combine(directory, "define.xml");
        var configPath = Path.Combine(directory, "config.xml");
        var dataPath = Path.Combine(directory, "DM.csv");
        File.WriteAllText(definePath, """
            <ODM xmlns="urn:test:odm">
              <MetaDataVersion OID="MDV.DM">
                <ItemDef OID="IT.NAME" Name="NAME" DataType="text" />
                <ItemGroupDef OID="IG.DM" Name="DM"><ItemRef ItemOID="IT.NAME" /></ItemGroupDef>
              </MetaDataVersion>
            </ODM>
            """);
        File.WriteAllText(configPath, ConfigurationXml("Required", "Variable=\"NAME\""));
        File.WriteAllText(dataPath, "NAME\n\n");

        try
        {
            using var validation = new Pinnacle21.Validator.ValidatorImpl().Prepare(
                [SourceOptions.FromFile(dataPath, "DM")],
                new ConfigOptions { DefineFile = definePath, ConfigurationFiles = [configPath] });

            var result = validation.Run();

            Assert.False(result.IsValid);
            Assert.Single(result.Diagnostics);
            Assert.Equal("R001", result.Diagnostics[0].Rule.Id);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void ConditionalRuleTypeOverridesSeverityForMatchingDomain()
    {
        var directory = CreateTemporaryDirectory();
        var dataPath = Path.Combine(directory, "DM.csv");
        var configPath = Path.Combine(directory, "configuration.xml");
        File.WriteAllText(dataPath, "NAME\n\n");
        File.WriteAllText(configPath, """
            <ODM xmlns="urn:test:odm" xmlns:val="http://www.opencdisc.org/schema/validator">
              <MetaDataVersion OID="MDV.DM">
                <ItemDef OID="IT.NAME" Name="NAME" DataType="text" />
                <ItemGroupDef OID="IG.DM" Name="DM">
                  <ItemRef ItemOID="IT.NAME" />
                  <val:ValidationRuleRef RuleID="R001" />
                </ItemGroupDef>
                <val:ValidationRules>
                  <val:Required ID="R001" Type="Error" Variable="NAME" Message="missing">
                    <val:Condition ItemGroupDef="DM" Type="Warning" Message="warning message" />
                  </val:Required>
                </val:ValidationRules>
              </MetaDataVersion>
            </ODM>
            """);

        try
        {
            using var validation = new Pinnacle21.Validator.ValidatorImpl().Prepare(
                [SourceOptions.FromFile(dataPath, "DM")],
                new ConfigOptions { ConfigurationFiles = [configPath] });

            var result = validation.Run();

            Assert.Single(result.Diagnostics);
            Assert.Equal(DiagnosticType.Warning, result.Diagnostics[0].Rule.Type);
            Assert.Equal("warning message", result.Diagnostics[0].Rule.Message);
            Assert.True(result.IsValid);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void DefineXmlCodelistAndValueListPropertiesAreLoaded()
    {
        var directory = CreateTemporaryDirectory();
        var configPath = Path.Combine(directory, "config.xml");
        File.WriteAllText(configPath, """
            <ODM xmlns="urn:test:odm" xmlns:def="http://www.cdisc.org/ns/def/v2.0" xmlns:val="http://www.opencdisc.org/schema/validator">
              <MetaDataVersion OID="MDV.DM">
                <CodeList OID="CL.C123.CODE" Name="Code List" DataType="text">
                  <CodeListItem CodedValue="A"><Decode><TranslatedText>Alpha</TranslatedText></Decode></CodeListItem>
                  <CodeListItem CodedValue="B"><Decode><TranslatedText>Beta</TranslatedText></Decode></CodeListItem>
                </CodeList>
                <def:WhereClauseDef OID="WC.ACTIVE">
                  <def:RangeCheck def:ItemOID="IT.ACTIVE" Comparator="eq"><def:CheckValue>Y</def:CheckValue></def:RangeCheck>
                </def:WhereClauseDef>
                <def:ValueListDef OID="VL.TEST">
                  <ItemRef ItemOID="IT.VALUE"><def:WhereClauseRef WhereClauseOID="WC.ACTIVE" /></ItemRef>
                </def:ValueListDef>
                <ItemDef OID="IT.ACTIVE" Name="ACTIVE" DataType="text" />
                <ItemDef OID="IT.VALUE" Name="VALUE" DataType="text">
                  <CodeListRef CodeListOID="CL.C123.CODE" />
                  <def:ValueListRef ValueListOID="VL.TEST" />
                </ItemDef>
                <ItemGroupDef OID="IG.DM" Name="DM">
                  <ItemRef ItemOID="IT.ACTIVE" />
                  <ItemRef ItemOID="IT.VALUE" />
                </ItemGroupDef>
              </MetaDataVersion>
            </ODM>
            """);

        try
        {
            var manager = new Pinnacle21.Validator.Settings.ConfigurationManager();
            var parser = new Pinnacle21.Validator.Settings.XmlConfigurationParser();
            Assert.True(parser.Parse([configPath], manager), string.Join(Environment.NewLine, parser.Errors));
            var template = manager.GetConfiguration("DM");
            Assert.NotNull(template);
            var value = template!.Variables["VALUE"];
            Assert.NotNull(value);
            Assert.Equal("Y", value.GetProperty("CodeList"));
            Assert.Equal("A\u001cB", value.GetProperty("CodeList.Values"));
            var dependency = Assert.Single(value.Dependencies);
            Assert.Equal("Y", dependency.GetProperty("@Clause"));
            Assert.Contains("ACTIVE", dependency.GetProperty("Expression", ""));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void TerminologyFileProvidesCodeListValuesToConfiguration()
    {
        var directory = CreateTemporaryDirectory();
        var terminologyPath = Path.Combine(directory, "terminology.xml");
        var configPath = Path.Combine(directory, "config.xml");
        File.WriteAllText(terminologyPath, """
            <ODM xmlns="urn:test:terminology">
              <MetaDataVersion OID="MDV.TERMS">
                <CodeList OID="CL.C999.SEX" Name="Sex" DataType="text">
                  <CodeListItem CodedValue="M"><Decode><TranslatedText>Male</TranslatedText></Decode></CodeListItem>
                  <CodeListItem CodedValue="F"><Decode><TranslatedText>Female</TranslatedText></Decode></CodeListItem>
                </CodeList>
              </MetaDataVersion>
            </ODM>
            """);
        File.WriteAllText(configPath, """
            <ODM xmlns="urn:test:odm">
              <MetaDataVersion OID="MDV.DM">
                <ItemDef OID="IT.SEX" Name="SEX" DataType="text"><CodeListRef CodeListOID="CL.C999.SEX" /></ItemDef>
                <ItemGroupDef OID="IG.DM" Name="DM"><ItemRef ItemOID="IT.SEX" /></ItemGroupDef>
              </MetaDataVersion>
            </ODM>
            """);

        try
        {
            var manager = new Pinnacle21.Validator.Settings.ConfigurationManager();
            var parser = new Pinnacle21.Validator.Settings.XmlConfigurationParser();
            var terminology = new Dictionary<string, string> { ["CL.C999"] = terminologyPath };

            Assert.True(parser.Parse(null, [configPath], manager, null, terminology), string.Join(Environment.NewLine, parser.Errors));
            var variable = manager.GetConfiguration("DM")!.Variables["SEX"];

            Assert.Equal("M\u001cF", variable.GetProperty("CodeList.Values"));
            Assert.Equal("M\u001fMale\u001cF\u001fFemale", variable.GetProperty("CodeList.PairedValues"));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void ValueListSupportsMultipleInValuesWithoutChangingAndPrecedence()
    {
        var directory = CreateTemporaryDirectory();
        var configPath = Path.Combine(directory, "config.xml");
        File.WriteAllText(configPath, """
            <ODM xmlns="urn:test:odm" xmlns:def="http://www.cdisc.org/ns/def/v2.0">
              <MetaDataVersion OID="MDV.DM">
                <def:WhereClauseDef OID="WC.STATUS">
                  <def:RangeCheck def:ItemOID="IT.STATUS" Comparator="in">
                    <def:CheckValue>Y</def:CheckValue><def:CheckValue>P</def:CheckValue>
                  </def:RangeCheck>
                </def:WhereClauseDef>
                <def:ValueListDef OID="VL.TEST">
                  <ItemRef ItemOID="IT.VALUE"><def:WhereClauseRef WhereClauseOID="WC.STATUS" /></ItemRef>
                </def:ValueListDef>
                <ItemDef OID="IT.STATUS" Name="STATUS" DataType="text" />
                <ItemDef OID="IT.VALUE" Name="VALUE" DataType="text"><def:ValueListRef ValueListOID="VL.TEST" /></ItemDef>
                <ItemGroupDef OID="IG.DM" Name="DM">
                  <ItemRef ItemOID="IT.STATUS" />
                  <ItemRef ItemOID="IT.VALUE" />
                </ItemGroupDef>
              </MetaDataVersion>
            </ODM>
            """);

        try
        {
            var manager = new Pinnacle21.Validator.Settings.ConfigurationManager();
            var parser = new Pinnacle21.Validator.Settings.XmlConfigurationParser();

            Assert.True(parser.Parse([configPath], manager), string.Join(Environment.NewLine, parser.Errors));
            var value = manager.GetConfiguration("DM")!.Variables["VALUE"];
            var expression = Assert.Single(value.Dependencies).GetProperty("Expression", "");
            Assert.StartsWith("(STATUS == 'Y' @or STATUS == 'P')", expression, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void ValueLevelMatchReportsMissingCombinationAndKeepsMatchingCombinationValid()
    {
        using var session = new Pinnacle21.Validator.ValidationSession(new SourceProvider(), referenceProvider: new SourceProvider());
        using var source = new InMemoryDataSource("DM", ["USUBJID", "TESTCD"],
        [
            new Dictionary<string, object?> { ["USUBJID"] = "01", ["TESTCD"] = "A" },
            new Dictionary<string, object?> { ["USUBJID"] = "01", ["TESTCD"] = "B" }
        ]);
        session.ReferenceProvider.Add(new InMemoryDataSource("Value Level Combination - DM - TEST [High]", ["USUBJID", "TESTCD"],
            [new Dictionary<string, object?> { ["USUBJID"] = "01", ["TESTCD"] = "A" }]));
        var template = new Pinnacle21.Validator.Settings.Template("DM");
        template.Rules.Add(new Pinnacle21.Validator.Settings.RuleDefinition("R-VLM", "ValueLevelMatch")
            .WithProperty("Message", "Combination %Combination% is invalid"));
        var manager = new Pinnacle21.Validator.Settings.ConfigurationManager();
        manager.Define(template);

        var rules = manager.CreateRules("DM", source, session, false);
        var rule = Assert.Single(rules);
        var reported = new List<Pinnacle21.Validator.Api.Model.Diagnostic>();
        var records = source.GetRecords(10);
        foreach (var record in records) rule.Validate(record, reported.Add);

        Assert.Single(reported);
        Assert.Equal("TEST", reported[0].Rule.Context);
        Assert.Equal(DiagnosticType.Error, reported[0].Rule.Type);
        Assert.Equal(2, rule.Metrics.Invoked);
        Assert.Equal(1, rule.Metrics.Failed);
    }

    [Fact]
    public void ValueLevelMatchExpandsConfiguredCombinationSources()
    {
        using var session = new Pinnacle21.Validator.ValidationSession(new SourceProvider(), referenceProvider: new SourceProvider());
        using var source = new InMemoryDataSource("DM", ["USUBJID", "TESTCD"],
            [new Dictionary<string, object?> { ["USUBJID"] = "01", ["TESTCD"] = "A" }]);
        session.ReferenceProvider.Add(new InMemoryDataSource("Value Level Combination - DM - TEST [Medium]", ["USUBJID", "TESTCD"],
            [new Dictionary<string, object?> { ["USUBJID"] = "01", ["TESTCD"] = "A" }]));
        var template = new Pinnacle21.Validator.Settings.Template("DM");
        template.Rules.Add(new Pinnacle21.Validator.Settings.RuleDefinition("R-VLM", "ValueLevelMatch")
            .WithProperty("Message", "Combination %Combination% is invalid"));
        var manager = new Pinnacle21.Validator.Settings.ConfigurationManager();
        manager.Define(template);

        var rules = manager.CreateRules("DM", source, session, false);

        var rule = Assert.Single(rules);
        Assert.Equal("TEST", rule.Metadata.Context);
        Assert.Equal(DiagnosticType.Warning, rule.Metadata.Type);
    }

    [Fact]
    public void TemplateVariablePatternExpandsAgainstActualSourceVariables()
    {
        using var session = new Pinnacle21.Validator.ValidationSession(new SourceProvider());
        using var source = new InMemoryDataSource("DM", ["Q01", "QAB"],
            [new Dictionary<string, object?> { ["Q01"] = null, ["QAB"] = "ok" }]);
        var template = new Pinnacle21.Validator.Settings.Template("DM");
        template.DefineVariable(new Pinnacle21.Validator.Settings.Definition(
                Pinnacle21.Validator.Settings.DefinitionTarget.Variable, "Q*")
            .WithProperty("Config", "Y")
            .WithProperty("Label", "Question $1"));
        template.Rules.Add(new Pinnacle21.Validator.Settings.RuleDefinition("R-TEMPLATE", "Required")
            .WithProperty("Variable", "%Variables[Q*]%")
            .WithProperty("Message", "Missing %Variable.Name%"));
        var manager = new Pinnacle21.Validator.Settings.ConfigurationManager();
        manager.Define(template);

        var rules = manager.CreateRules("DM", source, session, false);

        Assert.Equal(2, rules.Count);
        Assert.Contains(rules, rule => rule.Metadata.Context == "Q01" && rule.Metadata.Message == "Missing Q01");
        Assert.Contains(rules, rule => rule.Metadata.Context == "QAB" && rule.Metadata.Message == "Missing QAB");
    }

    [Fact]
    public void DefineOnlyConfigurationIsLoadedAndCreatesMetadataVariables()
    {
        var directory = CreateTemporaryDirectory();
        var definePath = Path.Combine(directory, "define.xml");
        File.WriteAllText(definePath, """
            <ODM xmlns="urn:test:odm">
              <MetaDataVersion OID="MDV.DM">
                <ItemDef OID="IT.NAME" Name="NAME" DataType="text" />
                <ItemGroupDef OID="IG.DM" Name="DM"><ItemRef ItemOID="IT.NAME" /></ItemGroupDef>
              </MetaDataVersion>
            </ODM>
            """);

        try
        {
            var manager = new Pinnacle21.Validator.Settings.ConfigurationManager();
            var parser = new Pinnacle21.Validator.Settings.XmlConfigurationParser();

            Assert.True(parser.Parse(definePath, [], manager), string.Join(Environment.NewLine, parser.Errors));
            var variable = Assert.Single(manager.GetConfiguration("DM")!.Variables.Values);
            Assert.Equal("NAME", variable.TargetName);
            Assert.Equal("Y", variable.GetProperty("Define"));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void CodeListPrefersEnglishDecodeWhenMultipleLanguagesExist()
    {
        var directory = CreateTemporaryDirectory();
        var configPath = Path.Combine(directory, "config.xml");
        File.WriteAllText(configPath, """
            <ODM xmlns="urn:test:odm">
              <MetaDataVersion OID="MDV.DM">
                <CodeList OID="CL.SEX" Name="Sex" DataType="text">
                  <CodeListItem CodedValue="M"><Decode><TranslatedText xml:lang="ja">男性</TranslatedText><TranslatedText xml:lang="en">Male</TranslatedText></Decode></CodeListItem>
                </CodeList>
                <ItemDef OID="IT.SEX" Name="SEX" DataType="text"><CodeListRef CodeListOID="CL.SEX" /></ItemDef>
                <ItemGroupDef OID="IG.DM" Name="DM"><ItemRef ItemOID="IT.SEX" /></ItemGroupDef>
              </MetaDataVersion>
            </ODM>
            """);

        try
        {
            var manager = new Pinnacle21.Validator.Settings.ConfigurationManager();
            var parser = new Pinnacle21.Validator.Settings.XmlConfigurationParser();
            Assert.True(parser.Parse([configPath], manager), string.Join(Environment.NewLine, parser.Errors));
            var variable = manager.GetConfiguration("DM")!.Variables["SEX"];
            Assert.Equal("M\u001fMale", variable.GetProperty("CodeList.PairedValues"));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void RejectSeverityMakesValidationResultInvalid()
    {
        var directory = CreateTemporaryDirectory();
        var dataPath = Path.Combine(directory, "DM.csv");
        var configPath = Path.Combine(directory, "configuration.xml");
        File.WriteAllText(dataPath, "NAME\n\n");
        File.WriteAllText(configPath, ConfigurationXml("Required", "Variable=\"NAME\"", "Reject"));

        try
        {
            using var validation = new Pinnacle21.Validator.ValidatorImpl().Prepare(
                [SourceOptions.FromFile(dataPath, "DM")],
                new ConfigOptions { ConfigurationFiles = [configPath] });
            var result = validation.Run();

            Assert.False(result.IsValid);
            Assert.Equal(DiagnosticType.Reject, result.Diagnostics.Single().Rule.Type);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void StandardPrototypeRulesAreAppliedToDefinedDataset()
    {
        var directory = CreateTemporaryDirectory();
        var definePath = Path.Combine(directory, "define.xml");
        var standardPath = Path.Combine(directory, "standard.xml");
        var configPath = Path.Combine(directory, "config.xml");
        var dataPath = Path.Combine(directory, "DM.csv");
        File.WriteAllText(definePath, """
            <ODM xmlns="urn:test:odm">
              <MetaDataVersion OID="MDV.DM">
                <ItemDef OID="IT.DEFINE.USUBJID" Name="USUBJID" DataType="text" />
                <ItemGroupDef OID="IG.DEFINE.DM" Name="DM" StandardOID="STD.SDTM">
                  <ItemRef ItemOID="IT.DEFINE.USUBJID" />
                </ItemGroupDef>
              </MetaDataVersion>
            </ODM>
            """);
        File.WriteAllText(standardPath, """
            <ODM xmlns="urn:test:odm" xmlns:val="http://www.opencdisc.org/schema/validator">
              <MetaDataVersion OID="MDV.STD">
                <val:Prototype ItemGroupOID="IG.STANDARD.DM" DatasetName="DM" KeyVariables="+USUBJID" />
                <ItemDef OID="IT.STANDARD.USUBJID" Name="USUBJID" DataType="text" />
                <ItemGroupDef OID="IG.STANDARD.DM" Name="STD_DM">
                  <ItemRef ItemOID="IT.STANDARD.USUBJID" />
                  <val:ValidationRuleRef RuleID="RSTD" />
                </ItemGroupDef>
                <val:ValidationRules>
                  <val:Required ID="RSTD" Type="Error" Variable="USUBJID" Message="prototype rule" />
                </val:ValidationRules>
              </MetaDataVersion>
            </ODM>
            """);
        File.WriteAllText(configPath, """
            <ODM xmlns="urn:test:odm">
              <MetaDataVersion OID="MDV.CONFIG">
                <ItemGroupDef OID="IG.CONFIG.DM" Name="DM">
                  <ItemRef ItemOID="IT.DEFINE.USUBJID" />
                </ItemGroupDef>
              </MetaDataVersion>
            </ODM>
            """);
        File.WriteAllText(dataPath, "USUBJID\n\n");

        try
        {
            using var validation = new Pinnacle21.Validator.ValidatorImpl().Prepare(
                [SourceOptions.FromFile(dataPath, "DM")],
                new ConfigOptions
                {
                    DefineFile = definePath,
                    ConfigurationFiles = [configPath],
                    StandardFiles = new Dictionary<string, string> { ["STD.SDTM"] = standardPath }
                });

            var result = validation.Run();

            Assert.Single(result.Diagnostics);
            Assert.Equal("RSTD", result.Diagnostics[0].Rule.Id);
            Assert.Equal("prototype rule", result.Diagnostics[0].Rule.Message);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void CdiscStandardNormalizesDatasetNameFromFileName()
    {
        var directory = CreateTemporaryDirectory();
        var dataPath = Path.Combine(directory, "DM.csv");
        var configPath = Path.Combine(directory, "config.xml");
        File.WriteAllText(dataPath, "NAME\nAlice\n");
        File.WriteAllText(configPath, """
            <ODM xmlns="urn:test:odm" xmlns:def="http://www.cdisc.org/ns/def/v2.0">
              <MetaDataVersion OID="MDV.DM" def:StandardName="SDTM" def:StandardVersion="1.7">
                <ItemDef OID="IT.NAME" Name="NAME" DataType="text" />
                <ItemGroupDef OID="IG.DM" Name="DM"><ItemRef ItemOID="IT.NAME" /></ItemGroupDef>
              </MetaDataVersion>
            </ODM>
            """);

        try
        {
            using var validation = new Pinnacle21.Validator.ValidatorImpl().Prepare(
                [SourceOptions.FromFile(dataPath, "INPUT")],
                new ConfigOptions { ConfigurationFiles = [configPath] });

            var result = validation.Run();

            Assert.Single(result.Sources);
            Assert.Equal("DM", result.Sources[0].Name);
            Assert.Equal("DM", result.Sources[0].Subname);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void InvalidConfigurationRaisesConfigurationException()
    {
        var directory = CreateTemporaryDirectory();
        var configPath = Path.Combine(directory, "invalid.xml");
        File.WriteAllText(configPath, "<not-xml");

        try
        {
            var validator = new Pinnacle21.Validator.ValidatorImpl();
            using var validation = validator.Prepare(
                [],
                new ConfigOptions { ConfigurationFiles = [configPath] });

            Assert.Throws<Pinnacle21.Validator.Settings.ConfigurationException>(() => validation.Run());
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void SystemConfigurationPropertyIsReplacedInRuleAttributes()
    {
        var directory = CreateTemporaryDirectory();
        var dataPath = Path.Combine(directory, "DM.csv");
        var configPath = Path.Combine(directory, "configuration.xml");
        File.WriteAllText(dataPath, "NAME\n\n");
        File.WriteAllText(configPath, """
            <ODM xmlns="urn:test:odm" xmlns:val="http://www.opencdisc.org/schema/validator">
              <MetaDataVersion OID="MDV.DM">
                <ItemDef OID="IT.NAME" Name="NAME" DataType="text" />
                <ItemGroupDef OID="IG.DM" Name="DM">
                  <ItemRef ItemOID="IT.NAME" />
                  <val:ValidationRuleRef RuleID="R001" />
                </ItemGroupDef>
                <val:ValidationRules>
                  <val:Required ID="R001" Type="Error" Variable="NAME" Message="%System.ExpectedMessage%" />
                </val:ValidationRules>
              </MetaDataVersion>
            </ODM>
            """);

        try
        {
            var config = new ConfigOptions
            {
                ConfigurationFiles = [configPath]
            };
            config.SetProperty("ExpectedMessage", "configured message");
            using var validation = new Pinnacle21.Validator.ValidatorImpl().Prepare(
                [SourceOptions.FromFile(dataPath, "DM")],
                config);
            var result = validation.Run();

            Assert.Equal("configured message", result.Diagnostics.Single().Rule.Message);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void InactiveConfiguredRuleReferenceIsIgnored()
    {
        var directory = CreateTemporaryDirectory();
        var dataPath = Path.Combine(directory, "DM.csv");
        var configPath = Path.Combine(directory, "configuration.xml");
        File.WriteAllText(dataPath, "NAME\n\n");
        File.WriteAllText(configPath, """
            <ODM xmlns="urn:test:odm" xmlns:val="http://www.opencdisc.org/schema/validator">
              <MetaDataVersion OID="MDV.DM">
                <ItemDef OID="IT.NAME" Name="NAME" DataType="text" />
                <ItemGroupDef OID="IG.DM" Name="DM">
                  <ItemRef ItemOID="IT.NAME" />
                  <val:ValidationRuleRef RuleID="R001" Active="No" />
                </ItemGroupDef>
                <val:ValidationRules>
                  <val:Required ID="R001" Type="Error" Variable="NAME" Message="missing" />
                </val:ValidationRules>
              </MetaDataVersion>
            </ODM>
            """);

        try
        {
            using var validation = new Pinnacle21.Validator.ValidatorImpl().Prepare(
                [SourceOptions.FromFile(dataPath, "DM")],
                new ConfigOptions { ConfigurationFiles = [configPath] });

            var result = validation.Run();

            Assert.Empty(result.Diagnostics);
            Assert.Empty(result.Metrics);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void DataSupplementAugmentsRecordsBeforeRuleEvaluation()
    {
        var directory = CreateTemporaryDirectory();
        var dataPath = Path.Combine(directory, "DM.csv");
        var supplementPath = Path.Combine(directory, "SUPP.csv");
        var configPath = Path.Combine(directory, "configuration.xml");
        File.WriteAllText(dataPath, "USUBJID\n01\n02\n");
        File.WriteAllText(supplementPath, "USUBJID,FLAG\n01,Y\n01,N\n");
        File.WriteAllText(configPath, """
            <ODM xmlns="urn:test:odm" xmlns:val="http://www.opencdisc.org/schema/validator">
              <MetaDataVersion OID="MDV.DM">
                <ItemDef OID="IT.USUBJID" Name="USUBJID" DataType="text" />
                <ItemGroupDef OID="IG.DM" Name="DM">
                  <ItemRef ItemOID="IT.USUBJID" />
                  <val:ValidationRuleRef RuleID="R-SUPP" />
                </ItemGroupDef>
                <val:DataSupplements>
                  <val:DataSupplement Source="SUPP" Prefix="SUB">
                    <val:KeyVariable Name="USUBJID" />
                    <val:Variable Name="FLAG" Alias="FLAG" Strategy="First" />
                  </val:DataSupplement>
                </val:DataSupplements>
                <val:ValidationRules>
                  <val:Required ID="R-SUPP" Type="Error" Variable="SUB:FLAG" Message="supplement is missing" />
                </val:ValidationRules>
              </MetaDataVersion>
            </ODM>
            """);

        try
        {
            using var validation = new Pinnacle21.Validator.ValidatorImpl().Prepare(
                [SourceOptions.FromFile(dataPath, "DM"), SourceOptions.FromFile(supplementPath, "SUPP")],
                new ConfigOptions { ConfigurationFiles = [configPath] });

            var result = validation.Run();

            Assert.Single(result.Diagnostics);
            Assert.Equal(1, result.Metrics.Single(x => x.RuleId == "R-SUPP").Failed);
            Assert.Equal(2, result.Diagnostics[0].Data!.Record);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void UniqueRuleUsesRevalidationForDuplicateRecordsWhenAmqFilterIsEnabled()
    {
        var directory = CreateTemporaryDirectory();
        var dataPath = Path.Combine(directory, "DM.csv");
        var configPath = Path.Combine(directory, "configuration.xml");
        File.WriteAllText(dataPath, "ID\nA\nA\nB\n");
        File.WriteAllText(configPath, """
            <ODM xmlns="urn:test:odm" xmlns:val="http://www.opencdisc.org/schema/validator">
              <MetaDataVersion OID="MDV.DM">
                <ItemDef OID="IT.ID" Name="ID" DataType="text" />
                <ItemGroupDef OID="IG.DM" Name="DM">
                  <ItemRef ItemOID="IT.ID" />
                  <val:ValidationRuleRef RuleID="R-UNIQUE" />
                </ItemGroupDef>
                <val:ValidationRules>
                  <val:Unique ID="R-UNIQUE" Type="Error" Variable="ID" Message="duplicate" />
                </val:ValidationRules>
              </MetaDataVersion>
            </ODM>
            """);

        try
        {
            var options = new ValidationOptions();
            options.SetProperty("UseAMQFilter", "true");
            using var validation = new Pinnacle21.Validator.ValidatorImpl().Prepare(
                [SourceOptions.FromFile(dataPath, "DM")],
                new ConfigOptions { ConfigurationFiles = [configPath] },
                options);

            var result = validation.Run();

            Assert.Equal(2, result.Diagnostics.Count);
            Assert.Equal([1, 2], result.Diagnostics.Select(d => d.Data!.Record).OrderBy(x => x).ToArray());
            var metric = result.Metrics.Single(x => x.RuleId == "R-UNIQUE");
            Assert.Equal(3, metric.Invoked);
            Assert.Equal(3, metric.Executed);
            Assert.Equal(2, metric.Failed);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void FilteredRecordsDoNotReachDataRulesAndSourceReportsFiltering()
    {
        var directory = CreateTemporaryDirectory();
        var dataPath = Path.Combine(directory, "DM.csv");
        var configPath = Path.Combine(directory, "configuration.xml");
        File.WriteAllText(dataPath, "STATUS,NAME\nSKIP,\nKEEP,\n");
        File.WriteAllText(configPath, """
            <ODM xmlns="urn:test:odm" xmlns:val="http://www.opencdisc.org/schema/validator">
              <MetaDataVersion OID="MDV.DM">
                <ItemDef OID="IT.STATUS" Name="STATUS" DataType="text" />
                <ItemDef OID="IT.NAME" Name="NAME" DataType="text" />
                <ItemGroupDef OID="IG.DM" Name="DM">
                  <ItemRef ItemOID="IT.STATUS" />
                  <ItemRef ItemOID="IT.NAME" />
                  <val:ValidationRuleRef RuleID="R-FILTER" Target="Filter" />
                  <val:ValidationRuleRef RuleID="R-REQUIRED" />
                </ItemGroupDef>
                <val:ValidationRules>
                  <val:Condition ID="R-FILTER" Type="Error" Test="STATUS == 'KEEP'" Message="filter" />
                  <val:Required ID="R-REQUIRED" Type="Error" Variable="NAME" Message="name required" />
                </val:ValidationRules>
              </MetaDataVersion>
            </ODM>
            """);

        try
        {
            using var validation = new Pinnacle21.Validator.ValidatorImpl().Prepare(
                [SourceOptions.FromFile(dataPath, "DM")],
                new ConfigOptions { ConfigurationFiles = [configPath] });

            var result = validation.Run();

            Assert.Single(result.Diagnostics);
            Assert.Equal("R-REQUIRED", result.Diagnostics[0].Rule.Id);
            Assert.True(result.Sources.Single().GetBoolean("Filtered"));
            Assert.Equal(1, result.Metrics.Single(x => x.RuleId == "R-REQUIRED").Invoked);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void MissingRequiredRuleVariableIsRemovedWithoutStoppingOtherRules()
    {
        var directory = CreateTemporaryDirectory();
        var dataPath = Path.Combine(directory, "DM.csv");
        var configPath = Path.Combine(directory, "configuration.xml");
        File.WriteAllText(dataPath, "NAME\nvalue\n");
        File.WriteAllText(configPath, """
            <ODM xmlns="urn:test:odm" xmlns:val="http://www.opencdisc.org/schema/validator">
              <MetaDataVersion OID="MDV.DM">
                <ItemDef OID="IT.NAME" Name="NAME" DataType="text" />
                <ItemGroupDef OID="IG.DM" Name="DM">
                  <ItemRef ItemOID="IT.NAME" />
                  <val:ValidationRuleRef RuleID="R-MISSING" />
                  <val:ValidationRuleRef RuleID="R-OK" />
                </ItemGroupDef>
                <val:ValidationRules>
                  <val:Required ID="R-MISSING" Type="Error" Variable="UNKNOWN" Message="missing variable" />
                  <val:Required ID="R-OK" Type="Error" Variable="NAME" Message="name required" />
                </val:ValidationRules>
              </MetaDataVersion>
            </ODM>
            """);

        try
        {
            using var validation = new Pinnacle21.Validator.ValidatorImpl().Prepare(
                [SourceOptions.FromFile(dataPath, "DM")],
                new ConfigOptions { ConfigurationFiles = [configPath] });

            var result = validation.Run();

            Assert.Empty(result.Diagnostics);
            Assert.Equal(0, result.Metrics.Single(metric => metric.RuleId == "R-MISSING").Invoked);
            Assert.Equal(1, result.Metrics.Single(metric => metric.RuleId == "R-OK").Executed);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void PrototypeSelectionStaysWithinConfiguredStandard()
    {
        using var session = new Pinnacle21.Validator.ValidationSession(new SourceProvider());
        using var source = new InMemoryDataSource("DM", ["NAME"],
            [new Dictionary<string, object?> { ["NAME"] = "Alice" }]);
        var manager = new Pinnacle21.Validator.Settings.ConfigurationManager();

        var sdtm = new Pinnacle21.Validator.Settings.Template("SDTM_DM");
        sdtm.SetPrototypeCriteria(new Pinnacle21.Validator.Settings.PrototypeCriteria(null, ["*"]));
        sdtm.Rules.Add(new Pinnacle21.Validator.Settings.RuleDefinition("R-SDTM", "Required")
            .WithProperty("Variable", "NAME"));
        manager.RegisterPrototype("STD.SDTM", sdtm);

        var adam = new Pinnacle21.Validator.Settings.Template("ADAM_DM");
        adam.SetPrototypeCriteria(new Pinnacle21.Validator.Settings.PrototypeCriteria(null, ["*"]));
        adam.Rules.Add(new Pinnacle21.Validator.Settings.RuleDefinition("R-ADAM", "Required")
            .WithProperty("Variable", "NAME"));
        manager.RegisterPrototype("STD.ADAM", adam);

        manager.Define(new Pinnacle21.Validator.Settings.Template("DM") { StandardOid = "STD.SDTM" });

        var rules = manager.CreateRules("DM", source, session, false);

        var rule = Assert.Single(rules);
        Assert.Equal("R-SDTM", rule.Metadata.Id);
    }

    private static string ConfigurationXml(string type, string attributes, string severity = "Error") => $"""
        <ODM xmlns="urn:test:odm" xmlns:val="http://www.opencdisc.org/schema/validator">
          <MetaDataVersion OID="MDV.DM">
            <ItemDef OID="IT.NAME" Name="NAME" DataType="text" />
            <ItemGroupDef OID="IG.DM" Name="DM">
              <ItemRef ItemOID="IT.NAME" />
              <val:ValidationRuleRef RuleID="R001" />
            </ItemGroupDef>
            <val:ValidationRules>
              <val:{type} ID="R001" Type="{severity}" Message="NAME is invalid" {attributes} />
            </val:ValidationRules>
          </MetaDataVersion>
        </ODM>
        """;

    private static string CreateTemporaryDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), $"validator-e2e-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }
}
