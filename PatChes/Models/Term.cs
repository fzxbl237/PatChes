using PatChes.Models.Enums;
using MiniExcelLibs.Attributes;
using SqlSugar;

namespace PatChes.Models;

[SugarTable("Term")]
[TenantAttribute("project")]
public class Term
{
    [SugarColumn(IsPrimaryKey = true, IsIdentity = true)]
    public int Id { get; set; }
    
    [SugarColumn(IsNullable = true)]
    public string? Name { get; set; }
    
    [SugarColumn(IsNullable = true)]
    public int CommentId { get; set; }
    
    [Navigate(NavigateType.OneToOne, nameof(CommentId))]
    public Comment? Comment { get; set; }
    
    [SugarColumn(IsIgnore=true)]
    public string? CommentUniqueId { get; set; }
    
    public int CodeListId { get; set; }
    
    [Navigate(NavigateType.OneToOne, nameof(CodeListId))]
    public CodeList? CodeList { get; set; }
    
    [SugarColumn(IsNullable = true)]
    public string? CodeListUniqueId { get; set; }
    
    public float Order { get; set; }
    
    
    [SugarColumn(IsNullable = true)]
    public string? Code { get; set; }
    
    [SugarColumn(IsNullable = true)]
    public string? DecodedValue { get; set; }
    
    [SugarColumn(IsNullable = false)]
    public bool HasErrors { get; set; } = false;
    
    public bool IsNameDuplicate{ get; set; }
    
    public bool DecodedValueConsistent { get; set; } = true;
    
    public CdiscDataType CdiscDataType { get; set; }
    
    public int ProjectId { get; set; }
}
