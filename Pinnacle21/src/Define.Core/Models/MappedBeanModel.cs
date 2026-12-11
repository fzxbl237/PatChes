namespace Pinnacle21.Define.Models;

public class ExcelRecord
{
    public const string YesLiteral = "Yes";
    public const string NoLiteral = "No";
    public int RowNum { get; set; }
    public string? SheetName { get; set; }
    public ExcelRecord SetRow(int rowNum) { RowNum = rowNum; return this; }
    public ExcelRecord SetSheetName(string? name) { SheetName = name; return this; }
}

public class MappedBeanModel : ExcelRecord
{
    public int? Id { get; set; }
    public MappedBeanModel SetId(int? id) { Id = id; return this; }
}
