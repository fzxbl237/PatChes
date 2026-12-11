using SqlSugar;

namespace PatChes.Models.Settings;

[Tenant("setting")]
[SugarTable("adam_ct_version")]
public class AdamCtVersion
{
    [SugarColumn(IsPrimaryKey = true, ColumnName = "bit_index")]
    public int BitIndex { get; set; }

    [SugarColumn(ColumnName = "version_date")]
    public string VersionDate { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "is_latest")]
    public int IsLatest { get; set; }

    public static (long MaskLo, long MaskHi) GetVersionMask(int bitIndex) =>
        SdtmCtVersion.GetVersionMask(bitIndex);
}

[Tenant("setting")]
[SugarTable("adam_ct_code_list")]
public class AdamCtCodeList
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

[Tenant("setting")]
[SugarTable("adam_ct_term")]
public class AdamCtTerm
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
