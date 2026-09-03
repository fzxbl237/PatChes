using AutoCompleteOptionBase = AtomUI.Desktop.Controls.AutoCompleteOption;
using PatChes.Models.Settings;

namespace PatChes.Models.AutoCompleteOption;

public record TermCompleteOption : AutoCompleteOptionBase
{
    public string? Synonyms { get; set; }
    public CodeListTerm? CodeListTerm { get; set; }
    public bool SynonymsIsEmpty { get; set; }
}
