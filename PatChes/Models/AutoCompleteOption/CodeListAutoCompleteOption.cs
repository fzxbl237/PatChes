using AutoCompleteOptionBase = AtomUI.Desktop.Controls.AutoCompleteOption;
using PatChes.Models;

namespace PatChes.Models.AutoCompleteOption;

public record CodeListAutoCompleteOption : AutoCompleteOptionBase
{
    public CodeList? CodeList { get; set; }
}
