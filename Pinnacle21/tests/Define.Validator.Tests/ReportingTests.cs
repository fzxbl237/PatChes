using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using Pinnacle21.Define.Models;
using Pinnacle21.Define.Models.Arm;
using Pinnacle21.Define.Parsers.Xml;
using Pinnacle21.Define.Validator.Content.Rules;
using Pinnacle21.Define.Validator;
using Pinnacle21.Define.Validator.Report;
using Pinnacle21.Define.Validator.Resources;
using Pinnacle21.Validator.Api.Model;
using Rule = Pinnacle21.Define.Validator.Resources.Rule;

namespace Define.Validator.Tests;

public sealed class ReportingTests
{
    [Fact]
    public void EmbeddedValidationResourcesContainEveryMetadataVersionAndLocalSchemaDependency()
    {
        var assembly = typeof(ResourceManager).Assembly;
        var resources = assembly.GetManifestResourceNames().ToHashSet(StringComparer.Ordinal);
        Assert.Equal(5, resources.Count(name => name.StartsWith("validation/data/", StringComparison.Ordinal)));
        foreach (var metadata in new[] { DefineMetadata.V1, DefineMetadata.V2, DefineMetadata.V2_1 })
        {
            Assert.NotNull(ResourceManager.GetOdmMetadata(metadata).Root);
            Assert.NotNull(ResourceManager.GetDefineMetadata(metadata).Root);
            Assert.Contains(metadata.DefineSchemaResourcePath, resources);
        }
        XNamespace xs = "http://www.w3.org/2001/XMLSchema";
        var schemas = resources.Where(name => name.EndsWith(".xsd", StringComparison.Ordinal)).ToArray();
        Assert.NotEmpty(schemas);
        foreach (var name in schemas)
        {
            using var stream = assembly.GetManifestResourceStream(name)!;
            using var reader = System.Xml.XmlReader.Create(stream, new System.Xml.XmlReaderSettings
            {
                DtdProcessing = System.Xml.DtdProcessing.Ignore,
                XmlResolver = null
            });
            var document = XDocument.Load(reader);
            Assert.Equal(xs + "schema", document.Root!.Name);
            foreach (var reference in document.Root.Elements().Where(element => element.Name == xs + "include" || element.Name == xs + "import" || element.Name == xs + "redefine"))
            {
                var location = (string?)reference.Attribute("schemaLocation");
                if (location is null || Uri.TryCreate(location, UriKind.Absolute, out _)) continue;
                var resolved = new Uri(new Uri("https://embedded.define/" + name), location).AbsolutePath.TrimStart('/');
                Assert.Contains(Uri.UnescapeDataString(resolved), resources);
            }
        }
    }

    [Fact]
    public void CodedDecodedValuesPreserveNullTextAndJavaReferenceIdentity()
    {
        var missing = new CodedDecodedValue(null, null);
        Assert.Null(missing.CodedValue); Assert.Null(missing.DecodedValue);
        var value = new CodedDecodedValue(" CODE ", " Decode ");
        Assert.Equal(" CODE ", value.CodedValue); Assert.Equal(" Decode ", value.DecodedValue);
        Assert.NotEqual(value, new CodedDecodedValue(" CODE ", " Decode "));
    }

    [Fact]
    public void MapsRuleIdsReplacementsSeverityAndLocatorWithoutLosingMetadata()
    {
        var source = new SourceDetails { Name = "DEFINE", Location = "define.xml" };
        var rule = Rule.NewBuilder().SetId("CUSTOM").SetCategory("Metadata").SetMessage("Invalid %value%")
            .SetDescription("Description").SetType(DiagnosticType.Notice).SetPublisherId("Publisher").SetImpact("High").Build();
        using var reader = new NoopDefineLineReader();
        var transformer = new MessageTransformer(source, RuleSet.FromMap(new Dictionary<string, Rule> { [rule.Id] = rule }), reader,
            new Dictionary<string, string> { ["DD0015"] = "CUSTOM" });
        Assert.True(transformer.IsRuleEnabled("DD0015"));
        transformer.Map("DD0015", new Dictionary<string, string?> { ["value"] = "'missing'" },
            new Dictionary<string, string?> { ["Variable Name"] = "AGE" }, new DiagnosticLocator("Variables", "Name", 12));
        var diagnostic = Assert.Single(transformer.GetDiagnostics());
        Assert.Equal("Invalid missing", diagnostic.Rule.Message);
        Assert.Equal("CUSTOM", diagnostic.Rule.Id);
        Assert.Equal(DiagnosticType.Notice, diagnostic.Rule.Type);
        Assert.Equal(DataInfo.Variable, diagnostic.Data?.Info);
        Assert.Equal("Metadata", diagnostic.Rule.Category);
        Assert.Equal("Publisher", diagnostic.Rule.PublisherId);
        Assert.Equal("High", diagnostic.Properties["Impact"]);
        Assert.Equal("High", RuleSet.FromMap(new Dictionary<string, Rule> { [rule.Id] = rule }).ToInstance(diagnostic).Metadata["Impact"]);
        Assert.Equal(12, diagnostic.Locator?.Id);
        Assert.Equal(Convert.ToHexString(SHA512.HashData(Encoding.UTF8.GetBytes("Invalid missing")))[..15], diagnostic.Rule.Context);
        transformer.Map("DISABLED", new Dictionary<string, string?>());
        Assert.Single(transformer.GetDiagnostics());
    }

    [Theory]
    [InlineData(DiagnosticType.Reject)]
    [InlineData(DiagnosticType.Error)]
    [InlineData(DiagnosticType.Warning)]
    [InlineData(DiagnosticType.Notice)]
    [InlineData(DiagnosticType.Info)]
    public void PreservesEverySupportedDiagnosticType(DiagnosticType type)
    {
        var rule = new Rule("RULE", null, "Message", null, type);
        var diagnostic = rule.ToDiagnostic(new SourceDetails { Name = "DEFINE", Location = "" }, rule.Message, new Dictionary<string, string?>());
        Assert.Equal(type, diagnostic.Rule.Type);
        var result = new ValidationResult([diagnostic], [], [], TimeSpan.Zero);
        Assert.Equal(type is not (DiagnosticType.Reject or DiagnosticType.Error), result.IsValid);
    }

    [Fact]
    public void DiagnosticImplementationPreservesSourceValuesContextAndFormatting()
    {
        var values = new Dictionary<string, string?> { ["Variable"] = "AGE" };
        var properties = new Dictionary<string, string?> { ["Impact"] = "High" };
        var diagnostic = new DiagnosticImpl("DD", "Metadata", "Message", "Description", DiagnosticType.Error,
            new SourceDetails { Name = "DEFINE", Location = "" }, new DataDetails(0, DataInfo.Variable), values, properties,
            new DiagnosticLocator("Variables", "Name", 7));
        Assert.Equal("DD: Message (Metadata/Error/Variable: AGE)", diagnostic.ToString());
        values["Variable"] = "SEX";
        Assert.Equal("SEX", diagnostic.GetVariable("Variable"));
        Assert.Contains("Variable", diagnostic.Variables);
        Assert.Equal("High", diagnostic.GetProperty("Impact"));
        var converted = diagnostic.ToDiagnostic();
        Assert.Equal(diagnostic.Context, converted.Rule.Context);
        Assert.Equal(diagnostic.Timestamp, converted.Timestamp);
        Assert.Equal(7, converted.Locator?.Id);
    }

    [Fact]
    public void SuppressesSchemaDuplicatesAndCountsOnlyReportedFailures()
    {
        var source = new SourceDetails { Name = "DEFINE", Location = "" };
        using var reader = new NoopDefineLineReader();
        var transformer = new MessageTransformer(source, RuleSet.FromMap(new Dictionary<string, Rule>
        {
            ["DD0007"] = new("DD0007", "Schema", "Missing child", null, DiagnosticType.Error)
        }), reader);
        transformer.Map("DD0007", "Missing child.", 4);
        transformer.Map("DD0007", new Dictionary<string, string?> { ["OID"] = "IT.AGE" });
        var diagnostic = Assert.Single(transformer.GetDiagnostics());
        Assert.Equal("4", diagnostic.Values["Line Number"]);
        var metrics = new WritableRuleMetricsImpl();
        metrics.RecordFailure(diagnostic);
        metrics.RecordFailure(diagnostic);
        Assert.Equal(2, metrics.GetFailureCount());
        Assert.Equal(0, metrics.GetDomainFailureCount("DM"));
        Assert.Equal(2, Assert.Single(metrics.ToMetrics()).Failed);
    }

    [Fact]
    public void MetricsKeepFirstContextMetadataAndExposeAllQueriesThroughInterface()
    {
        IWritableRuleMetrics metrics = new WritableRuleMetricsImpl();
        var source = new SourceDetails { Name = "DEFINE", Location = "" };
        metrics.RecordFailure(new Diagnostic(new RuleInstance("RULE", "DEFINE", "CONTEXT", "First", DiagnosticType.Warning), source, null, new Dictionary<string, string?>()));
        metrics.RecordFailure(new Diagnostic(new RuleInstance("RULE", "DEFINE", "CONTEXT", "Later", DiagnosticType.Error), source, null, new Dictionary<string, string?>()));
        Assert.Equal(2, metrics.GetFailureCount());
        Assert.Equal(2, metrics.GetDomainFailureCount("define", DiagnosticType.Warning));
        Assert.Equal(0, metrics.GetDomainFailureCount("DEFINE", DiagnosticType.Error));
        Assert.Equal("First", metrics.GetRuleMessage("DEFINE", "RULE", "CONTEXT"));
        Assert.Equal(DiagnosticType.Warning, metrics.GetRuleType("DEFINE", "RULE", "CONTEXT"));
        Assert.Equal(2, metrics.GetRuleExecutionCount("DEFINE", "RULE", "CONTEXT"));
        Assert.Equal(2, metrics.GetRuleInvocationCount("DEFINE", "RULE", "CONTEXT"));
        Assert.Equal(0, metrics.GetRuleFailureCount("DEFINE", "MISSING", "CONTEXT"));
        Assert.Equal(1, metrics.GetRuleElapsedCount("DEFINE", "MISSING", "CONTEXT"));
        Assert.Equal(SourceReference.Data, metrics.GetRuleReference("DEFINE", "RULE", "CONTEXT"));
        Assert.Contains("CONTEXT", metrics.GetDomainContexts("DEFINE")["RULE"]);
        Assert.Empty(metrics.GetDomainRules("DM"));
    }

