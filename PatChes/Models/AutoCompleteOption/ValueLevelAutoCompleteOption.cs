using AutoCompleteOptionBase = AtomUI.Desktop.Controls.AutoCompleteOption;
using PatChes.Models;

namespace PatChes.Models.AutoCompleteOption;

public record ValueLevelAutoCompleteOption : AutoCompleteOptionBase
{
    public Dataset? Dataset { get; set; }
    public Variable? Variable { get; set; }
    public CodeList? CodeList { get; set; }
    public Method? Method { get; set; }
    public Comment? Comment { get; set; }
}
