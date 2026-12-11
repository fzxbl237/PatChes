using System.Globalization;

namespace Pinnacle21.Define.Models;

public enum DocumentType { AnnotatedCrf, Supplemental, Leaf }

public sealed class Document : MappedBeanModel
{
    public string? Oid { get; set => field = JavaText.Trim(value); }
    public string? Title { get; set => field = JavaText.Trim(value); }
    public string? Href { get; set => field = JavaText.Trim(value); }
    public DocumentType? Type { get; set; }
    public Document SetType(string? href)
    {
        Type = JavaText.IsBlank(href) ? DocumentType.Leaf : BaseName(href!).ToLower(CultureInfo.CurrentCulture).EndsWith("crf", StringComparison.Ordinal) ? DocumentType.AnnotatedCrf : DocumentType.Supplemental;
        return this;
    }
    public Document SetType(DocumentType type) => SetType((DocumentType?)type);
    public Document SetType(DocumentType? type) { Type = type; return this; }
    public Document SetOid(string? value) { Oid = value; return this; }
    public Document SetTitle(string? value) { Title = value; return this; }
    public Document SetHref(string? value) { Href = value; return this; }
    private static string BaseName(string href)
    {
        if (href.Contains('\0')) throw new ArgumentException("Null byte present in file/path name. There are no known legitimate use cases for such data, but several injection attacks may use it", nameof(href));
        var separator = Math.Max(href.LastIndexOf('/'), href.LastIndexOf('\\'));
        var name = separator < 0 ? href : href[(separator + 1)..];
        var dot = name.LastIndexOf('.');
        return dot < 0 ? name : name[..dot];
    }
}
