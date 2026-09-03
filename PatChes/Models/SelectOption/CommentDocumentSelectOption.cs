using SelectOptionBase = AtomUI.Desktop.Controls.SelectOption;
using PatChes.Models;

namespace PatChes.Models.SelectOption;

public class CommentDocumentSelectOption : SelectOptionBase
{
    public string? Title { get; set; }
    public Document? Document { get; set; }
}
