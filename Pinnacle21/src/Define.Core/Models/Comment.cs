using Pinnacle21.Define.Parsers.Xml.Util;

namespace Pinnacle21.Define.Models;

public sealed class Comment : MappedBeanModel
{
    public string? Oid { get; set => field = JavaText.Trim(value); }
    public string? Description { get; set => field = JavaText.Trim(value); }
    public string? DocumentOid { get; set => field = JavaText.Trim(value); }
    public string? Pages { get; set => field = JavaText.Trim(value); }
    public string? FirstPage { get; set => field = JavaText.Trim(value); }
    public string? LastPage { get; set => field = JavaText.Trim(value); }
    public string? AnyPages => ParserUtils.AggregatePages(Pages, FirstPage, LastPage);
    public Comment SetOid(string? value) { Oid = value; return this; }
    public Comment SetDescription(string? value) { Description = value; return this; }
    public Comment SetDocumentOid(string? value) { DocumentOid = value; return this; }
    public Comment SetPages(string? value) { Pages = value; return this; }
    public Comment SetFirstPage(string? value) { FirstPage = value; return this; }
    public Comment SetLastPage(string? value) { LastPage = value; return this; }
}
