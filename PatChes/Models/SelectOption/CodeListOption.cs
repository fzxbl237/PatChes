using SelectOptionBase = AtomUI.Desktop.Controls.SelectOption;
using PatChes.Models.Settings;

namespace PatChes.Models.SelectOption;

public class CodeListOption : SelectOptionBase
{
    public CodeListReference? CodeListReference { get; set; }
}
