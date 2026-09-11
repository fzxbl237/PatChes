using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AtomUI.Controls.Utils;
using AtomUI.Desktop.Controls;
using PatChes.Models;
using PatChes.Models.AutoCompleteOption;
using PatChes.Models.Settings;
using PatChes.Services.Interface;
using P21.Validator.Api.Options;

namespace PatChes.ViewModels.Dialogs;

public class TermOptionsAsyncLoader(ICodeListService codeListService) : ICompleteOptionsAsyncLoader
{
    public string? CodeListCode { get; set; }
    public string? CodeListRef { get; set; }
    public CodeListReference? CodeListReference { get; set; }
    public async Task<CompleteOptionsLoadResult> LoadAsync(string? context, CancellationToken token)
    {
        List<IAutoCompleteOption> data = [];
        var codeListRef = CodeListRef ?? CodeListReference?.CodeListRef;
        List<CodeListTerm>? codeListTerms = null;
        if (!string.IsNullOrWhiteSpace(codeListRef))
        {
            codeListTerms = await codeListService.GetCodeListTermsAsync(codeListRef);
        }
        else if ((codeListTerms == null || codeListTerms.Count == 0)
                 && !string.IsNullOrWhiteSpace(CodeListCode))
        {
            codeListTerms = await codeListService.GetCodeListTermsByCodeAsync(CodeListCode);
        }

        if (codeListTerms != null)
        {
            foreach (var codeListTerm in codeListTerms)
            {
                if (!string.IsNullOrWhiteSpace(context)
                    && !(codeListTerm.CodeValue?.Contains(context, System.StringComparison.OrdinalIgnoreCase) == true
                         || codeListTerm.DecodedValue?.Contains(context, System.StringComparison.OrdinalIgnoreCase) == true))
                    continue;

                data.Add(new TermCompleteOption
                {
                    Header = $"{codeListTerm.CodeValue} {codeListTerm.DecodedValue}",
                    Content = codeListTerm.CodeValue,
                    Synonyms = codeListTerm.DecodedValue,
                    SynonymsIsEmpty = string.IsNullOrWhiteSpace(codeListTerm.DecodedValue),
                    CodeListTerm = codeListTerm
                });
            }

            return new CompleteOptionsLoadResult { Data = data };
        }

        return new CompleteOptionsLoadResult { Data = data };
    }
}