    [Fact]
    public void ParsesOnlyFirstConfigWithCaseInsensitiveIdsAndReportsTemplates()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, """
                <ODM><Study><MetaDataVersion><val:ValidationRules xmlns:val="http://www.opencdisc.org/schema/validator">
                <val:Rule ID="DD0015" Category="Metadata" Message="Message" Description="Description" Type="Warning" PublisherID="P21" Impact="Low"/>
                </val:ValidationRules></MetaDataVersion></Study></ODM>
                """);
            var templates = new List<Rule>();
            Action<Rule> acceptTemplate = _ => throw new InvalidOperationException("Listener failure");
            acceptTemplate += templates.Add;
            var rules = RuleSet.ParseConfig(new ConfigOptions { ConfigurationFiles = [path, "not-used.xml"] }, acceptTemplate);
            Assert.True(rules.Has("dd0015"));
            Assert.Equal(DiagnosticType.Warning, rules.Get("dd0015")?.Type);
            Assert.Equal("Low", Assert.Single(templates).Impact);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void ConfiguredRuleIdsUseJavaEightCaseInsensitiveOrdering()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, """
                <ODM><Study><MetaDataVersion><val:ValidationRules xmlns:val="http://www.opencdisc.org/schema/validator">
                  <val:Rule ID="RULEI" Message="First"/>
                  <val:Rule ID="RULEı" Message="Replacement"/>
                  <val:Rule ID="KEYK" Message="Kelvin"/>
                  <val:Rule ID="RULES" Message="Long S"/>
                  <val:Rule ID="&#x10400;" Message="Upper"/>
                  <val:Rule ID="&#x10428;" Message="Lower"/>
                </val:ValidationRules></MetaDataVersion></Study></ODM>
                """);
            var templates = new List<Rule>();
            var rules = RuleSet.ParseConfig(new ConfigOptions { ConfigurationFiles = [path] }, templates.Add);
            Assert.Equal(6, templates.Count);
            Assert.Equal(5, rules.Rules.Count);
            Assert.Equal("Replacement", rules.Get("rulei")!.Message);
            Assert.Same(rules.Get("RULEI"), rules.Get("RULE\u0130"));
            Assert.Equal("Kelvin", rules.Get("KEY\u212A")!.Message);
            Assert.Equal("Long S", rules.Get("RULE\u017F")!.Message);
            Assert.Equal("Upper", rules.Get("\uD801\uDC00")!.Message);
            Assert.Equal("Lower", rules.Get("\uD801\uDC28")!.Message);
            Assert.Equal(new[] { "KEYK", "RULE\u0131", "RULES", "\uD801\uDC00", "\uD801\uDC28" }, rules.Rules.Select(rule => rule.Id));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void RejectsDtdInRuleConfigAndRequiresMetadataRuleSection()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "<!DOCTYPE ODM [<!ENTITY payload 'unexpected'>]><ODM>&payload;</ODM>");
            var exception = Assert.Throws<InvalidDataException>(() => RuleSet.ParseConfig(new ConfigOptions { ConfigurationFiles = [path] }));
            Assert.IsType<System.Xml.XmlException>(exception.InnerException);
            File.WriteAllText(path, "<ODM><Study><MetaDataVersion/></Study></ODM>");
            Assert.Throws<InvalidDataException>(() => RuleSet.ParseConfig(new ConfigOptions { ConfigurationFiles = [path] }));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void RuleInstancesUseConfiguredIdentitySeverityAndSourceDomain()
    {
        var configured = new Rule("RULE", "Configured", "Template", "Description", DiagnosticType.Info, "Publisher", "High");
        var rules = RuleSet.FromMap(new Dictionary<string, Rule>(StringComparer.OrdinalIgnoreCase) { [configured.Id] = configured });
        var diagnostic = new Diagnostic(new RuleInstance("rule", "WRONG", "Context", "Expanded", DiagnosticType.Error),
            new SourceDetails { Name = "DEFINE", Location = "" }, null, new Dictionary<string, string?>());
        var instance = rules.ToInstance(diagnostic);
        Assert.Equal("RULE", instance.Id);
        Assert.Equal("DEFINE", instance.Domain);
        Assert.Equal(DiagnosticType.Info, instance.Type);
        Assert.Equal("Expanded", instance.Message);
        Assert.Equal("Context", instance.Context);
        Assert.Equal("High", instance.Metadata["impact"]);
        Assert.Equal("High", instance.Metadata["\u0131mpact"]);
        Assert.Equal("High", instance.Metadata["\u0130MPACT"]);
        Assert.Throws<KeyNotFoundException>(() => rules.ToInstance(diagnostic with { Rule = diagnostic.Rule with { Id = "NOTFOUND" } }));
    }

    [Fact]
    public void FiltersOnlyNamespaceRelatedNoiseAndPreservesOtherMessages()
    {
        var source = new SourceDetails { Name = "DEFINE", Location = "" };
        using var reader = new NoopDefineLineReader();
        var rules = RuleSet.FromMap(new Dictionary<string, Rule>
        {
            ["DD0002"] = new("DD0002", null, "invalid '%namespace%' namespace", null, DiagnosticType.Error),
            ["DD0004"] = new("DD0004", null, "Attribute invalid", null, DiagnosticType.Error),
            ["OTHER"] = new("OTHER", null, "Problem with '%element%'", null, DiagnosticType.Warning)
        });
        var transformer = new MessageTransformer(source, rules, reader);
        transformer.Map("DD0002", new Dictionary<string, string?> { ["namespace"] = "def" }, new Dictionary<string, string?>());
        transformer.Map("OTHER", new Dictionary<string, string?> { ["element"] = "def:BadElement" }, new Dictionary<string, string?>());
        transformer.Map("OTHER", new Dictionary<string, string?> { ["element"] = "GoodElement" }, new Dictionary<string, string?>());
        transformer.Map("DD0004", new Dictionary<string, string?> { ["XML"] = "<ODM>" });
        var diagnostics = transformer.GetDiagnostics();
        Assert.Equal(2, diagnostics.Count);
        Assert.Contains(diagnostics, diagnostic => diagnostic.Rule.Id == "DD0002");
        Assert.Contains(diagnostics, diagnostic => diagnostic.Rule.Message == "Problem with 'GoodElement'");
    }

    [Theory]
    [InlineData("def\u2003", false)]
    [InlineData("def\u00A0", false)]
    [InlineData("def\u0085", false)]
    [InlineData("prefix:def\u2003", false)]
    [InlineData("  def  ", true)]
    [InlineData("def\n", true)]
    [InlineData("def\u001C", true)]
    [InlineData("prefix:def ", true)]
    public void NamespaceFiltersUseJavaStringTrim(string namespaceValue, bool suppressed)
    {
        var source = new SourceDetails { Name = "DEFINE", Location = "" };
        using var reader = new NoopDefineLineReader();
        var rules = RuleSet.FromMap(new Dictionary<string, Rule>
        {
            ["DD0002"] = new("DD0002", null, "invalid '%namespace%' namespace", null, DiagnosticType.Error),
            ["OTHER"] = new("OTHER", null, "Problem with '%element%'", null, DiagnosticType.Warning)
        });
        var transformer = new MessageTransformer(source, rules, reader);
        transformer.Map("DD0002", new Dictionary<string, string?> { ["namespace"] = namespaceValue }, new Dictionary<string, string?>());
        transformer.Map("OTHER", new Dictionary<string, string?> { ["element"] = "def:Noise" }, new Dictionary<string, string?>());
        Assert.Equal(suppressed, transformer.GetDiagnostics().All(diagnostic => diagnostic.Rule.Id != "OTHER"));
    }

    [Fact]
    public void SchemaReplacementsKeepJavaNonBlankCaptures()
    {
        var source = new SourceDetails { Name = "DEFINE", Location = "" };
        using var reader = new NoopDefineLineReader();
        var transformer = new MessageTransformer(source, RuleSet.FromMap(new Dictionary<string, Rule>
        {
            ["DD0003"] = new("DD0003", null, "bad %attribute%", null, DiagnosticType.Error)
        }), reader);
        transformer.Map("DD0003", "The value 'x' of attribute '\u00A0' on element 'ODM' is not valid.", 1);
        Assert.Equal("bad \u00A0", Assert.Single(transformer.GetDiagnostics()).Rule.Message);
    }

    [Fact]
    public void ReadsBomLinesOutOfOrderAndReturnsNullBeyondEof()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "  first  \n second \n third", new UTF8Encoding(true));
            using var reader = new DefaultDefineLineReader(path);
            Assert.Equal("third", reader.GetLine(3));
            Assert.Equal("first", reader.GetLine(1));
            Assert.Equal("first", reader.GetLine(1));
            Assert.Null(reader.GetLine(10));
            File.WriteAllBytes(path, [0xD6, 0xD0, (byte)'\n', 0xE4, 0xB8, 0xAD, (byte)'\n', (byte)' ', 0xD6, 0xD0, (byte)' ']);
            using var encoded = new DefaultDefineLineReader(path);
            Assert.Equal("中", encoded.GetLine(1));
            Assert.Equal("涓\uFFFD", encoded.GetLine(2));
            Assert.Equal("中", encoded.GetLine(3));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task NativeEntryReportsDiagnosticsMetricsAndIsolatesListenerFailures()
    {
        var define = Path.GetTempFileName();
        var config = Path.GetTempFileName();
        try
        {
            File.WriteAllText(define, """
                <ODM xmlns="http://www.cdisc.org/ns/odm/v1.3" xmlns:def="http://www.cdisc.org/ns/def/v2.0"
                     ODMVersion="1.3.2" FileType="Snapshot" FileOID="FILE" CreationDateTime="2026-01-01T00:00:00">
                  <Study OID="STUDY"><GlobalVariables><StudyName>Study</StudyName><StudyDescription>Description</StudyDescription><ProtocolName>Protocol</ProtocolName></GlobalVariables>
                    <MetaDataVersion OID="MDV" Name="Metadata" def:DefineVersion="2.0.0" def:StandardName="UNSUPPORTED" def:StandardVersion="3.4">
                      <ItemGroupDef OID="IG.DM" Name="DM" Repeating="No" IsReferenceData="No" Purpose="Tabulation" def:Structure="One record per subject">
                        <ItemRef ItemOID="IT.AGE" OrderNumber="1" Mandatory="No"/>
                      </ItemGroupDef>
                      <ItemDef OID="IT.AGE" Name="AGE" DataType="integer" Length="3"/>
                    </MetaDataVersion>
                  </Study>
                </ODM>
                """);
            File.WriteAllText(config, """
                <ODM><Study><MetaDataVersion><val:ValidationRules xmlns:val="http://www.opencdisc.org/schema/validator">
                  <val:Rule ID="DD0021" Message="Invalid standard %value%" Type="Error"/>
                </val:ValidationRules></MetaDataVersion></Study></ODM>
                """);
            using var validation = new DefineValidator().Prepare(new SourceOptions { Source = define, Name = "DEFINE" }, new ConfigOptions { ConfigurationFiles = [config] });
            var reported = new List<Diagnostic>();
            var metrics = new List<RuleMetrics>();
            validation.DiagnosticReported += _ => throw new InvalidOperationException("Listener failure must not stop validation.");
            validation.DiagnosticReported += reported.Add;
            validation.RuleCompleted += metrics.Add;
            var result = await validation.RunAsync();
            Assert.True(result.CompletedSuccessfully, result.Cause?.ToString());
            Assert.False(result.IsValid);
            Assert.NotEmpty(result.Diagnostics);
            Assert.All(result.Diagnostics, diagnostic => Assert.Equal("DD0021", diagnostic.Rule.Id));
            Assert.Equal(result.Diagnostics.Count, reported.Count);
            Assert.Equal(result.Diagnostics.Count, metrics.Sum(metric => metric.Failed));
        }
        finally { File.Delete(define); File.Delete(config); }
    }

    private static (XPathRules Rules, MessageTransformer Transformer) XPathChecks(string content, string[] ids, DefineMetadata? metadata = null, string? standardName = null)
    {
        metadata ??= DefineMetadata.V2;
        var document = XDocument.Parse($"""
            <ODM xmlns="{metadata.Namespaces.OdmUri}" xmlns:def="{metadata.Namespaces.DefUri}" xmlns:arm="http://www.cdisc.org/ns/arm/v1.0" xmlns:xlink="http://www.w3.org/1999/xlink">
              <Study OID="STUDY"><MetaDataVersion OID="MDV" def:DefineVersion="{metadata.AsVersion()}">{content}</MetaDataVersion></Study>
            </ODM>
            """);
        var xpath = XPathEvaluator.NewInstance(document, metadata);
        var standard = standardName is null ? null : DefaultStandard.NewInstance(XDocument.Parse("<ODM/>"), standardName, "1.0");
        var lookup = DefaultStandardLookup.NewInstance(metadata, new ConfigOptions(), standard, null, xpath);
        var transformer = new MessageTransformer(new SourceDetails { Name = "DEFINE", Location = "" },
            RuleSet.FromMap(ids.ToDictionary(id => id, id => new Rule(id, null, id + " %attribute% %element% %value level% %codelist%", null, DiagnosticType.Error))), new NoopDefineLineReader());
        return (new XPathRules(Path.Combine(Path.GetTempPath(), "define.xml"), lookup, xpath, transformer), transformer);
    }

    [Fact]
    public void MetadataRulesUseVersionedResourcesAndDoNotDescendIntoDisallowedElements()
    {
        var (rules, transformer) = XPathChecks("""
            <ItemDef OID="IT.A" Name="A" DataType="text" Unexpected="value" DD0024flag="ignored" Comment="ODM-only">
              <MeasurementUnitRef MeasurementUnitOID="MU"><Unknown/></MeasurementUnitRef>
              <Unknown><Unknown/></Unknown>
            </ItemDef>
            """, ["DD0004", "DD0010", "DD0011", "DD0007", "DD0086"]);
        rules.AttributeNotAllowed();
        var diagnostics = transformer.GetDiagnostics();
        Assert.Single(diagnostics, diagnostic => diagnostic.Rule.Id == "DD0004");
        Assert.Single(diagnostics, diagnostic => diagnostic.Rule.Id == "DD0010");
        Assert.Single(diagnostics, diagnostic => diagnostic.Rule.Id == "DD0011");
        Assert.Single(diagnostics, diagnostic => diagnostic.Rule.Id == "DD0007");
        Assert.Equal("IT.A", diagnostics.Single(diagnostic => diagnostic.Rule.Id == "DD0004").Values["Element Identifier"]);
        var (longRules, longTransformer) = XPathChecks($"<ItemDef OID='IT.A' Name='{new string('a', 1001)}' DataType='text'/>", ["DD0086"]);
        longRules.AttributeNotAllowed();
        Assert.Equal("Name", Assert.Single(longTransformer.GetDiagnostics()).Values["Attribute"]);
    }

    [Fact]
    public void DuplicateAndCodelistRulesIncludeBlankValuesAndKeepMetadataVersionScopes()
    {
        var (rules, transformer) = XPathChecks("""
            <ItemGroupDef OID="IG.A"><ItemRef ItemOID="IT.A"/><ItemRef ItemOID="IT.A"/></ItemGroupDef>
            <ItemGroupDef OID="IG.A"/><ItemDef OID="IT.A"/><ItemDef OID="IT.A"/>
            <CodeList OID="CL.A" Name="List" DataType="text" SASFormatName="FORMAT">
              <EnumeratedItem CodedValue="A" Rank="1"/><CodeListItem CodedValue="A"><Decode><TranslatedText> </TranslatedText></Decode></CodeListItem>
            </CodeList><CodeList OID="CL.A"/>
            <def:ValueListDef OID="VL.A"/><def:ValueListDef OID="VL.A"/><def:ValueListDef OID=" "/>
            <def:CommentDef/><def:CommentDef/>
            """, ["OD0030", "OD0031", "OD0032", "OD0041", "OD0078", "OD0079", "DD0051", "DD0076", "DD0006", "DD0081", "DD0003", "DD0083"]);
        rules.DefineRuleOD0030(); rules.DefineRuleOD0031(); rules.DefineRuleOD0032(); rules.DuplicateSasDatasetNames();
        rules.DefineRuleDD0076(); rules.DefineRuleDD0081(); rules.DefineRuleDD0083();
        var diagnostics = transformer.GetDiagnostics();
        foreach (var id in new[] { "OD0030", "OD0031", "OD0032", "OD0041", "OD0078", "OD0079", "DD0051", "DD0076", "DD0006", "DD0081", "DD0003", "DD0083" }) Assert.Single(diagnostics, diagnostic => diagnostic.Rule.Id == id);
        Assert.Equal("A", diagnostics.Single(diagnostic => diagnostic.Rule.Id == "OD0079").Values["CodeList"]);
        Assert.Null(diagnostics.Single(diagnostic => diagnostic.Rule.Id == "DD0083").Values["Comment"]);
    }

    [Fact]
    public void DatasetAndLanguageChecksRespectDefine1AndCaseSensitiveLanguages()
    {
        var (rules, transformer) = XPathChecks("""
            <ItemGroupDef Name="DM" SASDatasetName="DM"><def:leaf xlink:href="dm.xpt"/></ItemGroupDef>
            <ItemGroupDef Name="AE" SASDatasetName="AE"><def:leaf xlink:href="wrong.xpt"/></ItemGroupDef>
            <ItemGroupDef Name="VS"/>
            <ItemDef OID="IT.A"><Description><TranslatedText xml:lang="en-US">A</TranslatedText><TranslatedText xml:lang="en">B</TranslatedText></Description></ItemDef>
            """, ["DD0047", "DD0052", "DD0070", "OD0021"]);
        rules.MissingSasDatasetName(); rules.SasDatasetArchiveLocation(); rules.MissingSasFieldName(); rules.ValidateTranslatedTextLang();
        var diagnostics = transformer.GetDiagnostics();
        foreach (var id in new[] { "DD0047", "DD0052", "DD0070", "OD0021" }) Assert.Single(diagnostics, diagnostic => diagnostic.Rule.Id == id);
        Assert.Equal("IT.A", diagnostics.Single(diagnostic => diagnostic.Rule.Id == "OD0021").Values["OID"]);
        var (v1Rules, v1Transformer) = XPathChecks("<ItemGroupDef Name='DM'/><ItemDef OID='IT.A'/>", ["DD0047", "DD0070"], DefineMetadata.V1);
        v1Rules.MissingSasDatasetName(); v1Rules.MissingSasFieldName();
        Assert.Empty(v1Transformer.GetDiagnostics());
    }

    [Fact]
    public void ArmChecksValidateBdsParameterBindingsAndRepeatedAnalysisVariables()
    {
        var (rules, transformer) = XPathChecks("""
            <ItemGroupDef OID="IG.AD" def:Class="BASIC DATA STRUCTURE"><ItemRef ItemOID="IT.PARAM"/></ItemGroupDef>
            <ItemDef OID="IT.PARAM" Name="PARAMCD"/>
            <arm:AnalysisResultDisplays><arm:ResultDisplay OID="RD" Name="Display">
              <arm:AnalysisResult OID="AR.MISSING"><arm:AnalysisDatasets><arm:AnalysisDataset ItemGroupOID="IG.AD"/></arm:AnalysisDatasets></arm:AnalysisResult>
              <arm:AnalysisResult OID="AR.OK" ParameterOID="IT.PARAM"><arm:AnalysisDatasets><arm:AnalysisDataset ItemGroupOID="IG.AD"><arm:AnalysisVariable ItemOID="IT.PARAM"/></arm:AnalysisDataset></arm:AnalysisDatasets></arm:AnalysisResult>
              <arm:AnalysisResult OID="AR.BAD" ParameterOID="IT.UNKNOWN"><arm:AnalysisDatasets>
                <arm:AnalysisDataset ItemGroupOID="IG.AD"><arm:AnalysisVariable ItemOID="IT.UNKNOWN"/><arm:AnalysisVariable ItemOID="IT.UNKNOWN"/></arm:AnalysisDataset>
                <arm:AnalysisDataset ItemGroupOID="IG.UNKNOWN"/>
              </arm:AnalysisDatasets><arm:ProgrammingCode><arm:Code>code</arm:Code></arm:ProgrammingCode></arm:AnalysisResult>
            </arm:ResultDisplay><arm:ResultDisplay OID="RD" Name="Display"><arm:AnalysisResult OID="AR.BAD"/></arm:ResultDisplay></arm:AnalysisResultDisplays>
            """, ["DD0087", "DD0088", "DD0089", "DD0090", "DD0091", "DD0092", "DD0093", "DD0094", "DD0095", "DD0096", "DD0097", "DD0098"], standardName: "ADaM-IG");
        rules.ExecuteDD0087(); rules.ExecuteDD0088(); rules.ExecuteDD0089(); rules.ExecuteDD0090(); rules.ExecuteDD0091();
        rules.ExecuteDD0092(); rules.ExecuteDD0093(); rules.ExecuteDD0094(); rules.ExecuteDD0095(); rules.ExecuteDD0096(); rules.ExecuteDD0097(); rules.ExecuteDD0098();
        var diagnostics = transformer.GetDiagnostics();
        Assert.DoesNotContain(diagnostics, diagnostic => diagnostic.Rule.Id == "DD0087");
        foreach (var id in new[] { "DD0088", "DD0089", "DD0091", "DD0092", "DD0093", "DD0094", "DD0095", "DD0098" }) Assert.Single(diagnostics, diagnostic => diagnostic.Rule.Id == id);
        Assert.Equal(2, diagnostics.Count(diagnostic => diagnostic.Rule.Id == "DD0090"));
        Assert.Equal(2, diagnostics.Count(diagnostic => diagnostic.Rule.Id == "DD0096"));
        Assert.Equal(2, diagnostics.Count(diagnostic => diagnostic.Rule.Id == "DD0097"));
        Assert.Equal("AR.BAD", diagnostics.Single(diagnostic => diagnostic.Rule.Id == "DD0093").Values["arm:AnalysisResult OID"]);
    }

    [Fact]
    public void ExternalFilesAndNoDataChecksUseDefineDirectoryWithoutNetworkAccess()
    {
        var path = Path.GetTempFileName();
        try
        {
            var (rules, transformer) = XPathChecks($"""
                <def:leaf ID="LF.EXISTS" xlink:href="{Path.GetFileName(path)}"><def:title>Present</def:title></def:leaf>
                <def:leaf ID="LF.MISSING" xlink:href="{Guid.NewGuid()}.pdf"><def:title> </def:title></def:leaf>
                <ItemGroupDef def:HasNoData="Yes"><def:leaf xlink:href="{Guid.NewGuid()}.xpt"><def:title> </def:title></def:leaf></ItemGroupDef>
                """, ["DD0084", "DD0006"], DefineMetadata.V2_1);
            rules.DefineRuleDD0084();
            var diagnostics = transformer.GetDiagnostics();
            Assert.Single(diagnostics, diagnostic => diagnostic.Rule.Id == "DD0084");
            Assert.Equal("LF.MISSING", Assert.Single(diagnostics, diagnostic => diagnostic.Rule.Id == "DD0006").Values["LeafID"]);
            Assert.Equal(path, rules.GetDefineResource(Path.GetFileName(path)));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void ExternalResourcePathsFollowJavaFileParentResolution()
    {
        var directory = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "define-java-file-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            File.WriteAllText(Path.Combine(directory, "abs.pdf"), "pdf");
            File.WriteAllText(Path.Combine(directory, "present.xsl"), "xsl");
            Directory.CreateDirectory(Path.Combine(directory, "leafdir"));
            var define = Path.Combine(directory, "define.xml");
            var document = XDocument.Parse($"""
                <?xml-stylesheet type="text/xsl" href="/present.xsl"?>
                <ODM xmlns="{DefineMetadata.V2_1.Namespaces.OdmUri}" xmlns:def="{DefineMetadata.V2_1.Namespaces.DefUri}" xmlns:xlink="http://www.w3.org/1999/xlink">
                  <Study OID="STUDY"><MetaDataVersion OID="MDV" def:DefineVersion="2.1.0">
                    <def:leaf ID="LF.ROOTED" xlink:href="/abs.pdf"><def:title>Present</def:title></def:leaf>
                    <def:leaf ID="LF.DIR" xlink:href="leafdir"><def:title>Directory</def:title></def:leaf>
                    <def:leaf ID="LF.MISSING" xlink:href="missing.pdf"><def:title> </def:title></def:leaf>
                    <def:leaf ID="LF.NBSP" xlink:href="x"><def:title>x</def:title></def:leaf>
                  </MetaDataVersion></Study>
                </ODM>
                """);
            var nbsp = document.Descendants().Single(element => (string?)element.Attribute("ID") == "LF.NBSP");
            nbsp.Attribute(XName.Get("href", "http://www.w3.org/1999/xlink"))!.Value = "\u00A0";
            nbsp.Elements().Single().Value = "\u00A0";
            var xpath = XPathEvaluator.NewInstance(document, DefineMetadata.V2_1);
            var lookup = DefaultStandardLookup.NewInstance(DefineMetadata.V2_1, new ConfigOptions(), null, null, xpath);
            var transformer = new MessageTransformer(new SourceDetails { Name = "DEFINE", Location = "" }, RuleSet.FromMap(new[] { "DD0084", "DD0085", "DD0006" }.ToDictionary(id => id, id => new Rule(id, null, id, null, DiagnosticType.Error))), new NoopDefineLineReader());
            var rules = new XPathRules(define, lookup, xpath, transformer);
            rules.DefineRuleDD0084();
            rules.DefineRuleDD0085();
            var diagnostics = transformer.GetDiagnostics();
            Assert.Equal(["leafdir", "missing.pdf", "\u00A0"], diagnostics.Where(diagnostic => diagnostic.Rule.Id == "DD0084").Select(diagnostic => diagnostic.Values["File"]));
            Assert.Equal("LF.MISSING", Assert.Single(diagnostics, diagnostic => diagnostic.Rule.Id == "DD0006").Values["LeafID"]);
            Assert.DoesNotContain(diagnostics, diagnostic => diagnostic.Rule.Id == "DD0085");
            Assert.Equal(Path.Combine(directory, "abs.pdf"), rules.GetDefineResource("/abs.pdf"));
            Assert.Equal(Path.Combine(directory, "abs.pdf"), rules.GetDefineResource("\\abs.pdf"));
            Assert.Equal(directory + "\\C:\\abs.pdf", rules.GetDefineResource("C:\\abs.pdf"));
            Assert.Equal(Path.Combine(directory, "sub", "file.pdf"), rules.GetDefineResource("sub/file.pdf"));
            Assert.Equal(Path.Combine(directory, "server", "share", "file.pdf"), rules.GetDefineResource("\\\\server\\share\\file.pdf"));
            var relative = new XPathRules("define.xml", lookup, xpath, transformer);
            Assert.Equal("file.pdf", relative.GetDefineResource("file.pdf"));
            Assert.Equal("\\abs.pdf", relative.GetDefineResource("\\abs.pdf"));
            Assert.Equal("sub\\file.pdf", relative.GetDefineResource("sub/file.pdf"));
        }
        finally { Directory.Delete(directory, true); }
    }

    [Theory]
    [InlineData("IG", true)]
    [InlineData("IG ", true)]
    [InlineData("STD.IG", true)]
    [InlineData("IG\u2003", false)]
    [InlineData("\u00A0IG", false)]
    [InlineData("STD.IG\u2003", false)]
    public void StandardOidLookupUsesJavaTrimToNull(string standardOid, bool missingDomain)
    {
        var document = XDocument.Parse($"""
            <ODM xmlns="{DefineMetadata.V2_1.Namespaces.OdmUri}" xmlns:def="{DefineMetadata.V2_1.Namespaces.DefUri}">
              <Study OID="STUDY"><MetaDataVersion OID="MDV" def:DefineVersion="2.1.0">
                <ItemGroupDef OID="IG.DM" Name="DM" def:StandardOID="IG"/>
              </MetaDataVersion></Study>
            </ODM>
            """);
        document.Descendants().Single(element => element.Name.LocalName == "ItemGroupDef").Attributes().Single(attribute => attribute.Name.LocalName == "StandardOID").Value = standardOid;
        var xpath = XPathEvaluator.NewInstance(document, DefineMetadata.V2_1);
        var standard = DefaultStandard.NewInstance(XDocument.Parse("<ODM/>"), "SDTMIG", "3.4");
        var transformer = new MessageTransformer(new SourceDetails { Name = "DEFINE", Location = "" }, RuleSet.FromMap(new Dictionary<string, Rule> { ["DD0045"] = new("DD0045", null, "DD0045", null, DiagnosticType.Error) }), new NoopDefineLineReader());
        var rules = new XPathRules("define.xml", new FixedStandardLookup(DefineMetadata.V2_1, standard, "IG"), xpath, transformer);
        rules.MissingDomain();
        Assert.Equal(missingDomain ? 1 : 0, transformer.GetDiagnostics().Count);
    }

    private sealed class FixedStandardLookup(DefineMetadata metadata, IStandard standard, string oid) : IStandardLookup
    {
        public DefineMetadata DefineMetadata => metadata;
        public IStandard? DefaultStandard => null;
        public ITerminology? DefaultTerminology => null;
        public ITerminology? DefineTerminology => null;
        public bool HasStandard(string value) => value == oid;
        public IStandard? GetStandard(string? value) => value == oid ? standard : null;
        public IReadOnlyCollection<IStandard> GetStandards() => [standard];
        public bool HasTerminology(string value) => false;
        public ITerminology? GetTerminology(string? value) => null;
        public IReadOnlyCollection<ITerminology> GetTerminologies() => [];
    }

    [Theory]
    [InlineData("DD0020", "1.0.0", false)]
    [InlineData("DD0020A", "1.0.0", true)]
    [InlineData("DD0020A", "2.0.0", false)]
    [InlineData("DD0020B", "2.1.4", false)]
    [InlineData("DD0020B", "2.7.0", true)]
    [InlineData("DD0020", "invalid", true)]
    public void DefineVersionRulesHonorConfiguredVersionPolicy(string id, string version, bool fatal)
    {
        var document = XDocument.Parse($"<ODM xmlns='{DefineMetadata.V2.Namespaces.OdmUri}' xmlns:def='{DefineMetadata.V2.Namespaces.DefUri}'><Study><MetaDataVersion def:DefineVersion='{version}'/></Study></ODM>");
        var xpath = XPathEvaluator.NewInstance(document, DefineMetadata.V2);
        var lookup = DefaultStandardLookup.NewInstance(DefineMetadata.V2, new ConfigOptions(), null, null, xpath);
        var transformer = new MessageTransformer(new SourceDetails { Name = "DEFINE", Location = "" }, RuleSet.FromMap(new Dictionary<string, Rule> { [id] = new(id, null, id, null, DiagnosticType.Error) }), new NoopDefineLineReader());
        var rules = new XPathRules("define.xml", lookup, xpath, transformer);
        rules.CheckValidDefineVersion();
        Assert.Equal(fatal, rules.HasFatalError);
        Assert.Equal(fatal ? 1 : 0, transformer.GetDiagnostics().Count);
    }

    [Theory]
    [InlineData("2.0.0\n", false, null)]
    [InlineData("2.0.0\u2003", true, "2.0.0\u2003")]
    [InlineData("\u00A0", true, "\u00A0")]
    [InlineData(" ", false, null)]
    public void DefineVersionCleaningMatchesJavaStringTrim(string version, bool fatal, string? reported)
    {
        var document = XDocument.Parse($"<ODM xmlns='{DefineMetadata.V2.Namespaces.OdmUri}' xmlns:def='{DefineMetadata.V2.Namespaces.DefUri}'><Study><MetaDataVersion OID='MDV' def:DefineVersion='2.0.0'/></Study></ODM>");
        document.Descendants().Single(element => element.Name.LocalName == "MetaDataVersion").Attribute(XName.Get("DefineVersion", DefineMetadata.V2.Namespaces.DefUri))!.Value = version;
        var xpath = XPathEvaluator.NewInstance(document, DefineMetadata.V2);
        var lookup = DefaultStandardLookup.NewInstance(DefineMetadata.V2, new ConfigOptions(), null, null, xpath);
        var transformer = new MessageTransformer(new SourceDetails { Name = "DEFINE", Location = "" }, RuleSet.FromMap(new Dictionary<string, Rule> { ["DD0020B"] = new("DD0020B", null, "DD0020B", null, DiagnosticType.Error) }), new NoopDefineLineReader());
        var rules = new XPathRules("define.xml", lookup, xpath, transformer);
        rules.CheckValidDefineVersion();
        Assert.Equal(fatal, rules.HasFatalError);
        if (reported is not null) Assert.Equal(reported, Assert.Single(transformer.GetDiagnostics()).Values["DefineVersion"]);
    }

    [Theory]
    [InlineData("\u00A0", "\u00A0", "\u00A0", "")]
    [InlineData("\u2007", "\u202F", "Name", "")]
    [InlineData(null, "\u00A0", "\u00A0", "")]
    [InlineData(" ", null, null, "StudyName,StudyDescription,ProtocolName")]
    [InlineData("\u00A0", null, " ", "StudyDescription,ProtocolName")]
    public void RequiredGlobalTextUsesJavaBlank(string? studyName, string? studyDescription, string? protocolName, string expected)
    {
        var metadata = DefineMetadata.V2;
        var document = XDocument.Parse($"""
            <ODM xmlns="{metadata.Namespaces.OdmUri}" xmlns:def="{metadata.Namespaces.DefUri}">
              <Study OID="STUDY">
                <GlobalVariables>
                  <StudyName>Name</StudyName>
                  <StudyDescription>Description</StudyDescription>
                  <ProtocolName>Protocol</ProtocolName>
                </GlobalVariables>
                <MetaDataVersion OID="MDV" def:DefineVersion="2.0.0">
                  <ItemGroupDef OID="IG.DM"><ItemRef ItemOID="IT.AGE"/></ItemGroupDef>
                  <ItemDef OID="IT.AGE"/>
                </MetaDataVersion>
              </Study>
            </ODM>
            """);
        SetOrRemove(document, "StudyName", studyName);
        SetOrRemove(document, "StudyDescription", studyDescription);
        SetOrRemove(document, "ProtocolName", protocolName);
        var xpath = XPathEvaluator.NewInstance(document, metadata);
        var lookup = DefaultStandardLookup.NewInstance(metadata, new ConfigOptions(), null, null, xpath);
        var transformer = new MessageTransformer(new SourceDetails { Name = "DEFINE", Location = "" }, RuleSet.FromMap(new Dictionary<string, Rule> { ["DD0006"] = new("DD0006", null, "DD0006 %element%", null, DiagnosticType.Error) }), new NoopDefineLineReader());
        new XPathRules("define.xml", lookup, xpath, transformer).RequiredElements();
        var reported = transformer.GetDiagnostics().Select(diagnostic => diagnostic.Rule.Message["DD0006 ".Length..]).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(expected.Length == 0 ? [] : expected.Split(',').Order(StringComparer.Ordinal).ToArray(), reported);
    }

    [Theory]
    [InlineData("\u00A0", "DD0021")]
    [InlineData("\u2007", "DD0021")]
    [InlineData(" ", "DD0003")]
    public void StandardNameBlankUsesJavaIsBlank(string name, string id)
    {
        var document = XDocument.Parse($"<ODM xmlns='{DefineMetadata.V2.Namespaces.OdmUri}' xmlns:def='{DefineMetadata.V2.Namespaces.DefUri}'><Study><MetaDataVersion OID='MDV' def:StandardName='X' def:DefineVersion='2.0.0'/></Study></ODM>");
        document.Descendants().Single(element => element.Name.LocalName == "MetaDataVersion").Attribute(XName.Get("StandardName", DefineMetadata.V2.Namespaces.DefUri))!.Value = name;
        var xpath = XPathEvaluator.NewInstance(document, DefineMetadata.V2);
        var lookup = DefaultStandardLookup.NewInstance(DefineMetadata.V2, new ConfigOptions(), null, null, xpath);
        var transformer = new MessageTransformer(new SourceDetails { Name = "DEFINE", Location = "" }, RuleSet.FromMap(new Dictionary<string, Rule>
        {
            ["DD0003"] = new("DD0003", null, "DD0003", null, DiagnosticType.Error),
            ["DD0021"] = new("DD0021", null, "DD0021", null, DiagnosticType.Error)
        }), new NoopDefineLineReader());
        new XPathRules("define.xml", lookup, xpath, transformer).DefineRuleDD0021();
        Assert.Equal(id, Assert.Single(transformer.GetDiagnostics()).Rule.Id);
    }

    [Theory]
    [InlineData("\u00A0", false)]
    [InlineData("\u2007", false)]
    [InlineData(" ", true)]
    public void OdmVersionBlankUsesJavaIsBlank(string version, bool missing)
    {
        var metadata = DefineMetadata.V2;
        var document = XDocument.Parse($"<ODM xmlns='{metadata.Namespaces.OdmUri}' xmlns:def='{metadata.Namespaces.DefUri}' ODMVersion='1.3.2'><Study><MetaDataVersion/></Study></ODM>");
        document.Root!.Attribute("ODMVersion")!.Value = version;
        var xpath = XPathEvaluator.NewInstance(document, metadata);
        var lookup = DefaultStandardLookup.NewInstance(metadata, new ConfigOptions(), null, null, xpath);
        var transformer = new MessageTransformer(new SourceDetails { Name = "DEFINE", Location = "" }, RuleSet.FromMap(new Dictionary<string, Rule> { ["DD0003"] = new("DD0003", null, "DD0003", null, DiagnosticType.Error) }), new NoopDefineLineReader());
        new XPathRules("define.xml", lookup, xpath, transformer).CheckNamespaces();
        Assert.Equal(missing ? 1 : 0, transformer.GetDiagnostics().Count);
    }

    [Theory]
    [InlineData("\u00A0", false)]
    [InlineData("\u202F", false)]
    [InlineData(" ", true)]
    public void SasFieldNameBlankUsesJavaIsBlank(string field, bool missing)
    {
        var (rules, transformer) = XPathChecks($"<ItemDef OID='IT.A' SASFieldName='{field}'/>", ["DD0070"]);
        rules.MissingSasFieldName();
        Assert.Equal(missing ? 1 : 0, transformer.GetDiagnostics().Count);
    }

    [Fact]
    public void ConfiguredStandardKeysUseJavaBlank()
    {
        var directory = Directory.CreateTempSubdirectory();
        var standardFile = Path.Combine(directory.FullName, "standard.xml");
        var terminologyFile = Path.Combine(directory.FullName, "terminology.xml");
        var relativeTerminology = Path.Combine(Environment.CurrentDirectory, "\u00A0");
        var createdRelative = false;
        try
        {
            File.WriteAllText(standardFile, "<ODM/>");
            File.WriteAllText(terminologyFile, "<ODM/>");
            var metadata = DefineMetadata.V2_1;
            var document = XDocument.Parse($"""
                <ODM xmlns="{metadata.Namespaces.OdmUri}" xmlns:def="{metadata.Namespaces.DefUri}">
                  <Study><MetaDataVersion>
                    <def:Standards>
                      <def:Standard OID="keep" Type="IG" Name="SDTMIG" Version="3.4"/>
                      <def:Standard OID="keep" Type="IG" Name="SPACE" Version="1"/>
                      <def:Standard OID="keep" Type="IG" Name="PREFIX" Version="1"/>
                      <def:Standard OID="keep" Type="IG" Name="NBSP" Version="1"/>
                      <def:Standard OID="keep" Type="CT" Name="CT" Version="1"/>
                    </def:Standards>
                  </MetaDataVersion></Study>
                </ODM>
                """);
            var standards = document.Descendants().Where(element => element.Name.LocalName == "Standard").ToArray();
            standards[0].SetAttributeValue("OID", "\u00A0");
            standards[1].SetAttributeValue("OID", " ");
            standards[2].SetAttributeValue("OID", "STD.");
            standards[3].SetAttributeValue("OID", "STD.\u202F");
            standards[4].SetAttributeValue("OID", "\u2007");
            var config = new ConfigOptions();
            config.SetProperty("standard=\u00A0", standardFile);
            config.SetProperty("standard= ", standardFile);
            config.SetProperty("standard=STD.", standardFile);
            config.SetProperty("standard=STD.\u202F", standardFile);
            config.SetProperty("terminology=\u2007", terminologyFile);
            var lookup = DefaultStandardLookup.NewInstance(metadata, config, XPathEvaluator.NewInstance(document, metadata));
            Assert.Equal("SDTMIG", lookup.GetStandard("\u00A0")?.StandardName);
            Assert.Equal("NBSP", lookup.GetStandard("\u202F")?.StandardName);
            Assert.False(lookup.HasStandard(" "));
            Assert.False(lookup.HasStandard(""));
            Assert.NotNull(lookup.GetTerminology("\u2007"));

            if (!File.Exists(relativeTerminology))
            {
                File.WriteAllText(relativeTerminology, "<ODM/>");
                createdRelative = true;
            }
            var terminologyConfig = new ConfigOptions();
            terminologyConfig.SetProperty("DefineXMLTerminology", "\u00A0");
            Assert.NotNull(DefaultStandardLookup.NewInstance(DefineMetadata.V2, terminologyConfig, XPathEvaluator.NewInstance(XDocument.Parse("<ODM/>"), DefineMetadata.V2)).DefineTerminology);
            terminologyConfig = new ConfigOptions();
            terminologyConfig.SetProperty("DefineXMLTerminology", " ");
            Assert.Null(DefaultStandardLookup.NewInstance(DefineMetadata.V2, terminologyConfig, XPathEvaluator.NewInstance(XDocument.Parse("<ODM/>"), DefineMetadata.V2)).DefineTerminology);
        }
        finally
        {
            if (createdRelative && File.Exists(relativeTerminology)) File.Delete(relativeTerminology);
            directory.Delete(true);
        }
    }

    private static void SetOrRemove(XDocument document, string localName, string? value)
    {
        var element = document.Descendants().Single(item => item.Name.LocalName == localName);
        if (value is null) element.Remove();
        else element.Value = value;
    }

    [Theory]
    [InlineData("UTF-8", false)]
    [InlineData("UTF-16", false)]
    [InlineData("ISO-8859-1", false)]
    [InlineData("utf-8", true)]
    [InlineData("windows-1252", true)]
    public void XmlEncodingRulesPreserveJavaCaseSensitivity(string encoding, bool invalid)
    {
        var (rules, transformer) = XPathChecks("", ["OD0011"]);
        rules.DefineRuleOD0011($"<?xml version='1.0' encoding='{encoding}'?>");
        Assert.Equal(invalid ? 1 : 0, transformer.GetDiagnostics().Count);
    }

    private static (ModelRules Rules, MessageTransformer Transformer) ModelChecks(Study study, string[] ids, DefineMetadata? metadata = null, string? standardName = null, XDocument? standardDocument = null, ITerminology? terminology = null)
    {
        metadata ??= study.DefineMetadata;
        var xpath = XPathEvaluator.NewInstance(XDocument.Parse("<ODM/>"), metadata);
        var standard = standardName is null ? null : DefaultStandard.NewInstance(standardDocument ?? XDocument.Parse("<ODM/>"), standardName, "3.4");
        var lookup = DefaultStandardLookup.NewInstance(metadata, new ConfigOptions(), standard, terminology, xpath);
        var transformer = new MessageTransformer(new SourceDetails { Name = "DEFINE", Location = "" }, RuleSet.FromMap(ids.ToDictionary(id => id, id => new Rule(id, null, id, null, DiagnosticType.Error))), new NoopDefineLineReader());
        return (new ModelRules(study, lookup, transformer), transformer);
    }

    [Theory]
    [InlineData("2.0.0", true)]
    [InlineData("2.1.0", false)]
    public void MultiStandardBindingsAreVersionGatedAndReportMissingOrInvalidOids(string version, bool ignored)
    {
        var metadata = DefineMetadata.Parse(version)!;
        var study = new Study().SetMetadata(metadata);
        study.SetStandard("GOOD", new Pinnacle21.Define.Models.Standard { Oid = "GOOD", Name = "SDTMIG", Type = "IG" });
        study.SetStandard("CT", new Pinnacle21.Define.Models.Standard { Oid = "CT", Type = "CT" });
        study.SetItemGroup(new ItemGroup { Name = "DM", StandardOid = "GOOD" });
        study.SetItemGroup(new ItemGroup { Name = "AE", StandardOid = "MISSING" });
        study.SetItemGroup(new ItemGroup { Name = "VS" });
        study.SetItemGroup(new ItemGroup { Name = "ZZ", NonStandard = "Yes", StandardOid = "GOOD" });
        study.SetItemGroup(new ItemGroup { Name = "YY", NonStandard = "Yes" });
        var xpath = XPathEvaluator.NewInstance(XDocument.Parse("<ODM/>"), metadata);
        var lookup = DefaultStandardLookup.NewInstance(metadata, new ConfigOptions(), null, null, xpath);
        var transformer = new MessageTransformer(new SourceDetails { Name = "DEFINE", Location = "" }, RuleSet.FromMap(new[] { "DD0119", "DD0120", "DD0121", "DD0122" }.ToDictionary(id => id, id => new Rule(id, null, id, null, DiagnosticType.Error))), new NoopDefineLineReader());
        var rules = new ModelRules(study, lookup, transformer);
        rules.CheckItemGroupStandard(); rules.CheckPublishingSetProvidedForStandard();
        var diagnostics = transformer.GetDiagnostics();
        Assert.Single(diagnostics, diagnostic => diagnostic.Rule.Id == "DD0119");
        foreach (var id in new[] { "DD0120", "DD0121", "DD0122" }) Assert.Equal(ignored ? 0 : 1, diagnostics.Count(diagnostic => diagnostic.Rule.Id == id));
    }

    [Fact]
    public void CodelistDatatypeChecksKeepNullOidBindings()
    {
        var study = new Study();
        study.SetCodeList(new CodeList { DataType = "text" });
        var group = new ItemGroup { Name = "DM" };
        group.Add(new Item { Name = "AGE", DataType = "integer", Id = 17 }); study.SetItemGroup(group);
        var (rules, transformer) = ModelChecks(study, ["OD0080"]);
        rules.ExecuteOD0080();
        var diagnostic = Assert.Single(transformer.GetDiagnostics());
        Assert.Equal("DM", diagnostic.Values["Dataset Name"]);
        Assert.Equal("AGE", diagnostic.Values["Variable Name"]);
        Assert.Equal("text", diagnostic.Values["CodeList DataType"]);
        Assert.Null(diagnostic.Values["CodeList ID"]);
        Assert.Equal(17, diagnostic.Locator?.Id);
    }

    [Fact]
    public void CodelistDatatypeChecksUseLastDuplicateOidAndCurrentValueListOid()
    {
        var study = new Study();
        study.SetCodeList("FIRST", new CodeList { Oid = "CL.RESULT", DataType = "integer" });
        study.SetCodeList("SECOND", new CodeList { Oid = "CL.RESULT", DataType = "text" });
        var list = new ValueList { Oid = "VL.ORPHAN", SourceItemGroupName = "LB", SourceItemName = "RESULT" };
        list.Add(new Item { Name = "ALT", DataType = "float", CodeListOid = "CL.RESULT", WhereClauseOid = "WC.ALT", Id = 19 });
        study.SetValueList("UNBOUND", "RESULT", list);
        var (rules, transformer) = ModelChecks(study, ["OD0080"]);
        rules.ExecuteOD0080();
        var diagnostic = Assert.Single(transformer.GetDiagnostics());
        Assert.Equal("VL.ORPHAN", diagnostic.Values["Dataset Name"]);
        Assert.Equal("RESULT", diagnostic.Values["Variable Name"]);
        Assert.Equal("text", diagnostic.Values["CodeList DataType"]);
        Assert.True(diagnostic.Values.ContainsKey("Where Clause"));
        Assert.Equal(19, diagnostic.Locator?.Id);
    }

    [Fact]
    public void NativeTerminologyResourcesResolveNciCodesAndPreserveCaseSensitiveTerms()
    {
        var builder = DefaultTerminology.NewBuilder();
        builder.AddTerminology(XDocument.Parse("""
            <ODM xmlns="http://www.cdisc.org/ns/odm/v1.3"><Study><MetaDataVersion>
              <CodeList OID="CL.C66731.SEX" Name="Sex" DataType="text" CodeListExtensible="Yes"><Alias Name="C66731"/>
                <CodeListItem CodedValue="M"><Decode><TranslatedText xml:lang="en">Male</TranslatedText></Decode><Alias Name="C20197"/></CodeListItem>
                <EnumeratedItem CodedValue="F"><Alias Name="C16576"/></EnumeratedItem>
              </CodeList>
            </MetaDataVersion></Study></ODM>
            """));
        var terminology = builder.Build();
        Assert.True(terminology.HasNciCode("C66731")); Assert.True(terminology.HasNciCode("C20197"));
        var list = terminology.GetCodeListByOid("CL.SEX")!;
        Assert.True(list.IsExtensible); Assert.Equal(2, list.GetCodelistItems().Count);
        Assert.Equal("Male", terminology.GetCodeListItemByNciCodeAndCodeListOid("CL.SEX", "C20197")!.DecodedValue);
        Assert.Equal("C16576", terminology.GetCodeListItemByCodedValueAndCodeListOid("CL.SEX", "F")!.Code);
        Assert.True(terminology.HasNamedCodeListWithCodedValue("Sex", "M"));
        Assert.False(terminology.HasNamedCodeListWithCodedValue("sex", "M"));
        Assert.False(terminology.HasNamedCodeListWithCodedValue("Sex", "m"));
        Assert.Null(terminology.GetCodeListItemByCodedValueAndCodeListOid(null, "M"));
    }

    [Fact]
    public void NativeStandardResourcesBindVariableReferencesAndTranslateStandardNames()
    {
        var standard = DefaultStandard.NewInstance(DefineMetadata.V2_1, XDocument.Parse("""
            <ODM xmlns="http://www.cdisc.org/ns/odm/v1.3" xmlns:def="http://www.cdisc.org/ns/def/v2.0" xmlns:val="http://www.opencdisc.org/schema/validator">
              <Study><MetaDataVersion def:StandardName="SDTM-IG" def:StandardVersion="3.4">
                <ItemGroupDef OID="IG.DM" Name="DM"><Description><TranslatedText>Demographics</TranslatedText></Description><ItemRef ItemOID="IT.DM.SEX" val:Core="Expected" KeySequence="2" OrderNumber="1" Mandatory="Yes"/></ItemGroupDef>
                <ItemDef OID="IT.DM.SEX" Name="SEX" DataType="text"><Description><TranslatedText>Sex</TranslatedText></Description><CodeListRef CodeListOID="CL.SEX"/></ItemDef>
                <val:TerminologyRef href="ct.xml"/><val:TerminologyRef href="ct.xml"/>
              </MetaDataVersion></Study>
            </ODM>
            """));
        Assert.Equal("SDTMIG", standard.StandardName); Assert.Equal("3.4", standard.StandardVersion);
        Assert.Equal("ct.xml", Assert.Single(standard.GetTerminologyRefs()));
        var group = standard.GetItemGroupByName("DM")!;
        Assert.Equal("Demographics", group.Description);
        var item = standard.GetVariableFromItemGroup(new ItemGroup { Name = "DM" }, new Item { Name = "SEX" })!;
        Assert.Equal("CL.SEX", item.CodeListOid); Assert.True(item.IsCoreAllowed); Assert.Equal("Sex", item.Label);
        Assert.Equal(2, group.GetItem("SEX")!.KeySequence);
    }

    [Fact]
    public void StandardAndTerminologyResourcesAcceptUnqualifiedOdmRootsWithQualifiedMetadata()
    {
        var document = XDocument.Parse("""
            <ODM xmlns:odm="http://www.cdisc.org/ns/odm/v1.3" xmlns:val="http://www.opencdisc.org/schema/validator">
              <odm:Study><odm:MetaDataVersion StandardName="SDTM-IG" StandardVersion="3.4">
                <odm:ItemGroupDef OID="IG.DM" Name="DM"><odm:ItemRef ItemOID="IT.DM.SEX" Core="Expected"/></odm:ItemGroupDef>
                <odm:ItemDef OID="IT.DM.SEX" Name="SEX"><odm:CodeListRef CodeListOID="CL.SEX"/></odm:ItemDef>
                <odm:CodeList OID="CL.C66731.SEX" Name="Sex"><odm:Alias Name="C66731"/><odm:EnumeratedItem CodedValue="M"/></odm:CodeList>
                <val:TerminologyRef href="ct.xml"/>
              </odm:MetaDataVersion></odm:Study>
            </ODM>
            """);
        var standard = DefaultStandard.NewInstance(DefineMetadata.V2_1, document);
        Assert.Equal("SDTMIG", standard.StandardName);
        Assert.Equal("3.4", standard.StandardVersion);
        Assert.Equal("ct.xml", Assert.Single(standard.GetTerminologyRefs()));
        Assert.Equal("CL.SEX", standard.GetItemGroupByName("DM")!.GetItem("SEX")!.CodeListOid);
        Assert.True(standard.GetVariableFromItemGroup(new ItemGroup { Name = "DM" }, new Item { Name = "SEX" })!.IsCoreAllowed);
        var builder = DefaultTerminology.NewBuilder(); builder.AddTerminology(document);
        Assert.True(builder.Build().HasNamedCodeListWithCodedValue("Sex", "M"));
    }

    [Fact]
    public void CodelistStandardsAndNoDataRulesPreserveJavaBranchPrecedence()
    {
        var study = new Study().SetMetadata(DefineMetadata.V2_1);
        study.SetStandard("CT", new Pinnacle21.Define.Models.Standard { Oid = "CT", Type = "CT" });
        study.SetStandard("IG", new Pinnacle21.Define.Models.Standard { Oid = "IG", Type = "IG" });
        foreach (var list in new[]
        {
            new CodeList { Oid = "INVALIDFLAG", NonStandard = "No" },
            new CodeList { Oid = "NONSTANDARDREF", NonStandard = "Yes", StandardOid = "CT", Code = "C1" },
            new CodeList { Oid = "NONSTANDARDNCI", NonStandard = "Yes", Code = "C1" },
            new CodeList { Oid = "MISSINGREF", Code = "C1" },
            new CodeList { Oid = "MISSINGCODE", StandardOid = "CT" },
            new CodeList { Oid = "WRONGTYPE", StandardOid = "IG", Code = "C1" },
            new CodeList { Oid = "GOOD", StandardOid = "CT", Code = "C1" }
        }) study.SetCodeList(list);
        var group = new ItemGroup { Name = "DM", HasNoDataString = "Yes", IsReferenceData = "Yes", IsRepeating = "Yes" };
        group.Add(new Item { Name = "AGE", HasNoDataString = "Yes" }); study.SetItemGroup(group);
        var (rules, transformer) = ModelChecks(study, ["DD0125", "DD0126", "DD0127", "DD0128", "DD0129", "DD0130", "DD0133", "DD0134", "DD0135"]);
        rules.CheckStandardExistsForCodeList(); rules.CheckIsNonStandardForCodeLists();
        rules.CheckCommentProvidedWhenItemGroupHasNoData(); rules.CheckCommentProvidedWhenItemRefHasNoData(); rules.CheckReferenceDataIsNotRepeating();
        var diagnostics = transformer.GetDiagnostics();
        foreach (var id in new[] { "DD0125", "DD0126", "DD0127", "DD0128", "DD0129", "DD0130", "DD0133", "DD0134", "DD0135" }) Assert.Single(diagnostics, diagnostic => diagnostic.Rule.Id == id);
        Assert.Equal("WRONGTYPE", diagnostics.Single(diagnostic => diagnostic.Rule.Id == "DD0125").Values["CodeList ID"]);
        Assert.Equal("AGE", diagnostics.Single(diagnostic => diagnostic.Rule.Id == "DD0134").Values["Variable"]);
    }

    [Fact]
    public void ValueLevelLengthsAndDuplicateCodelistNamesReportAllAffectedObjects()
    {
        var study = new Study().SetMetadata(DefineMetadata.V2_1);
        var group = new ItemGroup { Name = "LB" }; group.Add(new Item { Name = "LBORRES", Length = "10" }); study.SetItemGroup(group);
        var list = new ValueList { Oid = "VL.LB", SourceItemGroupName = "LB", SourceItemName = "LBORRES" };
        list.Add(new Item { Name = "SHORT", Length = "8", WhereClauseOid = "SHORT" }); list.Add(new Item { Name = "LONG", Length = "11", WhereClauseOid = "LONG" }); list.Add(new Item { Name = "INVALID", Length = "text", WhereClauseOid = "INVALID" });
        study.SetValueList("LB", "LBORRES", list);
        study.SetCodeList(new CodeList { Oid = "CL.ONE", Name = "Duplicate" }); study.SetCodeList(new CodeList { Oid = "CL.TWO", Name = "Duplicate" }); study.SetCodeList(new CodeList { Oid = "CL.BLANK", Name = " " });
        var (rules, transformer) = ModelChecks(study, ["DD0123", "DD0131"]);
        rules.CheckSourceVariableLengthFitsValueListItems(); rules.CheckForUniqueCodeListNames();
        var diagnostics = transformer.GetDiagnostics();
        var length = Assert.Single(diagnostics, diagnostic => diagnostic.Rule.Id == "DD0123");
        Assert.Equal("10", length.Values["Variable Length"]); Assert.Equal("11", length.Values["Value Level Length"]);
        Assert.Equal(2, diagnostics.Count(diagnostic => diagnostic.Rule.Id == "DD0131"));
    }

    [Theory]
    [InlineData("0x1.2p3", false)]
    [InlineData("1.25F", false)]
    [InlineData("+Infinity", false)]
    [InlineData("1e500", false)]
    [InlineData("nan", true)]
    [InlineData("infinity", true)]
    [InlineData("0x1.2", true)]
    [InlineData("1,000", true)]
    public void NumericCodelistValidationMatchesJavaFloatingPointSyntax(string value, bool invalid)
    {
        var study = new Study();
        var list = new CodeList { Oid = "CL.NUM", Name = "Number", DataType = "float" };
        list.Put(new CodeListItem { CodedValue = value }); study.SetCodeList(list);
        var xpath = XPathEvaluator.NewInstance(XDocument.Parse("<ODM/>"), DefineMetadata.V2);
        var lookup = DefaultStandardLookup.NewInstance(DefineMetadata.V2, new ConfigOptions(), null, null, xpath);
        var transformer = new MessageTransformer(new SourceDetails { Name = "DEFINE", Location = "" }, RuleSet.FromMap(new Dictionary<string, Rule> { ["OD0077"] = new("OD0077", null, "Invalid numeric term", null, DiagnosticType.Error) }), new NoopDefineLineReader());
        new ModelRules(study, lookup, transformer).CodeListChecks();
        Assert.Equal(invalid ? 1 : 0, transformer.GetDiagnostics().Count);
    }

    [Theory]
    [InlineData("１２", 1)]
    [InlineData("١٢", 1)]
    [InlineData("+12", 0)]
    [InlineData("2147483648", 0)]
    [InlineData("1.0", 1)]
    public void IntegerCodelistsApplyBothJavaBigIntegerAndFloatChecks(string value, int failures)
    {
        var study = new Study();
        var list = new CodeList { Oid = "NUM", DataType = "integer" }; list.Put(new CodeListItem { CodedValue = value }); study.SetCodeList(list);
        var (rules, transformer) = ModelChecks(study, ["OD0077"]);
        rules.CodeListChecks();
        Assert.Equal(failures, transformer.GetDiagnostics().Count);
    }

    [Theory]
    [InlineData("１２", 0)]
    [InlineData("١٢", 0)]
    [InlineData("+12", 0)]
    [InlineData("2147483648", 2)]
    [InlineData("0", 1)]
    [InlineData("-2147483648", 1)]
    public void ItemOrderAndLengthUseJavaIntegerParsingIncludingUnicodeDigits(string value, int failures)
    {
        var study = new Study();
        var group = new ItemGroup { Name = "DM" }; group.Add(new Item { Name = "AGE", Order = value, Length = value }); study.SetItemGroup(group);
        var (rules, transformer) = ModelChecks(study, ["OD0013"]);
        rules.ValidateItems();
        Assert.Equal(failures, transformer.GetDiagnostics().Count);
    }

    [Theory]
    [InlineData("yyyy-MM-dd'T'HH:mm:ss[.SSSSSSSSS][XXX]", true)]
    [InlineData("ppH", true)]
    [InlineData("[yyyy", true)]
    [InlineData("''", true)]
    [InlineData("'literal ''quote'''", true)]
    [InlineData("cc", false)]
    [InlineData("VV", true)]
    [InlineData("V", false)]
    [InlineData("OO", false)]
    [InlineData("SSSSSSSSSS", false)]
    [InlineData("yyyy-MM-dd]", false)]
    [InlineData("yyyy 'unfinished", false)]
    [InlineData("yyyy-MM-ddTHH:mm:ss", false)]
    [InlineData("p-H", false)]
    [InlineData("yyyy#MM", false)]
    [InlineData("aa", false)]
    [InlineData("cccc", true)]
    public void DateFormatChecksValidateJavaPatternsRatherThanDotNetPatterns(string pattern, bool valid)
    {
        Assert.Equal(valid, RuleUtils.LooksLikeADateFormat(pattern));
    }

    [Theory]
    [InlineData("\u00A0", true)]
    [InlineData("\u2007", true)]
    [InlineData("\u202F", true)]
    [InlineData("\u001C", false)]
    [InlineData("\u2003", false)]
    public void ValueLevelClassificationPreservesJavaWhitespaceRules(string oid, bool valueLevel)
    {
        Assert.Equal(valueLevel, RuleUtils.IsItemValueLevel(new Item { WhereClauseOid = oid }));
    }

    [Fact]
    public void ObjectReferencesRetainEveryInvalidUsageAndVersionSpecificCommentSources()
    {
        var study = new Study().SetMetadata(DefineMetadata.V2);
        var group = new ItemGroup { Name = "LB", CommentOid = "MISSING" };
        group.Add(new Item { Name = "LBORRES", MethodOid = "MISSING", CodeListOid = "MISSING", CommentOid = "MISSING" });
        group.Add(new Item { Name = "LBSTRESC", MethodOid = "USED", CodeListOid = "USED", CommentOid = "USED" });
        study.SetItemGroup(group);
        var list = new ValueList { Oid = "VL.LB", SourceItemGroupName = "LB", SourceItemName = "LBORRES" };
        list.Add(new Item { Name = "ALT", WhereClauseOid = "WC.ALT", MethodOid = "MISSING", CodeListOid = "MISSING", CommentOid = "MISSING" });
        study.SetValueList("LB", "LBORRES", list);
        study.SetWhereClause("WC.ALT", new WhereClause { Oid = "WC.ALT", CommentOid = "MISSING" });
        study.SetComment("USED", new Comment { Oid = "USED" });
        study.SetComment("UNUSED", new Comment { Oid = "UNUSED" });
        study.SetMethod("USED", new Method { Oid = "USED" });
        study.SetMethod("UNUSED", new Method { Oid = "UNUSED" });
        study.SetCodeList(new CodeList { Oid = "USED" });
        study.SetCodeList(new CodeList { Oid = "UNUSED" });
        study.SetCodeList(new CodeList { Oid = "ROLE" });
        study.AddRoleCodelistOid("ROLE");
        var (rules, transformer) = ModelChecks(study, ["DD0071", "DD0079", "DD0016", "DD0080", "OD0048", "DD0082"], standardName: "SDTM-IG");
        rules.CollectObjectReferences();
        var diagnostics = transformer.GetDiagnostics();
        Assert.Equal(4, diagnostics.Count(diagnostic => diagnostic.Rule.Id == "DD0071"));
        Assert.Equal(2, diagnostics.Count(diagnostic => diagnostic.Rule.Id == "DD0016"));
        Assert.Equal(2, diagnostics.Count(diagnostic => diagnostic.Rule.Id == "OD0048"));
        foreach (var id in new[] { "DD0079", "DD0080", "DD0082" }) Assert.Single(diagnostics, diagnostic => diagnostic.Rule.Id == id);
        Assert.Contains(diagnostics, diagnostic => diagnostic.Rule.Id == "DD0071" && diagnostic.Values.ContainsKey("Where Clause"));
        Assert.All(diagnostics.Where(diagnostic => diagnostic.Rule.Id == "DD0071"), diagnostic => Assert.Equal("MISSING", diagnostic.Values["Comment"]));
    }

    [Theory]
    [InlineData("2.0.0", 0)]
    [InlineData("2.1.0", 4)]
    public void CommentReferencesIncludeStudyStandardsCodelistsAndDictionariesOnlyAfterDefine20(string version, int expected)
    {
        var study = new Study().SetMetadata(DefineMetadata.Parse(version));
        study.CommentOid = "MISSING";
        study.SetStandard("IG", new Pinnacle21.Define.Models.Standard { Oid = "IG", Name = "SDTMIG", CommentOid = "MISSING" });
        study.SetCodeList(new CodeList { Oid = "CL", Name = "List", CommentOid = "MISSING" });
        study.SetDictionary("DICT", new Pinnacle21.Define.Models.Dictionary { Oid = "DICT", Name = "Dictionary", CommentOid = "MISSING" });
        var (rules, transformer) = ModelChecks(study, ["DD0071"]);
        rules.CollectObjectReferences();
        var diagnostics = transformer.GetDiagnostics();
        Assert.Equal(expected, diagnostics.Count);
        if (expected > 0)
        {
            foreach (var key in new[] { "Study", "Standard", "Codelist", "Dictionary" }) Assert.Single(diagnostics, diagnostic => diagnostic.Values.ContainsKey(key));
            Assert.Equal(2, diagnostics.Count(diagnostic => diagnostic.Locator is null));
        }
    }

    [Fact]
    public void ReferenceCollectorsPreserveCopiedContextsAndRemoveEveryUsageOfResolvedIds()
    {
        var identifiers = new Dictionary<string, string?> { ["Variable Name"] = "AGE" };
        var model = new Item { Id = 42 };
        var item = new ModelRules.ReferencedItem("MISSING", identifiers, model);
        identifiers["Variable Name"] = "CHANGED";
        var references = new ModelRules.ReferencedItems();
        references.AddItem(item);
        references.AddItem(new ModelRules.ReferencedItem("MISSING", new Dictionary<string, string?> { ["Variable Name"] = "SEX" }, null));
        references.AddItem(new ModelRules.ReferencedItem("RESOLVED", new Dictionary<string, string?>(), null));
        references.RemoveItem("RESOLVED");
        var (_, transformer) = ModelChecks(new Study(), ["DD0071"]);
        references.ReportInvalidReferences("Comment", "DD0071", transformer);
        var diagnostics = transformer.GetDiagnostics();
        Assert.Equal(2, diagnostics.Count);
        Assert.Equal("AGE", diagnostics[0].Values["Variable Name"]);
        Assert.Equal(42, diagnostics[0].Locator?.Id);
        Assert.Null(diagnostics[1].Locator);
        Assert.True(references.ContainsItem("MISSING"));
        Assert.False(references.ContainsItem("RESOLVED"));
    }

    [Fact]
    public void MeddraChecksUseTheFirstDictionaryAndOnlyAeMhCodingVariables()
    {
        var study = new Study();
        var ae = new ItemGroup { Name = "AE" };
        ae.Add(new Item { Name = "AEDECOD", CodeListOid = "WRONG", DictionaryOid = "ALSO-WRONG" });
        ae.Add(new Item { Name = "AELLT", DictionaryOid = "SECOND" });
        ae.Add(new Item { Name = "AETERM", CodeListOid = "WRONG" });
        study.SetItemGroup(ae);
        study.SetDictionary("FIRST", new Pinnacle21.Define.Models.Dictionary { Oid = "FIRST", DictionaryName = "meddra" });
        study.SetDictionary("SECOND", new Pinnacle21.Define.Models.Dictionary { Oid = "SECOND", DictionaryName = "MedDRA" });
        var (rules, transformer) = ModelChecks(study, ["DD0112", "DD0113"], standardName: "SDTM-IG");
        rules.CheckMeddra();
        var diagnostics = transformer.GetDiagnostics();
        Assert.Equal(2, diagnostics.Count);
        Assert.All(diagnostics, diagnostic => Assert.Equal("FIRST", diagnostic.Values["Expected Dictionary ID"]));
        Assert.Equal("WRONG", diagnostics.Single(diagnostic => diagnostic.Values["Variable"] == "AEDECOD").Values["Referenced Codelist ID"]);
        var (missingRules, missingTransformer) = ModelChecks(new Study(), ["DD0112"], standardName: "SDTM-IG");
        missingRules.CheckMeddra();
        Assert.Single(missingTransformer.GetDiagnostics());
    }

    [Fact]
    public void DocumentationChecksKeepJavaProgrammingCodeReferenceScope()
    {
        var study = new Study();
        foreach (var oid in new[] { "COMMENT", "METHOD", "DISPLAY", "DOC", "CODE", "CODEONLY", "UNUSED" }) study.SetDocument(oid, new Document { Oid = oid, Title = oid });
        study.SetComment("COMMENT", new Comment { Oid = "COMMENT", DocumentOid = "COMMENT" });
        study.SetMethod("METHOD", new Method { Oid = "METHOD", DocumentOid = "METHOD" });
        var display = new Pinnacle21.Define.Models.Arm.ResultDisplay { Name = "Display", DocumentReference = new DocumentReference { DocumentId = "DISPLAY" } };
        display.Add(new Pinnacle21.Define.Models.Arm.AnalysisResult
        {
            Oid = "WITH-DOC",
            Documentation = new Pinnacle21.Define.Models.Arm.Documentation().AddDocumentReference(new DocumentReference { DocumentId = "DOC" }),
            ProgrammingCode = new Pinnacle21.Define.Models.Arm.ProgrammingCode { DocumentReference = new DocumentReference { DocumentId = "CODE" } }
        });
        display.Add(new Pinnacle21.Define.Models.Arm.AnalysisResult { Oid = "CODE-ONLY", ProgrammingCode = new Pinnacle21.Define.Models.Arm.ProgrammingCode { DocumentReference = new DocumentReference { DocumentId = "CODEONLY" } } });
        study.SetResultDisplay("Display", display);
        var (rules, transformer) = ModelChecks(study, ["DD0078", "DD0117"], standardName: "SDTM-IG");
        rules.UnreferencedDocument();
        var diagnostics = transformer.GetDiagnostics();
        Assert.Equal("WITH-DOC", Assert.Single(diagnostics, diagnostic => diagnostic.Rule.Id == "DD0117").Values["Analysis Result"]);
        Assert.Equal(new[] { "CODEONLY", "UNUSED" }, diagnostics.Where(diagnostic => diagnostic.Rule.Id == "DD0078").Select(diagnostic => diagnostic.Values["Document Title"]).Order());
    }

    [Theory]
    [InlineData(true, null)]
    [InlineData(false, null)]
    [InlineData(false, "")]
    public void DocumentationChecksAcceptNullReferencesWithoutSkippingProgrammingCode(bool nullReference, string? documentId)
    {
        var study = new Study();
        study.SetDocument(null, new Document { Oid = null, Title = "NULL" });
        study.SetDocument("", new Document { Oid = "", Title = "EMPTY" });
        study.SetDocument("CODE", new Document { Oid = "CODE", Title = "CODE" });
        study.SetDocument("UNUSED", new Document { Oid = "UNUSED", Title = "UNUSED" });
        var documentation = new Pinnacle21.Define.Models.Arm.Documentation();
        documentation.GetDocumentReferences().Add(nullReference ? null! : new DocumentReference { DocumentId = documentId });
        var display = new Pinnacle21.Define.Models.Arm.ResultDisplay { Name = "Display" };
        display.Add(new Pinnacle21.Define.Models.Arm.AnalysisResult
        {
            Oid = "RESULT",
            Documentation = documentation,
            ProgrammingCode = new Pinnacle21.Define.Models.Arm.ProgrammingCode { DocumentReference = new DocumentReference { DocumentId = "CODE" } }
        });
        study.SetResultDisplay("Display", display);
        var (rules, transformer) = ModelChecks(study, ["DD0078", "DD0117"], standardName: "SDTM-IG");
        rules.UnreferencedDocument();
        var diagnostics = transformer.GetDiagnostics();
        Assert.Equal("RESULT", Assert.Single(diagnostics, diagnostic => diagnostic.Rule.Id == "DD0117").Values["Analysis Result"]);
        Assert.Equal("UNUSED", Assert.Single(diagnostics, diagnostic => diagnostic.Rule.Id == "DD0078").Values["Document Title"]);
    }

    [Fact]
    public void ArmCommentReferencesIgnoreMissingObjectsButResolveExistingAnalysisDatasetComments()
    {
        var study = new Study();
        study.SetComment("EXISTS", new Comment { Oid = "EXISTS" });
        var display = new Pinnacle21.Define.Models.Arm.ResultDisplay { Name = "Display" };
        display.Add(new Pinnacle21.Define.Models.Arm.AnalysisResult { Oid = "EXISTING", AnalysisDatasets = new Pinnacle21.Define.Models.Arm.AnalysisDatasets { CommentOid = "EXISTS" } });
        display.Add(new Pinnacle21.Define.Models.Arm.AnalysisResult { Oid = "MISSING", AnalysisDatasets = new Pinnacle21.Define.Models.Arm.AnalysisDatasets { CommentOid = "MISSING" } });
        study.SetResultDisplay("Display", display);
        var (rules, transformer) = ModelChecks(study, ["DD0071", "DD0079"]);
        rules.CollectObjectReferences();
        Assert.Empty(transformer.GetDiagnostics());
    }

    [Fact]
    public void TerminologyRulesMatchByNciCodeBeforeCodedValueAndCheckNonextensibleTerms()
    {
        var standard = XDocument.Parse("""
            <ODM xmlns="http://www.cdisc.org/ns/odm/v1.3"><Study><MetaDataVersion>
              <ItemGroupDef OID="IG.DM" Name="DM"><ItemRef ItemOID="IT.DM.SEX"/></ItemGroupDef>
              <ItemDef OID="IT.DM.SEX" Name="SEX"><CodeListRef CodeListOID="CL.SEX"/></ItemDef>
            </MetaDataVersion></Study></ODM>
            """);
        var terminologyBuilder = DefaultTerminology.NewBuilder();
        terminologyBuilder.AddTerminology(XDocument.Parse("""
            <ODM xmlns="http://www.cdisc.org/ns/odm/v1.3"><Study><MetaDataVersion>
              <CodeList OID="CL.C66731.SEX" Name="Sex"><Alias Name="C66731"/>
                <CodeListItem CodedValue="M"><Alias Name="C20197"/></CodeListItem>
                <CodeListItem CodedValue="F"><Alias Name="C16576"/></CodeListItem>
              </CodeList>
            </MetaDataVersion></Study></ODM>
            """));
        var terminology = terminologyBuilder.Build();
        var study = new Study();
        var group = new ItemGroup { Name = "DM" }; group.Add(new Item { Name = "SEX", CodeListOid = "SEX" }); study.SetItemGroup(group);
        var list = new CodeList { Oid = "SEX", Name = "Sex", Code = "WRONG" };
        list.Put(new CodeListItem { CodedValue = "MALE", Code = "C20197" });
        list.Put(new CodeListItem { CodedValue = "F" });
        list.Put(new CodeListItem { CodedValue = "UNKNOWN" });
        study.SetCodeList(list);
        var (rules, transformer) = ModelChecks(study, ["DD0118", "DD0028", "DD0032", "DD0024"], standardName: "SDTM-IG", standardDocument: standard, terminology: terminology);
        rules.CollectObjectReferences();
        var diagnostics = transformer.GetDiagnostics();
        foreach (var id in new[] { "DD0118", "DD0028", "DD0032", "DD0024" }) Assert.Single(diagnostics, diagnostic => diagnostic.Rule.Id == id);
        Assert.Equal("MALE", diagnostics.Single(diagnostic => diagnostic.Rule.Id == "DD0028").Values["Define Term"]);
        Assert.Equal("UNKNOWN", diagnostics.Single(diagnostic => diagnostic.Rule.Id == "DD0024").Values["Define CodedValue"]);
    }

    [Theory]
    [InlineData("1.0.0", "CDISC SDTM", 0, 0)]
    [InlineData("2.0.0", "SDTM-IG", 1, 1)]
    public void ExtensibleTerminologyKeepsUnknownCodeAndExtensionChecksIndependent(string version, string standardName, int missingExtension, int missingNciCode)
    {
        var terminologyBuilder = DefaultTerminology.NewBuilder();
        terminologyBuilder.AddTerminology(XDocument.Parse("""
            <ODM xmlns="http://www.cdisc.org/ns/odm/v1.3"><Study><MetaDataVersion>
              <CodeList OID="CL.C66731.SEX" Name="Sex" CodeListExtensible="Yes"><Alias Name="C66731"/>
                <EnumeratedItem CodedValue="M"><Alias Name="C20197"/></EnumeratedItem>
              </CodeList>
            </MetaDataVersion></Study></ODM>
            """));
        var standard = XDocument.Parse("""
            <ODM xmlns="http://www.cdisc.org/ns/odm/v1.3"><Study><MetaDataVersion>
              <ItemDef OID="IT.DM.SEX" Name="SEX"><CodeListRef CodeListOID="CL.SEX"/></ItemDef>
            </MetaDataVersion></Study></ODM>
            """);
        var study = new Study().SetMetadata(DefineMetadata.Parse(version));
        var group = new ItemGroup { Name = "DM" }; group.Add(new Item { Name = "SEX", CodeListOid = "SEX" }); study.SetItemGroup(group);
        var list = new CodeList { Oid = "SEX", Name = "Sex", Code = "C66731" };
        list.Put(new CodeListItem { CodedValue = "M" });
        list.Put(new CodeListItem { CodedValue = "UNKNOWN", Code = "INVALID" });
        list.Put(new CodeListItem { CodedValue = "EXTENDED", ExtendedValue = "Yes" });
        study.SetCodeList(list);
        var (rules, transformer) = ModelChecks(study, ["DD0029", "DD0032", "DD0034", "DD0024"], standardName: standardName, standardDocument: standard, terminology: terminologyBuilder.Build());
        rules.CollectObjectReferences();
        var diagnostics = transformer.GetDiagnostics();
        Assert.Equal(missingExtension, diagnostics.Count(diagnostic => diagnostic.Rule.Id == "DD0029"));
        Assert.Equal(missingNciCode, diagnostics.Count(diagnostic => diagnostic.Rule.Id == "DD0032"));
        Assert.Equal("INVALID", Assert.Single(diagnostics, diagnostic => diagnostic.Rule.Id == "DD0034").Values["Code"]);
        Assert.DoesNotContain(diagnostics, diagnostic => diagnostic.Rule.Id == "DD0024");
    }

    [Fact]
    public void StandardTerminologyChecksPreserveMissingAndUnknownCodelistCodeBranches()
    {
        var builder = DefaultTerminology.NewBuilder();
        builder.AddTerminology(XDocument.Parse("""
            <ODM xmlns="http://www.cdisc.org/ns/odm/v1.3"><Study><MetaDataVersion>
              <CodeList OID="CL.C66731.SEX" Name="Sex"><Alias Name="C66731"/></CodeList>
            </MetaDataVersion></Study></ODM>
            """));
        var standard = XDocument.Parse("""
            <ODM xmlns="http://www.cdisc.org/ns/odm/v1.3"><Study><MetaDataVersion>
              <ItemDef OID="IT.DM.SEX" Name="SEX"><CodeListRef CodeListOID="CL.SEX"/></ItemDef>
              <ItemDef OID="IT.DM.OTHER" Name="OTHER"><CodeListRef CodeListOID="CL.UNKNOWN"/></ItemDef>
            </MetaDataVersion></Study></ODM>
            """);
        var study = new Study();
        var group = new ItemGroup { Name = "DM" };
        group.Add(new Item { Name = "SEX", CodeListOid = "SEX" }); group.Add(new Item { Name = "OTHER", CodeListOid = "OTHER" }); study.SetItemGroup(group);
        study.SetCodeList(new CodeList { Oid = "SEX", Name = "Sex" });
        study.SetCodeList(new CodeList { Oid = "OTHER", Name = "Other", Code = "INVALID" });
        var (rules, transformer) = ModelChecks(study, ["DD0031", "DD0033", "DD0118"], standardName: "SDTM-IG", standardDocument: standard, terminology: builder.Build());
        rules.CollectObjectReferences();
        var diagnostics = transformer.GetDiagnostics();
        Assert.Equal("C66731", Assert.Single(diagnostics, diagnostic => diagnostic.Rule.Id == "DD0031").Values["Standard Codelist Code"]);
        var unknown = Assert.Single(diagnostics, diagnostic => diagnostic.Rule.Id == "DD0033");
        Assert.Equal("INVALID", unknown.Values["Define Codelist NCI Code"]);
        Assert.False(unknown.Values.ContainsKey("Standard Variable"));
        Assert.DoesNotContain(diagnostics, diagnostic => diagnostic.Rule.Id == "DD0118");
    }

    [Fact]
    public void NonCdiscWhereClauseChecksReportUnknownTermsAndTheFirstInvalidCodeDecodePair()
    {
        var standard = XDocument.Parse("""
            <ODM xmlns="http://www.cdisc.org/ns/odm/v1.3" xmlns:val="http://www.opencdisc.org/schema/validator"><Study><MetaDataVersion>
              <ItemDef OID="IT.LB.TESTCD" Name="TESTCD" val:DecodedVariable="TEST"/>
            </MetaDataVersion></Study></ODM>
            """);
        var study = new Study();
        var group = new ItemGroup { Name = "LB" };
        group.Add(new Item { Name = "TESTCD", CodeListOid = "TESTCD" }); group.Add(new Item { Name = "TEST" }); group.Add(new Item { Name = "RESULT", ValueListOid = "VL.RESULT" }); study.SetItemGroup(group);
        var list = new CodeList { Oid = "TESTCD" }; list.Put(new CodeListItem { CodedValue = "ALT", DecodedValue = "Alanine" }); study.SetCodeList(list);
        var values = new ValueList { Oid = "VL.RESULT", SourceItemGroupName = "LB", SourceItemName = "RESULT" };
        values.Add(new Item { Name = "BADTERM", WhereClauseOid = "WC.BADTERM" }); values.Add(new Item { Name = "BADPAIR", WhereClauseOid = "WC.BADPAIR" }); study.SetValueList("LB", "RESULT", values);
        study.SetWhereClause("WC.BADTERM", new WhereClause().Add(new RangeCheck { ItemOid = "TESTCD", Comparator = "EQ" }.AddValue("UNKNOWN")));
        study.SetWhereClause("WC.BADPAIR", new WhereClause().Add(new RangeCheck { ItemOid = "TESTCD", Comparator = "EQ" }.AddValue("ALT")).Add(new RangeCheck { ItemOid = "TEST", Comparator = "EQ" }.AddValue("Wrong decode")));
        var (rules, transformer) = ModelChecks(study, ["DD0151", "DD0152"], standardName: "Non-CDISC", standardDocument: standard);
        rules.ValidateItemGroupAndItems();
        var diagnostics = transformer.GetDiagnostics();
        Assert.Equal("UNKNOWN", Assert.Single(diagnostics, diagnostic => diagnostic.Rule.Id == "DD0151").Values["Value"]);
        Assert.Equal("Wrong decode", Assert.Single(diagnostics, diagnostic => diagnostic.Rule.Id == "DD0152").Values["Decoded Value"]);
    }

    [Fact]
    public void GroupValidationChecksAssignedValueAgainstBothParentAndValueLevelCodelists()
    {
        var study = new Study();
        var group = new ItemGroup { Name = "LB" };
        var source = new Item { Name = "LBORRES", Length = "1", DataType = "integer", CodeListOid = "PARENT", ValueListOid = "VL.LB" };
        group.Add(source); study.SetItemGroup(group);
        var parentCodelist = new CodeList { Oid = "PARENT" }; parentCodelist.Put(new CodeListItem { CodedValue = "1" }); study.SetCodeList(parentCodelist);
        var childCodelist = new CodeList { Oid = "CHILD" }; childCodelist.Put(new CodeListItem { CodedValue = "2" }); study.SetCodeList(childCodelist);
        var list = new ValueList { Oid = "VL.LB", SourceItemGroupName = "LB", SourceItemName = "LBORRES" };
        list.Add(new Item { Name = "ALT", WhereClauseOid = "WC.ALT", AssignedValue = "1E3", CodeListOid = "CHILD" });
        study.SetValueList("LB", "LBORRES", list);
        var (rules, transformer) = ModelChecks(study, ["DD0145", "DD0146", "DD0147"]);
        rules.ValidateItemGroupAndItems();
        var diagnostics = transformer.GetDiagnostics();
        Assert.Single(diagnostics, diagnostic => diagnostic.Rule.Id == "DD0145");
        Assert.Single(diagnostics, diagnostic => diagnostic.Rule.Id == "DD0146");
        Assert.Equal(new[] { "CHILD", "PARENT" }, diagnostics.Where(diagnostic => diagnostic.Rule.Id == "DD0147").Select(diagnostic => diagnostic.Values["Code List"]).Order());
        Assert.All(diagnostics, diagnostic => Assert.Equal("LBORRES", diagnostic.Values["Variable Name"]));
    }

    [Theory]
    [InlineData("1.0.0", 1)]
    [InlineData("2.0.0", 3)]
    public void OriginsInheritOnlyWhenValueLevelOriginIsMissing(string version, int expected)
    {
        var study = new Study().SetMetadata(DefineMetadata.Parse(version));
        var group = new ItemGroup { Name = "LB" };
        group.Add(new Item { Name = "LBORRES", Origin = "CRF", ValueListOid = "VL.LB" }); study.SetItemGroup(group);
        var list = new ValueList { Oid = "VL.LB", SourceItemGroupName = "LB", SourceItemName = "LBORRES" };
        list.Add(new Item { Name = "ALT", WhereClauseOid = "WC.ALT" });
        list.Add(new Item { Name = "AST", WhereClauseOid = "WC.AST", Origin = "Derived" });
        list.Add(new Item { Name = "BILI", WhereClauseOid = "WC.BILI", Origin = "Predecessor" });
        study.SetValueList("LB", "LBORRES", list);
        var (rules, transformer) = ModelChecks(study, ["DD0035", "DD0042", "DD0061", "DD0072"], standardName: "SDTM-IG");
        rules.ValidateItemGroupAndItems();
        var diagnostics = transformer.GetDiagnostics();
        Assert.Equal(expected, diagnostics.Count);
        Assert.DoesNotContain(diagnostics, diagnostic => diagnostic.Rule.Id == "DD0072");
        if (expected == 3) foreach (var id in new[] { "DD0035", "DD0042", "DD0061" }) Assert.Single(diagnostics, diagnostic => diagnostic.Rule.Id == id);
        else Assert.Equal("DD0061", Assert.Single(diagnostics).Rule.Id);
    }

    [Fact]
    public void SupplementalValueLevelChecksRequireQvalMetadataWithSingleQnamEquality()
    {
        var study = new Study();
        var group = new ItemGroup { Name = "SUPPLB" };
        group.Add(new Item { Name = "QNAM" }); group.Add(new Item { Name = "QVAL", ValueListOid = "VL.QVAL" }); study.SetItemGroup(group);
        var list = new ValueList { Oid = "VL.QVAL", SourceItemGroupName = "SUPPLB", SourceItemName = "QVAL" };
        list.Add(new Item { Name = "FASTING", WhereClauseOid = "WC.FASTING" }); study.SetValueList("SUPPLB", "QVAL", list);
        study.SetWhereClause("WC.FASTING", new WhereClause().Add(new RangeCheck { ItemGroupOid = "SUPPLB", ItemOid = "QNAM", Comparator = "EQ" }.AddValue("FASTING")));
        var (rules, transformer) = ModelChecks(study, ["DD0038"], standardName: "SDTM-IG");
        rules.ValidateItemGroupAndItems();
        Assert.Empty(transformer.GetDiagnostics());
        study.SetWhereClause("WC.FASTING", new WhereClause().Add(new RangeCheck { ItemGroupOid = "SUPPLB", ItemOid = "QNAM", Comparator = "IN" }.AddValue("FASTING")));
        var (invalidRules, invalidTransformer) = ModelChecks(study, ["DD0038"], standardName: "SDTM-IG");
        invalidRules.ValidateItemGroupAndItems();
        Assert.Equal("SUPPLB", Assert.Single(invalidTransformer.GetDiagnostics()).Values["Dataset Name"]);
    }

    [Fact]
    public void OriginChecksReportEveryDatasetWhenSubjectAndVisitOriginsDiffer()
    {
        var study = new Study();
        foreach (var name in new[] { "DM", "LB", "SV" })
        {
            var group = new ItemGroup { Name = name };
            group.Add(new Item { Name = "USUBJID", Origin = name == "DM" ? "Assigned" : "Derived" });
            group.Add(new Item { Name = "VISITNUM", Origin = name == "DM" ? "Assigned" : "Derived" });
            study.SetItemGroup(group);
        }
        var (rules, transformer) = ModelChecks(study, ["DD0109", "DD0110"], standardName: "SDTM-IG");
        rules.ValidateItemGroupAndItems();
        var diagnostics = transformer.GetDiagnostics();
        Assert.Equal(3, diagnostics.Count(diagnostic => diagnostic.Rule.Id == "DD0109"));
        Assert.Equal(2, diagnostics.Count(diagnostic => diagnostic.Rule.Id == "DD0110"));
        Assert.DoesNotContain(diagnostics, diagnostic => diagnostic.Rule.Id == "DD0110" && diagnostic.Values["Dataset Name"] == "SV");
    }

    [Fact]
    public void DescriptionRulesCheckMethodsCommentsAndDatasetsButSkipLabelsWithValueLevel()
    {
        var study = new Study();
        study.SetMethod("METHOD", new Method { Oid = "METHOD", Name = "Derive", Description = " " });
        study.SetComment("COMMENT", new Comment { Oid = "COMMENT" });
        var group = new ItemGroup { Name = "LB" };
        group.Add(new Item { Name = "RESULT", ValueListOid = "VL.RESULT" });
        group.Add(new Item { Name = "MISSINGLABEL" }); study.SetItemGroup(group);
        study.SetValueList("LB", "RESULT", new ValueList { Oid = "VL.RESULT" });
        var (rules, transformer) = ModelChecks(study, ["DD0057", "DD0058"]);
        rules.ValidateMethods(); rules.ValidateComments(); rules.ValidateItemGroupAndItems();
        var diagnostics = transformer.GetDiagnostics();
        Assert.Equal(3, diagnostics.Count(diagnostic => diagnostic.Rule.Id == "DD0057"));
        Assert.Equal("MISSINGLABEL", Assert.Single(diagnostics, diagnostic => diagnostic.Rule.Id == "DD0058").Values["Variable Name"]);
    }

    [Theory]
    [InlineData(false, false, false, 1)]
    [InlineData(true, false, false, 0)]
    [InlineData(false, true, false, 0)]
    [InlineData(false, false, true, 0)]
    public void Define21ExpectedCodelistsRespectNoDataAndValueLevelAlternatives(bool groupNoData, bool itemNoData, bool valueLevelCodelist, int expected)
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, """
                <ODM xmlns="http://www.cdisc.org/ns/odm/v1.3"><Study><MetaDataVersion>
                  <ItemGroupDef OID="IG.DM" Name="DM"><ItemRef ItemOID="IT.DM.SEX"/></ItemGroupDef>
                  <ItemDef OID="IT.DM.SEX" Name="SEX"><CodeListRef CodeListOID="CL.SEX"/></ItemDef>
                </MetaDataVersion></Study></ODM>
                """);
            var metadata = DefineMetadata.V2_1;
            var document = XDocument.Parse($"<ODM xmlns='{metadata.Namespaces.OdmUri}' xmlns:def='{metadata.Namespaces.DefUri}'><Study><MetaDataVersion><def:Standards><def:Standard OID='STD.IG' Name='SDTMIG' Type='IG' Version='3.4'/></def:Standards></MetaDataVersion></Study></ODM>");
            var xpath = XPathEvaluator.NewInstance(document, metadata);
            var lookup = DefaultStandardLookup.NewInstance(metadata, new ConfigOptions { StandardFiles = new Dictionary<string, string> { ["STD.IG"] = path } }, null, null, xpath);
            var study = new Study().SetMetadata(metadata);
            var group = new ItemGroup { Name = "DM", StandardOid = "IG", HasNoDataString = groupNoData ? "Yes" : "No" };
            group.Add(new Item { Name = "SEX", HasNoDataString = itemNoData ? "Yes" : "No", ValueListOid = "VL.SEX" }); study.SetItemGroup(group);
            if (valueLevelCodelist)
            {
                var list = new ValueList { Oid = "VL.SEX", SourceItemGroupName = "DM", SourceItemName = "SEX" };
                list.Add(new Item { Name = "SEX.VL", WhereClauseOid = "WC.SEX", DictionaryOid = "DICTIONARY" }); study.SetValueList("DM", "SEX", list);
            }
            var transformer = new MessageTransformer(new SourceDetails { Name = "DEFINE", Location = "" }, RuleSet.FromMap(new Dictionary<string, Rule> { ["DD0124"] = new("DD0124", null, "Missing codelist", null, DiagnosticType.Error) }), new NoopDefineLineReader());
            new ModelRules(study, lookup, transformer).CollectObjectReferences();
            Assert.Equal(expected, transformer.GetDiagnostics().Count);
            if (expected != 0) Assert.Equal("CL.SEX", Assert.Single(transformer.GetDiagnostics()).Values["Standard Codelist Code"]);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Define21NonextensibleCodelistsFlagAnyNonblankExtendedValueAndUnknownTerms()
    {
        var standardPath = Path.GetTempFileName(); var terminologyPath = Path.GetTempFileName();
        try
        {
            File.WriteAllText(standardPath, """
                <ODM xmlns="http://www.cdisc.org/ns/odm/v1.3"><Study><MetaDataVersion>
                  <ItemDef OID="IT.DM.SEX" Name="SEX"><CodeListRef CodeListOID="CL.SEX"/></ItemDef>
                </MetaDataVersion></Study></ODM>
                """);
            File.WriteAllText(terminologyPath, """
                <ODM xmlns="http://www.cdisc.org/ns/odm/v1.3"><Study><MetaDataVersion>
                  <CodeList OID="CL.C66731.SEX" Name="Sex"><Alias Name="C66731"/><EnumeratedItem CodedValue="M"><Alias Name="C20197"/></EnumeratedItem></CodeList>
                </MetaDataVersion></Study></ODM>
                """);
            var metadata = DefineMetadata.V2_1;
            var document = XDocument.Parse($"""
                <ODM xmlns="{metadata.Namespaces.OdmUri}" xmlns:def="{metadata.Namespaces.DefUri}"><Study><MetaDataVersion><def:Standards>
                  <def:Standard OID="STD.IG" Name="SDTMIG" Type="IG" Version="3.4"/>
                  <def:Standard OID="STD.CT" Type="CT"/>
                </def:Standards></MetaDataVersion></Study></ODM>
                """);
            var lookup = DefaultStandardLookup.NewInstance(metadata, new ConfigOptions
            {
                StandardFiles = new Dictionary<string, string> { ["STD.IG"] = standardPath },
                TerminologyFiles = new Dictionary<string, string> { ["STD.CT"] = terminologyPath }
            }, null, null, XPathEvaluator.NewInstance(document, metadata));
            var study = new Study().SetMetadata(metadata);
            var group = new ItemGroup { Name = "DM", StandardOid = "IG" };
            group.Add(new Item { Name = "SEX", CodeListOid = "SEX" }); study.SetItemGroup(group);
            var list = new CodeList { Oid = "SEX", Name = "Sex", StandardOid = "CT", Code = "C66731" };
            list.Put(new CodeListItem { CodedValue = "M", Code = "C20197", ExtendedValue = "No" });
            list.Put(new CodeListItem { CodedValue = "UNKNOWN", Code = "INVALID" }); study.SetCodeList(list);
            var transformer = new MessageTransformer(new SourceDetails { Name = "DEFINE", Location = "" }, RuleSet.FromMap(new[] { "DD0132", "DD0024", "DD0034" }.ToDictionary(id => id, id => new Rule(id, null, id, null, DiagnosticType.Error))), new NoopDefineLineReader());
            new ModelRules(study, lookup, transformer).CollectObjectReferences();
            var diagnostics = transformer.GetDiagnostics();
            Assert.Equal("M", Assert.Single(diagnostics, diagnostic => diagnostic.Rule.Id == "DD0132").Values["CodedValue"]);
            Assert.Equal("UNKNOWN", Assert.Single(diagnostics, diagnostic => diagnostic.Rule.Id == "DD0024").Values["Define CodedValue"]);
            Assert.DoesNotContain(diagnostics, diagnostic => diagnostic.Rule.Id == "DD0034");
        }
        finally { File.Delete(standardPath); File.Delete(terminologyPath); }
    }

    [Fact]
    public void UnreferencedDocumentCheckAllowsMissingOptionalProgrammingCode()
    {
        var study = new Study().SetMetadata(DefineMetadata.V2_1);
        var document = new Document { Oid = "DOC.ANALYSIS", Title = "Analysis source" };
        study.SetDocument(document.Oid, document);
        var documentation = new Documentation().SetDescription(new Description().SetText("Analysis details"));
        documentation.AddDocumentReference(new DocumentReference().SetDocumentId(document.Oid));
        var result = new AnalysisResult().SetOid("AR.NO.CODE").SetDocumentation(documentation);
        var display = new ResultDisplay().SetOid("RD.DISPLAY").SetName("Analysis display").Add(result);
        study.SetResultDisplay(display.Name, display);

        var (rules, transformer) = ModelChecks(study, ["DD0078"], standardName: "SDTM-IG");
        rules.UnreferencedDocument();

        Assert.Empty(transformer.GetDiagnostics());
    }

    [Fact]
    public void NativeContentEntryInvokesModelChecksIncludingSupplementalFailures()
    {
        var study = new Study();
        var group = new ItemGroup { Name = "DM" };
        group.Add(new Item { Name = "AGE", AssignedValue = "not-numeric", DataType = "integer", Length = "1" }); study.SetItemGroup(group);
        var xpath = XPathEvaluator.NewInstance(XDocument.Parse("<ODM/>"), DefineMetadata.V2);
        var lookup = DefaultStandardLookup.NewInstance(DefineMetadata.V2, new ConfigOptions(), DefaultStandard.NewInstance(XDocument.Parse("<ODM/>"), "SDTM-IG", "3.4"), null, xpath);
        var transformer = new MessageTransformer(new SourceDetails { Name = "DEFINE", Location = "" }, RuleSet.FromMap(new Dictionary<string, Rule> { ["DD0145"] = new("DD0145", null, "Invalid assigned value", null, DiagnosticType.Error) }), new NoopDefineLineReader());
        var validator = new Pinnacle21.Define.Validator.Content.ContentValidator(lookup, transformer);
        validator.ValidateStudy(study);
        Assert.Empty(validator.RuleErrors);
        Assert.Equal("not-numeric", Assert.Single(transformer.GetDiagnostics()).Values["Assigned Value"]);
    }

    [Fact]
    public void ModelRuleExceptionsFailBothContentEntriesAndDoNotLeakIntoTheNextRun()
    {
        var study = new Study();
        study.SetItemGroup(new ItemGroup());
        var lookup = DefaultStandardLookup.NewInstance(DefineMetadata.V2, new ConfigOptions(),
            DefaultStandard.NewInstance(XDocument.Parse("<ODM/>"), "SDTM-IG", "3.4"), null,
            XPathEvaluator.NewInstance(XDocument.Parse("<ODM/>"), DefineMetadata.V2));
        using var reader = new NoopDefineLineReader();
        var rules = new Dictionary<string, Rule>();
        var transformer = new MessageTransformer(new SourceDetails { Name = "DEFINE", Location = "" }, RuleSet.FromMap(rules), reader);
        var validator = new Pinnacle21.Define.Validator.Content.ContentValidator(lookup, transformer);

        var exception = Assert.Throws<InvalidOperationException>(() => validator.ValidateStudy(study));
        var aggregate = Assert.IsType<AggregateException>(exception.InnerException);
        Assert.Contains(aggregate.InnerExceptions, cause => cause is NullReferenceException);
        Assert.NotEmpty(validator.RuleErrors);
        Assert.Throws<InvalidOperationException>(() => new DefineContentValidator().Validate(study, lookup, rules));

        validator.ValidateStudy(new Study());
        Assert.Empty(validator.RuleErrors);
    }

    [Fact]
    public void DatasetChecksReportDuplicateOrderNumbersAndExactYesNoValues()
    {
        var study = new Study();
        var group = new ItemGroup { Name = "DM", IsRepeating = "yes", IsReferenceData = "no" };
        group.Add(new Item { Name = "A", Order = "1", Mandatory = "yes" });
        group.Add(new Item { Name = "B", Order = "1", Mandatory = "Yes" });
        group.Add(new Item { Name = "C", Order = "01", Mandatory = "No" });
        study.SetItemGroup(group);
        var (rules, transformer) = ModelChecks(study, ["OD0042", "OD0072", "OD0073", "OD0074", "DD0040", "DD0054"], standardName: "SDTM-IG");
        rules.ValidateItemGroupAndItems();
        var diagnostics = transformer.GetDiagnostics();
        foreach (var id in new[] { "OD0042", "OD0072", "OD0073", "OD0074", "DD0040", "DD0054" }) Assert.Single(diagnostics, diagnostic => diagnostic.Rule.Id == id);
        Assert.Equal("B", diagnostics.Single(diagnostic => diagnostic.Rule.Id == "OD0042").Values["Variable Name"]);
    }

    [Fact]
    public void DateFormatValidationAppliesToExternalVariableAndValueLevelButNotCdisc()
    {
        var study = new Study();
        var group = new ItemGroup { Name = "LB" };
        group.Add(new Item { Name = "RESULT", Format = "yyyy-MM-ddTHH:mm", ValueListOid = "VL.RESULT" }); study.SetItemGroup(group);
        var list = new ValueList { Oid = "VL.RESULT", SourceItemGroupName = "LB", SourceItemName = "RESULT" };
        list.Add(new Item { Name = "ALT", Format = "VVV", WhereClauseOid = "WC.ALT" });
        list.Add(new Item { Name = "AST", Format = "ppH", WhereClauseOid = "WC.AST" }); study.SetValueList("LB", "RESULT", list);
        var (rules, transformer) = ModelChecks(study, ["DX0016"], standardName: "Non-CDISC");
        rules.ValidateDateFormats();
        Assert.Equal(2, transformer.GetDiagnostics().Count);
        Assert.Contains(transformer.GetDiagnostics(), diagnostic => diagnostic.Values.ContainsKey("Where Clause"));
        var (cdiscRules, cdiscTransformer) = ModelChecks(study, ["DX0016"], standardName: "SDTM-IG");
        cdiscRules.ValidateDateFormats();
        Assert.Empty(cdiscTransformer.GetDiagnostics());
    }

    [Fact]
    public void MissingParentOriginAndDataTypeAreSatisfiedByCompleteValueLevelMetadata()
    {
        var study = new Study();
        var group = new ItemGroup { Name = "LB" };
        // Java initializes value-level caches during the first origin check.
        group.Add(new Item { Name = "USUBJID", Origin = "Assigned", DataType = "text" });
        group.Add(new Item { Name = "LBORRES", ValueListOid = "VL.LB" }); study.SetItemGroup(group);
        var list = new ValueList { Oid = "VL.LB", SourceItemGroupName = "LB", SourceItemName = "LBORRES" };
        list.Add(new Item { Name = "ALT", WhereClauseOid = "WC.ALT", Origin = "Assigned", DataType = "text" });
        study.SetValueList("LB", "LBORRES", list);
        var (rules, transformer) = ModelChecks(study, ["DD0072", "OD0075"], standardName: "SDTM-IG");
        rules.ValidateItemGroupAndItems();
        Assert.Empty(transformer.GetDiagnostics());
        list.Add(new Item { Name = "AST", WhereClauseOid = "WC.AST" });
        var (incompleteRules, incompleteTransformer) = ModelChecks(study, ["DD0072", "OD0075"], standardName: "SDTM-IG");
        incompleteRules.ValidateItemGroupAndItems();
        var diagnostics = incompleteTransformer.GetDiagnostics();
        Assert.Equal(2, diagnostics.Count(diagnostic => diagnostic.Rule.Id == "DD0072"));
        Assert.Equal(2, diagnostics.Count(diagnostic => diagnostic.Rule.Id == "OD0075"));
    }

    [Theory]
    [InlineData("float", "-0.25", false)]
    [InlineData("float", ".5", false)]
    [InlineData("float", "1.", true)]
    [InlineData("float", "1e3", true)]
    [InlineData("float", "NaN", true)]
    [InlineData("integer", "+1", true)]
    [InlineData("integer", "١", true)]
    [InlineData("integer", "-12", false)]
    [InlineData("integer", "1\n", false)]
    [InlineData("integer", "1\r\n", false)]
    [InlineData("integer", "1\r", false)]
    [InlineData("integer", "1\u2028", false)]
    [InlineData("integer", "1\u2029", false)]
    [InlineData("integer", "1\u0085", false)]
    [InlineData("integer", "1\n\n", true)]
    [InlineData("text", "non-numeric", false)]
    public void AssignedValueChecksUseJavaFindAnchorsAndStrictNumericSyntax(string type, string value, bool invalid)
    {
        var group = new ItemGroup { Name = "LB" };
        var item = new Item { Name = "LBORRES", DataType = type, AssignedValue = value };
        var (rules, transformer) = ModelChecks(new Study(), ["DD0145"]);
        rules.CheckAssignedValue(group, item, null);
        Assert.Equal(invalid ? 1 : 0, transformer.GetDiagnostics().Count);
    }

    [Theory]
    [InlineData(null, null, null, "DD0035")]
    [InlineData("", null, null, "DD0035")]
    [InlineData(null, "1", null, "DD0037")]
    [InlineData(null, "", "3", "DD0037")]
    [InlineData(null, "1", "3", null)]
    [InlineData("5", null, null, null)]
    [InlineData("", "", "3", null)]
    public void CrfPageChecksPreserveNullVersusBlankAndPartialRangeBranches(string? pages, string? first, string? last, string? expected)
    {
        var study = new Study();
        var group = new ItemGroup { Name = "LB" };
        group.Add(new Item { Name = "LBORRES", Origin = "CRF", Pages = pages, FirstPage = first, LastPage = last, Id = 31 }); study.SetItemGroup(group);
        var (rules, transformer) = ModelChecks(study, ["DD0035", "DD0037"], standardName: "SDTM-IG");
        rules.ValidateItemGroupAndItems();
        if (expected is null) Assert.Empty(transformer.GetDiagnostics());
        else
        {
            var diagnostic = Assert.Single(transformer.GetDiagnostics());
            Assert.Equal(expected, diagnostic.Rule.Id);
            Assert.Equal(expected == "DD0035" ? 31 : null, diagnostic.Locator?.Id);
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Yes")]
    [InlineData("No")]
    public void OptionalReferenceDataFlagDoesNotFailWhenAbsentOrValid(string? value)
    {
        var study = new Study(); study.SetItemGroup(new ItemGroup { Name = "LB", IsReferenceData = value });
        var (rules, transformer) = ModelChecks(study, ["OD0073"], standardName: "SDTM-IG");
        rules.ValidateItemGroupAndItems();
        Assert.Empty(transformer.GetDiagnostics());
    }

    [Fact]
    public void DatasetFlagsSkipNonCdiscButMandatoryStillReportsItsExactValue()
    {
        var study = new Study();
        var group = new ItemGroup { Name = "LB", IsRepeating = "yes", IsReferenceData = "no" };
        group.Add(new Item { Name = "RESULT", Mandatory = "yes", Id = 13 }); study.SetItemGroup(group);
        var (rules, transformer) = ModelChecks(study, ["OD0072", "OD0073", "OD0074"], standardName: "Non-CDISC");
        rules.ValidateItemGroupAndItems();
        var diagnostic = Assert.Single(transformer.GetDiagnostics());
        Assert.Equal("OD0074", diagnostic.Rule.Id);
        Assert.Equal("yes", diagnostic.Values["Mandatory"]);
        Assert.Equal(13, diagnostic.Locator?.Id);
    }

    [Fact]
    public void DuplicateValueLevelOrdersAreReportedOncePerUsageDuringMetadataCollection()
    {
        var study = new Study();
        var group = new ItemGroup { Name = "LB" }; group.Add(new Item { Oid = "LB.RESULT", Name = "RESULT", ValueListOid = "VL.RESULT", Origin = "Assigned", DataType = "text" }); study.SetItemGroup(group);
        var list = new ValueList { Oid = "VL.RESULT", SourceItemGroupName = "LB", SourceItemName = "RESULT" };
        list.Add(new Item { Name = "ALT", Order = "1", WhereClauseOid = "WC.ALT" });
        list.Add(new Item { Name = "AST", Order = "1", WhereClauseOid = "WC.AST" });
        list.Add(new Item { Name = "BILI", Order = "01", WhereClauseOid = "WC.BILI" }); study.SetValueList("LB", "RESULT", list);
        study.SetWhereClause("WC.AST", new WhereClause().Add(new RangeCheck { ItemOid = "TESTCD", Comparator = "EQ" }.AddValue("AST")));
        var (rules, transformer) = ModelChecks(study, ["OD0042"]);
        rules.ValidateItemGroupAndItems();
        var diagnostic = Assert.Single(transformer.GetDiagnostics());
        Assert.Equal("VL.RESULT", diagnostic.Values["ValueList Name"]);
        Assert.Equal("RESULT", diagnostic.Values["Variable Name"]);
        Assert.Equal(study.GetWhereClause("WC.AST")!.ToString(), diagnostic.Values["Where Clause"]);
    }

    [Fact]
    public void MissingDataTypesPreserveJavaCacheInitializationOrder()
    {
        var study = new Study(); var group = new ItemGroup { Name = "LB" };
        group.Add(new Item { Name = "FIRST" }); group.Add(new Item { Name = "SECOND" }); study.SetItemGroup(group);
        var (rules, transformer) = ModelChecks(study, ["OD0075"]);
        rules.ValidateDataType(group, group.GetItem("FIRST")!, null);
        Assert.Empty(transformer.GetDiagnostics());
        rules.ValidateItemGroupAndItems();
        Assert.Equal("SECOND", Assert.Single(transformer.GetDiagnostics()).Values["Variable Name"]);
        rules.ValidateDataType(group, group.GetItem("FIRST")!, null);
        Assert.Equal(2, transformer.GetDiagnostics().Count);
    }

    [Fact]
    public void ValueLevelDataTypesInheritParentButLengthsAndSignificantDigitsDoNot()
    {
        var study = new Study();
        var group = new ItemGroup { Name = "LB" }; group.Add(new Item { Name = "RESULT", DataType = "float", Length = "8", SignificantDigits = "3", ValueListOid = "VL.RESULT" }); study.SetItemGroup(group);
        var list = new ValueList { Oid = "VL.RESULT", SourceItemGroupName = "LB", SourceItemName = "RESULT" };
        list.Add(new Item { Name = "ALT", WhereClauseOid = "WC.ALT", Length = "8", SignificantDigits = "3" });
        list.Add(new Item { Name = "AST", WhereClauseOid = "WC.AST", DataType = "float" }); study.SetValueList("LB", "RESULT", list);
        var (rules, transformer) = ModelChecks(study, ["OD0075", "DD0068", "DD0069", "OD0070", "OD0071"]);
        rules.ValidateItemGroupAndItems();
        var diagnostics = transformer.GetDiagnostics();
        Assert.DoesNotContain(diagnostics, diagnostic => diagnostic.Rule.Id == "OD0075");
        foreach (var id in new[] { "DD0068", "DD0069", "OD0070", "OD0071" }) Assert.Single(diagnostics, diagnostic => diagnostic.Rule.Id == id);
        Assert.All(diagnostics, diagnostic => Assert.Equal("RESULT", diagnostic.Values["Variable Name"]));
    }

    [Fact]
    public void SdtmDayAndIdentifierOriginsKeepCaseSensitivityAndRequiredOriginMetadata()
    {
        var study = new Study();
        var group = new ItemGroup { Name = "LB" };
        group.Add(new Item { Name = "lbdy", Origin = "Assigned" });
        group.Add(new Item { Name = "DOMAIN", Origin = "Protocol" });
        group.Add(new Item { Name = "RDOMAIN", Origin = "Protocol" });
        group.Add(new Item { Name = "STUDYID", Origin = "Assigned" }); study.SetItemGroup(group);
        var (rules, transformer) = ModelChecks(study, ["DD0105", "DD0106", "DD0107", "DD0108"], standardName: "SDTM-IG");
        rules.ValidateItemGroupAndItems();
        var diagnostics = transformer.GetDiagnostics();
        foreach (var id in new[] { "DD0105", "DD0106", "DD0107", "DD0108" }) Assert.Single(diagnostics, diagnostic => diagnostic.Rule.Id == id);
        Assert.Equal("Derived", diagnostics.Single(diagnostic => diagnostic.Rule.Id == "DD0105").Values["Required Origin"]);
        Assert.Equal("Assigned", diagnostics.Single(diagnostic => diagnostic.Rule.Id == "DD0105").Values["Current Origin"]);
    }

    [Theory]
    [InlineData("2.0.0", "SEND-IG", "DERIVED")]
    [InlineData("2.1.0", "SENDIG", "Derived")]
    public void SendDerivedOriginsRequireMethodsWithVersionSpecificSpelling(string version, string standardName, string origin)
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "<ODM/>");
            var metadata = DefineMetadata.Parse(version)!;
            var study = new Study().SetMetadata(metadata);
            var group = new ItemGroup { Name = "LB", StandardOid = "IG" }; group.Add(new Item { Name = "LBORRES", Origin = origin }); study.SetItemGroup(group);
            var xpath = XPathEvaluator.NewInstance(XDocument.Parse($"<ODM xmlns='{metadata.Namespaces.OdmUri}' xmlns:def='{metadata.Namespaces.DefUri}'><Study><MetaDataVersion><def:Standards><def:Standard OID='STD.IG' Name='{standardName}' Type='IG' Version='3.1'/></def:Standards></MetaDataVersion></Study></ODM>"), metadata);
            var lookup = DefaultStandardLookup.NewInstance(metadata, new ConfigOptions { StandardFiles = new Dictionary<string, string> { ["STD.IG"] = path } }, DefaultStandard.NewInstance(XDocument.Parse("<ODM/>"), standardName, "3.1"), null, xpath);
            var ids = new[] { "DD0042", "DD0073" };
            var transformer = new MessageTransformer(new SourceDetails { Name = "DEFINE", Location = "" }, RuleSet.FromMap(ids.ToDictionary(id => id, id => new Rule(id, null, id, null, DiagnosticType.Error))), new NoopDefineLineReader());
            new ModelRules(study, lookup, transformer).ValidateItemGroupAndItems();
            Assert.Equal("DD0042", Assert.Single(transformer.GetDiagnostics()).Rule.Id);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void SendDerivedMethodChecksUseJavaDefaultCultureUppercase()
    {
        var previous = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo("tr-TR");
            var study = new Study(); var group = new ItemGroup { Name = "LB" };
            group.Add(new Item { Name = "FIRST", Origin = "DERIVED", Id = 71 });
            group.Add(new Item { Name = "SECOND", Origin = "DERİVED", Id = 72 }); study.SetItemGroup(group);
            var (rules, transformer) = ModelChecks(study, ["DD0042"], standardName: "SEND-IG");
            rules.ValidateItemGroupAndItems();
            var diagnostic = Assert.Single(transformer.GetDiagnostics());
            Assert.Equal(72, diagnostic.Locator?.Id);
            Assert.Equal("SECOND", diagnostic.Values["Variable Name"]);
        }
        finally { System.Globalization.CultureInfo.CurrentCulture = previous; }
    }

    [Fact]
    public void NonCdiscCodeDecodeChecksRejectDuplicateEqualityKeysButIgnoreNonEqualityAndDictionaries()
    {
        var standard = XDocument.Parse("""
            <ODM xmlns="http://www.cdisc.org/ns/odm/v1.3" xmlns:val="http://www.opencdisc.org/schema/validator"><Study><MetaDataVersion><ItemDef OID="IT.LB.TESTCD" Name="TESTCD" val:DecodedVariable="TEST"/></MetaDataVersion></Study></ODM>
            """);
        var study = new Study(); var group = new ItemGroup { Name = "LB" };
        group.Add(new Item { Name = "TESTCD", CodeListOid = "DICTIONARY" }); group.Add(new Item { Name = "TEST" }); group.Add(new Item { Name = "RESULT", ValueListOid = "VL.RESULT" }); study.SetItemGroup(group);
        study.SetDictionary("DICTIONARY", new Pinnacle21.Define.Models.Dictionary { Oid = "DICTIONARY" });
        var codes = new CodeList { Oid = "DICTIONARY" }; codes.Put(new CodeListItem { CodedValue = "ALT", DecodedValue = "Alanine" }); study.SetCodeList(codes);
        var list = new ValueList { Oid = "VL.RESULT", SourceItemGroupName = "LB", SourceItemName = "RESULT" }; list.Add(new Item { Name = "ALT", WhereClauseOid = "WC" }); study.SetValueList("LB", "RESULT", list);
        study.SetWhereClause("WC", new WhereClause().Add(new RangeCheck { ItemOid = "TESTCD", Comparator = "EQ" }.AddValue("UNKNOWN")));
        var (rules, transformer) = ModelChecks(study, ["DD0151", "DD0152"], standardName: "Non-CDISC", standardDocument: standard);
        rules.ValidateItemGroupAndItems(); Assert.Empty(transformer.GetDiagnostics());
        study.SetWhereClause("WC", new WhereClause().Add(new RangeCheck { ItemOid = "TESTCD", Comparator = "IN" }.AddValue("UNKNOWN")).Add(new RangeCheck { ItemOid = "TEST", Comparator = "EQ" }.AddValue("Wrong")));
        rules.ValidateItemGroupAndItems(); Assert.Empty(transformer.GetDiagnostics());
        study.SetWhereClause("WC", new WhereClause().Add(new RangeCheck { ItemOid = "TESTCD", Comparator = "EQ" }.AddValue("ALT")).Add(new RangeCheck { ItemOid = "TESTCD", Comparator = "EQ" }.AddValue("AST")));
        Assert.Throws<ArgumentException>(rules.ValidateItemGroupAndItems);
    }

    [Fact]
    public void DatasetPurposeAndClassChecksUseStandardDefaultsAndRejectSplitTrialDesign()
    {
        var study = new Study();
        study.SetItemGroup(new ItemGroup { Name = "LB", Purpose = "Analysis", Category = "UNKNOWN" });
        study.SetItemGroup(new ItemGroup { Name = "TVCO", Purpose = "Tabulation", Category = "TRIAL DESIGN" });
        study.SetItemGroup(new ItemGroup { Name = "LBCO", Purpose = "Tabulation", Category = "FINDINGS" });
        study.SetItemGroup(new ItemGroup { Name = "SUPPLBCO", Purpose = "Tabulation", Category = "RELATIONSHIP" });
        var (rules, transformer) = ModelChecks(study, ["DD0053", "DD0055", "DD0114"], standardName: "SDTM-IG");
        rules.ValidateItemGroupAndItems();
        var diagnostics = transformer.GetDiagnostics();
        foreach (var id in new[] { "DD0053", "DD0055", "DD0114" }) Assert.Single(diagnostics, diagnostic => diagnostic.Rule.Id == id);
        Assert.Equal("TVCO", diagnostics.Single(diagnostic => diagnostic.Rule.Id == "DD0114").Values["Dataset"]);
    }

    [Fact]
    public void DefineTerminologyOverridesDatasetPurposeClassAndOriginDefaults()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, """
                <ODM xmlns="http://www.cdisc.org/ns/odm/v1.3"><Study><MetaDataVersion>
                  <CodeList OID="CL.C1.SDTMIGPR"><EnumeratedItem CodedValue="Custom Purpose"/></CodeList>
                  <CodeList OID="CL.C2.SDTMIGOC"><EnumeratedItem CodedValue="Custom Class"/></CodeList>
                  <CodeList OID="CL.C3.SDTMIGOT"><EnumeratedItem CodedValue="Custom Origin"/></CodeList>
                </MetaDataVersion></Study></ODM>
                """);
            var config = new ConfigOptions(); config.SetProperty("DefineXMLTerminology", path);
            var lookup = DefaultStandardLookup.NewInstance(DefineMetadata.V2, config, DefaultStandard.NewInstance(XDocument.Parse("<ODM/>"), "SDTM-IG", "3.4"), null, XPathEvaluator.NewInstance(XDocument.Parse("<ODM/>"), DefineMetadata.V2));
            var study = new Study(); var group = new ItemGroup { Name = "LB", Purpose = "Custom Purpose", Category = "Custom Class" };
            var item = new Item { Name = "LBORRES", Origin = "Custom Origin" }; group.Add(item); study.SetItemGroup(group);
            var ids = new[] { "DD0053", "DD0055", "DD0073" };
            var transformer = new MessageTransformer(new SourceDetails { Name = "DEFINE", Location = "" }, RuleSet.FromMap(ids.ToDictionary(id => id, id => new Rule(id, null, id, null, DiagnosticType.Error))), new NoopDefineLineReader());
            new ModelRules(study, lookup, transformer).ValidateItemGroupAndItems();
            Assert.Empty(transformer.GetDiagnostics());
            group.Purpose = "Tabulation"; group.Category = "FINDINGS"; item.Origin = "Assigned";
            new ModelRules(study, lookup, transformer).ValidateItemGroupAndItems();
            foreach (var id in ids) Assert.Single(transformer.GetDiagnostics(), diagnostic => diagnostic.Rule.Id == id);
            File.WriteAllText(path, "<ODM/>");
            var emptyLookup = DefaultStandardLookup.NewInstance(DefineMetadata.V2, config, lookup.DefaultStandard, null, XPathEvaluator.NewInstance(XDocument.Parse("<ODM/>"), DefineMetadata.V2));
            var emptyTransformer = new MessageTransformer(new SourceDetails { Name = "DEFINE", Location = "" }, RuleSet.FromMap(ids.ToDictionary(id => id, id => new Rule(id, null, id, null, DiagnosticType.Error))), new NoopDefineLineReader());
            new ModelRules(study, emptyLookup, emptyTransformer).ValidateItemGroupAndItems();
            Assert.Empty(emptyTransformer.GetDiagnostics());
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void ValueLevelTypeChecksUseJavaCastMatrixAndKeepMissingTypesInSeparateRule()
    {
        var study = new Study(); var group = new ItemGroup { Name = "LB" };
        group.Add(new Item { Name = "RESULT", DataType = "datetime" }); group.Add(new Item { Name = "MISSING" }); group.Add(new Item { Name = "EMPTY", DataType = "" }); study.SetItemGroup(group);
        var list = new ValueList { Oid = "VL.RESULT", SourceItemGroupName = "LB", SourceItemName = "RESULT" };
        foreach (var type in new[] { "partialDatetime", "date", "partialDate", "time", "partialTime", "integer" }) list.Add(new Item { Name = type, DataType = type, WhereClauseOid = type });
        list.Add(new Item { Name = "UNSPECIFIED", WhereClauseOid = "UNSPECIFIED" }); study.SetValueList("LB", "RESULT", list);
        var (rules, transformer) = ModelChecks(study, ["DX5016", "DX5017"]);
        rules.ValidateValueLevelType(); rules.ValidateVariableDataTypeIsNotNull();
        var diagnostics = transformer.GetDiagnostics();
        Assert.Equal("RESULT", Assert.Single(diagnostics, diagnostic => diagnostic.Rule.Id == "DX5016").Values["Variable Name"]);
        Assert.Equal("MISSING", Assert.Single(diagnostics, diagnostic => diagnostic.Rule.Id == "DX5017").Values["Variable Name"]);
    }

    [Fact]
    public void TimeVariableDataTypesCheckOnlyCaseSensitiveParentSuffixesAndSkipAdam()
    {
        var study = new Study(); var group = new ItemGroup { Name = "LB" };
        group.Add(new Item { Name = "LBDTC", DataType = "text" }); group.Add(new Item { Name = "LBDUR", DataType = "durationDatetime" }); group.Add(new Item { Name = "lbendtc", DataType = "text" }); group.Add(new Item { Name = "VALUE.DTC", DataType = "text", WhereClauseOid = "WC" }); study.SetItemGroup(group);
        var (rules, transformer) = ModelChecks(study, ["DD0149"]);
        rules.ValidateTimeVariableDataType();
        Assert.Equal("LBDTC", Assert.Single(transformer.GetDiagnostics()).Values["Variable"]);
        var (adamRules, adamTransformer) = ModelChecks(study, ["DD0149"], standardName: "ADaM-IG");
        adamRules.ValidateTimeVariableDataType(); Assert.Empty(adamTransformer.GetDiagnostics());
    }

    [Theory]
    [InlineData("SDTMIG", "SDTM", false)]
    [InlineData("SDTMIG", "ADaM", true)]
    [InlineData("ADaMIG", "SDTM", false)]
    [InlineData("ADaMIG", "ADaM", false)]
    [InlineData("ADaMIG", "adam", true)]
    [InlineData("SENDIG-AR", "SEND-AR", true)]
    [InlineData("SENDIG-AR", "SEND", false)]
    [InlineData("SENDIG", "SENDSEND", true)]
    [InlineData("SENDIG", "SEND", false)]
    public void ExpectedStandardsUseExactTerminologyAndOnlyPrefixSendImplementationGuides(string name, string publishingSet, bool invalid)
    {
        var study = new Study().SetMetadata(DefineMetadata.V2_1);
        study.SetStandard("IG", new Pinnacle21.Define.Models.Standard { Oid = "IG", Type = "IG", Name = name });
        study.SetStandard("CT", new Pinnacle21.Define.Models.Standard { Oid = "CT", Type = "CT", PublishingSet = publishingSet });
        var (rules, transformer) = ModelChecks(study, ["DD0150"], standardName: name);
        rules.ExpectedStandardsProvided();
        Assert.Equal(invalid ? 1 : 0, transformer.GetDiagnostics().Count);
    }

    [Fact]
    public void StandardNameSubclassAndStatusRulesUseDefineTerminologyAndVersion21Gates()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, """
                <ODM xmlns="http://www.cdisc.org/ns/odm/v1.3"><Study><MetaDataVersion>
                  <CodeList OID="CL.C1.CTSTDNAM"><EnumeratedItem CodedValue="CDISC/NCI"/></CodeList>
                  <CodeList OID="CL.C2.CTSTDTYP"><EnumeratedItem CodedValue="SDTM"/></CodeList>
                  <CodeList OID="CL.C3.IGSTDNAM"><EnumeratedItem CodedValue="SDTMIG"/></CodeList>
                  <CodeList OID="CL.C4.STDSTAT"><EnumeratedItem CodedValue="Final"/></CodeList>
                  <CodeList OID="CL.C5.CSCCLMAP"><CodeListItem CodedValue="FINDINGS"><Decode><TranslatedText>CL.SUBCLASS</TranslatedText></Decode></CodeListItem></CodeList>
                  <CodeList OID="CL.C6.SUBCLASS"><EnumeratedItem CodedValue="Laboratory"/></CodeList>
                </MetaDataVersion></Study></ODM>
                """);
            var config = new ConfigOptions(); config.SetProperty("DefineXMLTerminology", path);
            foreach (var metadata in new[] { DefineMetadata.V2, DefineMetadata.V2_1 })
            {
                var study = new Study().SetMetadata(metadata);
                study.SetStandard("IG", new Pinnacle21.Define.Models.Standard { Oid = "IG", Type = "IG", Name = "Incorrect", Status = "Invalid" });
                study.SetStandard("CT", new Pinnacle21.Define.Models.Standard { Oid = "CT", Type = "CT", Name = "Other", PublishingSet = "Invalid", Status = "final" });
                study.SetStandard("ABSENT", new Pinnacle21.Define.Models.Standard { Oid = "ABSENT", Type = "CT", Name = "CDISC/NCI", Status = " " });
                var group = new ItemGroup { Name = "LB", Category = "FINDINGS" }; group.Subcategories.AddRange(["Laboratory", "Unknown"]); study.SetItemGroup(group);
                var lookup = DefaultStandardLookup.NewInstance(metadata, config, null, null, XPathEvaluator.NewInstance(XDocument.Parse("<ODM/>"), metadata));
                var ids = new[] { "DD0021", "DD0140", "DD0141" };
                var transformer = new MessageTransformer(new SourceDetails { Name = "DEFINE", Location = "" }, RuleSet.FromMap(ids.ToDictionary(id => id, id => new Rule(id, null, id, null, DiagnosticType.Error))), new NoopDefineLineReader());
                var rules = new ModelRules(study, lookup, transformer);
                rules.CheckValidStandardNames(); rules.CheckValidSubclass(); rules.CheckValidStandardStatus();
                var diagnostics = transformer.GetDiagnostics();
                Assert.Equal(metadata.SupportsMultipleStandards ? 3 : 0, diagnostics.Count(diagnostic => diagnostic.Rule.Id == "DD0021"));
                Assert.Equal(metadata.SupportsMultipleStandards ? 1 : 0, diagnostics.Count(diagnostic => diagnostic.Rule.Id == "DD0140"));
                Assert.Equal(metadata.SupportsMultipleStandards ? 1 : 0, diagnostics.Count(diagnostic => diagnostic.Rule.Id == "DD0141"));
                if (metadata.SupportsMultipleStandards) Assert.Equal("IG", diagnostics.Single(diagnostic => diagnostic.Rule.Id == "DD0141").Values["Standard OID"]);
            }
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void FatestcdUsesStandardEventsInterventionsLabelsWhenTerminologyIsUnavailable()
    {
        var standard = XDocument.Parse("""
            <ODM xmlns="http://www.cdisc.org/ns/odm/v1.3" xmlns:def="http://www.cdisc.org/ns/def/v2.0"><Study><MetaDataVersion>
              <ItemGroupDef Name="EVENTS" def:Class="EVENTS"><ItemRef ItemOID="IT.EVENTS.TERM"/></ItemGroupDef>
              <ItemDef OID="IT.EVENTS.TERM" Name="--TERM"><Description><TranslatedText>Reported Term</TranslatedText></Description></ItemDef>
            </MetaDataVersion></Study></ODM>
            """);
        var study = new Study();
        var group = new ItemGroup { Name = "FA" }; group.Add(new Item { Name = "FATESTCD", Origin = "Assigned", CodeListOid = "FATESTCD" }); study.SetItemGroup(group);
        var list = new CodeList { Oid = "FATESTCD", Name = "FA Test Code" };
        list.Put(new CodeListItem { CodedValue = "TERM", DecodedValue = "Incorrect" });
        list.Put(new CodeListItem { CodedValue = "UNKNOWN", DecodedValue = "Not in standard" }); study.SetCodeList(list);
        var (rules, transformer) = ModelChecks(study, ["DD0116"], standardName: "SDTM-IG", standardDocument: standard);
        rules.ValidateItemGroupAndItems();
        var diagnostic = Assert.Single(transformer.GetDiagnostics());
        Assert.Equal("TERM", diagnostic.Values["Coded Value"]);
        Assert.Equal("Reported Term", diagnostic.Values["Expected Decoded Value"]);
    }

    [Theory]
    [InlineData("interventions", false)]
    [InlineData("INTERVENTIONS", true)]
    [InlineData("events", true)]
    public void StandardEventClassUsesJavaDefaultCultureUppercase(string category, bool found)
    {
        var previous = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo("tr-TR");
            var standard = DefaultStandard.NewInstance(XDocument.Parse($"""
                <ODM xmlns="http://www.cdisc.org/ns/odm/v1.3"><Study><MetaDataVersion>
                  <ItemGroupDef Name="EVENTS" Class="{category}"><ItemRef ItemOID="IT.EVENTS.TERM"/></ItemGroupDef>
                  <ItemDef OID="IT.EVENTS.TERM" Name="--TERM"><Description><TranslatedText>Reported Term</TranslatedText></Description></ItemDef>
                </MetaDataVersion></Study></ODM>
                """), "SDTM-IG", "3.4");
            var term = new CodeListItem { CodedValue = "TERM" };
            Assert.Equal(found, standard.IsEventsOrInterventionsVariable(term));
            Assert.Equal(found, standard.GetVariableFromEventsOrInterventions(term) is not null);
        }
        finally { System.Globalization.CultureInfo.CurrentCulture = previous; }
    }

    [Fact]
    public void StandardsRetainUnnamedGroupsAndMissingOidDefinitionsAsDistinctCacheKeys()
    {
        var standard = DefaultStandard.NewInstance(XDocument.Parse("""
            <ODM xmlns="http://www.cdisc.org/ns/odm/v1.3"><Study><MetaDataVersion>
              <ItemGroupDef OID="IG.UNNAMED"><ItemRef/></ItemGroupDef>
              <ItemGroupDef OID="IG.EMPTY" Name=""><ItemRef ItemOID=""/></ItemGroupDef>
              <ItemDef Name="NULL-OID"><Description><TranslatedText>Missing</TranslatedText></Description></ItemDef>
              <ItemDef OID="" Name="EMPTY-OID"><Description><TranslatedText>Empty</TranslatedText></Description></ItemDef>
            </MetaDataVersion></Study></ODM>
            """), "SDTM-IG", "3.4");
        var unnamed = standard.GetItemGroupByName(null);
        var empty = standard.GetItemGroupByName("");
        Assert.NotNull(unnamed); Assert.NotNull(empty); Assert.NotSame(unnamed, empty);
        Assert.Null(unnamed.Name); Assert.Equal("", empty.Name);
        Assert.Equal("NULL-OID", Assert.Single(unnamed.GetItems()).Name);
        Assert.Equal("EMPTY-OID", Assert.Single(empty.GetItems()).Name);
        Assert.Same(unnamed, standard.GetItemGroupByName(null));
    }

    [Fact]
    public void MissingStandardVariableDoesNotPrimeReferenceCacheOrChangeEventLookup()
    {
        var standard = DefaultStandard.NewInstance(XDocument.Parse("""
            <ODM xmlns="http://www.cdisc.org/ns/odm/v1.3"><Study><MetaDataVersion>
              <ItemGroupDef Name="EVENTS" Class="EVENTS"><ItemRef ItemOID="IT.SHARED.TERM"/></ItemGroupDef>
              <ItemGroupDef Name="FINDINGS" Class="FINDINGS"><ItemRef ItemOID="IT.SHARED.TERM"/></ItemGroupDef>
              <ItemDef OID="IT.SHARED.TERM" Name="--TERM"><Description><TranslatedText>Reported Term</TranslatedText></Description></ItemDef>
            </MetaDataVersion></Study></ODM>
            """), "SDTM-IG", "3.4");
        Assert.Null(standard.GetVariableFromItemGroup(new ItemGroup { Name = "DM" }, new Item { Name = "MISSING" }));
        Assert.Equal("Reported Term", standard.GetVariableFromEventsOrInterventions(new CodeListItem { CodedValue = "TERM" })?.Label);
        Assert.NotNull(standard.GetVariableFromItemGroup(new ItemGroup { Name = "DM" }, new Item { Name = "--TERM" }));
        Assert.Null(standard.GetVariableFromEventsOrInterventions(new CodeListItem { CodedValue = "TERM" }));
    }

    [Fact]
    public void StandardEventVariablesUseJavaNullTextForMissingCodedValues()
    {
        var standard = DefaultStandard.NewInstance(XDocument.Parse("""
            <ODM xmlns="http://www.cdisc.org/ns/odm/v1.3"><Study><MetaDataVersion>
              <ItemGroupDef Name="EVENTS" Class="EVENTS"><ItemRef ItemOID="IT.EVENTS.NULL"/><ItemRef ItemOID="IT.EVENTS.EMPTY"/></ItemGroupDef>
              <ItemDef OID="IT.EVENTS.NULL" Name="__null"><Description><TranslatedText>Missing code</TranslatedText></Description></ItemDef>
              <ItemDef OID="IT.EVENTS.EMPTY" Name="__"><Description><TranslatedText>Empty code</TranslatedText></Description></ItemDef>
            </MetaDataVersion></Study></ODM>
            """), "SDTM-IG", "3.4");
        Assert.Equal("Missing code", standard.GetVariableFromEventsOrInterventions(new CodeListItem())?.Label);
        Assert.Equal("Empty code", standard.GetVariableFromEventsOrInterventions(new CodeListItem { CodedValue = "" })?.Label);
    }

    [Theory]
    [InlineData(false, "")]
    [InlineData(true, null)]
    public void StandardItemReferencesPreserveMissingElementsVersusMissingOidAttributes(bool present, string? expected)
    {
        var children = present ? "<CodeListRef/><ValueListRef/>" : "";
        var standard = DefaultStandard.NewInstance(XDocument.Parse($"""
            <ODM xmlns="http://www.cdisc.org/ns/odm/v1.3" xmlns:def="http://www.cdisc.org/ns/def/v2.0"><Study><MetaDataVersion>
              <ItemDef OID="IT.DM.AGE" Name="AGE"><Description><TranslatedText>Age</TranslatedText></Description>{children}</ItemDef>
            </MetaDataVersion></Study></ODM>
            """), "SDTM-IG", "3.4");
        var item = standard.GetVariableFromItemGroup(new ItemGroup { Name = "DM" }, new Item { Name = "AGE" });
        Assert.NotNull(item);
        Assert.Equal(expected, item.CodeListOid);
        Assert.Equal(expected, item.ValueListOid);
    }

    [Fact]
    public void FatestcdTerminologyMatchesNciCodesRatherThanDecodeTextAlone()
    {
        var builder = DefaultTerminology.NewBuilder();
        builder.AddTerminology(XDocument.Parse("""
            <ODM xmlns="http://www.cdisc.org/ns/odm/v1.3"><Study><MetaDataVersion>
              <CodeList OID="CL.C1.FATESTCD" Name="FA Test Code"><EnumeratedItem CodedValue="TERM"><Alias Name="C100"/></EnumeratedItem></CodeList>
              <CodeList OID="CL.C2.FATEST" Name="FA Test"><EnumeratedItem CodedValue="Reported Term"><Alias Name="C100"/></EnumeratedItem><EnumeratedItem CodedValue="Incorrect"><Alias Name="C101"/></EnumeratedItem></CodeList>
            </MetaDataVersion></Study></ODM>
            """));
        var study = new Study(); var group = new ItemGroup { Name = "FA" }; group.Add(new Item { Name = "FATESTCD", Origin = "Assigned", CodeListOid = "FATESTCD" }); study.SetItemGroup(group);
        var list = new CodeList { Oid = "FATESTCD", Name = "FA Test Code" }; var term = new CodeListItem { CodedValue = "TERM", DecodedValue = "Reported Term" }; list.Put(term); study.SetCodeList(list);
        var (rules, transformer) = ModelChecks(study, ["DD0116"], standardName: "SDTM-IG", terminology: builder.Build());
        rules.ValidateItemGroupAndItems(); Assert.Empty(transformer.GetDiagnostics());
        term.DecodedValue = "Incorrect";
        rules.ValidateItemGroupAndItems();
        Assert.Equal("Incorrect", Assert.Single(transformer.GetDiagnostics()).Values["Decoded Value"]);
    }

    [Theory]
    [InlineData("1.0.0")]
    [InlineData("2.0.0")]
    [InlineData("2.1.0")]
    public void EmbeddedSchemasCompileAndReportInvalidAttributesForEveryVersion(string version)
    {
        var metadata = DefineMetadata.Parse(version)!;
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, $"""
                <ODM xmlns="{metadata.Namespaces.OdmUri}" xmlns:def="{metadata.Namespaces.DefUri}" ODMVersion="{metadata.Namespaces.OdmVersion}" FileType="Snapshot" FileOID="FILE" CreationDateTime="2026-01-01T00:00:00" Unexpected="invalid">
                  <Study OID="STUDY"><MetaDataVersion OID="MDV" Name="Metadata" def:DefineVersion="{version}"/></Study>
                </ODM>
                """);
            using var reader = new DefaultDefineLineReader(file);
            var transformer = new MessageTransformer(new SourceDetails { Name = "DEFINE", Location = file }, RuleSet.FromMap(new[] { "DD0001", "DD0003", "SCHEMA_ATTRIBUTE", "DD0006", "DD0007" }.ToDictionary(id => id, id => new Rule(id, null, id, null, DiagnosticType.Error))), reader, new Dictionary<string, string> { ["DD0004"] = "SCHEMA_ATTRIBUTE" });
            var result = new Pinnacle21.Define.Validator.Schema.SchemaValidator(metadata, file, null, transformer).Validate();
            Assert.True(result.IsSuccessful, result.Cause?.ToString());
            Assert.NotNull(result.Document);
            Assert.Null(result.Cause);
            Assert.Single(transformer.GetDiagnostics(), diagnostic => diagnostic.Rule.Id == "SCHEMA_ATTRIBUTE");
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void TerminologyBuildersKeepUnnamedCodelistsAndUnsetAliasCodes()
    {
        var builder = DefaultTerminology.NewBuilder();
        builder.AddTerminology(XDocument.Parse("""
            <ODM xmlns="http://www.cdisc.org/ns/odm/v1.3"><Study><MetaDataVersion>
              <CodeList OID="CL.C123.UNNAMED"><Alias/><EnumeratedItem CodedValue="A"><Alias Name="C1"/></EnumeratedItem></CodeList>
              <CodeList OID="&#xA0;" Name="Spacing"><EnumeratedItem CodedValue="B"/></CodeList>
            </MetaDataVersion></Study></ODM>
            """));
        var terminology = builder.Build();
        Assert.True(terminology.HasNamedCodeListWithCodedValue(null, "A"));
        Assert.Null(terminology.GetCodeListByOid("CL.UNNAMED")!.Code);
        Assert.True(terminology.HasNciCode(null)); Assert.NotNull(terminology.GetCodeListByOid("\u00A0"));
        builder.AddTerminology(XDocument.Parse("""
            <ODM xmlns="http://www.cdisc.org/ns/odm/v1.3"><Study><MetaDataVersion><CodeList OID="CL.REPLACEMENT"><EnumeratedItem CodedValue="C"/></CodeList></MetaDataVersion></Study></ODM>
            """));
        Assert.True(terminology.HasNamedCodeListWithCodedValue(null, "C")); Assert.False(terminology.HasNamedCodeListWithCodedValue(null, "A"));
    }

    [Theory]
    [InlineData("CL.C123.\u00A0", "CL.\u00A0")]
    [InlineData("CL.C123.\u001F", "CL.C123.\u001F")]
    [InlineData("CL.C٢٣.TERM", "CL.TERM")]
    [InlineData("CL.C123.\u2003", "CL.C123.\u2003")]
    public void NciCodeStrippingUsesJavaBlankAndNumericSemantics(string oid, string expected)
    {
        Assert.Equal(expected, NciCodeStripper.Strip(oid));
    }

    [Fact]
    public async Task MissingFileIsNotReportedAsAValidSuccessfulRun()
    {
        var validator = new DefineValidator();
        using var validation = validator.Prepare(new SourceOptions { Source = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".xml"), Name = "DEFINE" }, new ConfigOptions());
        var result = await validation.RunAsync();
        Assert.False(result.CompletedSuccessfully);
        Assert.False(result.IsValid);
        Assert.IsType<FileNotFoundException>(result.Cause);
        Assert.Equal("DEFINE", Assert.Single(result.Sources).Name);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() => validation.Run(cancelled.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => validation.RunAsync(cancelled.Token));
        validation.Dispose();
        Assert.Throws<ObjectDisposedException>(() => validation.Run());
        await Assert.ThrowsAsync<ObjectDisposedException>(() => validation.RunAsync());
    }

    [Theory]
    [InlineData("MedDRA", "27.2", "27.2")]
    [InlineData("meddra", "27.0", null)]
    [InlineData("MEDDRA", "27.1", null)]
    [InlineData("MEDDRA", ".0", null)]
    [InlineData("MEDDRA", ".1", null)]
    [InlineData("MEDDRA", "1.10", "1.10")]
    [InlineData("MEDDRA", "", "")]
    [InlineData("MEDDRA", "\u0661.0", "\u0661.0")]
    [InlineData("meddria", "bad", null)]
    [InlineData("WHODrug", "bad", null)]
    [InlineData("meddr\u1E9A", "bad", "bad")]
    [InlineData("MEDDR\u1E9A", "27.2", "27.2")]
    [InlineData("Xmeddr\u1E9A", "bad", "bad")]
    public void MeddraVersionUsesJavaUppercaseExpansionAndFullVersionMatch(string dictionary, string version, string? reported)
    {
        var (rules, transformer) = MeddraChecks($"""<CodeList OID="CL.A"><ExternalCodeList Dictionary="{dictionary}" Version="{version}"/></CodeList>""");
        rules.MeddraVersion();
        Assert.Equal(reported is null ? [] : ["version " + reported], transformer.GetDiagnostics().Select(diagnostic => diagnostic.Rule.Message).ToArray());
    }

    [Fact]
    public void MeddraVersionAbortsOnNullDictionaryOrVersionLikeJava()
    {
        var (missingDictionary, missingDictionaryTransformer) = MeddraChecks("""
            <CodeList OID="CL.A"><ExternalCodeList Version="bad"/></CodeList>
            <CodeList OID="CL.B"><ExternalCodeList Dictionary="MedDRA" Version="bad"/></CodeList>
            """);
        Assert.Throws<NullReferenceException>(() => missingDictionary.MeddraVersion());
        Assert.Empty(missingDictionaryTransformer.GetDiagnostics());
        var (ignoredVersion, ignoredTransformer) = MeddraChecks("""
            <CodeList OID="CL.A"><ExternalCodeList Dictionary="WHODrug"/></CodeList>
            <CodeList OID="CL.B"><ExternalCodeList Dictionary="MedDRA" Version="bad"/></CodeList>
            """);
        ignoredVersion.MeddraVersion();
        Assert.Equal("version bad", Assert.Single(ignoredTransformer.GetDiagnostics()).Rule.Message);
        var (missingVersion, missingVersionTransformer) = MeddraChecks("""
            <CodeList OID="CL.A"><ExternalCodeList Dictionary="MedDRA"/></CodeList>
            <CodeList OID="CL.B"><ExternalCodeList Dictionary="MedDRA" Version="bad"/></CodeList>
            """);
        Assert.Throws<NullReferenceException>(() => missingVersion.MeddraVersion());
        Assert.Empty(missingVersionTransformer.GetDiagnostics());
    }

    [Fact]
    public void MeddraVersionRejectsNewlineInsideVersionLikeJavaMatches()
    {
        var metadata = DefineMetadata.V2;
        var document = XDocument.Parse($"""
            <ODM xmlns="{metadata.Namespaces.OdmUri}" xmlns:def="{metadata.Namespaces.DefUri}">
              <Study OID="STUDY"><MetaDataVersion OID="MDV" def:DefineVersion="2.0.0">
                <CodeList OID="CL.A"><ExternalCodeList Dictionary="MedDRA" Version="27.0"/></CodeList>
              </MetaDataVersion></Study>
            </ODM>
            """);
        document.Descendants().Single(element => element.Name.LocalName == "ExternalCodeList").Attribute("Version")!.Value = "27.0\n";
        var xpath = XPathEvaluator.NewInstance(document, metadata);
        var lookup = DefaultStandardLookup.NewInstance(metadata, new ConfigOptions(), null, null, xpath);
        var transformer = new MessageTransformer(new SourceDetails { Name = "DEFINE", Location = "" },
            RuleSet.FromMap(new Dictionary<string, Rule> { ["DD0025"] = new("DD0025", null, "version %version%", null, DiagnosticType.Error) }), new NoopDefineLineReader());
        new XPathRules("define.xml", lookup, xpath, transformer).MeddraVersion();
        Assert.Equal("version 27.0\n", Assert.Single(transformer.GetDiagnostics()).Rule.Message);
    }

    private static (XPathRules Rules, MessageTransformer Transformer) MeddraChecks(string content)
    {
        var metadata = DefineMetadata.V2;
        var document = XDocument.Parse($"""
            <ODM xmlns="{metadata.Namespaces.OdmUri}" xmlns:def="{metadata.Namespaces.DefUri}">
              <Study OID="STUDY"><MetaDataVersion OID="MDV" def:DefineVersion="2.0.0">{content}</MetaDataVersion></Study>
            </ODM>
            """);
        var xpath = XPathEvaluator.NewInstance(document, metadata);
        var lookup = DefaultStandardLookup.NewInstance(metadata, new ConfigOptions(), null, null, xpath);
        var transformer = new MessageTransformer(new SourceDetails { Name = "DEFINE", Location = "" },
            RuleSet.FromMap(new Dictionary<string, Rule> { ["DD0025"] = new("DD0025", null, "version %version%", null, DiagnosticType.Error) }), new NoopDefineLineReader());
        return (new XPathRules("define.xml", lookup, xpath, transformer), transformer);
    }

    [Fact]
    public void SasArchiveLocationMatchesJavaCaseFoldedDatasetNames()
    {
        var (rules, transformer) = XPathChecks("""
            <ItemGroupDef OID="IG.DM" SASDatasetName="DM&#x130;"><def:leaf xlink:href="dmi.xpt"/></ItemGroupDef>
            <ItemGroupDef OID="IG.AE" SASDatasetName="AE"><def:leaf xlink:href="dm.xpt"/></ItemGroupDef>
            """, ["DD0052"]);
        rules.SasDatasetArchiveLocation();
        Assert.Equal("IG.AE", Assert.Single(transformer.GetDiagnostics()).Values["Dataset"]);
    }

    [Fact]
    public void DomainMetricsMatchJavaCaseFoldedDefineName()
    {
        var metrics = new WritableRuleMetricsImpl();
        metrics.RecordFailure(new Diagnostic(new RuleInstance("RULE", "DEFINE", "CONTEXT", "Message", DiagnosticType.Error), new SourceDetails { Name = "DEFINE", Location = "" }, null, new Dictionary<string, string?>()));
        Assert.Contains("RULE", metrics.GetDomainRules("DEF\u0130NE"));
        Assert.Equal(1, metrics.GetDomainFailureCount("def\u0131ne"));
        Assert.Empty(metrics.GetDomainRules("DEF\u10D0NE"));
    }

    [Fact]
    public void IdentifierOriginsUseJavaCaseFoldingForDottedAndLongS()
    {
        var study = new Study();
        var group = new ItemGroup { Name = "LB" };
        group.Add(new Item { Name = "DOMA\u0130N", Origin = "Derived" });
        group.Add(new Item { Name = "LB\u017FTDY", Origin = "Assigned" });
        study.SetItemGroup(group);
        var (rules, transformer) = ModelChecks(study, ["DD0105", "DD0106"], standardName: "SDTM-IG");
        rules.ValidateItemGroupAndItems();
        var diagnostics = transformer.GetDiagnostics();
        Assert.Equal("Derived", diagnostics.Single(diagnostic => diagnostic.Rule.Id == "DD0106").Values["Origin"]);
        Assert.Equal("Assigned", diagnostics.Single(diagnostic => diagnostic.Rule.Id == "DD0105").Values["Current Origin"]);
    }

    [Fact]
    public void StandardDescriptionsUseJavaCaseFoldingInBothDirections()
    {
        var standard = XDocument.Parse("""
            <ODM xmlns="http://www.cdisc.org/ns/odm/v1.3"><Study><MetaDataVersion>
              <ItemGroupDef Name="DM"><Description><TranslatedText>Demographics</TranslatedText></Description><ItemRef ItemOID="IT.DM.AGE"/><ItemRef ItemOID="IT.DM.SEX"/></ItemGroupDef>
              <ItemGroupDef Name="LB"><Description><TranslatedText>&#x1C90;</TranslatedText></Description></ItemGroupDef>
              <ItemDef OID="IT.DM.AGE" Name="AGE"><Description><TranslatedText>Identifier</TranslatedText></Description></ItemDef>
              <ItemDef OID="IT.DM.SEX" Name="SEX"><Description><TranslatedText>&#x1C90;</TranslatedText></Description></ItemDef>
            </MetaDataVersion></Study></ODM>
            """);
        var study = new Study();
        var demographics = new ItemGroup { Name = "DM", Description = "Demograph\u0130cs" };
        demographics.Add(new Item { Name = "AGE", Label = "Ident\u0130fier" });
        demographics.Add(new Item { Name = "SEX", Label = "\u10D0" });
        study.SetItemGroup(demographics);
        study.SetItemGroup(new ItemGroup { Name = "LB", Description = "\u10D0" });
        var (rules, transformer) = ModelChecks(study, ["DD0136"], standardName: "SDTM-IG", standardDocument: standard);
        rules.CheckDatasetDescriptionMatchesStandard();
        Assert.Equal("LB", Assert.Single(transformer.GetDiagnostics()).Values["ItemGroupName"]);
    }

    [Fact]
    public void TerminologyFiltersUseJavaCaseFoldingForDottedI()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, """
                <ODM xmlns="http://www.cdisc.org/ns/odm/v1.3"><Study><MetaDataVersion>
                  <CodeList OID="CL.C1.ITDTYPE"><EnumeratedItem CodedValue="t&#x131;me"/></CodeList>
                  <CodeList OID="CL.C2.IGSTDNAM"><EnumeratedItem CodedValue="SDTMIG"/></CodeList>
                </MetaDataVersion></Study></ODM>
                """);
            var config = new ConfigOptions(); config.SetProperty("DefineXMLTerminology", path);
            var metadata = DefineMetadata.V2_1;
            var study = new Study().SetMetadata(metadata);
            study.SetStandard("IG", new Pinnacle21.Define.Models.Standard { Oid = "IG", Type = "\u0131G", Name = "Incorrect" });
            var group = new ItemGroup { Name = "LB" }; group.Add(new Item { Name = "LBDTC", DataType = "t\u0131me" }); study.SetItemGroup(group);
            var lookup = DefaultStandardLookup.NewInstance(metadata, config, null, null, XPathEvaluator.NewInstance(XDocument.Parse("<ODM/>"), metadata));
            var transformer = new MessageTransformer(new SourceDetails { Name = "DEFINE", Location = "" }, RuleSet.FromMap(new[] { "DD0149", "DD0021" }.ToDictionary(id => id, id => new Rule(id, null, "%value%", null, DiagnosticType.Error))), new NoopDefineLineReader());
            var rules = new ModelRules(study, lookup, transformer);
            rules.ValidateTimeVariableDataType();
            rules.CheckValidStandardNames();
            var diagnostic = Assert.Single(transformer.GetDiagnostics());
            Assert.Equal("DD0021", diagnostic.Rule.Id);
            Assert.Equal("Incorrect", diagnostic.Values["Standard Name"]);
        }
        finally { File.Delete(path); }
    }
}