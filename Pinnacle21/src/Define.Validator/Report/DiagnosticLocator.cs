using Pinnacle21.Define.Models;

namespace Pinnacle21.Define.Validator.Report;

public sealed class DiagnosticLocator
{
    public DiagnosticLocator() { }
    public DiagnosticLocator(MappedBeanModel model, string? columnName) : this(model.SheetName, columnName, model.Id ?? -1) { }
    public DiagnosticLocator(string? sheetName, string? columnName, int id) { SheetName = sheetName; ColumnName = columnName; Id = id; }
    public string? SheetName { get; set; }
    public string? ColumnName { get; set; }
    public int Id { get; set; }
}
