using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using System.Xml.Xsl;
using AtomUI.Desktop.Controls;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Controls.Primitives;
using LiteDB;
using PatChes.Controls.PdfPreview;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PatChes.Controls.Arc;
using PatChes.Models;
using PatChes.Models.Enums;
using PatChes.Services;
using PatChes.ViewModels;
using PatChes.Views;
using SqlSugar;
using IDbConnection = System.Data.IDbConnection;

namespace PatChes.Xpt.Tests;

public class DefineXmlPreviewTests
{
    private const string SampleDefineXml = """
<?xml version="1.0" encoding="utf-8"?>
<?xml-stylesheet type="text/xsl" href="define2-1-0.xsl"?>
<ODM xmlns="http://www.cdisc.org/ns/odm/v1.3"
     xmlns:def="http://www.cdisc.org/ns/def/v2.1"
     xmlns:xlink="http://www.w3.org/1999/xlink"
     ODMVersion="1.3.2"
     FileType="Snapshot"
     FileOID="TEST.SDTMIG.3.3"
     CreationDateTime="2026-01-01T00:00:00">
  <Study OID="STUDY.TEST">
    <GlobalVariables>
      <StudyName>Test Study 测试研究</StudyName>
      <StudyDescription>Test Desc &amp; &lt;Special&gt;</StudyDescription>
      <ProtocolName>TEST-001</ProtocolName>
    </GlobalVariables>
    <MetaDataVersion OID="MDV.TEST" Name="Study TEST, Data Definitions" Description="SDTM Define-XML 2.1" def:DefineVersion="2.1.0">
      <def:Standards>
        <def:Standard OID="STD.1" Name="SDTMIG" Type="IG" Version="3.3" Status="Final" />
      </def:Standards>
      <def:AnnotatedCRF>
        <def:DocumentRef leafID="LF.blankcrf" />
      </def:AnnotatedCRF>
      <def:ValueListDef OID="VL.VS.VSORRES">
        <ItemRef ItemOID="IT.VS.VSORRES.SYSBP" OrderNumber="1" Mandatory="No" MethodOID="MT.VS.SYSBP">
          <def:WhereClauseRef WhereClauseOID="WC.VS.SYSBP" />
        </ItemRef>
      </def:ValueListDef>
      <def:WhereClauseDef OID="WC.VS.SYSBP">
        <RangeCheck SoftHard="Soft" def:ItemOID="IT.VS.VSTESTCD" Comparator="EQ">
          <CheckValue>SYSBP</CheckValue>
        </RangeCheck>
      </def:WhereClauseDef>
      <ItemGroupDef OID="IG.AE" Domain="AE" Name="AE" Repeating="Yes" IsReferenceData="No" SASDatasetName="AE" Purpose="Tabulation" def:Structure="One record per adverse event per subject" def:StandardOID="STD.1" def:ArchiveLocationID="LF.AE" def:CommentOID="COM.AE">
        <Description><TranslatedText xml:lang="en">Adverse Events 不良事件</TranslatedText></Description>
        <ItemRef ItemOID="IT.AE.STUDYID" OrderNumber="1" Mandatory="Yes" KeySequence="1" />
        <ItemRef ItemOID="IT.AE.AETERM" OrderNumber="2" Mandatory="Yes" />
        <def:Class Name="EVENTS" />
        <def:leaf ID="LF.AE" xlink:href="ae.xpt"><def:title>ae.xpt</def:title></def:leaf>
      </ItemGroupDef>
      <ItemGroupDef OID="IG.VS" Domain="VS" Name="VS" Repeating="Yes" IsReferenceData="No" SASDatasetName="VS" Purpose="Tabulation" def:Structure="One record per vital sign measurement per time point per visit per subject" def:StandardOID="STD.1">
        <Description><TranslatedText xml:lang="en">Vital Signs</TranslatedText></Description>
        <ItemRef ItemOID="IT.VS.VSTESTCD" OrderNumber="1" Mandatory="Yes" />
        <ItemRef ItemOID="IT.VS.VSORRES" OrderNumber="2" Mandatory="No" />
        <def:Class Name="FINDINGS" />
      </ItemGroupDef>
      <ItemDef OID="IT.AE.STUDYID" Name="STUDYID" DataType="text" Length="20" SASFieldName="STUDYID">
        <Description><TranslatedText xml:lang="en">Study Identifier</TranslatedText></Description>
        <def:Origin Type="Assigned" />
      </ItemDef>
      <ItemDef OID="IT.AE.AETERM" Name="AETERM" DataType="text" Length="200" SASFieldName="AETERM">
        <Description><TranslatedText xml:lang="en">Reported Term for the Adverse Event</TranslatedText></Description>
        <CodeListRef CodeListOID="CL.TEST" />
        <def:Origin Type="Collected" Source="Investigator" />
      </ItemDef>
      <ItemDef OID="IT.VS.VSTESTCD" Name="VSTESTCD" DataType="text" Length="8" SASFieldName="VSTESTCD">
        <Description><TranslatedText xml:lang="en">Vital Signs Test Short Name</TranslatedText></Description>
      </ItemDef>
      <ItemDef OID="IT.VS.VSORRES" Name="VSORRES" DataType="text" Length="20" SASFieldName="VSORRES">
        <Description><TranslatedText xml:lang="en">Result or Finding in Original Units</TranslatedText></Description>
        <def:ValueListRef ValueListOID="VL.VS.VSORRES" />
      </ItemDef>
      <ItemDef OID="IT.VS.VSORRES.SYSBP" Name="SYSBP" DataType="float" Length="8" SignificantDigits="1" SASFieldName="VSORRES">
        <Description><TranslatedText xml:lang="en">Systolic Blood Pressure</TranslatedText></Description>
      </ItemDef>
      <CodeList OID="CL.TEST" Name="Test CodeList" DataType="text">
        <CodeListItem CodedValue="Y"><Decode><TranslatedText xml:lang="en">Yes</TranslatedText></Decode></CodeListItem>
        <CodeListItem CodedValue="N"><Decode><TranslatedText xml:lang="en">No</TranslatedText></Decode></CodeListItem>
      </CodeList>
      <MethodDef OID="MT.VS.SYSBP" Name="Method for SYSBP" Type="Computation">
        <Description><TranslatedText xml:lang="en">Computed from raw systolic BP</TranslatedText></Description>
      </MethodDef>
      <def:CommentDef OID="COM.AE">
        <Description><TranslatedText xml:lang="en">AE comment text</TranslatedText></Description>
      </def:CommentDef>
      <def:leaf ID="LF.blankcrf" xlink:href="blankcrf.pdf"><def:title>Annotated Case Report Form</def:title></def:leaf>
    </MetaDataVersion>
  </Study>
</ODM>
""";

