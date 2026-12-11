using SqlSugar;

namespace PatChes.Models;

[SugarTable("config_dictionary_version")]
[TenantAttribute("setting")]
public class DictionaryVersion
{
    [SugarColumn(IsPrimaryKey = true, IsIdentity = true)]
    public int Id { get; set; }

    [SugarColumn(IsNullable = true)]
    public string? DictionaryName { get; set; }

    [SugarColumn(IsNullable = true)]
    public string? Version { get; set; }
}
