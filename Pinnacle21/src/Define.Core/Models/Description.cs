namespace Pinnacle21.Define.Models;

public sealed class Description
{
    public string? Language { get; set; }
    public string? Text { get; set; }
    public Description SetLanguage(string? value) { Language = value; return this; }
    public Description SetText(string? value) { Text = value; return this; }
}

public sealed class DocumentReference
{
    public string? DocumentId { get; set; }
    public Document? Document { get; set; }
    public string? Pages { get; set; }
    public DocumentReference SetDocumentId(string? value) { DocumentId = value; return this; }
    public DocumentReference SetDocument(Document? value) { Document = value; return this; }
    public DocumentReference SetPages(string? value) { Pages = value; return this; }
}
