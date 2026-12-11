namespace Pinnacle21.Define.Models;

public sealed class Dictionary : MappedBeanModel
{
    public string? Oid { get; set => field = JavaText.Trim(value); }
    public string? Name { get; set => field = JavaText.Trim(value); }
    public string? DataType { get; set => field = JavaText.Trim(value); }
    public string? DictionaryName { get; set => field = JavaText.Trim(value); }
    public string? Version { get; set => field = JavaText.Trim(value); }
    public string? CommentOid { get; set; }
    public Dictionary SetOid(string? value) { Oid = value; return this; }
    public Dictionary SetName(string? value) { Name = value; return this; }
    public Dictionary SetDataType(string? value) { DataType = value; return this; }
    public Dictionary SetDictionary(string? value) { DictionaryName = value; return this; }
    public string? GetDictionary() => DictionaryName;
    public Dictionary SetVersion(string? value) { Version = value; return this; }
    public Dictionary SetCommentOid(string? value) { CommentOid = value; return this; }
}
