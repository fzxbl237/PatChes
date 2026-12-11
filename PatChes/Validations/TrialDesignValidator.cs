using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Text.RegularExpressions;
using PatChes.Controls.DataGrid;
using PatChes.Services;
using PatChes.ViewModels;

namespace PatChes.Validations;

public sealed record TrialDesignValidationIssue(
    string RuleId,
    DataGridValidationSeverity Severity,
    string PropertyName,
    string Message,
    TrialDesignRow? Row = null,
    string? StudyId = null,
    string? ParameterCode = null)
{
    public bool IsError => Severity is DataGridValidationSeverity.Error or DataGridValidationSeverity.InValid;
    public bool IsWarning => Severity == DataGridValidationSeverity.Warning;

    public string DisplayLocation
    {
        get
        {
            if (Row != null)
            {
                var parts = new List<string>(3);
                if (!string.IsNullOrWhiteSpace(Row.StudyId)) parts.Add(Row.StudyId.Trim());
                if (!string.IsNullOrWhiteSpace(Row.ParmCode)) parts.Add(Row.ParmCode.Trim());
                if (!string.IsNullOrWhiteSpace(Row.Seq)) parts.Add($"#{Row.Seq.Trim()}");
                return parts.Count > 0 ? string.Join(" · ", parts) : PropertyName;
            }

            if (!string.IsNullOrWhiteSpace(StudyId) && !string.IsNullOrWhiteSpace(ParameterCode))
                return $"{StudyId} · {ParameterCode}";

            return ParameterCode ?? StudyId ?? "TS";
        }
    }
}

public sealed record TrialDesignValidationReport(
    IReadOnlyDictionary<TrialDesignRow, Dictionary<string, List<DataGridValidationResult>>> RowErrors,
    IReadOnlyList<TrialDesignValidationIssue> Issues,
    IReadOnlyList<TrialDesignValidationIssue> DatasetIssues,
    int ErrorCount,
    int WarningCount)
{
    public static TrialDesignValidationReport Empty { get; } = new(
        new Dictionary<TrialDesignRow, Dictionary<string, List<DataGridValidationResult>>>(),
        [],
        [],
        0,
        0);

    public bool HasIssues => ErrorCount > 0 || WarningCount > 0;
}

/// <summary>
/// Validates Trial Summary (TS) rows against Pinnacle 21 SDTM-IG 3.4 (FDA) validation rules.
/// </summary>
public static partial class TrialDesignValidator
{
    private static readonly StringComparer IgnoreCase = TrialDesignCatalog.IgnoreCase;

    private static readonly HashSet<string> Iso21090NullFlavorCodes = new(StringComparer.Ordinal)
    {
        "NI", "INV", "OTH", "PINF", "NINF", "UNC", "DER", "UNK",
        "ASKU", "NAV", "NASK", "QS", "TRC", "MSK", "NA"
    };

    private static readonly HashSet<string> DisallowedTsvalNullFlavors = new(StringComparer.OrdinalIgnoreCase)
    {
        "NI", "INV", "OTH", "PINF", "NINF", "UNC", "DER", "UNK",
        "ASKU", "NAV", "NASK", "QS", "TRC", "MSK", "NA",
        "No information", "Invalid", "Other", "Positive infinity", "Negative infinity",
        "Unencoded", "Derived", "Unknown", "Asked but unknown", "Temporarily unavailable",
        "Not asked", "Sufficient quantity", "Trace", "Masked", "Not applicable"
    };

    private static readonly Dictionary<string, string> SingleRecordParameterRules = new(IgnoreCase)
    {
        ["ADDON"] = "SD1214",
        ["AGEMAX"] = "SD1216",
        ["AGEMIN"] = "SD1218",
        ["LENGTH"] = "SD1220",
        ["PLANSUB"] = "SD1222",
        ["RANDOM"] = "SD1224",
        ["SEXPOP"] = "SD1225",
        ["NARMS"] = "SD1227"
    };

    private static readonly Dictionary<string, string> DurationParameterRules = new(IgnoreCase)
    {
        ["AGEMAX"] = "SD1215",
        ["AGEMIN"] = "SD1217",
        ["LENGTH"] = "SD1219"
    };

    private static readonly Dictionary<string, string> IntegerParameterRules = new(IgnoreCase)
    {
        ["PLANSUB"] = "SD1221",
        ["NARMS"] = "SD2246",
        ["ACTSUB"] = "SD2249"
    };

    private static readonly Dictionary<string, string> YesNoParameterRules = new(IgnoreCase)
    {
        ["RANDOM"] = "SD1223",
        ["ADDON"] = "SD1295",
        ["ADAPT"] = "SD1296"
    };

    private static readonly Dictionary<string, (string RuleId, string ExpectedRef)> RequiredReferenceByParameter = new(IgnoreCase)
    {
        ["INDIC"] = ("SD2240", "SNOMED"),
        ["CURTRT"] = ("SD2241", "UNII"),
        ["TRT"] = ("SD2242", "UNII"),
        ["PCLAS"] = ("SD2243", "MED-RT"),
        ["COMPTRT"] = ("SD2256", "UNII"),
        ["TDIGRP"] = ("SD2266", "SNOMED")
    };

    private static readonly (string Code, string RuleId, bool IsReject)[] FdaRequiredParameters =
    [
        ("ADDON", "SD2201", false),
        ("AGEMAX", "SD2202", false),
        ("AGEMIN", "SD2203", false),
        ("LENGTH", "SD2204", false),
        ("PLANSUB", "SD2205", false),
        ("RANDOM", "SD2206", false),
        ("SEXPOP", "SD2207", false),
        ("STOPRULE", "SD2208", false),
        ("TBLIND", "SD2209", false),
        ("TCNTRL", "SD2210", false),
        ("TITLE", "SD2213", false),
        ("TPHASE", "SD2214", false),
        ("TTYPE", "SD2215", false),
        ("OBJPRIM", "SD2217", false),
        ("SPONSOR", "SD2218", false),
        ("OUTMSPRI", "SD2222", false),
        ("FCNTRY", "SD2224", false),
        ("ADAPT", "SD2225", false),
        ("DCUTDTC", "SD2226", false),
        ("DCUTDESC", "SD2227", false),
        ("NARMS", "SD2229", false),
        ("STYPE", "SD2230", false),
        ("SSTDTC", "SD2232", true),
        ("SENDTC", "SD2233", false),
        ("ACTSUB", "SD2234", false),
        ("HLTSUBJI", "SD2235", false)
    ];

