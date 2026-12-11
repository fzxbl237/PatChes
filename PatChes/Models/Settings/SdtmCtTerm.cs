using SqlSugar;

namespace PatChes.Models.Settings;

[Tenant("setting")]
[SugarTable("sdtm_ct_term")]
public class SdtmCtTerm
{
    [SugarColumn(IsPrimaryKey = true, IsIdentity = true, ColumnName = "id")]
    public int Id { get; set; }

    [SugarColumn(ColumnName = "code_list_ref")]
    public string? CodeListRef { get; set; }

    [SugarColumn(IsNullable = true, ColumnName = "code_value")]
    public string? CodeValue { get; set; }

    [SugarColumn(IsNullable = true, ColumnName = "code")]
    public string? Code { get; set; }

    [SugarColumn(IsNullable = true, ColumnName = "decoded_value")]
    public string? DecodedValue { get; set; }

    [SugarColumn(ColumnName = "version_mask_lo")]
    public long VersionMaskLo { get; set; }

    [SugarColumn(ColumnName = "version_mask_hi")]
    public long VersionMaskHi { get; set; }

    public CodeListTerm ToCodeListTerm() => new()
    {
        Id = Id,
        CodeListRef = CodeListRef,
        CodeValue = CodeValue,
        Code = Code,
        DecodedValue = DecodedValue,
    };
}
