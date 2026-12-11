using Pinnacle21.Define.Parsers.Xml.Util;

namespace Pinnacle21.Define.Models;

public sealed class Method : MappedBeanModel
{
    public string? Oid { get; set => field = JavaText.Trim(value); }
    public string? Name { get; set => field = JavaText.Trim(value); }
    public string? Type { get; set => field = JavaText.Trim(value); }
    public string? Description { get; set => field = JavaText.Trim(value); }
    public string? Language { get; set => field = JavaText.Trim(value); }
    public string? DocumentOid { get; set => field = JavaText.Trim(value); }
    public string? Pages { get; set => field = JavaText.Trim(value); }
    public string? FirstPage { get; set => field = JavaText.Trim(value); }
    public string? LastPage { get; set => field = JavaText.Trim(value); }
    public string? ExpressionContext { get; set => field = JavaText.Trim(value); }
    public string? ExpressionCode { get; set => field = JavaText.Trim(value); }
    public string? AnyPages => ParserUtils.AggregatePages(Pages, FirstPage, LastPage);
    public Method SetOid(string? value) { Oid = value; return this; }
    public Method SetName(string? value) { Name = value; return this; }
    public Method SetType(string? value) { Type = value; return this; }
    public Method SetDescription(string? value) { Description = value; return this; }
    public Method SetLanguage(string? value) { Language = value; return this; }
    public Method SetDocumentOid(string? value) { DocumentOid = value; return this; }
    public Method SetPages(string? value) { Pages = value; return this; }
    public Method SetFirstPage(string? value) { FirstPage = value; return this; }
    public Method SetLastPage(string? value) { LastPage = value; return this; }
    public Method SetExpressionContext(string? value) { ExpressionContext = value; return this; }
    public Method SetExpressionCode(string? value) { ExpressionCode = value; return this; }
}
