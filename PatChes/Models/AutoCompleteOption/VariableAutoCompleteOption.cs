using AutoCompleteOptionBase = AtomUI.Desktop.Controls.AutoCompleteOption;
using PatChes.Models;

namespace PatChes.Models.AutoCompleteOption;

public record VariableAutoCompleteOption : AutoCompleteOptionBase
{
    public Method? Method { get; set; }
    public Comment? Comment { get; set; }
    public CodeList? CodeList { get; set; }
    public string? UniqueId { get; set; }
    public string? Name { get; set; }
    public string? Color { get; set; }
    public string? Tag { get; set; }
}