    private static readonly (string Code, string RuleId)[] FdaDesiredParameters =
    [
        ("REGID", "SD2221"),
        ("EXTTIND", "SD2273"),
        ("NCOHORT", "SD2274"),
        ("OBJSEC", "SD2275"),
        ("PDPSTIND", "SD2276"),
        ("PDSTIND", "SD2277"),
        ("PIPIND", "SD2278"),
        ("RDIND", "SD2279"),
        ("SDTIGVER", "SD2280"),
        ("SDTMVER", "SD2281"),
        ("THERAREA", "SD2282"),
        ("ONGOSIND", "SD2287")
    ];

    private static readonly HashSet<string> GencCountryCodes = new(StringComparer.Ordinal)
    {
        "ABW","AFG","AGO","AIA","ALB","AND","ARE","ARG","ARM","ASM","ATA","ATF","ATG","AUS","AUT","AX2","AZE",
        "BDI","BEL","BEN","BES","BFA","BGD","BGR","BHR","BHS","BIH","BLM","BLR","BLZ","BMU","BOL","BRA","BRB",
        "BRN","BTN","BVT","BWA","CAF","CAN","CCK","CHE","CHL","CHN","CIV","CMR","COD","COG","COK","COL","COM",
        "CPT","CPV","CRI","CUB","CUW","CXR","CYM","CYP","CZE","DEU","DGA","DJI","DMA","DNK","DOM","DZA","ECU",
        "EGY","ERI","ESH","ESP","EST","ETH","FIN","FJI","FLK","FRA","FRO","FSM","GAB","GBR","GEO","GGY","GHA",
        "GIB","GIN","GLP","GMB","GNB","GNQ","GRC","GRD","GRL","GTM","GUF","GUM","GUY","HKG","HMD","HND","HRV",
        "HTI","HUN","IDN","IMN","IND","IOT","IRL","IRN","IRQ","ISL","ISR","ITA","JAM","JEY","JOR","JPN","KAZ",
        "KEN","KGZ","KHM","KIR","KNA","KOR","KWT","LAO","LBN","LBR","LBY","LCA","LIE","LKA","LSO","LTU","LUX",
        "LVA","MAC","MAF","MAR","MCO","MDA","MDG","MDV","MEX","MHL","MKD","MLI","MLT","MMR","MNE","MNG","MNP",
        "MOZ","MRT","MSR","MTQ","MUS","MWI","MYS","MYT","NAM","NCL","NER","NFK","NGA","NIC","NIU","NLD","NOR",
        "NPL","NRU","NZL","OMN","PAK","PAN","PCN","PER","PHL","PLW","PNG","POL","PRI","PRK","PRT","PRY","PYF",
        "QAT","REU","ROU","RUS","RWA","SAU","SDN","SEN","SGP","SGS","SHN","SLB","SLE","SLV","SMR","SOM","SPM",
        "SRB","SSD","STP","SUR","SVK","SVN","SWE","SWZ","SXM","SYC","SYR","TCA","TCD","TGO","THA","TJK","TKL",
        "TKM","TLS","TON","TTO","TUN","TUR","TUV","TWN","TZA","UGA","UKR","URY","USA","UZB","VAT","VCT","VEN",
        "VGB","VIR","VNM","VUT","WLF","WSM","XAC","XBI","XBK","XCS","XEU","XGL","XGZ","XHO","XJA","XJM","XJN",
        "XJV","XKR","XKS","XMW","XNV","XPL","XPR","XQZ","XSP","XSV","XTR","XWB","XWK","XXD","YEM","ZAF","ZMB",
        "ZWE"
    };

    private static readonly HashSet<string> ExplicitValueRuleParameters = new(IgnoreCase)
    {
        "RANDOM", "ADDON", "ADAPT", "FCNTRY"
    };

    [GeneratedRegex(@"^[\x20-\x7E]*$", RegexOptions.CultureInvariant)]
    private static partial Regex AsciiPrintableRegex();

    [GeneratedRegex(@"^(R\d*/)?P(?:\d+(?:\.\d+)?Y)?(?:\d+(?:\.\d+)?M)?(?:\d+(?:\.\d+)?W)?(?:\d+(?:\.\d+)?D)?(?:T(?:\d+(?:\.\d+)?H)?(?:\d+(?:\.\d+)?M)?(?:\d+(?:\.\d+)?S)?)?$", RegexOptions.CultureInvariant)]
    private static partial Regex P21DurationRegex();

    [GeneratedRegex(@"^[0-9]+$", RegexOptions.CultureInvariant)]
    private static partial Regex UnsignedIntegerRegex();

