namespace Pinnacle21.Define.Models.Arm;

public sealed class AnalysisVariable
{
    public Item? Item { get; set; }
    public AnalysisVariable SetItem(Item? value) { Item = value; return this; }
}
public sealed class AnalysisDataset
{
    private readonly List<AnalysisVariable> variables = [];
    public ItemGroup? ItemGroup { get; set; }
    public WhereClause? WhereClause { get; set; }
    public IReadOnlyList<AnalysisVariable> GetAnalysisVariables() => variables.AsReadOnly();
    public AnalysisDataset Add(AnalysisVariable value) { variables.Add(value); return this; }
    public AnalysisDataset AddAll(IEnumerable<AnalysisVariable> values) { variables.AddRange(values); return this; }
    public AnalysisDataset SetItemGroup(ItemGroup? value) { ItemGroup = value; return this; }
    public AnalysisDataset SetWhereClause(WhereClause? value) { WhereClause = value; return this; }
}
public sealed class AnalysisDatasets
{
    private readonly List<AnalysisDataset> datasets = [];
    public string? CommentOid { get; set; }
    public Comment? Comment { get; set; }
    public IReadOnlyList<AnalysisDataset> GetDatasets() => datasets.AsReadOnly();
    public AnalysisDatasets Add(AnalysisDataset value) { datasets.Add(value); return this; }
    public AnalysisDatasets AddAll(IEnumerable<AnalysisDataset>? values) { if (values is not null) datasets.AddRange(values); return this; }
    public AnalysisDatasets SetCommentOid(string? value) { CommentOid = value; return this; }
    public AnalysisDatasets SetComment(Comment? value) { Comment = value; return this; }
}
public sealed class ProgrammingCode
{
    public string? Context { get; set; }
    public string? Code { get; set; }
    public DocumentReference? DocumentReference { get; set; }
    public ProgrammingCode SetContext(string? value) { Context = value; return this; }
    public ProgrammingCode SetCode(string? value) { Code = value; return this; }
    public ProgrammingCode SetDocumentReference(DocumentReference? value) { DocumentReference = value; return this; }
}
public sealed class Documentation
{
    private readonly List<DocumentReference> references = [];
    public Description? Description { get; set; }
    public List<DocumentReference> GetDocumentReferences() => references;
    public Documentation AddDocumentReference(DocumentReference? value) { if (value is not null) references.Add(value); return this; }
    public Documentation SetDescription(Description? value) { Description = value; return this; }
}
public sealed class AnalysisResult
{
    public string? Oid { get; set; }
    public string? GetOID() => Oid;
    public string? ParameterOid { get; set; }
    public string? ParamcdDataset { get; set; }
    public string? AnalysisReason { get; set; }
    public string? AnalysisPurpose { get; set; }
    public Description? Description { get; set; }
    public AnalysisDatasets? AnalysisDatasets { get; set; }
    public Documentation? Documentation { get; set; }
    public ProgrammingCode? ProgrammingCode { get; set; }
    public AnalysisResult SetOid(string? value) { Oid = value; return this; }
    public AnalysisResult SetOID(string? value) => SetOid(value);
    public AnalysisResult SetParameterOid(string? value) { ParameterOid = value; return this; }
    public AnalysisResult SetParameterOID(string? value) => SetParameterOid(value);
    public AnalysisResult SetParamcdDataset(string? value) { ParamcdDataset = value; return this; }
    public AnalysisResult SetAnalysisReason(string? value) { AnalysisReason = value; return this; }
    public AnalysisResult SetAnalysisPurpose(string? value) { AnalysisPurpose = value; return this; }
    public AnalysisResult SetDescription(Description? value) { Description = value; return this; }
    public AnalysisResult SetAnalysisDatasets(AnalysisDatasets? value) { AnalysisDatasets = value; return this; }
    public AnalysisResult SetDocumentation(Documentation? value) { Documentation = value; return this; }
    public AnalysisResult SetProgrammingCode(ProgrammingCode? value) { ProgrammingCode = value; return this; }
    public override string ToString() => $"AnalysisResult{{oid='{Oid ?? "null"}', parameterOid='{ParameterOid ?? "null"}', paramcdDataset='{ParamcdDataset ?? "null"}', analysisReason='{AnalysisReason ?? "null"}', analysisPurpose='{AnalysisPurpose ?? "null"}', description={Description?.ToString() ?? "null"}, analysisDatasets={AnalysisDatasets?.ToString() ?? "null"}, documentation={Documentation?.ToString() ?? "null"}, code={ProgrammingCode?.ToString() ?? "null"}}}";
}
public sealed class ResultDisplay
{
    private readonly List<AnalysisResult> results = [];
    public string? Oid { get; set; }
    public string? GetOID() => Oid;
    public string? Name { get; set; }
    public Description? Description { get; set; }
    public DocumentReference? DocumentReference { get; set; }
    public IReadOnlyList<AnalysisResult> GetAnalysisResults() => results.AsReadOnly();
    public ResultDisplay Add(AnalysisResult value) { results.Add(value); return this; }
    public ResultDisplay AddAll(IEnumerable<AnalysisResult>? values) { if (values is not null) results.AddRange(values); return this; }
    public ResultDisplay SetOid(string? value) { Oid = value; return this; }
    public ResultDisplay SetOID(string? value) => SetOid(value);
    public ResultDisplay SetName(string? value) { Name = value; return this; }
    public ResultDisplay SetDescription(Description? value) { Description = value; return this; }
    public ResultDisplay SetDocumentReference(DocumentReference? value) { DocumentReference = value; return this; }
}
