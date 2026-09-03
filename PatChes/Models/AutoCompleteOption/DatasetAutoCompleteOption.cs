using AutoCompleteOptionBase = AtomUI.Desktop.Controls.AutoCompleteOption;
using PatChes.Models;

namespace PatChes.Models.AutoCompleteOption;

public record DatasetAutoCompleteOption : AutoCompleteOptionBase
{
    public Comment? Comment { get; set; }
}
