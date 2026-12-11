using System.Globalization;
using System.Text.RegularExpressions;
using Pinnacle21.Define;
using Pinnacle21.Define.Models;
using Pinnacle21.Define.Validator.Report;
using Pinnacle21.Define.Validator.Resources;

namespace Pinnacle21.Define.Validator.Content.Rules;

public sealed class CodedDecodedValue(string? codedValue, string? decodedValue)
{
    public string? CodedValue { get; } = codedValue;
    public string? DecodedValue { get; } = decodedValue;
}

public sealed class ModelRules : AbstractRules
{
    private readonly Study study;
    private readonly IStandardLookup lookup;
    private readonly DefineMetadata metadata;
    private readonly bool isAdam, isSdtm, isCdisc;
    private Dictionary<string, Dictionary<string, bool>>? valueLevelMetadataInfo;
    private string? usubjidOrigin, visitnumOrigin = "";
    private readonly Dictionary<string, string?> usubjids = new(StringComparer.Ordinal), visitnums = new(StringComparer.Ordinal);
    private bool dd0109, dd0110;
    public ModelRules(Study study, IStandardLookup lookup, MessageTransformer transformer) : base(transformer)
    {
        this.study = study; this.lookup = lookup; metadata = lookup.DefineMetadata;
        isAdam = RuleUtils.HasStandardWithName(lookup, metadata.Standards.IsAdam);
        isSdtm = !isAdam && RuleUtils.HasStandardWithName(lookup, metadata.Standards.IsSdtm);
        isCdisc = isAdam || isSdtm || RuleUtils.HasStandardWithName(lookup, metadata.Standards.IsSend);
    }
    private IEnumerable<(Item Item, string? Dataset, string? Variable, ValueList? ValueList)> Items()
    {
        foreach (var group in study.GetItemGroups()) foreach (var item in group.GetItems()) yield return (item, group.Name, item.Name, null);
        foreach (var list in study.GetValueLists()) foreach (var item in list.GetItems()) yield return (item, list.SourceItemGroupName, list.SourceItemName, list);
    }
    [ValidationRule("DD0053, DD0069"), ForExternalVendor]
    public void ValidateItemGroupAndItems()
    {
        foreach (var group in study.GetItemGroups())
        {
            CheckDuplicateOrderNumbers(group, null);
            CheckPurpose(group);
            HasDescription(group);
            if (RuleUtils.IsBlank(group.Structure)) Transformer.Map("DD0003", MapOf("attribute", "Structure", "object", "ItemGroupDef"), MapOf("ItemGroupName", group.Name), new DiagnosticLocator(group, "Dataset"));
            HasKeyVariablesValue(group);
            if (isCdisc && group.IsRepeating is not ("Yes" or "No")) Transformer.Map("OD0072", MapOf("Dataset Name", group.Name, "Repeating", group.IsRepeating), new DiagnosticLocator(group, "Repeating"));
            HasValidIsReferenceDataValue(group);
            if (!IsMissingClass(group)) ValidateClass(group);
            if (!IsDefine1() && isCdisc && group.Name!.StartsWith("SUPP", StringComparison.Ordinal) && !ValidateValueLevelMetadata(group))
                Transformer.Map("DD0038", MapOf("dataset", group.Name), MapOf("Dataset Name", group.Name));
            foreach (var item in group.GetItems())
            {
                CheckLengthAttribute(group, item, null);
                CheckSignificantDigits(group, item, null);
                if (study.GetValueList(group.Name, item.Name) is null && RuleUtils.IsBlank(item.Label)) Transformer.Map("DD0058", MapOf("Dataset Name", group.Name, "Variable Name", item.Name), new DiagnosticLocator(item, "Label"));
                HasValidMandatoryValue(group, item, null);
                ValidateDataType(group, item, null);
                ValidateOrigin(group, item, null);
                CheckAssignedValue(group, item, null);
                if (study.GetValueList(group.Name, item.Name) is not { } list) continue;
                foreach (var value in list.GetItems())
                {
                    CheckLengthAttribute(group, value, item);
                    CheckSignificantDigits(group, value, item);
                    HasValidMandatoryValue(group, value, item);
                    ValidateDataType(group, value, item);
                    ValidateOrigin(group, value, item);
                    CheckAssignedValue(group, value, item);
                    CheckValueInCodelist(group, value, item);
                    CheckCodeAndDecodeValueInCodelist(group, value, item);
                }
            }
        }
        if (dd0109) foreach (var pair in usubjids) Transformer.Map("DD0109", MapOf("Dataset Name", pair.Key, "Origin", pair.Value));
        if (dd0110) foreach (var pair in visitnums) Transformer.Map("DD0110", MapOf("Dataset Name", pair.Key, "Origin", pair.Value));
    }
    private bool ValidateValueLevelMetadata(ItemGroup group)
    {
        foreach (var item in group.GetItems())
        {
            if (item.Name?.Contains("QVAL", StringComparison.Ordinal) != true) continue;
            if (RuleUtils.IsBlank(item.ValueListOid)) return false;
            if (study.GetValueList(item.ValueListOid) is not { } list) continue;
            foreach (var value in list.GetItems())
            {
                if (value.Name?.Contains("QVAL", StringComparison.Ordinal) == true || value.KeySequence is not null && value.Name?.Contains("QNAM", StringComparison.Ordinal) == true) return true;
                if (study.GetWhereClause(value.WhereClauseOid)?.GetRangeChecks() is not { Count: 1 } checks) continue;
                var check = checks[0];
                if (check.Comparator == "EQ" && check.GetValues().Count == 1 && !RuleUtils.IsBlank(check.ItemGroupOid) && !RuleUtils.IsBlank(check.ItemOid) && study.GetItem(check.ItemGroupOid, check.ItemOid)?.Name?.Contains("QNAM", StringComparison.Ordinal) == true) return true;
            }
        }
        return false;
    }
    [SupplementalValidationRule("DD0040")]
    public void HasKeyVariablesValue(ItemGroup group)
    {
        if (group.KeyVariables.Count == 0) Transformer.Map("DD0040", MapOf("Dataset Name", group.Name), new DiagnosticLocator(group, "Key Variables"));
    }
    [ValidationRule("DD0057")]
    public void ValidateMethods() { foreach (var method in study.GetMethods()) HasDescription(method); }
    [ValidationRule("DD0057")]
    public void ValidateComments() { foreach (var comment in study.GetComments()) HasDescription(comment); }
    [SupplementalValidationRule("DD0057")]
    private void HasDescription(MappedBeanModel model)
    {
        var (description, key, value, column) = model switch
        {
            ItemGroup group => (group.Description, "Dataset Name", group.Name, "Label"),
            Comment comment => (comment.Description, "Comment ID", comment.Oid, "Description"),
            Method method => (method.Description, "Method Name", method.Name, "Description"),
            _ => throw new ArgumentException("Unsupported description model.", nameof(model))
        };
        if (RuleUtils.IsBlank(description)) Transformer.Map("DD0057", MapOf(key, value), new DiagnosticLocator(model, column));
    }
    private HashSet<string?>? StandardCodedValues(IStandard standard, string adamOid, string sdtmOid, string sendOid)
    {
        var oid = RuleUtils.IsAdam(metadata, standard) ? adamOid : RuleUtils.IsSdtm(metadata, standard) ? sdtmOid : RuleUtils.IsSend(metadata, standard) ? sendOid : null;
        return oid is null || lookup.DefineTerminology is null ? null : CodedValues(lookup.DefineTerminology, oid);
    }
    [SupplementalValidationRule("DD0053")]
    public void CheckPurpose(ItemGroup group)
    {
        if (IsNonStandard(group) || GetStandard(group) is not { } standard) return;
        HashSet<string?>? valid = lookup.DefineTerminology is not null ? StandardCodedValues(standard, "CL.ADAMIGPR", "CL.SDTMIGPR", "CL.SENDIGPR") : RuleUtils.IsAdam(metadata, standard) ? ["Analysis"] : RuleUtils.IsSdtm(metadata, standard) || RuleUtils.IsSend(metadata, standard) ? ["Tabulation"] : null;
        if (valid is not null && !valid.Contains(group.Purpose)) Transformer.Map("DD0053", MapOf("Dataset", group.Name, "Purpose", group.Purpose));
    }
    [SupplementalValidationRule("DD0054")]
    public bool IsMissingClass(ItemGroup group)
    {
        if (!isCdisc) return true;
        if (!RuleUtils.IsBlank(group.Category)) return false;
        Transformer.Map("DD0054", MapOf("Dataset Name", group.Name), new DiagnosticLocator(group, "Class"));
        return true;
    }
    [SupplementalValidationRule("DD0055")]
    public void ValidateClass(ItemGroup group)
    {
        if (IsNonStandard(group) || GetStandard(group) is not { } standard) return;
        var valid = lookup.DefineTerminology is not null ? StandardCodedValues(standard, "CL.ADAMIGOC", "CL.SDTMIGOC", "CL.SENDIGOC") : RuleUtils.IsAdam(metadata, standard) ? metadata.Classes.Adam(standard.StandardVersion).Cast<string?>().ToHashSet() : RuleUtils.IsSdtm(metadata, standard) || RuleUtils.IsSend(metadata, standard) ? metadata.Classes.Sdtm().Cast<string?>().ToHashSet() : null;
        if (valid is null) return;
        if (!valid.Contains(group.Category)) Transformer.Map("DD0055", MapOf("Dataset Name", group.Name, "Class", group.Category), new DiagnosticLocator(group, "Class"));
        else if (!RuleUtils.IsAdam(metadata, standard) && group.IsSplit(standard.StandardName!) && group.Category is not ("FINDINGS" or "FINDINGS ABOUT" or "EVENTS" or "INTERVENTIONS") && !group.IsSuppqual) Transformer.Map("DD0114", MapOf("Dataset", group.Name, "Class", group.Category));
    }
    private static string ItemId(ItemGroup group, Item item) => item.Oid ?? (group.Domain ?? "null") + "." + (item.Name ?? "null");
    private Dictionary<string, Dictionary<string, bool>> ValueLevelMetadataInfo()
    {
        if (valueLevelMetadataInfo is not null) return valueLevelMetadataInfo;
        var origins = new Dictionary<string, bool>(StringComparer.Ordinal);
        var types = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (var group in study.GetItemGroups())
            foreach (var item in group.GetItems())
            {
                if (RuleUtils.IsBlank(item.ValueListOid)) continue;
                var list = study.GetValueList(item.ValueListOid);
                CheckDuplicateOrderNumbers(null, list);
                if (list is null) continue;
                var values = list.GetItems();
                origins[ItemId(group, item)] = values.Count != 0 && values.All(value => !RuleUtils.IsBlank(value.Origin));
                types[ItemId(group, item)] = values.Count != 0 && values.All(value => !RuleUtils.IsBlank(value.DataType));
            }
        return valueLevelMetadataInfo = new() { ["variableHasValueLevelOrigins"] = origins, ["variableHasValueLevelDataTypes"] = types };
    }
    [SupplementalValidationRule("OD0042")]
    private void CheckDuplicateOrderNumbers(ItemGroup? group, ValueList? list)
    {
        if (group is null && list is null) return;
        var orders = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in list?.GetItems() ?? group!.GetItems())
            if (!RuleUtils.IsBlank(item.Order) && !orders.Add(item.Order)) Transformer.Map("OD0042", list is null ? MapOf("Dataset Name", group!.Name, "Variable Name", item.Name, "Order Number", item.Order) : MapOf("ValueList Name", list.Oid, "Variable Name", list.SourceItemName, "Where Clause", RuleUtils.GetComputedWhereClauseString(study, item.WhereClauseOid), "Order Number", item.Order));
    }
    [SupplementalValidationRule("OD0073")]
    public void HasValidIsReferenceDataValue(ItemGroup group)
    {
        if (isCdisc && !RuleUtils.IsBlank(group.IsReferenceData) && group.IsReferenceData is not ("Yes" or "No")) Transformer.Map("OD0073", MapOf("Dataset Name", group.Name, "Reference Data", group.IsReferenceData));
    }
    [SupplementalValidationRule("OD0074")]
    private void HasValidMandatoryValue(ItemGroup group, Item item, Item? source)
    {
        if (item.Mandatory is not ("Yes" or "No")) Transformer.Map("OD0074", RuleUtils.MergeMaps(RuleUtils.PutLevelAppropriateData(study, group, item, source), MapOf("Mandatory", item.Mandatory)), RuleUtils.GetLevelAppropriateLocator(item, "Mandatory", "Mandatory"));
    }
    [SupplementalValidationRule("OD0075")]
    public void ValidateDataType(ItemGroup group, Item item, Item? source)
    {
        if (source is not null)
        {
            if (!RuleUtils.IsBlank(item.DataType)) CheckIfValidDataTypeValue(group, item, source);
            else if (RuleUtils.IsBlank(source.DataType)) ThrowOD0075(group, item, source);
            else CheckIfValidDataTypeValue(group, source, source);
        }
        else if (!RuleUtils.IsBlank(item.DataType)) CheckIfValidDataTypeValue(group, item, null);
        // Java does not initialize this cache until the first origin check.
        else if (valueLevelMetadataInfo is not null && !valueLevelMetadataInfo["variableHasValueLevelDataTypes"].GetValueOrDefault(ItemId(group, item))) ThrowOD0075(group, item, null);
    }
    public void CheckIfValidDataTypeValue(ItemGroup group, Item item, Item? source)
    {
        if (VariableDataTypes() is { } valid && !valid.Contains(item.DataType)) ThrowOD0075(group, item, source);
    }
    public void ThrowOD0075(ItemGroup group, Item item, Item? source) => Transformer.Map("OD0075", MapOf("Variable", item.Name, "Variable.Define.DataType", item.DataType), RuleUtils.MergeMaps(RuleUtils.PutLevelAppropriateData(study, group, item, source), MapOf("Variable OID", item.Oid, "Data Type", item.DataType)), RuleUtils.GetLevelAppropriateLocator(item, "Data Type", "Data Type"));
    [SupplementalValidationRule("DD0068, OD0070")]
    private void CheckLengthAttribute(ItemGroup group, Item item, Item? source)
    {
        if (item.DataType is not ("integer" or "float" or "text"))
        {
            if (!RuleUtils.IsBlank(item.Length)) Transformer.Map("DD0068", RuleUtils.MergeMaps(RuleUtils.PutLevelAppropriateData(study, group, item, source), MapOf("Variable OID", item.Oid, "DataType", item.DataType, "Length", item.Length)), RuleUtils.GetLevelAppropriateLocator(item, "Length", "Length"));
        }
        else if (RuleUtils.IsBlank(item.Length)) Transformer.Map("OD0070", RuleUtils.MergeMaps(RuleUtils.PutLevelAppropriateData(study, group, item, source), MapOf("DataType", item.DataType)), RuleUtils.GetLevelAppropriateLocator(item, "Length", "Length"));
    }
    [SupplementalValidationRule("DD0069, OD0071")]
    private void CheckSignificantDigits(ItemGroup group, Item item, Item? source)
    {
        if (item.DataType != "float")
        {
            if (!RuleUtils.IsBlank(item.SignificantDigits)) Transformer.Map("DD0069", RuleUtils.MergeMaps(RuleUtils.PutLevelAppropriateData(study, group, item, source), MapOf("DataType", item.DataType, "SignificantDigits", item.SignificantDigits)), RuleUtils.GetLevelAppropriateLocator(item, "Significant Digits", "Significant Digits"));
        }
        else if (RuleUtils.IsBlank(item.SignificantDigits)) Transformer.Map("OD0071", RuleUtils.MergeMaps(RuleUtils.PutLevelAppropriateData(study, group, item, source), MapOf("DataType", item.DataType)), RuleUtils.GetLevelAppropriateLocator(item, "Significant Digits", "Significant Digits"));
    }
    [SupplementalValidationRule("DD0072")]
    private bool OriginIsMissing(ItemGroup group, Item item, Item? source)
    {
        if (!isCdisc) return true;
        if (!RuleUtils.IsBlank(item.Origin)) return false;
        if (source is not null ? RuleUtils.IsBlank(source.Origin) : !valueLevelMetadataInfo!["variableHasValueLevelOrigins"].GetValueOrDefault(ItemId(group, item)))
            Transformer.Map("DD0072", RuleUtils.PutLevelAppropriateData(study, group, item, source), RuleUtils.GetLevelAppropriateLocator(item, "Origin", "Origin"));
        return true;
    }
    [SupplementalValidationRule("DD0061, DD0035, DD0037, DD0073, DD0042")]
    private void ValidateOrigin(ItemGroup group, Item item, Item? source)
    {
        ValueLevelMetadataInfo();
        var standard = GetStandard(group);
        var name = source is null ? item.Name : source.Name;
        if (RuleUtils.IsSdtm(metadata, standard) && item.Origin != "Derived" && !RuleUtils.IsBlank(name) && (!RuleUtils.IsBlank(group.Name) && JavaText.EqualsIgnoreCase(name, group.Name + "DY") || JavaText.EndsWithIgnoreCase(name, "STDY") || JavaText.EndsWithIgnoreCase(name, "ENDY")))
            Transformer.Map("DD0105", MapOf("define variable", name), RuleUtils.MergeMaps(RuleUtils.PutLevelAppropriateData(study, group, item, source), MapOf("Current Origin", item.Origin, "Required Origin", "Derived")), RuleUtils.GetLevelAppropriateLocator(item, "Origin", "Origin"));
        if (IsDefine1() ? RuleUtils.IsBlank(item.Origin) : OriginIsMissing(group, item, source)) return;
        InvalidOriginTypeValue(group, item, source);
        if (item.Origin == "Predecessor")
        {
            if (RuleUtils.IsBlank(item.Predecessor)) Transformer.Map("DD0061", RuleUtils.PutLevelAppropriateData(study, group, item, source), RuleUtils.GetLevelAppropriateLocator(item, "Predecessor", "Predecessor"));
        }
        else if (metadata.Origins.ArePagesRequired(item)) ShouldHavePages(group, item, source);
        else if (item.Origin == "Derived" || RuleUtils.IsSend(metadata, standard) && item.Origin == "Derived".ToUpper(CultureInfo.CurrentCulture)) ShouldHaveMethod(group, item, source);
    }
    [SupplementalValidationRule("DD0035, DD0037")]
    private void ShouldHavePages(ItemGroup group, Item item, Item? source)
    {
        if (IsDefine1() || !isCdisc) return;
        if (item.FirstPage is null && item.LastPage is null && RuleUtils.IsBlank(item.Pages)) Transformer.Map("DD0035", RuleUtils.PutLevelAppropriateData(study, group, item, source), new DiagnosticLocator(item, "Pages"));
        else if (item.Pages is null && (RuleUtils.IsBlank(item.FirstPage) || RuleUtils.IsBlank(item.LastPage))) Transformer.Map("DD0037", RuleUtils.PutLevelAppropriateData(study, group, item, source));
    }
    [SupplementalValidationRule("DD0042")]
    private void ShouldHaveMethod(ItemGroup group, Item item, Item? source)
    {
        if (!IsDefine1() && isCdisc && RuleUtils.IsBlank(item.MethodOid)) Transformer.Map("DD0042", RuleUtils.PutLevelAppropriateData(study, group, item, source), RuleUtils.GetLevelAppropriateLocator(item, "Method", "Method"));
    }
    [SupplementalValidationRule("DD0073")]
    private void InvalidOriginTypeValue(ItemGroup group, Item item, Item? source)
    {
        if (IsDefine1() || !isCdisc || GetStandard(group) is not { } standard) return;
        var valid = lookup.DefineTerminology is not null ? StandardCodedValues(standard, "CL.ADAMIGOT", "CL.SDTMIGOT", "CL.SENDIGOT") : RuleUtils.IsSdtm(metadata, standard) ? metadata.Origins.Sdtm().Cast<string?>().ToHashSet() : RuleUtils.IsAdam(metadata, standard) ? metadata.Origins.Adam().Cast<string?>().ToHashSet() : RuleUtils.IsSend(metadata, standard) ? metadata.Origins.Send().Cast<string?>().ToHashSet() : null;
        if (valid is not null && !valid.Contains(item.Origin)) Transformer.Map("DD0073", RuleUtils.MergeMaps(RuleUtils.PutLevelAppropriateData(study, group, item, source), MapOf("Origin", item.Origin)), RuleUtils.GetLevelAppropriateLocator(item, "Origin", "Origin"));
        else ValidateSpecificVariables(group, item);
    }
    private void ValidateSpecificVariables(ItemGroup group, Item item)
    {
        if (!isCdisc) return;
        var standard = GetStandard(group);
        var details = MapOf("Dataset Name", group.Name, "Origin", item.Origin);
        if (JavaText.EqualsIgnoreCase(item.Name, "DOMAIN") || JavaText.EqualsIgnoreCase(item.Name, "RDOMAIN"))
        {
            if (!RuleUtils.IsBlank(item.Origin) && item.Origin != "Assigned" && !RuleUtils.IsSend(metadata, standard)) Transformer.Map(JavaText.EqualsIgnoreCase(item.Name, "DOMAIN") ? "DD0106" : "DD0107", details, new DiagnosticLocator(item, "Origin"));
        }
        else if (JavaText.EqualsIgnoreCase(item.Name, "STUDYID") && !RuleUtils.IsAdam(metadata, standard))
        {
            if (!RuleUtils.IsBlank(item.Origin) && item.Origin != "Protocol" && !RuleUtils.IsSend(metadata, standard)) Transformer.Map("DD0108", details, new DiagnosticLocator(item, "Origin"));
        }
        else if (group.Domain != "RELREC" && JavaText.EqualsIgnoreCase(item.Name, "USUBJID"))
        {
            usubjids[group.Name ?? ""] = item.Origin;
            if (RuleUtils.IsBlank(usubjidOrigin)) usubjidOrigin = item.Origin;
            else if (usubjidOrigin != item.Origin) dd0109 = true;
        }
        else if ((group.Name ?? "").ToUpper(CultureInfo.CurrentCulture) is not ("TV" or "SV") && JavaText.EqualsIgnoreCase(item.Name, "VISITNUM"))
        {
            visitnums[group.Name ?? ""] = item.Origin;
            if (RuleUtils.IsBlank(visitnumOrigin)) visitnumOrigin = item.Origin;
            else if (visitnumOrigin != item.Origin) dd0110 = true;
        }
        else if (JavaText.EqualsIgnoreCase(item.Name, "FATESTCD")) CheckFATESTCD(group, item);
    }
    private void CheckFATESTCD(ItemGroup group, Item item)
    {
        if (RuleUtils.IsBlank(item.CodeListOid) || study.GetCodeList(item.CodeListOid) is not { } list) return;
        var terminology = GetTerminology(list);
        var codes = terminology?.GetCodeListByOid("CL.FATESTCD");
        var tests = terminology?.GetCodeListByOid("CL.FATEST");
        foreach (var term in list.GetCodelistItems())
        {
            string? expected;
            if (codes is null || tests is null)
            {
                if (GetStandard(group) is not { } standard || !standard.IsEventsOrInterventionsVariable(term) || standard.GetVariableFromEventsOrInterventions(term) is not { } variable || term.DecodedValue == variable.Label) continue;
                expected = variable.Label;
            }
            else
            {
                if (codes.GetItem(term.CodedValue) is not { } code) continue;
                var test = tests.GetItem(term.DecodedValue);
                if (test is not null && test.Code == code.Code) continue;
                expected = code.DecodedValue;
            }
            Transformer.Map("DD0116", MapOf("codelist", list.Name), MapOf("Coded Value", term.CodedValue, "Decoded Value", term.DecodedValue, "Expected Decoded Value", expected));
        }
    }
    [SupplementalValidationRule("DD0145, DD0146, DD0147")]
    public void CheckAssignedValue(ItemGroup group, Item item, Item? source)
    {
        if (string.IsNullOrEmpty(item.AssignedValue)) return;
        var length = string.IsNullOrEmpty(item.Length) && source is not null ? source.Length : item.Length;
        if (!string.IsNullOrEmpty(length) && (!RuleUtils.TryParseInteger(length, out var number) || number < item.AssignedValue.Length)) Transformer.Map("DD0146", RuleUtils.MergeMaps(RuleUtils.PutLevelAppropriateData(study, group, item, source), MapOf("Length", length, "Assigned Value", item.AssignedValue)), new DiagnosticLocator(item, "Length"));
        var type = string.IsNullOrEmpty(item.DataType) && source is not null ? source.DataType : item.DataType;
        // Java Matcher.find() permits $ before a final Java line terminator.
        const string end = @"(?=\z|\r\n\z|[\n\r\u0085\u2028\u2029]\z)";
        var pattern = type switch { "float" => @"\A-?(?:[0-9]*\.)?[0-9]+" + end, "integer" => @"\A-?[0-9]+" + end, _ => null };
        if (pattern is not null && !Regex.IsMatch(item.AssignedValue, pattern, RegexOptions.None, TimeSpan.FromSeconds(2))) Transformer.Map("DD0145", MapOf("dataset", group.Name, "variable", item.Name), RuleUtils.MergeMaps(RuleUtils.PutLevelAppropriateData(study, group, item, source), MapOf("Data Type", type, "Assigned Value", item.AssignedValue)), RuleUtils.GetLevelAppropriateLocator(item, "Assigned Value", "Assigned Value"));
        if (!string.IsNullOrEmpty(item.CodeListOid)) ValidateValueInCodelist(group, item, source, item.CodeListOid);
        if (source is not null && !string.IsNullOrEmpty(source.CodeListOid) && source.CodeListOid != item.CodeListOid) ValidateValueInCodelist(group, item, source, source.CodeListOid);
    }
    private void ValidateValueInCodelist(ItemGroup group, Item item, Item? source, string oid)
    {
        if (study.GetCodeList(oid)?.GetItem(item.AssignedValue) is null) Transformer.Map("DD0147", RuleUtils.MergeMaps(RuleUtils.PutLevelAppropriateData(study, group, item, source), MapOf("Code List", oid, "Assigned Value", item.AssignedValue)), RuleUtils.GetLevelAppropriateLocator(item, "Assigned Value", "Assigned Value"));
    }
    private bool IsNonCdisc(ItemGroup group) => GetStandard(group) is { } standard && StandardType.NonCdisc.IsStandardOfType(standard.StandardName);
    private static bool IsRangeCheckEqOnly(RangeCheck check) => check.Comparator == "EQ" && check.GetValues().Count == 1;
    [SupplementalValidationRule("DD0151")]
    private void CheckValueInCodelist(ItemGroup group, Item item, Item source)
    {
        if (!IsNonCdisc(group) || study.GetWhereClause(item.WhereClauseOid) is not { } where) return;
        foreach (var check in where.GetRangeChecks().Where(IsRangeCheckEqOnly))
        {
            var variable = group.GetItem(check.ItemOid);
            if (variable is null || study.GetDictionary(variable.CodeListOid) is not null || study.GetCodeList(variable.CodeListOid) is not { } list) continue;
            foreach (var value in check.GetValues().Where(value => list.GetItem(value) is null)) Transformer.Map("DD0151", RuleUtils.MergeMaps(RuleUtils.PutLevelAppropriateData(study, group, item, source), MapOf("Value", value)), RuleUtils.GetLevelAppropriateLocator(item, null, "Where Clause"));
        }
    }
    [SupplementalValidationRule("DD0152")]
    private void CheckCodeAndDecodeValueInCodelist(ItemGroup group, Item item, Item source)
    {
        if (!IsNonCdisc(group) || GetStandard(group) is not { } standard || study.GetWhereClause(item.WhereClauseOid) is not { } where) return;
        var pairs = where.GetRangeChecks().Where(IsRangeCheckEqOnly).ToDictionary(check => new ValueTuple<string?>(check.ItemOid), check => check.GetValues().First());
        if (pairs.Count <= 1) return;
        foreach (var pair in pairs)
        {
            var variable = group.GetItem(pair.Key.Item1);
            if (variable is null || study.GetCodeList(variable.CodeListOid)?.GetItem(pair.Value) is not { } term || RuleUtils.IsBlank(term.DecodedValue)) continue;
            var expected = standard.GetVariableFromItemGroup(group, variable);
            if (expected is null || RuleUtils.IsBlank(expected.DecodedVariableName) || !pairs.TryGetValue(new(expected.DecodedVariableName), out var decoded) || decoded == term.DecodedValue) continue;
            Transformer.Map("DD0152", RuleUtils.MergeMaps(RuleUtils.PutLevelAppropriateData(study, group, item, source), MapOf("Coded Value", pair.Value, "Decoded Value", decoded)), RuleUtils.GetLevelAppropriateLocator(item, null, "Where Clause"));
            break;
        }
    }
    [ValidationRule("DD0016, DD0071, DD0079, DD0080, DD0082, DD0124, OD0048"), ForExternalVendor]
    public void CollectObjectReferences()
    {
        var comments = new ReferencedItems();
        var methods = new ReferencedItems();
        var codelists = new ReferencedItems();
        foreach (var group in study.GetItemGroups())
        {
            comments.Add(group.CommentOid, MapOf("Dataset Name", group.Name), group);
            foreach (var item in group.GetItems())
            {
                InvalidTermInCodeList(group, item);
                var identifiers = RuleUtils.PutLevelAppropriateData(study, group, item, null);
                methods.Add(item.MethodOid, identifiers, item);
                codelists.Add(item.CodeListOid, identifiers, item);
                comments.Add(item.CommentOid, identifiers, item);
            }
        }
        foreach (var list in study.GetValueLists())
        {
            var group = study.GetItemGroup(list.SourceItemGroupName);
            var source = study.GetItem(list.SourceItemGroupName, list.SourceItemName);
            foreach (var item in list.GetItems())
            {
                var identifiers = RuleUtils.PutLevelAppropriateData(study, group, item, source);
                comments.Add(item.CommentOid, identifiers, item);
                methods.Add(item.MethodOid, identifiers, item);
                codelists.Add(item.CodeListOid, identifiers, item);
                if (!RuleUtils.IsBlank(item.WhereClauseOid) && study.GetWhereClause(item.WhereClauseOid) is { } where) comments.Add(where.CommentOid, identifiers, where);
            }
        }
        foreach (var display in study.GetResultDisplays())
            foreach (var result in display.GetAnalysisResults())
                if (result.AnalysisDatasets is { } datasets && !RuleUtils.IsBlank(datasets.CommentOid) && study.GetComment(datasets.CommentOid) is not null)
                    comments.Add(datasets.CommentOid, MapOf("Analysis Display", display.Name, "Analysis Result", result.Oid), null);
        if (IsNewerThanDefine2())
        {
            comments.Add(study.CommentOid, MapOf("Study", study.Oid), null);
            foreach (var standard in study.GetStandards()) comments.Add(standard.CommentOid, MapOf("Standard", standard.Name), null);
            foreach (var list in study.GetCodeLists()) comments.Add(list.CommentOid, MapOf("Codelist", list.Name), list);
            foreach (var dictionary in study.GetDictionaries()) comments.Add(dictionary.CommentOid, MapOf("Dictionary", dictionary.Name), dictionary);
        }
        CheckCommentReferences(comments);
        CheckMethodReferences(methods);
        CheckCodeListReferences(codelists);
    }
    [SupplementalValidationRule("DD0071, DD0079")]
    public void CheckCommentReferences(ReferencedItems references)
    {
        if (IsDefine1()) return;
        foreach (var comment in study.GetComments())
        {
            if (RuleUtils.IsBlank(comment.Oid)) continue;
            if (!references.ContainsItem(comment.Oid)) Transformer.Map("DD0079", MapOf("comment", comment.Oid), MapOf("Comment", comment.Oid), new DiagnosticLocator(comment, "ID"));
            else references.RemoveItem(comment.Oid);
        }
        references.ReportInvalidReferences("Comment", "DD0071", Transformer);
    }
    [SupplementalValidationRule("DD0016, DD0080")]
    public void CheckMethodReferences(ReferencedItems references)
    {
        if (!isCdisc) return;
        foreach (var method in study.GetMethods())
        {
            if (RuleUtils.IsBlank(method.Oid)) continue;
            if (!references.ContainsItem(method.Oid)) Transformer.Map("DD0080", MapOf("method", method.Oid), MapOf("Method", method.Oid), new DiagnosticLocator(method, "ID"));
            else references.RemoveItem(method.Oid);
        }
        references.ReportInvalidReferences("Method", "DD0016", Transformer);
    }
    [SupplementalValidationRule("OD0048, DD0082")]
    public void CheckCodeListReferences(ReferencedItems references)
    {
        foreach (var list in study.GetCodeLists())
        {
            if (RuleUtils.IsBlank(list.Oid)) continue;
            if (!references.ContainsItem(list.Oid) && RuleUtils.IsBlank(list.Dictionary))
            {
                if (!study.RoleCodelistOids.Contains(list.Oid)) Transformer.Map("DD0082", MapOf("codelist", list.Oid), MapOf("CodeList Name", list.Oid), new DiagnosticLocator(list, "ID"));
                continue;
            }
            references.RemoveItem(list.Oid);
        }
        references.ReportInvalidReferences("Codelist", "OD0048", Transformer);
    }
    public sealed class ReferencedItem
    {
        public ReferencedItem(string value, IReadOnlyDictionary<string, string?> variableMap, MappedBeanModel? model)
        {
            Value = value; VariableMap = new Dictionary<string, string?>(variableMap); Model = model;
        }
        public string Value { get; }
        public Dictionary<string, string?> VariableMap { get; }
        public MappedBeanModel? Model { get; }
        public DiagnosticLocator? BuildLocator(string column) => Model is null ? null : new DiagnosticLocator(Model, column);
    }
    public sealed class ReferencedItems
    {
        private readonly Dictionary<string, List<ReferencedItem>> items = new(StringComparer.Ordinal);
        internal void Add(string? value, IReadOnlyDictionary<string, string?> identifiers, MappedBeanModel? model)
        {
            if (!RuleUtils.IsBlank(value)) AddItem(new ReferencedItem(value, identifiers, model));
        }
        public void AddItem(ReferencedItem item)
        {
            if (!items.TryGetValue(item.Value, out var usages)) items[item.Value] = usages = [];
            usages.Add(item);
        }
        public void RemoveItem(string value) => items.Remove(value);
        public bool ContainsItem(string value) => items.ContainsKey(value);
        public void ReportInvalidReferences(string label, string ruleId, MessageTransformer transformer)
        {
            foreach (var item in items.Values.SelectMany(usages => usages))
            {
                item.VariableMap[label] = item.Value;
                transformer.Map(ruleId, item.VariableMap, item.BuildLocator(label));
            }
        }
    }
    private bool IsValidStandardName(string? name) => !RuleUtils.IsBlank(name) && metadata.Standards.HasStandard(name);
    private bool IsValidStandardVersion(string? name, string? version) => metadata.Standards.HasStandardVersion(name, version);
    private void InvalidTermInCodeList(ItemGroup group, Item item)
    {
        if (IsNonStandard(group) || GetStandard(group) is not { } standard || !IsValidStandardName(standard.StandardName) || !IsValidStandardVersion(standard.StandardName, standard.StandardVersion)) return;
        ValidateVariableAgainstStandard(group, item, standard);
    }
    private void ValidateVariableAgainstStandard(ItemGroup group, Item item, IStandard standard)
    {
        if (RuleUtils.IsBlank(group.Domain) || standard.GetVariableFromItemGroup(group, item) is not { } expected) return;
        if (!RuleUtils.IsBlank(expected.CodeListOid) && !HasCodeList(item) && (item.ValueListOid is null || study.GetValueList(item.ValueListOid)?.GetItems().Any(HasCodeList) != true))
        {
            if (IsNewerThanDefine2() && !group.HasNoData && !item.HasNoData) Transformer.Map("DD0124", MapOf("Variable", item.Name, "Standard Codelist Code", expected.CodeListOid));
            return;
        }
        var list = study.GetCodeList(item.CodeListOid);
        if (GetTerminology(list) is { } terminology) ValidateStandardCodeList(item, list, expected, terminology.GetCodeListByOid(expected.CodeListOid), terminology);
    }
    private static bool HasCodeList(Item item) => !RuleUtils.IsBlank(item.CodeListOid) || !RuleUtils.IsBlank(item.DictionaryOid);
    private void ValidateStandardCodeList(Item item, CodeList? list, Item expectedItem, CodeList? expectedList, ITerminology terminology)
    {
        if (list is null || list.IsExternal || !isCdisc) return;
        var expectedCode = expectedList?.Code;
        if (!RuleUtils.IsBlank(expectedCode) && RuleUtils.IsBlank(list.Code))
        {
            if (IsDefine2()) Transformer.Map("DD0031", MapOf("codelist", list.Name), MapOf("Variable", item.Name, "Define Codelist", list.Name, "Standard Codelist", expectedList!.Name, "Standard Codelist Code", expectedCode));
        }
        else if (!RuleUtils.IsBlank(expectedCode) && list.Code != expectedCode)
            Transformer.Map("DD0118", MapOf("define codelist code", list.Code, "define codelist", list.Name, "define variable", item.Name, "standard codelist code", expectedCode, "standard codelist", expectedList!.Name, "standard variable", expectedItem.Name), MapOf("Define Variable", item.Name, "Define Codelist", list.Name, "Define Codelist Code", list.Code, "Standard Variable", expectedItem.Name, "Standard Codelist", expectedList.Name, "Standard Codelist Code", expectedCode));
        else if (!RuleUtils.IsBlank(list.Code) && !terminology.HasNciCode(list.Code))
        {
            var details = MapOf("Define Variable", item.Name, "Define Codelist", list.Name, "Define Codelist NCI Code", list.Code);
            if (expectedList is not null) details = RuleUtils.MergeMaps(details, MapOf("Standard Variable", expectedItem.Name, "Standard Codelist", expectedList.Name, "Standard Codelist NCI Code", expectedList.Code));
            Transformer.Map("DD0033", MapOf("codelist", list.Name), details);
        }
        ValidateStandardCodeListTerms(item, list, expectedList, terminology);
    }
    private void ValidateStandardCodeListTerms(Item item, CodeList list, CodeList? expectedList, ITerminology terminology)
    {
        if (expectedList is null || !isCdisc) return;
        foreach (var term in list.GetCodelistItems())
        {
            var expected = terminology.GetCodeListItemByNciCodeAndCodeListOid(expectedList.Oid, term.Code) ?? terminology.GetCodeListItemByCodedValueAndCodeListOid(expectedList.Oid, term.CodedValue);
            if (expected is null && !expectedList.IsExtensible)
                Transformer.Map("DD0024", MapOf("codelist", expectedList.Name, "variable", item.Name), MapOf("Standard CodeList", expectedList.Name, "Define CodeList", list.Name, "Define CodedValue", term.CodedValue, "Define Variable", item.Name), new DiagnosticLocator(term, "Term"));
            else if (RuleUtils.IsBlank(term.Code))
            {
                if (!IsDefine1() && expected is not null && !RuleUtils.IsBlank(expected.Code)) Transformer.Map("DD0032", MapOf("codelist", list.Name), MapOf("CodedValue", term.CodedValue));
            }
            else if (!terminology.HasNciCode(term.Code)) Transformer.Map("DD0034", MapOf("codelist", list.Name), MapOf("CodedValue", term.CodedValue, "Code", term.Code));
            if (expected is null && expectedList.IsExtensible && RuleUtils.IsBlank(term.ExtendedValue) && !IsDefine1()) Transformer.Map("DD0029", MapOf("CodeList", list.Name, "CodedValue", term.CodedValue));
            if (IsNewerThanDefine2() && !expectedList.IsExtensible && !RuleUtils.IsBlank(term.ExtendedValue)) Transformer.Map("DD0132", MapOf("CodeList ID", list.Oid, "CodeList", list.Name, "CodedValue", term.CodedValue));
            if (expected is not null && !RuleUtils.IsBlank(expected.Code) && !RuleUtils.IsBlank(term.CodedValue) && !RuleUtils.IsBlank(expected.CodedValue) && term.CodedValue != expected.CodedValue)
                Transformer.Map("DD0028", MapOf("codelist", list.Name), MapOf("Define Term", term.CodedValue, "Define Term Code", term.Code, "Standard Term", expected.CodedValue, "Standard Term Code", expected.Code), new DiagnosticLocator(term, "NCI Term Code"));
        }
    }
    [ValidationRule("DD0112")]
    public void CheckMeddra()
    {
        if (!isSdtm) return;
        var dictionary = study.GetDictionaries().FirstOrDefault(dictionary => JavaText.EqualsIgnoreCase(dictionary.DictionaryName, "MedDRA"));
        if (dictionary is null) { Transformer.Map("DD0112", MapOf()); return; }
        foreach (var item in new[] { "AE", "MH" }.SelectMany(name => study.GetItemGroup(name)?.GetItems() ?? []))
        {
            if (!Regex.IsMatch(item.Name ?? "", @"\A(AE|MH)(LLT|LLTCD|DECOD|PTCD|HLT|HLTCD|HLGT|HLGTCD|BODSYS|BDSYCD|SOC|SOCCD)\z", RegexOptions.None, TimeSpan.FromSeconds(2))) continue;
            if (!RuleUtils.IsBlank(item.CodeListOid) && item.CodeListOid != dictionary.Oid)
                Transformer.Map("DD0113", MapOf("define variable", item.Name), MapOf("Variable", item.Name, "Expected Dictionary ID", dictionary.Oid, "Referenced Codelist ID", item.CodeListOid));
            else if (!RuleUtils.IsBlank(item.DictionaryOid) && item.DictionaryOid != dictionary.Oid)
                Transformer.Map("DD0113", MapOf("define variable", item.Name), MapOf("Variable", item.Name, "Expected Dictionary ID", dictionary.Oid, "Referenced Dictionary ID", item.DictionaryOid));
        }
    }
    [ValidationRule("DD0078")]
    public void UnreferencedDocument()
    {
        var documents = study.GetDocuments();
        if (documents.Count == 0) return;
        var remaining = new Dictionary<ValueTuple<string?>, Document>();
        foreach (var document in documents) remaining[new(document.Oid)] = document;
        void Remove(string? oid) { if (!RuleUtils.IsBlank(oid)) remaining.Remove(new(oid)); }
        foreach (var comment in study.GetComments()) { if (remaining.Count == 0) return; Remove(comment.DocumentOid); }
        foreach (var method in study.GetMethods()) { if (remaining.Count == 0) return; Remove(method.DocumentOid); }
        foreach (var document in study.GetSupplementalDocuments()) { if (remaining.Count == 0) return; Remove(document.Oid); }
        foreach (var document in study.GetAnnotatedCrfs()) { if (remaining.Count == 0) return; Remove(document.Oid); }
        foreach (var display in study.GetResultDisplays())
        {
            var displayId = display.DocumentReference?.DocumentId;
            if (displayId is not null && study.GetDocument(displayId) is not null) Remove(displayId);
            foreach (var result in display.GetAnalysisResults())
            {
                var documentation = result.Documentation;
                var references = documentation?.GetDocumentReferences() ?? [];
                if (references.Count != 0 && RuleUtils.IsBlank(documentation?.Description?.Text)) Transformer.Map("DD0117", MapOf("Analysis Result", result.Oid));
                foreach (var reference in references)
                {
                    if (reference is not null && study.GetDocument(reference.DocumentId) is not null) Remove(reference.DocumentId);
                    // Java checks ProgrammingCode only inside the documentation-reference loop.
                    var codeReference = result.ProgrammingCode?.DocumentReference;
                    if (codeReference?.DocumentId is { } codeId && study.GetDocument(codeId) is not null) Remove(codeId);
                }
            }
        }
        if (isCdisc)
            foreach (var document in remaining.Values)
                if (!RuleUtils.IsBlank(document.Oid)) Transformer.Map("DD0078", MapOf("document", document.Oid), MapOf("Document Title", document.Title), new DiagnosticLocator(document, "ID"));
    }
    [ValidationRule("DX0016"), ForExternalVendor]
    public void ValidateDateFormats()
    {
        if (isCdisc) return;
        foreach (var group in study.GetItemGroups())
            foreach (var item in group.GetItems())
            {
                CheckDateFormat(group, item, false);
                if (study.GetValueList(group.Name, item.Name) is { } list)
                    foreach (var value in list.GetItems()) CheckDateFormat(group, value, true);
            }
    }
    private void CheckDateFormat(ItemGroup group, Item item, bool valueLevel)
    {
        if (RuleUtils.IsBlank(item.Format) || RuleUtils.LooksLikeADateFormat(item.Format)) return;
        var context = MapOf("Dataset Name", group.Name, "Variable Name", item.Name);
        if (valueLevel) context["Where Clause"] = RuleUtils.GetComputedWhereClauseString(study, item.WhereClauseOid);
        context["Format"] = item.Format;
        Transformer.Map("DX0016", context, new DiagnosticLocator(item, "Format"));
    }
    [ValidationRule("OD0013")]
    public void ValidateItems()
    {
        foreach (var (item, dataset, variable, valueLevel) in Items())
            foreach (var (name, label, value) in new[] { ("OrderNumber", "Order Number", item.Order), ("Length", "Length", item.Length) })
                if (value is not null && (!RuleUtils.TryParseInteger(value, out var number) || name == "Length" && number <= 0))
                {
                    var details = MapOf("Dataset Name", dataset, "Variable Name", variable, label, value);
                    if (valueLevel is not null) details["Where Clause"] = RuleUtils.GetComputedWhereClauseString(study, item.WhereClauseOid);
                    Transformer.Map("OD0013", MapOf("attribute", name), details);
                }
    }
    [ValidationRule("DD0003")]
    public void CheckCodelistNameAndItemCodedValues()
    {
        foreach (var list in study.GetCodeLists())
        {
            if (RuleUtils.IsBlank(list.Name)) Transformer.Map("DD0003", MapOf("attribute", "Name", "object", "CodeList"), MapOf("CodeList OID", list.Oid), new DiagnosticLocator(list, "ID"));
            foreach (var item in list.GetCodelistItems()) if (RuleUtils.IsBlank(item.CodedValue)) Transformer.Map("DD0003", MapOf("attribute", "CodedValue", "object", "CodeListItem"), MapOf("CodeList OID", list.Oid), new DiagnosticLocator(item, "Codelist"));
        }
    }
    [ValidationRule("DD0074")]
    public void ExecuteDD0074()
    {
        if (metadata == DefineMetadata.V1 || !isCdisc) return;
        foreach (var list in study.GetValueLists())
            foreach (var item in list.GetItems())
            {
                var parent = study.GetItem(list.SourceItemGroupName, list.SourceItemName);
                if (parent is not null && !RuleUtils.IsBlank(parent.Origin) && !RuleUtils.IsBlank(item.Origin) && parent.Origin != item.Origin)
                    Transformer.Map("DD0074", MapOf("Dataset Name", list.SourceItemGroupName, "Variable Name", parent.Name, "Variable Origin", parent.Origin, "ValueLevel Variable Where Clause", RuleUtils.GetComputedWhereClauseString(study, item.WhereClauseOid), "ValueLevel Variable Origin", item.Origin), new DiagnosticLocator(item, "Origin"));
            }
    }
    [ValidationRule("DD0077, OD0077"), ForExternalVendor]
    public void CodeListChecks()
    {
        foreach (var list in study.GetCodeLists())
        {
            HasValidCodelistDataType(list);
            var items = list.GetCodelistItems();
            foreach (var item in items)
            {
                if (!(isCdisc || list.Oid is null || !list.Oid.EndsWith(".AssignedValue", StringComparison.Ordinal)) || item.CodedValue is null) continue;
                if (list.DataType == "integer" && !IsJavaInteger(item.CodedValue)) Transformer.Map("OD0077", MapOf("Codelist ID", list.Oid, "Codelist DataType", list.DataType, "Term", item.CodedValue), new DiagnosticLocator(item, "Data Type"));
                if (list.DataType is "float" or "integer" && !IsJavaFloat(item.CodedValue)) Transformer.Map("OD0077", MapOf("Codelist ID", list.Oid, "Codelist DataType", list.DataType, "Term", item.CodedValue), new DiagnosticLocator(item, "Term"));
            }
            if (isCdisc && items.Any(item => !RuleUtils.IsBlank(item.Order)) && items.FirstOrDefault(item => RuleUtils.IsBlank(item.Order)) is { } missing) Transformer.Map("DD0077", MapOf("CodeList Name", list.Name), new DiagnosticLocator(missing, "Order"));
        }
    }
    [SupplementalValidationRule("OD0076")]
    public void HasValidCodelistDataType(CodeList list)
    {
        var valid = lookup.DefineTerminology is null ? new HashSet<string?> { "text", "integer", "float" } : CodedValues(lookup.DefineTerminology, "CL.CLDTYPE");
        if (valid is not null && !valid.Contains(list.DataType)) Transformer.Map("OD0076", MapOf("Codelist", list.Oid, "Data Type", list.DataType), new DiagnosticLocator(list, "Data Type"));
    }
    private static bool IsJavaInteger(string value)
    {
        var index = value.Length > 0 && value[0] is '+' or '-' ? 1 : 0;
        return index < value.Length && value[index..].All(character => char.GetUnicodeCategory(character) == UnicodeCategory.DecimalDigitNumber);
    }
    private static bool IsJavaFloat(string value)
    {
        value = value.Trim('\0', '\x01', '\x02', '\x03', '\x04', '\x05', '\x06', '\x07', '\b', '\t', '\n', '\v', '\f', '\r', '\x0e', '\x0f', '\x10', '\x11', '\x12', '\x13', '\x14', '\x15', '\x16', '\x17', '\x18', '\x19', '\x1a', '\x1b', '\x1c', '\x1d', '\x1e', '\x1f', ' ');
        if (value is "NaN" or "+NaN" or "-NaN" or "Infinity" or "+Infinity" or "-Infinity") return true;
        return Regex.IsMatch(value, @"\A[+-]?(?:(?:[0-9]+(?:\.[0-9]*)?|\.[0-9]+)(?:[eE][+-]?[0-9]+)?|0[xX](?:[0-9a-fA-F]+(?:\.[0-9a-fA-F]*)?|\.[0-9a-fA-F]+)[pP][+-]?[0-9]+)[fFdD]?\z", RegexOptions.None, TimeSpan.FromSeconds(2));
    }
    private static HashSet<string?>? CodedValues(ITerminology terminology, string oid) => terminology.GetCodeListByOid(oid)?.GetCodelistItems().Select(item => item.CodedValue).ToHashSet();
    [ValidationRule("DD0102")]
    public void ExecuteDD00102()
    {
        if (!isSdtm) return;
        var documents = study.GetAnnotatedCrfs();
        if (!documents.Any(document => document.Href == "acrf.pdf")) Transformer.Map("DD0102", MapOf(), documents.FirstOrDefault() is { } document ? new DiagnosticLocator(document, "ID") : null);
    }
    [ValidationRule("DD0104, DD0003")]
    public void ExecuteDD00104()
    {
        if (metadata == DefineMetadata.V1 || !isCdisc) return;
        var types = lookup.DefineTerminology is null ? new HashSet<string?> { "Computation", "Imputation" } : CodedValues(lookup.DefineTerminology, "CL.MTTYPE");
        var standard = lookup.DefaultStandard?.StandardName;
        foreach (var method in study.GetMethods())
        {
            if (!metadata.Standards.AdamNames().Contains(standard ?? "") && !metadata.Standards.SendNames().Contains(standard ?? "") && RuleUtils.IsBlank(method.Name)) Transformer.Map("DD0003", MapOf("attribute", "Name", "object", "MethodRef"), MapOf("Method OID", method.Oid), new DiagnosticLocator(method, "ID"));
            if (types is not null && !types.Contains(method.Type)) Transformer.Map("DD0104", MapOf("Method OID", method.Oid, "Method Type", method.Type), new DiagnosticLocator(method, "Type"));
        }
    }
    [ValidationRule("OD0080"), ForExternalVendor]
    public void ExecuteOD0080()
    {
        var types = new Dictionary<ValueTuple<string?>, string?>();
        foreach (var list in study.GetCodeLists())
            if (RuleUtils.IsBlank(list.Dictionary)) types[new(list.Oid)] = list.DataType;
        foreach (var (item, dataset, variable, valueLevel) in Items())
        {
            var type = types.GetValueOrDefault(new(item.CodeListOid));
            if (RuleUtils.IsBlank(type) || type == item.DataType) continue;
            var details = MapOf("Dataset Name", valueLevel is null ? dataset : valueLevel.Oid, "Variable Name", variable, "Variable DataType", item.DataType, "CodeList ID", item.CodeListOid, "CodeList DataType", type);
            if (valueLevel is not null) details["Where Clause"] = RuleUtils.GetComputedWhereClauseString(study, item.WhereClauseOid);
            Transformer.Map("OD0080", details, new DiagnosticLocator(item, "Data Type"));
        }
    }
    [SupplementalValidationRule("OD0081")]
    public void CheckEmptyCodelist(CodeList list)
    {
        if (list.GetCodelistItems().Count == 0 && RuleUtils.IsBlank(list.Dictionary)) Transformer.Map("OD0081", MapOf("codelist", list.Oid), MapOf("Codelist", list.Oid), new DiagnosticLocator(list, "ID"));
    }
    [ValidationRule("OD0082"), ForExternalVendor]
    public void ExecuteOD0082()
    {
        foreach (var list in study.GetCodeLists())
        {
            CheckEmptyCodelist(list);
            var items = list.GetCodelistItems();
            if (items.Any(item => !RuleUtils.IsBlank(item.DecodedValue)) && items.Any(item => RuleUtils.IsBlank(item.DecodedValue) && !RuleUtils.IsBlank(item.CodedValue))) Transformer.Map("OD0082", MapOf("codelist", list.Oid), MapOf("CodeList ID", list.Oid));
        }
    }
    public bool IsDefine1() => metadata == DefineMetadata.V1;
    public bool IsDefine2() => metadata == DefineMetadata.V2;
    public bool IsNewerThanDefine2() => metadata.SupportsMultipleStandards;
    public string GetDefineVersionName() => metadata.DefineMetadataVersion;
    private bool IsNonStandard(ItemGroup? group) => group is not null && RuleUtils.IsNonStandard(lookup, group.IsNonStandard, group.StandardOid);
    private IStandard? GetStandard(ItemGroup? group) => !metadata.SupportsMultipleStandards || IsNonStandard(group) ? lookup.DefaultStandard : group is null ? null : lookup.GetStandard(group.StandardOid);
    private ITerminology? GetTerminology(CodeList? list) => !metadata.SupportsMultipleStandards ? lookup.DefaultTerminology : list is null ? null : lookup.GetTerminology(list.StandardOid);
    private HashSet<string?>? VariableDataTypes() => lookup.DefineTerminology is { } terminology ? CodedValues(terminology, "CL.ITDTYPE") : IsDefine1() ? ["text", "integer", "float", "datetime", "date", "time"] : ["text", "integer", "float", "datetime", "date", "time", "partialDate", "partialTime", "partialDatetime", "incompleteDatetime", "durationDatetime"];
    private static int? ItemLength(Item? item) => RuleUtils.TryParseInteger(item?.Length, out var length) ? length : null;
    [ValidationRule("DD0115")]
    public void SplitOrUnsplitOnly()
    {
        foreach (var group in study.GetItemGroups())
        {
            var standard = GetStandard(group);
            if (standard is null || !isCdisc || !group.IsSplit(standard.StandardName ?? "")) continue;
            var name = group.Name ?? "";
            var size = name.StartsWith("SUPP", StringComparison.Ordinal) ? 6 : 2;
            if (name.Length >= size && study.GetItemGroup(name[..size]) is { } full) Transformer.Map("DD0115", MapOf("Split Dataset Name", name, "Full Dataset Name", full.Name));
        }
    }
    [ValidationRule("DD0125")]
    public void CheckStandardExistsForCodeList()
    {
        if (!metadata.SupportsMultipleStandards) return;
        foreach (var list in study.GetCodeLists()) if (!RuleUtils.IsBlank(list.StandardOid) && study.GetStandard(list.StandardOid)?.IsControlledTerminology != true) Transformer.Map("DD0125", MapOf("CodeList ID", list.Oid, "Standard OID", list.StandardOid));
    }
    [ValidationRule("DD0126, DD0127, DD0128, DD0129")]
    public void CheckIsNonStandardForCodeLists()
    {
        if (!metadata.SupportsMultipleStandards) return;
        foreach (var list in study.GetCodeLists())
        {
            if (!RuleUtils.IsBlank(list.NonStandard) && list.NonStandard != "Yes") { Transformer.Map("DD0130", MapOf("CodeList ID", list.Oid)); continue; }
            if (list.IsNonStandard)
            {
                if (!RuleUtils.IsBlank(list.StandardOid)) Transformer.Map("DD0126", MapOf("CodeList ID", list.Oid, "Standard OID", list.StandardOid));
                else if (!RuleUtils.IsBlank(list.Code)) Transformer.Map("DD0127", MapOf("CodeList ID", list.Oid, "CodeList Code", list.Code));
            }
            else if (RuleUtils.IsBlank(list.StandardOid)) Transformer.Map("DD0128", MapOf("CodeList ID", list.Oid));
            else if (RuleUtils.IsBlank(list.Code)) Transformer.Map("DD0129", MapOf("CodeList ID", list.Oid, "Standard OID", list.StandardOid));
        }
    }
    [ValidationRule("DD0123"), ForExternalVendor]
    public void CheckSourceVariableLengthFitsValueListItems()
    {
        if (IsDefine1()) return;
        foreach (var list in study.GetValueLists())
        {
            if (ItemLength(study.GetItem(list.SourceItemGroupName, list.SourceItemName)) is not { } sourceLength) continue;
            foreach (var item in list.GetItems()) if (ItemLength(item) is { } length && length > sourceLength)
                Transformer.Map("DD0123", MapOf("dataset", list.SourceItemGroupName, "variable", list.SourceItemName), MapOf("Dataset Name", list.SourceItemGroupName, "Variable Name", list.SourceItemName, "Variable Length", sourceLength.ToString(CultureInfo.InvariantCulture), "Where Clause", RuleUtils.GetComputedWhereClauseString(study, item.WhereClauseOid), "Value Level Length", length.ToString(CultureInfo.InvariantCulture)), new DiagnosticLocator(item, "Length"));
        }
    }
    [ValidationRule("DD0131")]
    public void CheckForUniqueCodeListNames()
    {
        if (!metadata.SupportsMultipleStandards) return;
        foreach (var list in study.GetCodeLists().Where(list => !RuleUtils.IsBlank(list.Name)).GroupBy(list => list.Name).Where(group => group.Count() > 1).SelectMany(group => group)) Transformer.Map("DD0131", MapOf("CodeList ID", list.Oid, "CodeList Name", list.Name));
    }
    [ValidationRule("DD0133")]
    public void CheckCommentProvidedWhenItemGroupHasNoData()
    {
        if (!metadata.SupportsMultipleStandards) return;
        foreach (var group in study.GetItemGroups().Where(group => group.HasNoData && RuleUtils.IsBlank(group.CommentOid))) Transformer.Map("DD0133", MapOf("ItemGroupName", group.Name));
    }
    [ValidationRule("DD0134")]
    public void CheckCommentProvidedWhenItemRefHasNoData()
    {
        if (!metadata.SupportsMultipleStandards) return;
        foreach (var group in study.GetItemGroups()) foreach (var item in group.GetItems().Where(item => item.HasNoData && RuleUtils.IsBlank(item.CommentOid))) Transformer.Map("DD0134", MapOf("ItemGroupName", group.Name, "Variable", item.Name));
    }
    [ValidationRule("DD0135")]
    public void CheckReferenceDataIsNotRepeating()
    {
        if (IsDefine1()) return;
        foreach (var group in study.GetItemGroups().Where(group => group.IsReferenceData == "Yes" && group.IsRepeating == "Yes")) Transformer.Map("DD0135", MapOf("ItemGroupName", group.Name));
    }
    private ItemGroup? StandardItemGroup(ItemGroup group)
    {
        var standard = GetStandard(group);
        return IsNonStandard(group) || standard is null || group.IsSplit(standard.StandardName ?? "") || group.IsSuppqual ? null : standard.GetItemGroupByName(group.Name);
    }
    [ValidationRule("DD0136")]
    public void CheckDatasetDescriptionMatchesStandard()
    {
        if (IsDefine1()) return;
        foreach (var group in study.GetItemGroups())
            if ((RuleUtils.IsSdtm(metadata, GetStandard(group)) || RuleUtils.IsSend(metadata, GetStandard(group))) && !RuleUtils.IsBlank(group.Description) && StandardItemGroup(group) is { } expected && !JavaText.EqualsIgnoreCase(group.Description, expected.Description)) Transformer.Map("DD0136", MapOf("ItemGroupName", group.Name));
    }
    [ValidationRule("DD0137")]
    public void CheckItemDescriptionMatchesStandard()
    {
        if (!metadata.SupportsMultipleStandards) return;
        foreach (var group in study.GetItemGroups())
            if ((RuleUtils.IsSdtm(metadata, GetStandard(group)) || RuleUtils.IsSend(metadata, GetStandard(group))) && StandardItemGroup(group) is { } expected)
                foreach (var item in group.GetItems()) if (!RuleUtils.IsBlank(item.Label) && expected.GetItem(item.Name) is { } expectedItem && !JavaText.EqualsIgnoreCase(item.Label, expectedItem.Label)) Transformer.Map("DD0137", MapOf("Variable", item.Name));
    }
    [ValidationRule("DD0138")]
    public void CheckEachStandardIsFound()
    {
        if (!metadata.SupportsMultipleStandards) return;
        foreach (var standard in study.GetStandards()) if (!RuleUtils.IsBlank(standard.Oid) && !(standard.IsControlledTerminology ? lookup.HasTerminology(standard.Oid) : lookup.HasStandard(standard.Oid))) Transformer.Map("DD0138", MapOf("Standard OID", standard.Oid, "Standard Type", standard.Type, "Standard Name", standard.IsControlledTerminology ? standard.PublishingSet : standard.Name));
    }
    [ValidationRule("DD0139")]
    public void CheckEachStandardIsReferenced()
    {
        var referenced = study.GetItemGroups().Select(group => group.StandardOid).Concat(study.GetCodeLists().Select(list => list.StandardOid)).ToHashSet();
        foreach (var oid in study.GetStandards().Select(standard => standard.Oid).Where(oid => !RuleUtils.IsBlank(oid)).Distinct().Where(oid => !referenced.Contains(oid)))
        {
            var standard = study.GetStandard(oid); var name = standard?.IsControlledTerminology == true ? standard.PublishingSet : standard?.Name;
            var details = MapOf("Standard OID", oid);
            if (standard?.Type is { } type) details["Standard Type"] = type;
            if (name is not null) details["Standard Name"] = name;
            Transformer.Map("DD0139", MapOf("standard", name), details);
        }
    }
    [ValidationRule("DD0021")]
    public void CheckValidStandardNames()
    {
        if (!metadata.SupportsMultipleStandards || lookup.DefineTerminology is not { } terminology) return;
        foreach (var (type, oid, publishingSet) in new[] { ("CT", "CL.CTSTDNAM", false), ("CT", "CL.CTSTDTYP", true), ("IG", "CL.IGSTDNAM", false) })
        {
            var valid = CodedValues(terminology, oid);
            if (valid is null) continue;
            foreach (var standard in study.GetStandards().Where(standard => JavaText.EqualsIgnoreCase(standard.Type, type)))
            {
                var value = publishingSet ? standard.PublishingSet : standard.Name;
                if (publishingSet && value is null || valid.Contains(value)) continue;
                Transformer.Map("DD0021", MapOf("value", value), MapOf("Standard OID", standard.Oid, "Standard Type", standard.Type, "Standard Name", type == "CT" ? standard.PublishingSet : standard.Name));
            }
        }
    }
    private static bool IsValidDataTypeCast(string baseType, string childType) => baseType == childType || baseType switch
    {
        "text" => true, "float" => childType == "integer", "datetime" => childType is "partialDatetime" or "date" or "partialDate" or "time" or "partialTime",
        "partialDatetime" => childType is "date" or "partialDate" or "time" or "partialTime", "date" => childType == "partialDate", "time" => childType == "partialTime", _ => false
    };
    [ValidationRule("DX5016"), ForExternalVendor]
    public void ValidateValueLevelType()
    {
        foreach (var list in study.GetValueLists())
        {
            var source = study.GetItem(list.SourceItemGroupName, list.SourceItemName);
            if (source is null) continue;
            foreach (var item in list.GetItems()) if (source.DataType is { } baseType && item.DataType is { } childType && !IsValidDataTypeCast(baseType, childType))
                Transformer.Map("DX5016", MapOf("dataset", list.SourceItemGroupName, "variable", source.Name), RuleUtils.PutLevelAppropriateData(study, study.GetItemGroup(list.SourceItemGroupName), item, source), RuleUtils.GetLevelAppropriateLocator(item, "Data Type", "Data Type"));
        }
    }
    [ValidationRule("DX5017"), ForExternalVendor]
    public void ValidateVariableDataTypeIsNotNull()
    {
        foreach (var group in study.GetItemGroups()) foreach (var item in group.GetItems().Where(item => item.DataType is null)) Transformer.Map("DX5017", MapOf("dataset", group.Name, "variable", item.Name), RuleUtils.PutLevelAppropriateData(study, group, item, null), RuleUtils.GetLevelAppropriateLocator(item, "Data Type", "Data Type"));
    }
    [ValidationRule("DD0140")]
    public void CheckValidSubclass()
    {
        if (!metadata.SupportsMultipleStandards || lookup.DefineTerminology is not { } terminology || terminology.GetCodeListByOid("CL.CSCCLMAP") is not { } mapping) return;
        foreach (var group in study.GetItemGroups())
        {
            if (RuleUtils.IsBlank(group.Category)) continue;
            var oid = mapping.GetCodelistItems().FirstOrDefault(item => item.CodedValue == group.Category)?.DecodedValue;
            if (oid is null || CodedValues(terminology, oid) is not { } valid) continue;
            foreach (var subclass in group.Subcategories) if (!valid.Contains(subclass)) Transformer.Map("DD0140", MapOf("subclass", subclass, "class", group.Category), MapOf("ItemGroupName", group.Name));
        }
    }
    [ValidationRule("DD0141")]
    public void CheckValidStandardStatus()
    {
        if (!metadata.SupportsMultipleStandards || lookup.DefineTerminology is not { } terminology || CodedValues(terminology, "CL.STDSTAT") is not { } values) return;
        var valid = values.Select(value => value?.ToUpper(CultureInfo.CurrentCulture)).ToHashSet();
        foreach (var standard in study.GetStandards()) if (!RuleUtils.IsBlank(standard.Status) && !valid.Contains(standard.Status.ToUpper(CultureInfo.CurrentCulture))) Transformer.Map("DD0141", MapOf("Standard OID", standard.Oid, "Standard Type", standard.Type, "Standard Name", standard.Name));
    }
    [ValidationRule("DD0148")]
    public void PredecessorSyntax()
    {
        foreach (var item in study.GetItems()) if (item.Origin == "Predecessor" && !RuleUtils.IsBlank(item.Predecessor) && Pinnacle21.Define.Parser.PredecessorParser.Create().Parse(item.Predecessor) is null) Transformer.Map("DD0148", MapOf("Predecessor", item.Predecessor), new DiagnosticLocator(item, "Predecessor"));
    }
    [ValidationRule("DD0149")]
    public void ValidateTimeVariableDataType()
    {
        if (isAdam) return;
        var types = VariableDataTypes();
        var valid = types?.Where(type => JavaText.ContainsIgnoreCase(type, "time") || JavaText.ContainsIgnoreCase(type, "date")).ToHashSet();
        if (valid is null) return;
        foreach (var item in study.GetItems()) if (item.Name is { } name && (name.EndsWith("DTC", StringComparison.Ordinal) || name.EndsWith("DUR", StringComparison.Ordinal)) && RuleUtils.IsBlank(item.WhereClauseOid) && !valid.Contains(item.DataType)) Transformer.Map("DD0149", MapOf("Variable", name, "Data Type", item.DataType), new DiagnosticLocator(item, "Data Type"));
    }
    [ValidationRule("DD0150")]
    public void ExpectedStandardsProvided()
    {
        if (!metadata.SupportsMultipleStandards || lookup.DefaultStandard is not { } standard) return;
        string expectedIg; string[] expectedCts; bool prefix;
        if (RuleUtils.IsSdtm(metadata, standard)) { expectedIg = "SDTMIG"; expectedCts = ["SDTM"]; prefix = false; }
        else if (RuleUtils.IsAdam(metadata, standard)) { expectedIg = "ADaMIG"; expectedCts = ["SDTM", "ADaM"]; prefix = false; }
        else if (RuleUtils.IsSend(metadata, standard)) { expectedIg = "SENDIG"; expectedCts = ["SEND"]; prefix = true; }
        else return;
        // The class file applies the SEND prefix comparator only to implementation-guide names.
        // Controlled-terminology publishing sets always use case-sensitive equality.
        bool MatchesIg(string? actual) => prefix ? actual?.StartsWith(expectedIg, StringComparison.Ordinal) == true : actual == expectedIg;
        var standards = study.GetStandards();
        var foundIg = standards.Any(candidate => candidate.IsImplementationGuide && MatchesIg(candidate.Name));
        var foundCt = expectedCts.Any(expected => standards.Any(candidate => candidate.IsControlledTerminology && candidate.PublishingSet == expected));
        if (!foundIg || !foundCt) Transformer.Map("DD0150", MapOf());
    }
    [ValidationRule("DD0119")]
    public void CheckPublishingSetProvidedForStandard()
    {
        foreach (var standard in study.GetStandards()) if (standard.IsControlledTerminology && RuleUtils.IsBlank(standard.PublishingSet)) Transformer.Map("DD0119", MapOf("Standard OID", standard.Oid));
    }
    [ValidationRule("DD0120, DD0121, DD0122")]
    public void CheckItemGroupStandard()
    {
        if (!metadata.SupportsMultipleStandards) return;
        foreach (var group in study.GetItemGroups())
        {
            if (group.IsNonStandard) { if (!RuleUtils.IsBlank(group.StandardOid)) Transformer.Map("DD0120", MapOf("ItemGroupName", group.Name)); continue; }
            if (RuleUtils.IsBlank(group.StandardOid)) Transformer.Map("DD0121", MapOf("ItemGroupName", group.Name));
            else if (!study.HasStandard(group.StandardOid)) Transformer.Map("DD0122", MapOf("ItemGroupName", group.Name, "Standard OID", group.StandardOid));
        }
    }
}
