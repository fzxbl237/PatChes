using SelectOptionBase = AtomUI.Desktop.Controls.SelectOption;
using PatChes.Models.Dto;

namespace PatChes.Models.SelectOption;

public class VariableOption : SelectOptionBase
{
    public VariableDto Variable { get; set; } = null!;
}
