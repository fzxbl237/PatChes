using SelectOptionBase = AtomUI.Desktop.Controls.SelectOption;
using PatChes.Models;

namespace PatChes.Models.SelectOption;

public class MethodDocumentSelectOption : SelectOptionBase
{
    public string? Title { get; set; }
    public Document? Document { get; set; }
}