    [Fact]
    public void TransformToHtml_RendersDefineStylesheetWithoutDynamicCodeAndMatchesCompiledOutput()
    {
        var xslPath = Path.Combine(AppContext.BaseDirectory, "Assets", "define2-1-0.xsl");
        Assert.True(File.Exists(xslPath), $"Stylesheet not found at {xslPath}");
        var xsl = File.ReadAllText(xslPath);

        var html = SdtmDefineViewModel.TransformToHtml(SampleDefineXml, xsl);

        Assert.False(string.IsNullOrWhiteSpace(html));
        Assert.False(html.StartsWith('\uFEFF'), "Rendered HTML should not start with a UTF-8 BOM.");
        Assert.Contains("charset=utf-8", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Adverse Events 不良事件", html);
        Assert.Contains("Systolic Blood Pressure", html);
        Assert.Contains("Test CodeList", html);
        Assert.Contains("Computed from raw systolic BP", html);
        Assert.Contains("AE comment text", html);
        Assert.Contains("function toggle_submenu", html);

        if (RuntimeFeature.IsDynamicCodeSupported)
        {
            var compiled = new XslCompiledTransform();
            using var xslReader = XmlReader.Create(new StringReader(xsl));
            compiled.Load(xslReader);
            using var xmlReader = XmlReader.Create(new StringReader(SampleDefineXml));
            using var compiledOutput = new MemoryStream();
            using (var compiledWriter = new StreamWriter(compiledOutput, new UTF8Encoding(false), leaveOpen: true))
            {
                compiled.Transform(xmlReader, null, compiledWriter);
            }

            var compiledHtml = Encoding.UTF8.GetString(compiledOutput.ToArray());

            Assert.Equal(NormalizeLineEndings(compiledHtml), NormalizeLineEndings(html));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TransformToHtml_ResolvesValueLevelReferencesWithinFirstMetadataVersion(bool ambiguousItem)
    {
        var xml = XDocument.Parse(SampleDefineXml);
        var odm = xml.Root!.Name.Namespace;
        var def = xml.Root.GetNamespaceOfPrefix("def")!;
        var study = xml.Root.Element(odm + "Study")!;
        var metadata = study.Element(odm + "MetaDataVersion")!;

        var rangeCheck = metadata.Element(def + "WhereClauseDef")!.Element(odm + "RangeCheck")!;
        rangeCheck.SetAttributeValue(def + "ItemOID", "IT.AE.AETERM");
        rangeCheck.Element(odm + "CheckValue")!.Value = "Y";
        metadata.Element(def + "ValueListDef")!.Element(odm + "ItemRef")!
            .Add(new XElement(def + "WhereClauseRef", new XAttribute("WhereClauseOID", "WC.MISSING")));
        metadata.Elements(odm + "ItemDef").Single(item => (string?)item.Attribute("OID") == "IT.VS.VSORRES.SYSBP")
            .Add(new XElement(odm + "CodeListRef", new XAttribute("CodeListOID", "CL.MISSING")));

        if (ambiguousItem)
        {
            metadata.Add(new XElement(odm + "ItemGroupDef",
                new XAttribute("OID", "IG.DUPLICATE"), new XAttribute("Name", "DUPLICATE"),
                new XAttribute("Purpose", "Tabulation"),
                new XElement(odm + "ItemRef", new XAttribute("ItemOID", "IT.AE.AETERM"))));
        }

        // A second version must neither make the cross-dataset link ambiguous nor resolve missing references.
        study.Add(new XElement(odm + "MetaDataVersion", new XAttribute("OID", "MDV.OTHER"),
            new XElement(odm + "ItemGroupDef", new XAttribute("OID", "IG.OTHER"),
                new XElement(odm + "ItemRef", new XAttribute("ItemOID", "IT.AE.AETERM"))),
            new XElement(def + "WhereClauseDef", new XAttribute("OID", "WC.MISSING")),
            new XElement(odm + "CodeList", new XAttribute("OID", "CL.MISSING"))));

        var xsl = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Assets", "define2-1-0.xsl"));
        var html = SdtmDefineViewModel.TransformToHtml(xml.ToString(), xsl);

        Assert.Contains("id=\"IG.AE.IT.AE.AETERM\"", html);
        if (ambiguousItem)
        {
            Assert.Contains("AETERM = \"Y\" (Yes)", html);
            Assert.DoesNotContain("href=\"#IG.AE.IT.AE.AETERM\"", html);
            Assert.DoesNotContain("href=\"#IG.DUPLICATE.IT.AE.AETERM\"", html);
        }
        else
        {
            Assert.Contains("href=\"#IG.AE.IT.AE.AETERM\" title=\"Reported Term for the Adverse Event\">AETERM</a> = \"Y\" (Yes)", html);
        }

        Assert.Contains("onclick=\"toggle_vlm(this);\"", html);
        Assert.Contains("[unresolved: WC.MISSING]", html);
        Assert.Contains("[unresolved: CL.MISSING]", html);
    }

    [Fact]
    public void PreviewTransformOnlyRoutesPhysicalPagesFromTheAnnotatedCrfLeaf()
    {
        const string prefix = "https://patches.invalid/acrf/test/";
        var xml = SampleDefineXml.Replace("<def:Origin Type=\"Collected\" Source=\"Investigator\" />", """
            <def:Origin Type="Collected" Source="Investigator">
              <def:DocumentRef leafID="LF.blankcrf">
                <def:PDFPageRef Type="PhysicalRef" PageRefs="73 75 77 80 8.5 2147483648 10A 0" />
                <def:PDFPageRef Type="NamedDestination" PageRefs="page=81" />
              </def:DocumentRef>
              <def:DocumentRef leafID="LF.other">
                <def:PDFPageRef Type="PhysicalRef" PageRefs="73" />
              </def:DocumentRef>
            </def:Origin>
            """, StringComparison.Ordinal).Replace("</MetaDataVersion>", """
            <def:leaf ID="LF.other" xlink:href="blankcrf.pdf"><def:title>Other document</def:title></def:leaf>
            </MetaDataVersion>
            """, StringComparison.Ordinal);
        var xsl = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Assets", "define2-1-0.xsl"));
        var previewHtml = SdtmDefineViewModel.TransformToHtml(xml, xsl, prefix);

        var routedLinks = System.Text.RegularExpressions.Regex.Matches(previewHtml, $"href=\"{System.Text.RegularExpressions.Regex.Escape(prefix)}([0-9]+)\"");
        Assert.Equal(new[] { "73", "75", "77", "80" }, routedLinks.Select(match => match.Groups[1].Value));
        Assert.Contains("href=\"blankcrf.pdf#page=73\">73</a>", previewHtml); // Same href, different leaf.
        Assert.Contains("href=\"blankcrf.pdf#page=81\">page=81</a>", previewHtml); // Named destination.
        var originalHtml = SdtmDefineViewModel.TransformToHtml(xml, xsl);
        Assert.DoesNotContain(prefix, originalHtml);
        Assert.Contains("href=\"blankcrf.pdf#page=80\">80</a>", originalHtml);
    }

    [Fact]
    public void PreviewDocumentUsesFileForOversizedUtf8HtmlAndDeletesItOnDispose()
    {
        const string htmlStart = "<html><head><meta charset=\"utf-8\"></head><body><a href=\"#IG.AE\">AE</a><div id=\"IG.AE\">";
        var html = htmlStart + new string('测', 750_000) + "</div></body></html>";
        using var small = DefinePreviewWindow.PreviewDocument.Create(htmlStart, webView2: true);
        Assert.Null(small.FileUri);
        Assert.Same(htmlStart, small.Html);
        using var nonWindows = DefinePreviewWindow.PreviewDocument.Create(html, webView2: false);
        Assert.Null(nonWindows.FileUri);
        Assert.Same(html, nonWindows.Html);

        string path;
        using (var large = DefinePreviewWindow.PreviewDocument.Create(html, webView2: true))
        {
            Assert.Null(large.Html);
            Assert.True(large.FileUri?.IsFile);
            path = large.FileUri!.LocalPath;
            Assert.Equal(html, File.ReadAllText(path, Encoding.UTF8));
            var anchor = new Uri(large.FileUri, "#IG.AE");
            Assert.Equal("#IG.AE", anchor.Fragment);
            Assert.Equal(large.FileUri.AbsoluteUri, anchor.GetLeftPart(UriPartial.Path));
            Assert.Equal(large.FileUri, anchor);
        }

        Assert.False(File.Exists(path));
        Assert.False(Directory.Exists(Path.GetDirectoryName(path)));
    }

    [Fact]
    public void PreviewDocumentUsesFileForOversizedAsciiUtf16HtmlAndMatchesNormalizedFileUris()
    {
        // ASCII HTML of ~1.6M chars is < 2 MiB in UTF-8 (~1.6 MiB) but > 2 MiB in UTF-16 (~3.2 MiB),
        // which WebView2 NavigateToString(LPCWSTR) rejects with E_INVALIDARG.
        const string htmlStart = "<html><head><meta charset=\"utf-8\"></head><body><a href=\"#IG.AE\">AE</a><div id=\"IG.AE\">";
        var asciiHtml = htmlStart + new string('A', 1_600_000) + "</div></body></html>";
        Assert.True(Encoding.UTF8.GetByteCount(asciiHtml) < 2 * 1024 * 1024);
        Assert.True(asciiHtml.Length * sizeof(char) > 2 * 1024 * 1024);

        string path;
        using (var doc = DefinePreviewWindow.PreviewDocument.Create(asciiHtml, webView2: true))
        {
            Assert.Null(doc.Html);
            Assert.NotNull(doc.FileUri);
            Assert.True(doc.FileUri.IsFile);
            path = doc.FileUri.LocalPath;
            Assert.Equal(asciiHtml, File.ReadAllText(path, Encoding.UTF8));

            Assert.True(DefinePreviewWindow.IsSamePreviewFile(doc.FileUri, doc.FileUri));
            Assert.True(DefinePreviewWindow.IsSamePreviewFile(new Uri(doc.FileUri, "#IG.AE"), doc.FileUri));
            if (OperatingSystem.IsWindows())
            {
                var lowerDriveUri = new Uri(doc.FileUri.AbsoluteUri.Replace("file:///C:/", "file:///c:/", StringComparison.Ordinal));
                Assert.True(DefinePreviewWindow.IsSamePreviewFile(lowerDriveUri, doc.FileUri));
            }

            var otherFileUri = new UriBuilder { Scheme = Uri.UriSchemeFile, Host = string.Empty, Path = Path.Combine(Path.GetDirectoryName(path)!, "other.html") }.Uri;
            Assert.False(DefinePreviewWindow.IsSamePreviewFile(otherFileUri, doc.FileUri));
        }

        Assert.False(File.Exists(path));
    }

    [Fact]
    public void ExportDoesNotThrowWhenDatasetsOrVariablesHaveDuplicateNames()
    {
        using var stream = new MemoryStream();
        DefineXmlExportService.WriteXml(
            stream,
            new Project { ProtocolCode = "DUP" },
            new ProjectConfig(),
            CdiscDataType.Sdtm,
            [
                new Dataset { Name = "DM", Class = "SPECIAL PURPOSE" },
                new Dataset { Name = "dm", Class = "SPECIAL PURPOSE" }
            ],
            [
                new Variable { DatasetName = "DM", VariableName = "STUDYID", Order = 1 },
                new Variable { DatasetName = "DM", VariableName = "studyid", Order = 2 },
                new Variable { DatasetName = "DM", VariableName = "USUBJID", Order = 3 }
            ],
            [
                new ValueLevel { Id = 1, Dataset = "DM", Variable = "USUBJID", Order = 1, WhereClause = "STUDYID EQ A" }
            ],
            new Dictionary<int, List<WhereClause>>(),
            [], [], [], [], [], []);

        var xml = Encoding.UTF8.GetString(stream.ToArray());
        Assert.Contains("IT.DM.USUBJID.DM.STUDYID.EQ.A", xml);
    }

    [Fact]
    public async Task GenerateXmlKeepsVariableOrderTermOrderAndProjectTypeScope()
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
            projectDb.CodeFirst.InitTables(typeof(ProjectConfig), typeof(Dataset), typeof(Variable),
                typeof(ValueLevel), typeof(WhereClause), typeof(CodeList), typeof(Term),
                typeof(PatChes.Models.Dictionary), typeof(Method), typeof(Comment), typeof(Document));
            var project = new Project { Id = 8, ProtocolCode = "PREVIEW" };
            projectDb.Insertable(new Dataset { ProjectId = 8, Name = "AE", KeyVariables = "NOTFOUND STUDYID" }).ExecuteCommand();
            projectDb.Insertable(new[]
            {
                new Variable { ProjectId = 8, DatasetName = "AE", VariableName = "AETERM", Order = 2,
                    Label = "Reported Term", DataType = "text", Length = 40, CodeListUniqueId = "CT", Mandatory = "Yes" },
                new Variable { ProjectId = 8, DatasetName = "AE", VariableName = "STUDYID", Order = 1 },
                new Variable { ProjectId = 8, CdiscDataType = CdiscDataType.Adam, DatasetName = "AE", VariableName = "ADAMONLY" },
                new Variable { ProjectId = 9, DatasetName = "AE", VariableName = "OTHERPROJECT" }
            }).ExecuteCommand();
            var listId = projectDb.Insertable(new CodeList { ProjectId = 8, UniqueId = "CT" }).ExecuteReturnIdentity();
            var otherListId = projectDb.Insertable(new CodeList { ProjectId = 9, UniqueId = "OTHERCT" }).ExecuteReturnIdentity();
            var adamListId = projectDb.Insertable(new CodeList { ProjectId = 8, CdiscDataType = CdiscDataType.Adam, UniqueId = "ADAMCT" }).ExecuteReturnIdentity();
            projectDb.Insertable(new[]
            {
                new Term { ProjectId = 8, CodeListId = listId, Name = "Y", DecodedValue = "Yes", Order = 2.5f },
                // The original export selects by parent CodeListId even if the term's scope fields differ.
                new Term { ProjectId = 9, CdiscDataType = CdiscDataType.Adam, CodeListId = listId, Name = "N", DecodedValue = "No", Order = 1.5f },
                new Term { ProjectId = 9, CodeListId = otherListId, Name = "OTHERTERM" },
                new Term { ProjectId = 8, CdiscDataType = CdiscDataType.Adam, CodeListId = adamListId, Name = "ADAMTERM" }
            }).ExecuteCommand();

            var service = new DefineXmlExportService(db, new CurrentProjectService());
            using var exported = new MemoryStream();
            await service.ExportAsync(exported, project, CdiscDataType.Sdtm);
            var xml = Encoding.UTF8.GetString(exported.ToArray());
            var parsed = XDocument.Parse(xml);
            var odm = parsed.Root!.Name.Namespace;
            var refs = parsed.Descendants(odm + "ItemRef").ToArray();
            Assert.Equal(new[] { "IT.AE.STUDYID", "IT.AE.AETERM" }, refs.Select(row => (string?)row.Attribute("ItemOID")));
            Assert.Equal("1", (string?)refs[0].Attribute("KeySequence"));
            var items = parsed.Descendants(odm + "ItemDef").ToArray();
            Assert.Equal(new[] { "STUDYID", "AETERM" }, items.Select(row => (string?)row.Attribute("Name")));
            Assert.Equal("40", (string?)items[1].Attribute("Length"));
            Assert.Equal("CL.CT", (string?)items[1].Element(odm + "CodeListRef")?.Attribute("CodeListOID"));
            var list = Assert.Single(parsed.Descendants(odm + "CodeList"));
            var terms = list.Elements(odm + "CodeListItem").ToArray();
            Assert.Equal(new[] { "N", "Y" }, terms.Select(row => (string?)row.Attribute("CodedValue")));
            Assert.Equal(new[] { "1.5", "2.5" }, terms.Select(row => (string?)row.Attribute("OrderNumber")));
            Assert.Equal("No", terms[0].Element(odm + "Decode")?.Value);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static string NormalizeLineEndings(string text) =>
        text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
}

public sealed class DefineXmlExportTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private static readonly XNamespace Odm = "http://www.cdisc.org/ns/odm/v1.3";
    private static readonly XNamespace Def = "http://www.cdisc.org/ns/def/v2.1";

    private XDocument Render(CdiscDataType type, IReadOnlyList<Dataset> datasets, IReadOnlyList<Variable> variables,
        IReadOnlyList<ValueLevel> levels, IReadOnlyDictionary<int, List<WhereClause>> stored,
        IReadOnlyList<CodeList> lists, IReadOnlyList<Term> terms)
    {
        using var stream = new MemoryStream();
        DefineXmlExportService.WriteXml(stream, new Project { ProtocolCode = "TEST" }, new ProjectConfig(), type,
            datasets, variables, levels, stored, lists, terms, [], [], [], []);
        var xml = Encoding.UTF8.GetString(stream.ToArray());
        var stable = System.Text.RegularExpressions.Regex.Replace(xml, "CreationDateTime=\"[^\"]+\"", "CreationDateTime=\"\"");
        output.WriteLine($"{type}: {Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(stable)))}");
        return XDocument.Parse(xml);
    }

    [Theory]
    [InlineData(CdiscDataType.Sdtm)]
    [InlineData(CdiscDataType.Adam)]
    public void ExportPreservesKeysTermTiesAndSharedConditionReferences(CdiscDataType type)
    {
        var xml = Render(type,
            [new() { Name = "VS", Class = "FINDINGS", KeyVariables = "missing, id ID, other TEST" },
             new() { Name = "AE", Class = "EVENTS", KeyVariables = "other,ID" }],
            [new() { DatasetName = "VS", VariableName = "ID", Order = 2 },
             new() { DatasetName = "vs", VariableName = "TEST", Order = 1 },
             new() { DatasetName = "VS", VariableName = "RESULT", Order = 3 },
             new() { DatasetName = "VS", VariableName = "UNIT", Order = 4 },
             new() { DatasetName = "AE", VariableName = "ID", Order = 1 },
             new() { DatasetName = "AE", VariableName = "OTHER", Order = 2 }],
            [new() { Id = 1, Dataset = "VS", Variable = "RESULT", Order = 2, WhereClause = "ID EQ ignored" },
             new() { Id = 2, Dataset = "VS", Variable = "RESULT", Order = 1, WhereClause = "UNKNOWN NOT IN (X, Y) AND test >= 1" },
             new() { Id = 3, Dataset = "VS", Variable = "UNIT", Order = 1, WhereClause = "VS.TEST IN (A, B) and ID = 7" },
             new() { Id = 4, Dataset = "AE", Variable = "ID", WhereClause = "invalid" }],
            new Dictionary<int, List<WhereClause>>
            {
                [1] = [new() { Variable = "ID", Comparator = "=", Values = "7" },
                       new() { Variable = "TEST", Comparator = "IN", Values = "A,B" }],
                [2] = []
            },
            [new() { Id = 5, UniqueId = "MIXED" }, new() { Id = 6, UniqueId = "ENUM" },
             new() { Id = 7, UniqueId = "EMPTY", Terminology = "SDTM 2026-03-27" }],
            [new() { CodeListId = 5, Name = "Z", Order = 2.5f }, new() { CodeListId = 6, Name = "E" },
             new() { CodeListId = 5, Name = "B", Order = 1.5f, DecodedValue = "Beta" },
             new() { CodeListId = 5, Name = "A", Order = 1.5f }]);

        var groups = xml.Descendants(Odm + "ItemGroupDef").ToArray();
        Assert.Equal(["IG.AE", "IG.VS"], groups.Select(g => (string?)g.Attribute("OID")));
        Assert.Equal(["2", "1", "3", "1", null, null], groups.Elements(Odm + "ItemRef").Select(r => (string?)r.Attribute("KeySequence")));
        var lists = xml.Descendants(Odm + "CodeList").ToArray();
        Assert.Equal(["B", "A", "Z"], lists[0].Elements(Odm + "CodeListItem").Select(t => (string?)t.Attribute("CodedValue")));
        Assert.Equal("E", (string?)lists[1].Element(Odm + "EnumeratedItem")?.Attribute("CodedValue"));
        var empty = Assert.Single(lists[2].Elements(Odm + "EnumeratedItem"));
        Assert.Equal("", (string?)empty.Attribute("CodedValue"));
        Assert.Equal("Yes", (string?)empty.Attribute(Def + "ExtendedValue"));

        const string shared = "VS.TEST.IN.VS.ID.EQ.AB7";
        const string other = "VS.test.GE.VS.UNKNOWN.NOT IN.1XY";
        var clauses = xml.Descendants(Def + "WhereClauseDef").ToArray();
        Assert.Equal(["WC." + shared, "WC." + other], clauses.Select(c => (string?)c.Attribute("OID")));
        // The first occurrence supplies the original RangeCheck order, not the sorted OID order.
        Assert.Equal(["IT.VS.ID", "IT.VS.TEST"], clauses[0].Elements(Odm + "RangeCheck").Select(r => (string?)r.Attribute(Def + "ItemOID")));
        Assert.Equal(["7", "A", "B"], clauses[0].Descendants(Odm + "CheckValue").Select(v => v.Value));
        Assert.Equal(["WC." + other, "WC." + shared, "WC." + shared],
            xml.Descendants(Def + "WhereClauseRef").Select(r => (string?)r.Attribute("WhereClauseOID")));
        var refs = xml.Descendants(Def + "ValueListDef").Elements(Odm + "ItemRef").Select(r => (string?)r.Attribute("ItemOID")).ToArray();
        Assert.Equal(["IT.VS.RESULT." + other, "IT.VS.RESULT." + shared, "IT.VS.UNIT." + shared], refs);
        var items = xml.Descendants(Odm + "ItemDef").ToArray();
        Assert.Equal([refs[1], refs[0], refs[2]], items.Skip(6).Select(i => (string?)i.Attribute("OID")));
        Assert.Equal(["VL.VS.RESULT", "VL.VS.UNIT"], items.Elements(Def + "ValueListRef").Select(r => (string?)r.Attribute("ValueListOID")));
    }

    [Fact]
    public void ExportDoesNotRescanMetadataForEveryItem()
    {
        var datasets = Enumerable.Range(0, 10).Select(i => new Dataset { Name = $"D{i}", KeyVariables = "V0 V1" }).ToArray();
        var variables = new CountingList<Variable>(datasets.SelectMany(d => Enumerable.Range(0, 100)
            .Select(i => new Variable { DatasetName = d.Name, VariableName = $"V{i}", Order = i })).ToArray());
        var levels = new CountingList<ValueLevel>(datasets.SelectMany(d => Enumerable.Range(0, 10)
            .Select(i => new ValueLevel { Dataset = d.Name, Variable = "V99", Order = i, WhereClause = $"V0 EQ {i}" })).ToArray());
        var lists = Enumerable.Range(1, 100).Select(i => new CodeList { Id = i, UniqueId = $"L{i}" }).ToArray();
        var terms = new CountingList<Term>(lists.SelectMany(l => Enumerable.Range(0, 20)
            .Select(i => new Term { CodeListId = l.Id, Name = $"T{i}", Order = i })).ToArray());

        var xml = Render(CdiscDataType.Sdtm, datasets, variables, levels, new Dictionary<int, List<WhereClause>>(), lists, terms);
        Assert.Equal(1100, xml.Descendants(Odm + "ItemDef").Count());
        Assert.Equal(100, xml.Descendants(Def + "WhereClauseDef").Count());
        Assert.Equal(2000, xml.Descendants(Odm + "EnumeratedItem").Count());
        output.WriteLine($"Variables: {variables.Reads}, levels: {levels.Reads}, terms: {terms.Reads}");
        Assert.InRange(variables.Reads, variables.Count, 2 * variables.Count);
        Assert.Equal(levels.Count, levels.Reads);
        Assert.Equal(terms.Count, terms.Reads);
    }

    private sealed class CountingList<T>(T[] items) : IReadOnlyList<T>
    {
        public int Reads { get; private set; }
        public int Count => items.Length;
        public T this[int index] { get { Reads++; return items[index]; } }
        public IEnumerator<T> GetEnumerator()
        {
            for (var i = 0; i < Count; i++)
                yield return this[i];
        }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }
}

[Collection(HeadlessUiCollection.Name)]
public sealed class DefineLoadingMessageTests(TrialDesignHeadlessFixture headless)
{
    [Fact]
    public Task DefinePreviewPageLinksOpenTheCapturedProjectsPdfAtTheRequestedPage() => headless.Session.Dispatch(async () =>
    {
        using var stream = new MemoryStream();
        using var database = new LiteDatabase(stream);
        AddAcrf(database, 1, 0, CreateAnnotatedPdf());
        AddAcrf(database, 2, 1, [0, 1, 2]);
        var projects = new CurrentProjectService { CurrentProject = new Project { Id = 1 } };
        var service = new AcrfPreviewService(projects, database);
        var owner = new DefinePreviewWindow(service, 1);
        const string prefix = "https://patches.invalid/acrf/test/";
        owner.Show();
        try
        {
            owner.SetDocument(DefinePreviewWindow.PreviewDocument.Create(
                $"<html><body><a href=\"{prefix}2\">2</a></body></html>", webView2: false, acrfPageLinkPrefix: prefix));
            owner.UpdateLayout();
            projects.CurrentProject = new Project { Id = 2 };

            var request = new WebViewNavigationStartingEventArgs { Request = new Uri(prefix + "2") };
            owner.OnNavigationStarted(null, request);
            Assert.True(request.Cancel);
            Dispatcher.UIThread.RunJobs();

            var pdfWindow = Assert.IsType<AcrfPreviewWindow>(Assert.Single(owner.OwnedWindows));
            var viewer = pdfWindow.FindControl<PdfViewer>("Preview")!;
            var overlay = viewer.FindControl<Grid>("LoadingOverlay")!;
            var until = DateTime.UtcNow.AddSeconds(5);
            while (overlay.IsVisible && DateTime.UtcNow < until)
                await Task.Delay(15);

            Assert.False(overlay.IsVisible);
            Assert.Equal(3, viewer.PageCount);
            Assert.Equal(2, viewer.CurrentPageNumber);
        }
        finally
        {
            owner.Close();
        }
    }, CancellationToken.None);

    [Fact]
    public Task DefinePreviewDoesNotInterceptOrdinaryAnchorsOrInvalidPageUris() => headless.Session.Dispatch(() =>
    {
        using var stream = new MemoryStream();
        using var database = new LiteDatabase(stream);
        var owner = new DefinePreviewWindow(new AcrfPreviewService(new CurrentProjectService(), database), 1);
        const string prefix = "https://patches.invalid/acrf/test/";
        owner.Show();
        try
        {
            owner.SetDocument(DefinePreviewWindow.PreviewDocument.Create("<html></html>", webView2: false, acrfPageLinkPrefix: prefix));
            var anchor = new WebViewNavigationStartingEventArgs { Request = new Uri("https://patches.invalid/define/#IG.AE") };
            owner.OnNavigationStarted(null, anchor);
            Assert.False(anchor.Cancel);

            var invalidPage = new WebViewNavigationStartingEventArgs { Request = new Uri(prefix + "0") };
            owner.OnNavigationStarted(null, invalidPage);
            Assert.False(invalidPage.Cancel);

            var popup = new WebViewNewWindowRequestedEventArgs { Request = new Uri("https://patches.invalid/other.pdf#page=2") };
            owner.OnNewWindowRequested(null, popup);
            Assert.False(popup.Handled);
            Assert.Empty(owner.OwnedWindows);
        }
        finally
        {
            owner.Close();
        }
    }, CancellationToken.None);

    [Fact]
    public async Task AcrfPreviewLoadsLatestUploadForTheProjectCapturedAtClick()
    {
        using var stream = new MemoryStream();
        using var database = new LiteDatabase(stream);
        var projects = new CurrentProjectService();
        var preview = new AcrfPreviewService(projects, database);
        var noProject = await preview.LoadCurrentAsync(default);
        Assert.Equal(UiTextKey.AcrfPreviewNoProject, noProject.Error);

        AddAcrf(database, 1, 0, [1]);
        AddAcrf(database, 1, 1, [2]);
        AddAcrf(database, 2, 2, [3]);
        AddAcrf(database, 3, 3, null);
        projects.CurrentProject = new Project { Id = 1 };
        var pending = preview.LoadCurrentAsync(default);
        projects.CurrentProject = new Project { Id = 2 };
        Assert.Equal(new byte[] { 2 }, (await pending).Bytes);
        Assert.Equal(new byte[] { 3 }, (await preview.LoadCurrentAsync(default)).Bytes);
        projects.CurrentProject = new Project { Id = 3 };
        Assert.Equal(UiTextKey.AcrfPreviewMissingFile, (await preview.LoadCurrentAsync(default)).Error);
        projects.CurrentProject = new Project { Id = 4 };
        Assert.Equal(UiTextKey.AcrfPreviewNoFile, (await preview.LoadCurrentAsync(default)).Error);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => preview.LoadCurrentAsync(new CancellationToken(true)));
    }

    [Theory]
    [InlineData(2, false, null)]
    [InlineData(3, false, null)]
    [InlineData(4, false, UiTextKey.AcrfPreviewPageOutOfRange)]
    [InlineData(2, true, UiTextKey.AcrfPreviewLoadFailed)]
    public Task AcrfPreviewWindowRendersTheRequestedPageAndItsAnnotations(
        int pageNumber, bool invalidPdf, UiTextKey? error) => headless.Session.Dispatch(async () =>
    {
        using var stream = new MemoryStream();
        using var database = new LiteDatabase(stream);
        var projects = new CurrentProjectService { CurrentProject = new Project { Id = 1 } };
        AddAcrf(database, 1, 0, invalidPdf ? [0, 1, 2] : CreateAnnotatedPdf());
        var owner = new AtomUI.Desktop.Controls.Window { Width = 800, Height = 600 };
        owner.Show();
        var window = new AcrfPreviewWindow(new AcrfPreviewService(projects, database), pageNumber);
        window.Show(owner);
        try
        {
            var viewer = window.FindControl<PdfViewer>("Preview")!;
            var status = viewer.FindControl<Avalonia.Controls.TextBlock>("StatusText")!;
            var overlay = viewer.FindControl<Grid>("LoadingOverlay")!;
            var until = DateTime.UtcNow.AddSeconds(5);
            while (overlay.IsVisible && DateTime.UtcNow < until)
                await Task.Delay(15);
            Assert.False(overlay.IsVisible);
            if (error is { } key)
            {
                Assert.Equal(string.Format(UiText.Get(key), pageNumber, 3), status.Text);
                Assert.Equal(0, viewer.CurrentPageNumber);
                return;
            }

            Assert.Equal(3, viewer.PageCount);
            Assert.Equal(pageNumber, viewer.CurrentPageNumber);
            var scroll = viewer.FindControl<Avalonia.Controls.ScrollViewer>("MainScrollViewer")!;
            var pages = viewer.FindControl<StackPanel>("PagesPanel")!;
            var target = (Border)pages.Children[pageNumber - 1];
            Assert.True(scroll.Offset.Y > 100);
            Assert.InRange(target.TranslatePoint(default, scroll)!.Value.Y, 0, scroll.Viewport.Height);
            var bitmap = Assert.IsType<WriteableBitmap>(target.GetVisualDescendants().OfType<Image>().Single().Source);
            if (pageNumber == 2)
            {
                // The cyan FreeText appearance is not part of the page's content stream.
                using var pixels = bitmap.Lock();
                var offset = (int)(70d / 300 * pixels.Size.Height) * pixels.RowBytes +
                             (int)(55d / 300 * pixels.Size.Width) * 4;
                Assert.Equal(unchecked((int)0xFF00FFFF), Marshal.ReadInt32(pixels.Address, offset));
            }

            var pageBox = viewer.FindControl<Avalonia.Controls.TextBox>("CurrentPageNumberText")!;
            Assert.Equal(pageNumber.ToString(), pageBox.Text);
            var slider = viewer.FindControl<Avalonia.Controls.Slider>("ZoomSlider")!;
            var originalWidth = target.Width;
            slider.Value = 125;
            Assert.True(target.Width > originalWidth);
        }
        finally
        {
            window.Close();
            owner.Close();
        }
    }, CancellationToken.None);

    private static void AddAcrf(LiteDatabase database, int projectId, int minute, byte[]? data)
    {
        var file = new ProjectFile
        {
            ProjectId = projectId, FileType = ProjectFileType.Acrf, FileName = "uploaded-acrf.pdf",
            UploadedAt = new DateTime(2025, 1, 1, 0, minute, 0, DateTimeKind.Utc), StorageId = ObjectId.NewObjectId()
        };
        database.GetCollection<ProjectFile>("project_files").Insert(file);
        if (data != null)
        {
            using var upload = new MemoryStream(data);
            database.FileStorage.Upload(file.StorageId.ToString(), file.FileName, upload);
        }
    }

    private static byte[] CreateAnnotatedPdf()
    {
        const string text = "BT /F1 14 Tf 20 270 Td (Sample CRF) Tj ET";
        const string appearance = "0 1 1 rg 0 0 160 65 re f 0 g BT /F1 14 Tf 8 30 Td (AETERM) Tj ET";
        string[] objects =
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Count 3 /Kids [3 0 R 4 0 R 5 0 R] /MediaBox [0 0 300 300] /Resources << /Font << /F1 9 0 R >> >> >>",
            "<< /Type /Page /Parent 2 0 R /Contents 6 0 R >>",
            "<< /Type /Page /Parent 2 0 R /Contents 6 0 R /Annots [7 0 R] >>",
            "<< /Type /Page /Parent 2 0 R /Contents 6 0 R >>",
            $"<< /Length {text.Length} >>\nstream\n{text}\nendstream",
            "<< /Type /Annot /Subtype /FreeText /Rect [50 170 210 235] /Contents (AETERM) /DA (/F1 14 Tf 0 g) /F 4 /AP << /N 8 0 R >> >>",
            $"<< /Type /XObject /Subtype /Form /BBox [0 0 160 65] /Resources << /Font << /F1 9 0 R >> >> /Length {appearance.Length} >>\nstream\n{appearance}\nendstream",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>"
        ];
        var pdf = new StringBuilder("%PDF-1.7\n");
        var offsets = new List<int>();
        for (var i = 0; i < objects.Length; i++)
        {
            offsets.Add(pdf.Length);
            pdf.Append($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }
        var xref = pdf.Length;
        pdf.Append($"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets) pdf.Append($"{offset:D10} 00000 n \n");
        pdf.Append($"trailer\n<< /Size {objects.Length + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(pdf.ToString());
    }

    [Fact]
    public Task LoadingScopesOnlyCloseTheirOwnToastAndRunCallbacks() => headless.Session.Dispatch(() =>
    {
        var stack = new ToastStack();
        ArcMotion.SetLevel(stack, ArcMotionLevel.Off);
        var window = new AtomUI.Desktop.Controls.Window
        {
            Width = 800,
            Height = 600,
            Content = new Grid { Children = { new Border(), stack } }
        };
        window.Show();
        try
        {
            window.UpdateLayout();
            var exportClosedCount = 0;
            var importClosedCount = 0;
            using var export = MessageService.ShowLoading(stack, "Exporting");
            var import = MessageService.ShowLoading(stack, "Importing");
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            Assert.Equal(2, stack.Count);
            Assert.NotNull(stack.Panel);
            Assert.Equal(2, stack.Panel.Present.Count);
            Assert.All(stack.Panel.Present, item => Assert.Equal(ToastKind.Loading, item.Kind));
            Assert.All(stack.Panel.Present, item => Assert.True(item.IsLoading));
            Assert.All(stack.Panel.Present, item => Assert.False(item.IsTimerRunning));

            // TopCenter default: centered horizontally, 16px from top, tucked toast 14px below at 0.95 scale.
            Assert.Equal(ToastStackPosition.TopCenter, stack.Position);
            Assert.Equal(16, stack.Panel.ListRect.Top, 1);
            Assert.Equal((800 - 360) / 2.0, stack.Panel.ListRect.Left, 1);
            Assert.Equal(0, stack.Panel.Present[0].LiftY, 3);
            Assert.Equal(14, stack.Panel.Present[1].LiftY, 3);
            Assert.Equal(0.95, stack.Panel.Present[1].DepthScale, 3);

            import.Close(() =>
            {
                importClosedCount++;
                stack.Show(new ToastOptions { Title = "Import finished", Kind = ToastKind.Success });
            });
            import.Close(() => importClosedCount++);
            import.Dispose();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            Assert.Equal(1, importClosedCount);
            Assert.Equal(2, stack.Count);
            Assert.Contains(stack.Panel.Present, item => item.Title == "Exporting" && item.Kind == ToastKind.Loading);
            Assert.Contains(stack.Panel.Present, item => item.Title == "Import finished" && item.Kind == ToastKind.Success);

            export.Close(() => exportClosedCount++);
            export.Dispose();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            Assert.Equal(1, exportClosedCount);
            var remaining = Assert.Single(stack.Panel.Present);
            Assert.Equal("Import finished", remaining.Title);
            Assert.Equal(ToastKind.Success, remaining.Kind);
        }
        finally
        {
            window.Close();
        }
    }, CancellationToken.None);

    [Fact]
    public Task LoadingScopeMorphsInPlaceOnSuccessAndRunsInitialOnCloseOnDispose() => headless.Session.Dispatch(() =>
    {
        var stack = new ToastStack();
        ArcMotion.SetLevel(stack, ArcMotionLevel.Off);
        var window = new AtomUI.Desktop.Controls.Window
        {
            Width = 800,
            Height = 600,
            Content = new Grid { Children = { new Border(), stack } }
        };
        window.Show();
        try
        {
            window.UpdateLayout();
            using (var loading = MessageService.ShowLoading(stack, "Exporting Excel"))
            {
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                var item = Assert.Single(stack.Panel!.Present);
                Assert.True(item.IsLoading);
                Assert.False(item.IsTimerRunning);

                loading.Success("Define Excel exported successfully");
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();

                // Morphs the exact same ToastStackItem in place instead of stacking a second toast.
                Assert.Equal(1, stack.Count);
                Assert.Same(item, Assert.Single(stack.Panel.Present));
                Assert.Equal(ToastKind.Success, item.Kind);
                Assert.False(item.IsLoading);
                Assert.Equal("Define Excel exported successfully", item.Title);
                Assert.True(item.IsTimerRunning);

                // Swapped glyph layer must be measured/arranged to the icon slot bounds (never 0x0).
                var iconSwap = Assert.Single(item.GetVisualDescendants().OfType<MessagesGlyphSwap>());
                Assert.NotNull(iconSwap.CurrentLayer);
                Assert.Equal(18, iconSwap.CurrentLayer.Bounds.Width, 1);
                Assert.Equal(20, iconSwap.CurrentLayer.Bounds.Height, 1);
            }

            // Leaving the using scope after morphing keeps the morphed success toast visible for its auto-dismiss timer.
            Assert.Equal(1, stack.Count);
            stack.Dismiss();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(0, stack.Count);

            var closedCount = 0;
            using (MessageService.ShowLoading(stack, "Working", onClose: () =>
                   {
                       closedCount++;
                       stack.Show(new ToastOptions { Title = "Done", Kind = ToastKind.Info });
                   }))
            {
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                var loadingItem = Assert.Single(stack.Panel!.Present);
                Assert.Equal(ToastKind.Loading, loadingItem.Kind);
                Assert.Equal(0, closedCount);
            }

            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Assert.Equal(1, closedCount);
            var doneItem = Assert.Single(stack.Panel!.Present);
            Assert.Equal("Done", doneItem.Title);
            Assert.Equal(ToastKind.Info, doneItem.Kind);
        }
        finally
        {
            window.Close();
        }
    }, CancellationToken.None);

    [Fact]
    public Task FullMotionLoadingMorphArrangesNewGlyphLayerAndAlignsIconWithTitle() => headless.Session.Dispatch(() =>
    {
        var stack = new ToastStack();
        ArcMotion.SetLevel(stack, ArcMotionLevel.Full);
        var window = new AtomUI.Desktop.Controls.Window
        {
            Width = 800,
            Height = 600,
            Content = new Grid { Children = { new Border(), stack } }
        };
        window.Show();
        try
        {
            window.UpdateLayout();
            using var loading = MessageService.ShowLoading(stack, "Exporting Excel");
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            var item = Assert.Single(stack.Panel!.Present);
            var iconSwap = Assert.Single(item.GetVisualDescendants().OfType<MessagesGlyphSwap>());
            var loadingLayer = iconSwap.CurrentLayer;
            Assert.NotNull(loadingLayer);
            Assert.True(loadingLayer.IsSpinner);
            Assert.Equal(18, loadingLayer.Bounds.Width, 1);
            Assert.Equal(20, loadingLayer.Bounds.Height, 1);

            loading.Success("Define Excel exported successfully");
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            var successLayer = iconSwap.CurrentLayer;
            Assert.NotNull(successLayer);
            Assert.NotSame(loadingLayer, successLayer);
            Assert.False(successLayer.IsSpinner);
            Assert.Equal(18, successLayer.Bounds.Width, 1);
            Assert.Equal(20, successLayer.Bounds.Height, 1);

            var titleSwap = item.GetVisualDescendants().OfType<MessagesTextSwap>().First(x => x.Name == "PART_Title");
            Assert.NotNull(titleSwap.CurrentBlock);
            Assert.True(titleSwap.CurrentBlock.Bounds.Width > 0);
            Assert.True(titleSwap.CurrentBlock.Bounds.Height > 0);

            var iconTop = iconSwap.TranslatePoint(new Point(0, 0), item)!.Value.Y;
            var titleTop = titleSwap.TranslatePoint(new Point(0, 0), item)!.Value.Y;
            var closeButton = item.CloseButton!;
            var closeTop = closeButton.TranslatePoint(new Point(0, 0), item)!.Value.Y;
            var iconCenterY = iconTop + iconSwap.Bounds.Height / 2.0;
            var firstLineCenterY = titleTop + titleSwap.LineHeight / 2.0;
            var closeCenterY = closeTop + closeButton.Bounds.Height / 2.0;

            Assert.InRange(Math.Abs(iconTop - titleTop), 0, 1.0);
            Assert.InRange(Math.Abs(iconCenterY - firstLineCenterY), 0, 1.5);
            Assert.InRange(Math.Abs(iconCenterY - closeCenterY), 0, 1.5);

            // Also verify a single-line title shares the exact same vertical center as icon and close button.
            stack.Update(item.Id, new ToastUpdate { Title = "Saved", Kind = ToastKind.Info });
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            var infoLayer = iconSwap.CurrentLayer;
            Assert.NotNull(infoLayer);
            Assert.NotSame(successLayer, infoLayer);
            Assert.Equal(18, infoLayer.Bounds.Width, 1);
            Assert.Equal(20, infoLayer.Bounds.Height, 1);
            Assert.Equal(20, titleSwap.Bounds.Height, 1);
            var singleLineCenterY = titleSwap.TranslatePoint(new Point(0, 0), item)!.Value.Y + titleSwap.Bounds.Height / 2.0;
            Assert.InRange(Math.Abs(iconCenterY - singleLineCenterY), 0, 1.5);
        }
        finally
        {
            window.Close();
        }
    }, CancellationToken.None);

    [Fact]
    public async Task ScheduledDefinePageRefreshesUseIndependentSqliteConnections()
    {
        using var db = new AotSqlSugarScope([
            new ConnectionConfig { ConfigId = "project", DbType = DbType.Sqlite, ConnectionString = "Data Source=:memory:" }
        ]);
        var (callerConnection, refreshed) = await headless.Session.Dispatch(async () =>
        {
            var caller = db.GetConnectionScope("project").Ado.Connection;
            var first = new TaskCompletionSource<IDbConnection>(TaskCreationOptions.RunContinuationsAsynchronously);
            var second = new TaskCompletionSource<IDbConnection>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var firstRegistration = ScheduleRefresh(first);
            using var secondRegistration = ScheduleRefresh(second);
            // Keep the headless dispatcher pumping while the queued refreshes post back to it.
            var connections = await Task.WhenAll(first.Task, second.Task).WaitAsync(TimeSpan.FromSeconds(5));
            return (caller, connections);
        }, CancellationToken.None);

        Assert.NotSame(callerConnection, refreshed[0]);
        Assert.NotSame(callerConnection, refreshed[1]);
        Assert.NotSame(refreshed[0], refreshed[1]);

        IDisposable ScheduleRefresh(TaskCompletionSource<IDbConnection> completion)
        {
            var page = new TestDefinePage();
            // The base implementation activates synchronously; no region navigation is needed here.
            page.OnNavigatedToAsync(null!).GetAwaiter().GetResult();
            return page.RegisterActiveProjectRefresh(async cancellationToken =>
            {
                var connection = await Task.Run(() => db.GetConnectionScope("project").Ado.Connection, cancellationToken);
                completion.SetResult(connection);
            });
        }
    }

    private sealed class TestDefinePage : ConfirmNavigationViewModelBase;

    [Fact]
    public Task PreviewFocusRemainsAvailableAfterWebView2QuotaError() => headless.Session.Dispatch(() =>
    {
        if (!OperatingSystem.IsWindows())
            return;

        var webView = new TestPreviewWebView(new COMException("MoveFocus", unchecked((int)0x80070718)));
        var button = new Avalonia.Controls.Button();
        var window = new Avalonia.Controls.Window { Content = new StackPanel { Children = { button, webView } } };
        window.Show();
        try
        {
            Assert.True(button.Focus());
            Assert.True(webView.Focus());
            Assert.True(webView.IsFocused);
            Assert.Equal(1, webView.FocusAttempts);

            Assert.True(button.Focus());
            Assert.True(webView.Focus());
            Assert.True(webView.IsFocused);
            Assert.Equal(2, webView.FocusAttempts);
        }
        finally { window.Close(); }
    }, CancellationToken.None);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task PreviewFocusPropagatesOtherExceptions(bool otherHResult) => headless.Session.Dispatch(() =>
    {
        var failure = otherHResult
            ? new COMException("Other COM failure", unchecked((int)0x80004005))
            : new ExternalException("Not a COM failure", unchecked((int)0x80070718));
        var webView = new TestPreviewWebView(failure);
        var window = new Avalonia.Controls.Window { Content = webView };
        window.Show();
        try
        {
            Assert.Same(failure, Record.Exception(() => { webView.Focus(); }));
            Assert.Equal(1, webView.FocusAttempts);
        }
        finally { window.Close(); }
    }, CancellationToken.None);

    private sealed class TestPreviewWebView(Exception firstFailure) : DefinePreviewWindow.PreviewWebView
    {
        public int FocusAttempts { get; private set; }

        protected override void ForwardFocus(FocusChangedEventArgs e)
        {
            if (++FocusAttempts == 1)
                throw firstFailure;

            base.ForwardFocus(e);
        }
    }

    [Fact]
    public Task PreviewClosesItsLoadingMessageWhenClosedBeforeNavigation() => headless.Session.Dispatch(() =>
    {
        var preview = new DefinePreviewWindow();
        ArcMotion.SetLevel(preview.Messages, ArcMotionLevel.Off);
        preview.Show();
        var stack = preview.Messages;
        try
        {
            preview.UpdateLayout();
            var item = Assert.Single(stack.Panel!.Present);
            Assert.Equal(ToastKind.Loading, item.Kind);
            Assert.True(item.IsLoading);
            Assert.False(string.IsNullOrWhiteSpace(item.Title));
            var title = Assert.Single(item.GetVisualDescendants().OfType<Avalonia.Controls.TextBlock>(), text => text.Text == item.Title);
            Assert.True(title.Bounds.Width > 0 && title.Bounds.Height > 0);
        }
        finally
        {
            preview.Close();
        }
        Assert.Equal(0, stack.Count);
        Assert.Empty(stack.Panel!.Present);
    }, CancellationToken.None);
}