    [GeneratedRegex(@"^([1-2]\d{3})-(0[1-9]|1[0-2])-(0[1-9]|[1-2]\d|3[0-1])(?:$|T|/)", RegexOptions.CultureInvariant)]
    private static partial Regex FullStartDatePrefixRegex();

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}$", RegexOptions.CultureInvariant)]
    private static partial Regex IsoDateVersionRegex();

    public static TrialDesignValidationReport Validate(
        IReadOnlyList<TrialDesignRow> rows,
        TrialDesignCatalog? catalog,
        string defaultStudyId = "")
    {
        var rowErrors = new Dictionary<TrialDesignRow, Dictionary<string, List<DataGridValidationResult>>>(ReferenceEqualityComparer.Instance);
        var issues = new List<TrialDesignValidationIssue>();
        var datasetIssues = new List<TrialDesignValidationIssue>();
        var errorCount = 0;
        var warningCount = 0;

        void AddRowIssue(TrialDesignRow row, string propertyName, string ruleId, DataGridValidationSeverity severity, string message)
        {
            var formatted = $"[{ruleId}] {message}";
            if (!rowErrors.TryGetValue(row, out var byProperty))
            {
                byProperty = new Dictionary<string, List<DataGridValidationResult>>(StringComparer.Ordinal);
                rowErrors[row] = byProperty;
            }
            if (!byProperty.TryGetValue(propertyName, out var list))
            {
                list = [];
                byProperty[propertyName] = list;
            }
            list.Add(new DataGridValidationResult(formatted, severity));
            issues.Add(new TrialDesignValidationIssue(ruleId, severity, propertyName, message, row, row.StudyId.Trim(), row.ParmCode.Trim()));
            if (severity is DataGridValidationSeverity.Error or DataGridValidationSeverity.InValid)
                errorCount++;
            else if (severity == DataGridValidationSeverity.Warning)
                warningCount++;
        }

        void AddDatasetIssue(string ruleId, DataGridValidationSeverity severity, string message, string? studyId = null, string? parameterCode = null)
        {
            var issue = new TrialDesignValidationIssue(ruleId, severity, string.Empty, message, null, studyId, parameterCode);
            datasetIssues.Add(issue);
            issues.Add(issue);
            if (severity is DataGridValidationSeverity.Error or DataGridValidationSeverity.InValid)
                errorCount++;
            else if (severity == DataGridValidationSeverity.Warning)
                warningCount++;
        }

        if (rows.Count == 0)
        {
            AddDatasetIssue("SD0001", DataGridValidationSeverity.Error, "No records in TS domain.");
            return new TrialDesignValidationReport(rowErrors, issues, datasetIssues, errorCount, warningCount);
        }

        var knownParameterCodes = catalog?.ParameterCodes.ToHashSet(IgnoreCase);
        var activeRows = new List<TrialDesignRow>(rows.Count);
        foreach (var row in rows)
        {
            if (!row.IsUnfilledOptionalPreset)
                activeRows.Add(row);
        }

        // 1. Per-row validation across ALL rows (required and non-required / optional presets)
        foreach (var row in rows)
        {
            ValidateSingleRow(row, catalog, knownParameterCodes, AddRowIssue);
        }

        // 2. Cross-row uniqueness and one-to-one consistency checks across all rows
        ValidateCrossRowConsistency(rows, AddRowIssue);

        // 3. Per-study conditional dependencies and FDA required/desired parameter checks
        ValidateStudyLevelRules(rows, activeRows, defaultStudyId, AddRowIssue, AddDatasetIssue);

        // Order issues so Errors appear before Warnings in the summary flyout
        issues.Sort(static (left, right) =>
        {
            var sevCompare = right.Severity.CompareTo(left.Severity);
            if (sevCompare != 0) return sevCompare;
            var locCompare = string.Compare(left.DisplayLocation, right.DisplayLocation, StringComparison.OrdinalIgnoreCase);
            return locCompare != 0 ? locCompare : string.Compare(left.RuleId, right.RuleId, StringComparison.Ordinal);
        });

        return new TrialDesignValidationReport(rowErrors, issues, datasetIssues, errorCount, warningCount);
    }

    private static void ValidateSingleRow(
        TrialDesignRow row,
        TrialDesignCatalog? catalog,
        HashSet<string>? knownParameterCodes,
        Action<TrialDesignRow, string, string, DataGridValidationSeverity, string> addIssue)
    {
        var studyId = row.StudyId;
        var seq = row.Seq;
        var groupId = row.GroupId;
        var parmCode = row.ParmCode;
        var parm = row.Parm;
        var val = row.Val;
        var valNf = row.ValNF;
        var valCode = row.ValCode;
        var reference = row.Ref;
        var version = row.Version;

        var trimmedParmCode = parmCode.Trim();
        var trimmedParm = parm.Trim();
        var trimmedVal = val.Trim();
        var trimmedValNf = valNf.Trim();
        var trimmedValCode = valCode.Trim();
        var trimmedRef = reference.Trim();
        var trimmedVer = version.Trim();

        // SD0002: Required variables cannot be null
        if (string.IsNullOrWhiteSpace(studyId))
            addIssue(row, nameof(TrialDesignRow.StudyId), "SD0002", DataGridValidationSeverity.Error, "Null value in STUDYID variable marked as Required.");

        if (string.IsNullOrWhiteSpace(seq))
        {
            addIssue(row, nameof(TrialDesignRow.Seq), "SD0002", DataGridValidationSeverity.Error, "Null value in TSSEQ variable marked as Required.");
        }
        else if (!double.TryParse(seq.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedSeq) ||
                 !double.IsFinite(parsedSeq) || parsedSeq <= 0)
        {
            addIssue(row, nameof(TrialDesignRow.Seq), "SD0055", DataGridValidationSeverity.Error, "TSSEQ must be a positive numeric sequence number.");
        }

        if (string.IsNullOrWhiteSpace(parmCode))
            addIssue(row, nameof(TrialDesignRow.ParmCode), "SD0002", DataGridValidationSeverity.Error, "Null value in TSPARMCD variable marked as Required.");

        if (string.IsNullOrWhiteSpace(parm))
            addIssue(row, nameof(TrialDesignRow.Parm), "SD0002", DataGridValidationSeverity.Error, "Null value in TSPARM variable marked as Required.");

        // SD0020 / SD0019: Length constraints
        if (parmCode.Length > 8)
            addIssue(row, nameof(TrialDesignRow.ParmCode), "SD0020", DataGridValidationSeverity.Error, $"TSPARMCD length ({parmCode.Length}) exceeds 8 characters.");

        if (parm.Length > 40)
            addIssue(row, nameof(TrialDesignRow.Parm), "SD0019", DataGridValidationSeverity.Error, $"TSPARM length ({parm.Length}) exceeds 40 characters.");

        // SD1029: Printable ASCII for TSPARMCD / TSPARM
        if (parmCode.Length > 0 && !AsciiPrintableRegex().IsMatch(parmCode))
            addIssue(row, nameof(TrialDesignRow.ParmCode), "SD1029", DataGridValidationSeverity.Error, "Non-ASCII or non-printable characters in TSPARMCD.");

        if (parm.Length > 0 && !AsciiPrintableRegex().IsMatch(parm))
            addIssue(row, nameof(TrialDesignRow.Parm), "SD1029", DataGridValidationSeverity.Error, "Non-ASCII or non-printable characters in TSPARM.");

        // SD1021: Unexpected character values (leading space/tab, CR/LF, or dot-only)
        CheckUnexpectedChars(row, nameof(TrialDesignRow.StudyId), "STUDYID", studyId, addIssue);
        CheckUnexpectedChars(row, nameof(TrialDesignRow.GroupId), "TSGRPID", groupId, addIssue);
        CheckUnexpectedChars(row, nameof(TrialDesignRow.ParmCode), "TSPARMCD", parmCode, addIssue);
        CheckUnexpectedChars(row, nameof(TrialDesignRow.Parm), "TSPARM", parm, addIssue);
        CheckUnexpectedChars(row, nameof(TrialDesignRow.Val), "TSVAL", val, addIssue);
        CheckUnexpectedChars(row, nameof(TrialDesignRow.ValNF), "TSVALNF", valNf, addIssue);
        CheckUnexpectedChars(row, nameof(TrialDesignRow.ValCode), "TSVALCD", valCode, addIssue);
        CheckUnexpectedChars(row, nameof(TrialDesignRow.Ref), "TSVCDREF", reference, addIssue);
        CheckUnexpectedChars(row, nameof(TrialDesignRow.Version), "TSVCDVER", version, addIssue);

        // CT2002 / CT2003: TSPARMCD / TSPARM controlled terminology
        if (catalog != null && trimmedParmCode.Length > 0)
        {
            if (knownParameterCodes != null && !knownParameterCodes.Contains(trimmedParmCode))
            {
                addIssue(row, nameof(TrialDesignRow.ParmCode), "CT2002", DataGridValidationSeverity.Warning,
                    $"TSPARMCD '{trimmedParmCode}' is not in the standard CDISC Trial Summary Parameter Short Name extensible codelist.");
            }
            else if (trimmedParm.Length > 0 &&
                     catalog.ParameterName(trimmedParmCode) is { Length: > 0 } expectedParm &&
                     !string.Equals(trimmedParm, expectedParm, StringComparison.Ordinal))
            {
                addIssue(row, nameof(TrialDesignRow.Parm), "CT2003", DataGridValidationSeverity.Error,
                    $"TSPARM '{trimmedParm}' does not match standard CDISC term '{expectedParm}' for TSPARMCD '{trimmedParmCode}'.");
            }
        }

        // SD2017 / SD2018: TSVAL and TSVALNF mutual exclusion & completeness
        var hasVal = !string.IsNullOrWhiteSpace(val);
        var hasValNf = !string.IsNullOrWhiteSpace(valNf);
        if (!hasVal && !hasValNf)
        {
            if (row.IsUnfilledOptionalPreset)
            {
                addIssue(row, nameof(TrialDesignRow.Val), "SD2017", DataGridValidationSeverity.Warning,
                    "Missing values for both TSVAL and TSVALNF. Optional parameter will be omitted from export unless TSVAL or TSVALNF is populated.");
            }
            else
            {
                addIssue(row, nameof(TrialDesignRow.Val), "SD2017", DataGridValidationSeverity.Error,
                    "Missing values for both TSVAL and TSVALNF. Populate TSVAL or select a null flavor in TSVALNF.");
            }
        }
        else if (hasVal && hasValNf)
        {
            addIssue(row, nameof(TrialDesignRow.ValNF), "SD2018", DataGridValidationSeverity.Error,
                "Both TSVAL and TSVALNF are populated. TSVALNF must be null when TSVAL is populated.");
        }

        // SD2283: TSVALNF must be valid ISO 21090 Null Flavor
        if (hasValNf && !Iso21090NullFlavorCodes.Contains(trimmedValNf))
        {
            addIssue(row, nameof(TrialDesignRow.ValNF), "SD2283", DataGridValidationSeverity.Error,
                $"Value '{trimmedValNf}' for TSVALNF is not found in ISO 21090 Null Flavor codelist.");
        }

        // SD1297: TSVAL must not contain an ISO 21090 Null Flavor value or synonym
        if (hasVal && DisallowedTsvalNullFlavors.Contains(trimmedVal))
        {
            addIssue(row, nameof(TrialDesignRow.Val), "SD1297", DataGridValidationSeverity.Error,
                $"TSVAL '{trimmedVal}' is a value from the ISO 21090 Null Flavor codelist; use TSVALNF instead.");
        }

        // Parameter-specific value rules when TSVAL is populated
        if (hasVal && trimmedParmCode.Length > 0)
        {
            ValidateParameterValue(row, catalog, trimmedParmCode, trimmedVal, trimmedValCode, trimmedRef, addIssue);
        }

        // SD1268 / SD1260: Reference terminology & version pairing
        if (trimmedVer.Length > 0 && trimmedRef.Length == 0)
        {
            addIssue(row, nameof(TrialDesignRow.Ref), "SD1268", DataGridValidationSeverity.Error,
                "TSVCDREF is null when TSVCDVER is populated.");
        }

        if (trimmedRef.Length > 0 && trimmedVer.Length == 0 && !hasValNf && (hasVal || trimmedValCode.Length > 0) &&
            IsVersionedReferenceTerminology(trimmedRef))
        {
            addIssue(row, nameof(TrialDesignRow.Version), "SD1260", DataGridValidationSeverity.Warning,
                $"TSVCDVER is null when Reference Terminology '{trimmedRef}' is versioned.");
        }

        // SD2240, SD2241, SD2242, SD2243, SD2256, SD2266: Required TSVCDREF by TSPARMCD
        if (hasVal && !hasValNf && RequiredReferenceByParameter.TryGetValue(trimmedParmCode, out var requiredRef))
        {
            if (!MatchesRequiredReference(trimmedParmCode, trimmedRef, trimmedVer, requiredRef.ExpectedRef))
            {
                var detail = IgnoreCase.Equals(trimmedParmCode, "PCLAS")
                    ? "TSVCDREF must be 'MED-RT' (or 'NDF-RT' for versions 2018-02-05 or earlier) when TSPARMCD='PCLAS'."
                    : $"TSVCDREF must be '{requiredRef.ExpectedRef}' when TSPARMCD='{trimmedParmCode}'.";
                addIssue(row, nameof(TrialDesignRow.Ref), requiredRef.RuleId, DataGridValidationSeverity.Error, detail);
            }
        }
    }

    private static void ValidateParameterValue(
        TrialDesignRow row,
        TrialDesignCatalog? catalog,
        string parmCode,
        string val,
        string valCode,
        string reference,
        Action<TrialDesignRow, string, string, DataGridValidationSeverity, string> addIssue)
    {
        // SD1215 (AGEMAX), SD1217 (AGEMIN), SD1219 (LENGTH), plus other duration parameters
        if (DurationParameterRules.TryGetValue(parmCode, out var durationRule))
        {
            if (!IsValidP21Duration(val))
            {
                addIssue(row, nameof(TrialDesignRow.Val), durationRule, DataGridValidationSeverity.Error,
                    $"Invalid TSVAL value '{val}' for {parmCode}. Must be a valid ISO 8601 duration (e.g., P18Y, P12W).");
            }
            return;
        }

        if (row.ValueKind == TrialDesignValueKind.Duration)
        {
            if (!IsValidP21Duration(val))
            {
                addIssue(row, nameof(TrialDesignRow.Val), "SD1230", DataGridValidationSeverity.Error,
                    $"Invalid ISO 8601 duration '{val}' for {parmCode}.");
            }
            return;
        }

        // SD2245 (DCUTDTC), SD2247 + SD2247A (SSTDTC), SD2248 (SENDTC), plus other date parameters
        if (IgnoreCase.Equals(parmCode, "SSTDTC"))
        {
            if (!IsValidIso8601DateOrInterval(val))
            {
                addIssue(row, nameof(TrialDesignRow.Val), "SD2247", DataGridValidationSeverity.Error,
                    $"Invalid TSVAL value '{val}' for SSTDTC. Must be in ISO 8601 format (FDA Reject).");
            }
            else if (!HasCompleteFullDate(val))
            {
                addIssue(row, nameof(TrialDesignRow.Val), "SD2247A", DataGridValidationSeverity.Error,
                    $"Incomplete date '{val}' for SSTDTC. Study Start Date must include at least a full date YYYY-MM-DD (FDA Reject).");
            }
            return;
        }

        if (IgnoreCase.Equals(parmCode, "DCUTDTC"))
        {
            if (!IsValidIso8601DateOrInterval(val))
            {
                addIssue(row, nameof(TrialDesignRow.Val), "SD2245", DataGridValidationSeverity.Error,
                    $"Invalid TSVAL value '{val}' for DCUTDTC. Must be in ISO 8601 format.");
            }
            return;
        }

        if (IgnoreCase.Equals(parmCode, "SENDTC"))
        {
            if (!IsValidIso8601DateOrInterval(val))
            {
                addIssue(row, nameof(TrialDesignRow.Val), "SD2248", DataGridValidationSeverity.Error,
                    $"Invalid TSVAL value '{val}' for SENDTC. Must be in ISO 8601 format.");
            }
            return;
        }

        if (row.ValueKind == TrialDesignValueKind.Date)
        {
            if (!IsValidIso8601DateOrInterval(val))
            {
                addIssue(row, nameof(TrialDesignRow.Val), "SD1230", DataGridValidationSeverity.Error,
                    $"Invalid ISO 8601 date '{val}' for {parmCode}.");
            }
            return;
        }

        // SD1221 (PLANSUB), SD2246 (NARMS), SD2249 (ACTSUB)
        if (IntegerParameterRules.TryGetValue(parmCode, out var intRule))
        {
            if (!UnsignedIntegerRegex().IsMatch(val))
            {
                addIssue(row, nameof(TrialDesignRow.Val), intRule, DataGridValidationSeverity.Error,
                    $"Invalid TSVAL value '{val}' for {parmCode}. Must be a non-negative integer.");
            }
            return;
        }

        // SD1269: RANDQT must be numeric and 0 < value <= 1
        if (IgnoreCase.Equals(parmCode, "RANDQT"))
        {
            if (!double.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out var ratio) ||
                !double.IsFinite(ratio) || ratio <= 0 || ratio > 1)
            {
                addIssue(row, nameof(TrialDesignRow.Val), "SD1269", DataGridValidationSeverity.Error,
                    $"TSVAL '{val}' must be a number greater than 0 and less than or equal to 1 when TSPARMCD='RANDQT'.");
            }
            return;
        }

        // Generic integer / decimal value kinds (e.g., NCOHORT, NUMSEUST, DOSE)
        if (row.ValueKind == TrialDesignValueKind.Integer)
        {
            if (!BigInteger.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
            {
                addIssue(row, nameof(TrialDesignRow.Val), "SD1230", DataGridValidationSeverity.Error,
                    $"TSVAL '{val}' must be an integer for {parmCode}.");
            }
            return;
        }

        if (row.ValueKind == TrialDesignValueKind.Decimal)
        {
            if (!double.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || !double.IsFinite(number))
            {
                addIssue(row, nameof(TrialDesignRow.Val), "SD1230", DataGridValidationSeverity.Error,
                    $"TSVAL '{val}' must be numeric for {parmCode}.");
            }
            return;
        }

        // SD1223 (RANDOM), SD1295 (ADDON), SD1296 (ADAPT): Y / N
        if (YesNoParameterRules.TryGetValue(parmCode, out var ynRule))
        {
            if (!string.Equals(val, "Y", StringComparison.Ordinal) && !string.Equals(val, "N", StringComparison.Ordinal))
            {
                addIssue(row, nameof(TrialDesignRow.Val), ynRule, DataGridValidationSeverity.Error,
                    $"Invalid TSVAL value '{val}' for {parmCode}. Must be 'Y' or 'N'.");
            }
            return;
        }

        // SD1323: FCNTRY GENC 3-letter country code
        if (IgnoreCase.Equals(parmCode, "FCNTRY"))
        {
            if (!GencCountryCodes.Contains(val))
            {
                addIssue(row, nameof(TrialDesignRow.Val), "SD1323", DataGridValidationSeverity.Error,
                    $"Invalid TSVAL value '{val}' for FCNTRY. Must be a valid 3-letter GENC country code (e.g., USA, CHN).");
            }
            return;
        }

        // CT2004 / CT2005 / CT2006: CDISC Controlled Terminology validation
        if (!ExplicitValueRuleParameters.Contains(parmCode) &&
            !row.HasAsyncValueOptions &&
            (reference.Length == 0 || IsCdiscReference(reference)))
        {
            var options = row.ValueOptions;
            if (options.Count == 0 && catalog != null)
            {
                options = catalog.Options(new Dictionary<string, string>(IgnoreCase)
                {
                    ["TSPARMCD"] = parmCode,
                    ["TSGRPID"] = row.GroupId
                });
            }

            if (options.Count > 0)
            {
                var matchingTerms = options.Where(t => string.Equals(t.Value, val, StringComparison.Ordinal)).ToArray();
                if (matchingTerms.Length == 0)
                {
                    if (!row.IsValueExtensible)
                    {
                        addIssue(row, nameof(TrialDesignRow.Val), "CT2004", DataGridValidationSeverity.Error,
                            $"TSVAL '{val}' is not found in the non-extensible CDISC CT codelist for {parmCode}.");
                    }
                    else if (!IgnoreCase.Equals(val, "OTHER") && !IgnoreCase.Equals(val, "MULTIPLE"))
                    {
                        addIssue(row, nameof(TrialDesignRow.Val), "CT2005", DataGridValidationSeverity.Warning,
                            $"TSVAL '{val}' is not found in the extensible CDISC CT codelist for {parmCode}.");
                    }
                }
                else if (valCode.Length > 0 && matchingTerms.Any(t => t.Code.Length > 0) &&
                         !matchingTerms.Any(t => IgnoreCase.Equals(t.Code, valCode)))
                {
                    var expectedCodes = string.Join(", ", matchingTerms.Select(t => t.Code).Where(c => c.Length > 0).Distinct(IgnoreCase));
                    addIssue(row, nameof(TrialDesignRow.ValCode), "CT2006", DataGridValidationSeverity.Warning,
                        $"TSVALCD '{valCode}' does not match expected CDISC CT code ({expectedCodes}) for TSVAL '{val}'.");
                }
            }
        }
    }

    private static void ValidateCrossRowConsistency(
        IReadOnlyList<TrialDesignRow> activeRows,
        Action<TrialDesignRow, string, string, DataGridValidationSeverity, string> addIssue)
    {
        // SD1038: Non-unique TSSEQ within STUDYID + TSPARMCD
        var seqGroups = activeRows
            .Where(r => !string.IsNullOrWhiteSpace(r.ParmCode) && !string.IsNullOrWhiteSpace(r.Seq))
            .GroupBy(r => (
                Study: r.StudyId.TrimEnd(' '),
                Code: r.ParmCode.Trim().ToUpperInvariant(),
                SeqKey: NormalizeSequenceKey(r.Seq)));

        foreach (var group in seqGroups)
        {
            var items = group.ToArray();
            if (items.Length <= 1) continue;
            foreach (var row in items)
            {
                addIssue(row, nameof(TrialDesignRow.Seq), "SD1038", DataGridValidationSeverity.Error,
                    $"Non-unique TSSEQ '{row.Seq.Trim()}' within TSPARMCD '{row.ParmCode.Trim()}'.");
            }
        }

        // SD1069: Inconsistent TSPARM within TSPARMCD
        var parmByCode = activeRows
            .Where(r => !string.IsNullOrWhiteSpace(r.ParmCode) && !string.IsNullOrWhiteSpace(r.Parm))
            .GroupBy(r => r.ParmCode.Trim(), IgnoreCase);

        foreach (var group in parmByCode)
        {
            var distinctParms = group.Select(r => r.Parm.Trim()).Distinct(StringComparer.Ordinal).ToArray();
            if (distinctParms.Length <= 1) continue;
            foreach (var row in group)
            {
                addIssue(row, nameof(TrialDesignRow.Parm), "SD1069", DataGridValidationSeverity.Error,
                    $"Inconsistent TSPARM values for TSPARMCD '{group.Key}'. All records with the same TSPARMCD must share the same TSPARM.");
            }
        }

        // SD1070: Inconsistent TSPARMCD within TSPARM
        var codeByParm = activeRows
            .Where(r => !string.IsNullOrWhiteSpace(r.ParmCode) && !string.IsNullOrWhiteSpace(r.Parm))
            .GroupBy(r => r.Parm.Trim(), StringComparer.Ordinal);

        foreach (var group in codeByParm)
        {
            var distinctCodes = group.Select(r => r.ParmCode.Trim()).Distinct(IgnoreCase).ToArray();
            if (distinctCodes.Length <= 1) continue;
            foreach (var row in group)
            {
                addIssue(row, nameof(TrialDesignRow.ParmCode), "SD1070", DataGridValidationSeverity.Error,
                    $"Inconsistent TSPARMCD values for TSPARM '{group.Key}'. All records with the same TSPARM must share the same TSPARMCD.");
            }
        }

        // SD1278: Inconsistent TSVALCD within (TSPARMCD, TSVAL, TSVCDREF) when TSPARMCD != 'STOPRULE'
        var valCodeGroups = activeRows
            .Where(r => !string.IsNullOrWhiteSpace(r.ParmCode) &&
                        !IgnoreCase.Equals(r.ParmCode.Trim(), "STOPRULE") &&
                        !string.IsNullOrWhiteSpace(r.Val))
            .GroupBy(r => (
                Code: r.ParmCode.Trim().ToUpperInvariant(),
                Val: r.Val.Trim(),
                Ref: r.Ref.Trim().ToUpperInvariant()));

        foreach (var group in valCodeGroups)
        {
            var distinctCodes = group.Select(r => r.ValCode.Trim()).Distinct(IgnoreCase).ToArray();
            if (distinctCodes.Length <= 1) continue;
            foreach (var row in group)
            {
                addIssue(row, nameof(TrialDesignRow.ValCode), "SD1278", DataGridValidationSeverity.Warning,
                    $"Inconsistent TSVALCD within TSVAL '{group.Key.Val}' for TSPARMCD '{group.Key.Code}'.");
            }
        }

        // SD1214, SD1216, SD1218, SD1220, SD1222, SD1224, SD1225, SD1227: Single-record parameters per STUDYID
        var singleRecordGroups = activeRows
            .Where(r => !string.IsNullOrWhiteSpace(r.ParmCode) && SingleRecordParameterRules.ContainsKey(r.ParmCode.Trim()))
            .GroupBy(r => (Study: r.StudyId.TrimEnd(' '), Code: r.ParmCode.Trim().ToUpperInvariant()));

        foreach (var group in singleRecordGroups)
        {
            var items = group.ToArray();
            if (items.Length <= 1) continue;
            var ruleId = SingleRecordParameterRules[group.Key.Code];
            foreach (var row in items)
            {
                addIssue(row, nameof(TrialDesignRow.ParmCode), ruleId, DataGridValidationSeverity.Error,
                    $"Multiple {group.Key.Code} records. TS domain must contain only one record for '{group.Key.Code}'.");
            }
        }
    }

    private static void ValidateStudyLevelRules(
        IReadOnlyList<TrialDesignRow> allRows,
        IReadOnlyList<TrialDesignRow> activeRows,
        string defaultStudyId,
        Action<TrialDesignRow, string, string, DataGridValidationSeverity, string> addRowIssue,
        Action<string, DataGridValidationSeverity, string, string?, string?> addDatasetIssue)
    {
        var studyIds = activeRows
            .Select(r => r.StudyId.TrimEnd(' '))
            .Where(s => s.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        if (studyIds.Length == 0)
        {
            var fallback = defaultStudyId.TrimEnd(' ');
            if (fallback.Length > 0)
                studyIds = [fallback];
            else
                return;
        }

        foreach (var studyId in studyIds)
        {
            var studyAllRows = allRows.Where(r => r.StudyId.TrimEnd(' ') == studyId).ToArray();
            var studyActiveRows = activeRows.Where(r => r.StudyId.TrimEnd(' ') == studyId).ToArray();
            var activeByCode = studyActiveRows
                .Where(r => !string.IsNullOrWhiteSpace(r.ParmCode))
                .GroupBy(r => r.ParmCode.Trim(), IgnoreCase)
                .ToDictionary(g => g.Key, g => g.ToArray(), IgnoreCase);
            var allByCode = studyAllRows
                .Where(r => !string.IsNullOrWhiteSpace(r.ParmCode))
                .GroupBy(r => r.ParmCode.Trim(), IgnoreCase)
                .ToDictionary(g => g.Key, g => g.ToArray(), IgnoreCase);

            bool HasActiveValue(string code, string expectedValue) =>
                activeByCode.TryGetValue(code, out var matches) &&
                matches.Any(r => IgnoreCase.Equals(r.Val.Trim(), expectedValue));

            bool HasAnyNonEmptyVal(string code) =>
                activeByCode.TryGetValue(code, out var matches) &&
                matches.Any(r => !string.IsNullOrWhiteSpace(r.Val));

            void RequireConditionalValue(string targetCode, string ruleId, DataGridValidationSeverity severity, string message)
            {
                if (HasAnyNonEmptyVal(targetCode))
                    return;

                if (allByCode.TryGetValue(targetCode, out var existingRows) && existingRows.Length > 0)
                {
                    foreach (var targetRow in existingRows)
                        addRowIssue(targetRow, nameof(TrialDesignRow.Val), ruleId, severity, message);
                }
                else
                {
                    addDatasetIssue(ruleId, severity, message, studyId, targetCode);
                }
            }

            // SD1306: TDIGRP TSVAL must be null when HLTSUBJI == 'Y'
            if (HasActiveValue("HLTSUBJI", "Y") && activeByCode.TryGetValue("TDIGRP", out var tdigrpRows))
            {
                foreach (var tdigrp in tdigrpRows.Where(r => !string.IsNullOrWhiteSpace(r.Val)))
                {
                    addRowIssue(tdigrp, nameof(TrialDesignRow.Val), "SD1306", DataGridValidationSeverity.Error,
                        "TDIGRP TSVAL must be null when HLTSUBJI equals 'Y' (healthy subjects).");
                }
            }

            // SD1307 / SD2211: TDIGRP required with TSVAL when HLTSUBJI == 'N'
            if (HasActiveValue("HLTSUBJI", "N"))
            {
                var ruleId = activeByCode.ContainsKey("TDIGRP") ? "SD1307" : "SD2211";
                RequireConditionalValue("TDIGRP", ruleId, DataGridValidationSeverity.Error,
                    "TSVAL is required for TDIGRP (Diagnosis Group) when HLTSUBJI equals 'N'.");
            }

            // SD1308 / SD2216: CURTRT required with TSVAL when ADDON == 'Y'
            if (HasActiveValue("ADDON", "Y"))
            {
                var ruleId = activeByCode.ContainsKey("CURTRT") ? "SD1308" : "SD2216";
                RequireConditionalValue("CURTRT", ruleId, DataGridValidationSeverity.Error,
                    "TSVAL is required for CURTRT (Current Therapy or Treatment) when ADDON equals 'Y'.");
            }

            // Interventional study conditional rules: STYPE == 'INTERVENTIONAL'
            var isInterventional = HasActiveValue("STYPE", "INTERVENTIONAL");
            if (isInterventional)
            {
                // SD1309 / SD2219: TRT
                RequireConditionalValue("TRT", activeByCode.ContainsKey("TRT") ? "SD1309" : "SD2219",
                    DataGridValidationSeverity.Error,
                    "TSVAL is required for TRT (Investigational Therapy or Treatment) when STYPE equals 'INTERVENTIONAL'.");

                // SD1310 / SD2228: INTMODEL
                RequireConditionalValue("INTMODEL", activeByCode.ContainsKey("INTMODEL") ? "SD1310" : "SD2228",
                    DataGridValidationSeverity.Error,
                    "TSVAL is required for INTMODEL (Intervention Model) when STYPE equals 'INTERVENTIONAL'.");

                // SD1311 / SD2231: INTTYPE
                RequireConditionalValue("INTTYPE", activeByCode.ContainsKey("INTTYPE") ? "SD1311" : "SD2231",
                    DataGridValidationSeverity.Error,
                    "TSVAL is required for INTTYPE (Intervention Type) when STYPE equals 'INTERVENTIONAL'.");

                // SD2212: TINDTP
                if (!activeByCode.ContainsKey("TINDTP"))
                {
                    if (allByCode.TryGetValue("TINDTP", out var tindtpRows) && tindtpRows.Length > 0)
                    {
                        foreach (var targetRow in tindtpRows)
                            addRowIssue(targetRow, nameof(TrialDesignRow.Val), "SD2212", DataGridValidationSeverity.Error,
                                "TINDTP (Trial Indication Type) is required when STYPE equals 'INTERVENTIONAL'.");
                    }
                    else
                    {
                        addDatasetIssue("SD2212", DataGridValidationSeverity.Error,
                            "Missing TINDTP Trial Summary Parameter when STYPE equals 'INTERVENTIONAL'.", studyId, "TINDTP");
                    }
                }
            }

            // SD2223 / SD1312: PCLAS
            var isDrugOrBiologic = HasActiveValue("INTTYPE", "DRUG") || HasActiveValue("INTTYPE", "BIOLOGIC");
            if (isDrugOrBiologic)
            {
                RequireConditionalValue("PCLAS", activeByCode.ContainsKey("PCLAS") ? "SD1312" : "SD2223",
                    DataGridValidationSeverity.Error,
                    "TSVAL is required for PCLAS (Pharmacologic Class) when INTTYPE is 'DRUG' or 'BIOLOGIC'.");
            }
            else if (isInterventional)
            {
                RequireConditionalValue("PCLAS", "SD1312",
                    DataGridValidationSeverity.Warning,
                    "TSVAL is missing for PCLAS (Pharmacologic Class) when STYPE equals 'INTERVENTIONAL'.");
            }

            // FDA Required Parameters (SD2201-SD2210, SD2213-SD2215, SD2217-SD2218, SD2222, SD2224-SD2227, SD2229-SD2230, SD2232-SD2235)
            foreach (var (code, ruleId, isReject) in FdaRequiredParameters)
            {
                if (activeByCode.ContainsKey(code))
                    continue;

                if (IgnoreCase.Equals(code, "RANDOM"))
                {
                    // RANDOM is an optional preset in VL.TS.TSVAL; surface SD2206 as a Warning.
                    if (allByCode.TryGetValue(code, out var randomRows) && randomRows.Length > 0)
                    {
                        foreach (var randomRow in randomRows)
                            addRowIssue(randomRow, nameof(TrialDesignRow.Val), ruleId, DataGridValidationSeverity.Warning,
                                "Missing RANDOM (Trial is Randomized) Trial Summary Parameter value.");
                    }
                    else
                    {
                        addDatasetIssue(ruleId, DataGridValidationSeverity.Warning,
                            "Missing RANDOM Trial Summary Parameter.", studyId, code);
                    }
                    continue;
                }

                var suffix = isReject ? " (FDA Reject)" : string.Empty;
                addDatasetIssue(ruleId, DataGridValidationSeverity.Error,
                    $"Missing {code} Trial Summary Parameter{suffix}.", studyId, code);
            }

            // FDA Desired Parameters (SD2221, SD2273-SD2282, SD2287)
            foreach (var (code, ruleId) in FdaDesiredParameters)
            {
                if (activeByCode.ContainsKey(code))
                    continue;

                addDatasetIssue(ruleId, DataGridValidationSeverity.Warning,
                    $"Missing {code} Trial Summary Parameter (FDA Desired).", studyId, code);
            }
        }
    }

    private static void CheckUnexpectedChars(
        TrialDesignRow row,
        string propertyName,
        string variableName,
        string value,
        Action<TrialDesignRow, string, string, DataGridValidationSeverity, string> addIssue)
    {
        if (value.Length == 0)
            return;

        if (value[0] is ' ' or '\t')
        {
            addIssue(row, propertyName, "SD1021", DataGridValidationSeverity.Warning,
                $"Unexpected leading whitespace in {variableName}.");
            return;
        }

        if (value.IndexOfAny(['\r', '\n']) >= 0)
        {
            addIssue(row, propertyName, "SD1021", DataGridValidationSeverity.Warning,
                $"Unexpected carriage return or line feed in {variableName}.");
            return;
        }

        var allDots = true;
        for (var i = 0; i < value.Length; i++)
        {
            if (value[i] != '.')
            {
                allDots = false;
                break;
            }
        }
        if (allDots)
        {
            addIssue(row, propertyName, "SD1021", DataGridValidationSeverity.Warning,
                $"Unexpected character value '{value}' in {variableName}.");
        }
    }

    private static string NormalizeSequenceKey(string seq)
    {
        var trimmed = seq.Trim();
        if (decimal.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var numeric))
            return numeric.ToString("G29", CultureInfo.InvariantCulture);
        return trimmed.ToUpperInvariant();
    }

    internal static bool IsValidP21Duration(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return false;
        var trimmed = text.Trim();
        if (trimmed.Equals("P", StringComparison.Ordinal) ||
            trimmed.Equals("PT", StringComparison.Ordinal) ||
            trimmed.EndsWith("P", StringComparison.Ordinal) ||
            trimmed.EndsWith("PT", StringComparison.Ordinal))
        {
            return false;
        }
        return Iso8601Duration.IsValid(trimmed) && !trimmed.StartsWith('-') || P21DurationRegex().IsMatch(trimmed);
    }

    internal static bool IsValidIso8601DateOrInterval(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return false;
        var trimmed = text.Trim();
        var slashIndex = trimmed.IndexOf('/');
        if (slashIndex < 0)
            return Iso8601Date.IsValid(trimmed);

        if (trimmed.IndexOf('/', slashIndex + 1) >= 0)
            return false;

        var left = trimmed[..slashIndex];
        var right = trimmed[(slashIndex + 1)..];
        return Iso8601Date.IsValid(left) && Iso8601Date.IsValid(right);
    }

    internal static bool HasCompleteFullDate(string text)
    {
        var match = FullStartDatePrefixRegex().Match(text.Trim());
        if (!match.Success)
            return false;

        var year = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
        var month = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
        var day = int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture);
        return day >= 1 && day <= DateTime.DaysInMonth(year, month);
    }

    private static bool IsCdiscReference(string reference) =>
        IgnoreCase.Equals(reference, "CDISC") ||
        IgnoreCase.Equals(reference, "CDISC CT") ||
        reference.StartsWith("CDISC SDTM", StringComparison.OrdinalIgnoreCase) ||
        IgnoreCase.Equals(reference, "SDTM") ||
        IgnoreCase.Equals(reference, "SDTM CT");

    private static bool IsVersionedReferenceTerminology(string reference) =>
        IsCdiscReference(reference) ||
        IgnoreCase.Equals(reference, "SNOMED") ||
        IgnoreCase.Equals(reference, "SNOMED CT") ||
        IgnoreCase.Equals(reference, "UNII") ||
        IgnoreCase.Equals(reference, "FDA UNII") ||
        IgnoreCase.Equals(reference, "NDF-RT") ||
        IgnoreCase.Equals(reference, "MED-RT") ||
        IgnoreCase.Equals(reference, "NDF-RT/MED-RT");

    private static bool MatchesRequiredReference(string parmCode, string actualRef, string version, string expectedRef)
    {
        if (IgnoreCase.Equals(actualRef, expectedRef))
            return true;

        if (IgnoreCase.Equals(parmCode, "PCLAS") && IgnoreCase.Equals(actualRef, "NDF-RT"))
        {
            if (version.Length == 0)
                return true;
            if (IsoDateVersionRegex().IsMatch(version) &&
                string.CompareOrdinal(version, "2018-02-05") <= 0)
            {
                return true;
            }
        }

        return false;
    }
}
