using SqlSugar;

namespace PatChes.Models.Settings;

[Tenant("setting")]
[SugarTable("sdtm_ct_code_list")]
public class SdtmCtCodeList
{
    [SugarColumn(IsPrimaryKey = true, IsIdentity = true, ColumnName = "id")]
    public int Id { get; set; }

    [SugarColumn(ColumnName = "code_list_ref")]
    public string? CodeListRef { get; set; }

    [SugarColumn(IsNullable = true, ColumnName = "code_list_code")]
    public string? CodeListCode { get; set; }

    [SugarColumn(IsNullable = true, ColumnName = "code_list_name")]
    public string? CodeListName { get; set; }

    [SugarColumn(IsNullable = true, ColumnName = "extensible")]
    public string? Extensible { get; set; }

    [SugarColumn(ColumnName = "version_mask_lo")]
    public long VersionMaskLo { get; set; }

    [SugarColumn(ColumnName = "version_mask_hi")]
    public long VersionMaskHi { get; set; }

    public CodeListReference ToCodeListReference() => new()
    {
        CodeListRef = CodeListRef,
        CodeListCode = CodeListCode,
        CodeListName = CodeListName,
        Extensible = Extensible,
    };
}
