using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Pinnacle21.Define.Models;
using Pinnacle21.Define.Validator.Report;
using Pinnacle21.Define.Validator.Resources;

namespace Pinnacle21.Define.Validator.Content.Rules;

public static class RuleUtils
{
    public const string KeyDatasetName = "Dataset Name", KeyVariableName = "Variable Name", KeyWhereClause = "Where Clause";
    internal static bool IsBlank([NotNullWhen(false)] string? value) => value is null || value.All(character =>
        character is ' ' or '\t' or '\n' or '\u000B' or '\f' or '\r' or (>= '\u001C' and <= '\u001F')
        || (char.GetUnicodeCategory(character) is UnicodeCategory.SpaceSeparator or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator
            && character is not ('\u00A0' or '\u2007' or '\u202F')));
    internal static bool TryParseInteger(string? value, out int result)
    {
        result = 0;
        if (string.IsNullOrEmpty(value)) return false;
        var index = value[0] is '+' or '-' ? 1 : 0;
        if (index == value.Length) return false;
        var negative = value[0] == '-';
        var limit = negative ? int.MinValue : -int.MaxValue;
        var accumulated = 0;
        for (; index < value.Length; index++)
        {
            var character = value[index];
            if (char.GetUnicodeCategory(character) != UnicodeCategory.DecimalDigitNumber) return false;
            var digit = (int)char.GetNumericValue(character);
            if (accumulated < limit / 10) return false;
            accumulated *= 10;
            if (accumulated < limit + digit) return false;
            accumulated -= digit;
        }
        result = negative ? accumulated : -accumulated;
        return true;
    }
    public static string GetDescription(XElement element) => element.Elements().FirstOrDefault(child => child.Name.LocalName == "Description")?.Elements().FirstOrDefault(child => child.Name.LocalName == "TranslatedText")?.Value ?? "";
    public static string? GetComputedWhereClauseString(Study? study, string? oid) => string.IsNullOrEmpty(oid) ? null : study?.GetWhereClause(oid)?.ToString();
    public static bool IsItemValueLevel(Item item) => !IsBlank(item.WhereClauseOid);
    public static Dictionary<string, string?> PutLevelAppropriateData(Study study, ItemGroup? group, Item? item, Item? source)
    {
        var values = new Dictionary<string, string?>();
        if (group is not null) values[KeyDatasetName] = group.Name;
        if (item is not null)
        {
            if (IsItemValueLevel(item)) { if (source?.Name is not null) values[KeyVariableName] = source.Name; values[KeyWhereClause] = GetComputedWhereClauseString(study, item.WhereClauseOid); }
            else values[KeyVariableName] = item.Name;
        }
        return values;
    }
    public static DiagnosticLocator GetLevelAppropriateLocator(Item item, string? variableColumn, string? valueLevelColumn) => new(item, IsItemValueLevel(item) ? valueLevelColumn : variableColumn);
    public static Dictionary<string, string?> MapOf(params string?[] values)
    {
        var result = new Dictionary<string, string?>();
        for (var index = 0; index < values.Length - 1; index += 2) if (values[index] is { } key) result[key] = values[index + 1];
        return result;
    }
    public static Dictionary<string, string?> MergeMaps(IReadOnlyDictionary<string, string?> first, IReadOnlyDictionary<string, string?> second)
    {
        var result = new Dictionary<string, string?>(first);
        foreach (var pair in second) result[pair.Key] = pair.Value;
        return result;
    }
    public static bool HasStandardWithName(IStandardLookup lookup, Predicate<string?>? predicate) => predicate is not null && (lookup.DefineMetadata.SupportsMultipleStandards ? lookup.GetStandards().Any(standard => predicate(standard.StandardName)) : lookup.DefaultStandard is { } standard && predicate(standard.StandardName));
    public static bool IsAdam(DefineMetadata metadata, IStandard? standard) => standard is not null && metadata.Standards.IsAdam(standard.StandardName);
    public static bool IsSdtm(DefineMetadata metadata, IStandard? standard) => standard is not null && metadata.Standards.IsSdtm(standard.StandardName);
    public static bool IsSend(DefineMetadata metadata, IStandard? standard) => standard is not null && metadata.Standards.IsSend(standard.StandardName);
    public static bool IsCdisc(DefineMetadata metadata, IStandard? standard) => IsAdam(metadata, standard) || IsSdtm(metadata, standard) || IsSend(metadata, standard);
    public static bool IsNonStandard(IStandardLookup lookup, bool nonStandard, string? oid) => lookup.DefineMetadata.SupportsMultipleStandards && nonStandard && IsBlank(oid);
    public static bool IsMethodApplicableForStandard(MethodInfo method, StandardType? type) => method.GetCustomAttribute<ValidationRuleAttribute>() is { } rule && !IsBlank(rule.Id) && (type != StandardType.NonCdisc || method.IsDefined(typeof(ForExternalVendorAttribute)));
    public static bool IsPreCheck(MethodInfo method) => method.GetCustomAttribute<ValidationRuleAttribute>()?.IsPreCheck == true;
    public static bool LooksLikeADateFormat(string format)
    {
        ArgumentNullException.ThrowIfNull(format);
        var optionalDepth = 0;
        for (var index = 0; index < format.Length;)
        {
            var symbol = format[index++];
            if (symbol == '\'')
            {
                var closed = false;
                while (index < format.Length)
                {
                    if (format[index++] != '\'') continue;
                    if (index < format.Length && format[index] == '\'') { index++; continue; }
                    closed = true;
                    break;
                }
                if (!closed) return false;
                continue;
            }
            if (symbol == '[') { optionalDepth++; continue; }
            if (symbol == ']') { if (optionalDepth-- == 0) return false; continue; }
            if (symbol is '#' or '{' or '}') return false;
            if (!char.IsAsciiLetter(symbol)) continue;
            var count = 1;
            while (index < format.Length && format[index] == symbol) { index++; count++; }
            if (symbol == 'p')
            {
                if (index == format.Length || !char.IsAsciiLetter(format[index])) return false;
                symbol = format[index++];
                count = 1;
                while (index < format.Length && format[index] == symbol) { index++; count++; }
            }
            var valid = symbol switch
            {
                'G' or 'M' or 'L' or 'Q' or 'q' or 'E' or 'e' => count <= 5,
                'c' => count is 1 or 3 or 4 or 5,
                'u' or 'y' or 'Y' or 'A' or 'n' or 'N' => count <= 19,
                'D' => count <= 3,
                'd' or 'H' or 'h' or 'K' or 'k' or 'm' or 's' or 'w' => count <= 2,
                'W' or 'F' or 'a' => count == 1,
                'S' => count <= 9,
                'V' => count == 2,
                'z' => count <= 4,
                'O' => count is 1 or 4,
                'X' or 'x' or 'Z' => count <= 5,
                _ => false
            };
            if (!valid) return false;
        }
        // Java's builder closes any remaining optional sections in toFormatter().
        return true;
    }
    public static bool ValidatePrefix(string? domain, string? dataset) => domain is not null && dataset?.StartsWith(domain, StringComparison.Ordinal) == true;
    public static bool IsMismatch(string name, string? domain, string dataset, string standard) => new ItemGroup { Name = name }.IsSplit(standard) && new ItemGroup { Name = dataset }.Domain != domain && !ValidatePrefix(domain, dataset);
    public static string? GetBaseHref(XElement? leaf) => Path.GetFileNameWithoutExtension(leaf?.Attributes().FirstOrDefault(attribute => attribute.Name.LocalName == "href")?.Value.Replace('\\', '/') ?? "");
    public static bool IsSplitDataset(string? domain, XElement? group)
    {
        var href = GetBaseHref(group?.Elements().FirstOrDefault(element => element.Name.LocalName == "leaf")) ?? "";
        return href.Length != 2 && Regex.IsMatch(href, "\\A" + domain + ".{1,2}\\z", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(2));
    }
}
