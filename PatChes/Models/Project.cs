using System.Collections.Generic;
using SqlSugar;

namespace PatChes.Models;

[TenantAttribute("project")]
public class Project
{
    [SugarColumn(IsPrimaryKey = true, IsIdentity = true)]
    public int Id { get; set; }

    public string? ProjectCode { get; set; }

    [SugarColumn(IsNullable = true)]
    public string? ProtocolCode { get; set; }

    [SugarColumn(IsNullable = true)]
    public string? ProtocolDescription { get; set; }

    [SugarColumn(IsNullable = true)]
    public string? DrugCode { get; set; }

    [Navigate(NavigateType.OneToOne, nameof(Id), nameof(ProjectConfig.ProjectId))]
    public ProjectConfig? Config { get; set; }

    [Navigate(NavigateType.OneToMany, nameof(Dataset.ProjectId))]
    public List<Dataset>? Datasets { get; set; }

    [SugarColumn(IsNullable = false)]
    public bool HasErrors { get; set; } = false;
}