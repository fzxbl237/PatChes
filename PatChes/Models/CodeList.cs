using System.Collections.Generic;
using PatChes.Models.Enums;
using SqlSugar;

namespace PatChes.Models;

[TenantAttribute("project")]
public class CodeList
{
    [SugarColumn(IsPrimaryKey = true, IsIdentity = true)]
    public int Id { get; set; }
    
    [SugarColumn(IsNullable = true)]
    public string? UniqueId { get; set; }
    
    [SugarColumn(IsNullable = true)]
    public string? CodeListRef { get; set; }
    
    [SugarColumn(IsNullable = true)]
    public string? Name { get; set; }
    
    [SugarColumn(IsNullable = true)]
    public string? Code { get; set; }
    
    [SugarColumn(IsNullable = true)]
    public string? Type { get; set; }
    
    [SugarColumn(IsNullable = true)]
    public string? Terminology { get; set; }
    
    [SugarColumn(IsNullable = true)]
    public int CommentId { get; set; }
    
    [Navigate(NavigateType.OneToOne, nameof(CommentId))]
    public Comment? Comment { get; set; }
    
    [SugarColumn(IsNullable = true)]
    public string? CommentUniqueId{ get; set; }
    
    [SugarColumn(IsNullable = true)]
    public string? DeveloperNotes { get; set; }
    
    [SugarColumn(IsNullable = false)]
    public bool HasErrors { get; set; } = false;
    
    [Navigate(NavigateType.OneToMany, nameof(Term.CodeListId))]
    public List<Term>?  Terms { get; set; }
    
    public CdiscDataType CdiscDataType { get; set; }
    
    public int ProjectId { get; set; }
}
