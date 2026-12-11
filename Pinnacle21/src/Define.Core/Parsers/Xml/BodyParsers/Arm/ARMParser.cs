using System.Xml.Linq;
using Pinnacle21.Define.Models;
using Pinnacle21.Define.Models.Arm;
using Pinnacle21.Define.Parsers.Xml.Util;

namespace Pinnacle21.Define.Parsers.Xml.BodyParsers.Arm;

public sealed class ARMParser
{
    private Func<string?, WhereClause?>? findWhereClause;
    private Study study = null!;
    private XPathEvaluator? evaluator;
    private DefineMetadata Metadata { get; set; } = null!;
    private static string? Attribute(XElement? element, string name) => BodyParser.Attribute(element, name);
    private static XElement? Child(XElement? element, string name) => BodyParser.Child(element, name);
    private static IEnumerable<XElement> Children(XElement? element, string name) => BodyParser.Children(element, name);
    public ARMParser SetWhereClauseMap(IReadOnlyDictionary<string, WhereClause> value) { findWhereClause = value is null ? null : key => key is null ? null : value.GetValueOrDefault(key); return this; }
    internal ARMParser SetWhereClauseMap(IReadOnlyDictionary<ValueTuple<string?>, WhereClause> value) { findWhereClause = value is null ? null : key => value.GetValueOrDefault(new(key)); return this; }
    public ARMParser SetStudy(Study value) { study = value; Metadata = value.DefineMetadata; return this; }
    public ARMParser SetXPathEvaluator(XPathEvaluator value) { evaluator = value; return this; }
    public ProgrammingCode? ParseProgrammingCode(XElement? element) => element is null ? null : new ProgrammingCode
    {
        Context = Attribute(element, "Context"), Code = BodyParser.ElementText(Child(element, "Code")),
        DocumentReference = ParseDocumentReference(Child(element, "DocumentRef"))
    };
    public Documentation? ParseDocumentation(XElement? element)
    {
        if (element is null) return null;
        var documentation = new Documentation { Description = ParseDescription(Child(element, "Description")) };
        foreach (var reference in Children(element, "DocumentRef")) documentation.AddDocumentReference(ParseDocumentReference(reference));
        return documentation;
    }
    public DocumentReference? ParseDocumentReference(XElement? element)
    {
        if (element is null) return null;
        var oid = ParserUtils.SubstringWithPrefix(Metadata.Prefixes.Leaf, Attribute(element, "leafID"));
        var result = new DocumentReference { DocumentId = oid, Document = study.GetDocument(oid) };
        var pages = Child(element, "PDFPageRef");
        if (!JavaText.IsBlank(Attribute(pages, "PageRefs"))) result.Pages = Attribute(pages, "PageRefs");
        else if (!JavaText.IsBlank(Attribute(pages, "FirstPage")) && !JavaText.IsBlank(Attribute(pages, "LastPage"))) result.Pages = Attribute(pages, "FirstPage") + "-" + Attribute(pages, "LastPage");
        return result;
    }
    public AnalysisDatasets? ParseAnalysisDatasets(XElement? element)
    {
        if (element is null) return null;
        var oid = ParserUtils.SubstringWithPrefix(Metadata.Prefixes.Comment, Attribute(element, "CommentOID"));
        var result = new AnalysisDatasets { CommentOid = oid, Comment = study.GetComment(oid) };
        foreach (var child in Children(element, "AnalysisDataset"))
        {
            var dataset = new AnalysisDataset { ItemGroup = study.GetItemGroupByOid(ParserUtils.SubstringWithPrefix(Metadata.Prefixes.ItemGroup, Attribute(child, "ItemGroupOID"))) };
            var reference = Child(child, "WhereClauseRef");
            if (reference is not null)
            {
                var rawOid = Attribute(reference, "WhereClauseOID");
                var whereOid = ParserUtils.SubstringWithPrefix(Metadata.Prefixes.WhereClause, rawOid);
                var where = study.GetWhereClause(whereOid);
                if (where is null)
                {
                    where = (findWhereClause ?? throw new NullReferenceException())(BodyParser.Trim(rawOid));
                    study.SetWhereClause(whereOid, where!);
                }
                dataset.WhereClause = where;
            }
            foreach (var variable in Children(child, "AnalysisVariable")) dataset.Add(new AnalysisVariable { Item = study.GetItemByOid(ParserUtils.SubstringWithPrefix(Metadata.Prefixes.Item, Attribute(variable, "ItemOID"))) });
            result.Add(dataset);
        }
        return result;
    }
    public List<AnalysisResult>? ParseAnalysisResult(IEnumerable<XElement>? elements)
    {
        var results = elements?.Select(element => ParseAnalysisResult(element)!).ToList();
        return results is { Count: > 0 } ? results : null;
    }
    public AnalysisResult? ParseAnalysisResult(XElement? element)
    {
        if (element is null) return null;
        var parameter = Attribute(element, "ParameterOID");
        var dataset = JavaText.IsBlank(parameter) ? null : (evaluator ?? throw new NullReferenceException()).SelectSingleElement("/*[self::ODM or self::odm:ODM]/odm:Study/odm:MetaDataVersion/odm:ItemGroupDef[odm:ItemRef[@ItemOID=$id]]", new Dictionary<string, string> { ["id"] = parameter! });
        return new AnalysisResult
        {
            Oid = ParserUtils.SubstringWithPrefix(Metadata.Prefixes.AnalysisResult, Attribute(element, "OID")),
            ParameterOid = ParserUtils.SubstringWithPrefix(Metadata.Prefixes.Item, parameter), ParamcdDataset = Attribute(dataset, "Name"),
            AnalysisReason = Attribute(element, "AnalysisReason"), AnalysisPurpose = Attribute(element, "AnalysisPurpose"),
            Description = ParseDescription(Child(element, "Description")), AnalysisDatasets = ParseAnalysisDatasets(Child(element, "AnalysisDatasets")),
            Documentation = ParseDocumentation(Child(element, "Documentation")), ProgrammingCode = ParseProgrammingCode(Child(element, "ProgrammingCode"))
        };
    }
    private static Description? ParseDescription(XElement? element)
    {
        var text = Child(element, "TranslatedText");
        return text is null ? null : new Description { Text = BodyParser.ElementText(text), Language = Attribute(text, "lang") };
    }
    public ResultDisplay ParseResultDisplay(XElement element) => new ResultDisplay
    {
        Oid = ParserUtils.SubstringWithPrefix(Metadata.Prefixes.ResultDisplay, Attribute(element, "OID")), Name = Attribute(element, "Name"),
        Description = ParseDescription(Child(element, "Description")), DocumentReference = ParseDocumentReference(Child(element, "DocumentRef"))
    }.AddAll(ParseAnalysisResult(Children(element, "AnalysisResult")));
}

