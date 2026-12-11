using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using AtomUI.Controls.Utils;
using AtomUI.Desktop.Controls;
using PatChes.Models;
using PatChes.Models.AutoCompleteOption;
using PatChes.Models.Settings;
using PatChes.Services.Interface;

namespace PatChes.ViewModels.Dialogs;

public class TermOptionsAsyncLoader(ICodeListService codeListService) : ICompleteOptionsAsyncLoader
{
    private string? CodeListCode { get; init; }
    private string? CodeListRef { get; init; }
    private string? SdtmCtVersion { get; init; }

    internal static TermOptionsAsyncLoader ForCodeList(ICodeListService service, CodeList? codeList) =>
        ForCodeList(service, codeList?.Code, codeList?.CodeListRef, codeList?.Terminology);

    internal static TermOptionsAsyncLoader ForCodeList(
        ICodeListService service, string? code, string? reference, string? terminology) => new(service)
    {
        CodeListCode = code,
        CodeListRef = reference,
        SdtmCtVersion = GetCatalogVersion(terminology)
    };

    private static string? GetCatalogVersion(string? terminology)
    {
        if (string.IsNullOrWhiteSpace(terminology))
            return null;

        var trimmed = terminology.Trim();
        var match = Regex.Match(trimmed, @"\d{4}-\d{2}-\d{2}$");
        // An unknown but explicit version must not fall back to the compatibility views.
        return match.Success ? match.Value : trimmed;
    }

    internal sealed record TermDefault(CodeListTerm CatalogTerm, string? DecodedValue)
    {
        public string? CodeValue => CatalogTerm.CodeValue;
        public string? Code => CatalogTerm.Code;
    }

    internal async Task<List<TermDefault>> LoadTermDefaultsAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var terms = await LoadCatalogTermsAsync(token);
        token.ThrowIfCancellationRequested();

        // Keep the catalog term intact: editor defaults can differ from its stored decode.
        var defaults = new List<TermDefault>(terms.Count);
        var testNamesByRef = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        foreach (var term in terms)
        {
            var decode = term.DecodedValue;
            if (term.CodeListRef == "CL.DOMAIN" && term.CodeValue == "LC" && term.Code == "C228235")
            {
                decode = "Lab Test Results in Conventional Units";
            }
            else if (term.CodeListRef is { } reference && reference.EndsWith("TESTCD", StringComparison.OrdinalIgnoreCase))
            {
                decode = string.Empty;
                if (!string.IsNullOrWhiteSpace(term.Code))
                {
                    if (!testNamesByRef.TryGetValue(reference, out var namesByCode))
                    {
                        namesByCode = await LoadTestNamesByCodeAsync(reference, token);
                        testNamesByRef.Add(reference, namesByCode);
                    }
                    if (namesByCode.TryGetValue(term.Code, out var name))
                        decode = name;
                }
            }
            else if (term.CodeListRef?.EndsWith("TEST", StringComparison.OrdinalIgnoreCase) == true)
            {
                decode = string.Empty;
            }
            defaults.Add(new TermDefault(term, decode));
        }
        return defaults;
    }

    private async Task<List<CodeListTerm>> LoadCatalogTermsAsync(CancellationToken token)
    {
        if (!string.IsNullOrWhiteSpace(CodeListRef))
        {
            var terms = await codeListService.GetCodeListTermsAsync(CodeListRef, SdtmCtVersion);
            token.ThrowIfCancellationRequested();
            if (terms.Count > 0 || string.IsNullOrWhiteSpace(CodeListCode))
                return terms;

            // Keep valid empty lists empty. An OID missing from this release can still resolve by NCI code.
            var reference = await codeListService.GetCodeListReferenceByOidAsync(CodeListRef, SdtmCtVersion);
            token.ThrowIfCancellationRequested();
            if (reference != null)
                return terms;
        }

        return string.IsNullOrWhiteSpace(CodeListCode)
            ? []
            : await codeListService.GetCodeListTermsByCodeAsync(CodeListCode, SdtmCtVersion);
    }

    private async Task<Dictionary<string, string>> LoadTestNamesByCodeAsync(string testCodeRef, CancellationToken token)
    {
        var testNameRef = testCodeRef[..^2];
        var exactPair = await codeListService.GetCodeListReferenceByOidAsync(testNameRef, SdtmCtVersion);
        token.ThrowIfCancellationRequested();
        if (exactPair == null)
        {
            // Some catalog OIDs are irregular (e.g. CL.OESTESTCD / CL.OETEST).
            // As in the catalog builder, use the paired list title if the exact OID is missing.
            const string codeTitleSuffix = " Test Code";
            var testCodeList = await codeListService.GetCodeListReferenceByOidAsync(testCodeRef, SdtmCtVersion);
            token.ThrowIfCancellationRequested();
            if (testCodeList?.CodeListName is not { } title || !title.EndsWith(codeTitleSuffix, StringComparison.Ordinal))
                return [];

            var testNameTitle = title[..^codeTitleSuffix.Length] + " Test Name";
            var references = await codeListService.GetAllCodeListReferencesAsync(SdtmCtVersion);
            token.ThrowIfCancellationRequested();
            var matches = references
                .Where(list => list.CodeListName == testNameTitle &&
                               list.CodeListRef?.EndsWith("TEST", StringComparison.OrdinalIgnoreCase) == true)
                .Select(list => list.CodeListRef!)
                .Distinct(StringComparer.Ordinal)
                .Take(2)
                .ToArray();
            if (matches.Length != 1)
                return [];
            testNameRef = matches[0];
        }

        var testNames = await codeListService.GetCodeListTermsAsync(testNameRef, SdtmCtVersion);
        token.ThrowIfCancellationRequested();
        var namesByCode = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in testNames.Where(term => !string.IsNullOrWhiteSpace(term.Code) &&
                                                     !string.IsNullOrWhiteSpace(term.CodeValue))
                     .GroupBy(term => term.Code!, StringComparer.OrdinalIgnoreCase))
        {
            var names = group.Select(term => term.CodeValue!).Distinct(StringComparer.Ordinal).Take(2).ToArray();
            if (names.Length == 1)
                namesByCode.Add(group.Key, names[0]);
        }
        return namesByCode;
    }

    public async Task<CompleteOptionsLoadResult> LoadAsync(string? context, CancellationToken token)
    {
        List<IAutoCompleteOption> data = [];
        foreach (var term in await LoadTermDefaultsAsync(token))
        {
            if (!string.IsNullOrWhiteSpace(context)
                && !(term.CodeValue?.Contains(context, StringComparison.OrdinalIgnoreCase) == true
                     || term.DecodedValue?.Contains(context, StringComparison.OrdinalIgnoreCase) == true))
                continue;

            data.Add(new TermCompleteOption
            {
                Header = $"{term.CodeValue} {term.DecodedValue}",
                Content = term.CodeValue,
                Synonyms = term.DecodedValue,
                SynonymsIsEmpty = string.IsNullOrWhiteSpace(term.DecodedValue),
                CodeListTerm = term.CatalogTerm
            });
        }

        // AtomUI only opens the candidate popup when it has a row. This row cannot be selected.
        if (data.Count == 0)
            data.Add(new TermCompleteOption
            {
                Header = UiText.Get(UiTextKey.NoMatchingReferenceTerms),
                IsEnabled = false,
                SynonymsIsEmpty = true
            });

        return new CompleteOptionsLoadResult { Data = data };
    }
}
