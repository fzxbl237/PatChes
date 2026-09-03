using AutoCompleteOptionBase = AtomUI.Desktop.Controls.AutoCompleteOption;
using PatChes.Models;

namespace PatChes.Models.AutoCompleteOption;

public record DocumentAutoCompleteOption : AutoCompleteOptionBase
{
    public Document? Document { get; set; }
}
