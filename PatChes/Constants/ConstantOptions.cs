using System.Collections.Generic;
using AtomUI.Controls.Utils;
using AtomUI.Desktop.Controls;

namespace PatChes.Constants;

public sealed record CodeDescriptionOption(string Code, string Description);

public static class ConstantOptions
{
    public static readonly IReadOnlyList<string> DataTypes =
    [
        "text",
        "integer",
        "float",
        "datetime",
        "date",
        "time",
        "partialDate",
        "partialTime",
        "partialDateTime",
        "incompleteDatetime",
        "durationDatetime",
        "intervalDatetime"
    ];

    public static readonly IReadOnlyList<string> YesNoOptions = ["Yes", "No"];

    public static readonly IReadOnlyList<string> MethodTypes = ["Computation", "Imputation"];

    public static readonly IReadOnlyList<string> Classes =
    [
        "",
        "EVENTS", 
        "FINDINGS", 
        "FINDINGS ABOUT", 
        "INTERVENTIONS",
        "RELATIONSHIP",
        "SPECIAL PURPOSE",
        "STUDY REFERENCE",
        "TRIAL DESIGN"
    ];
    
    public static readonly IReadOnlyList<string> SdtmStandards =
    [
        "",
        "SDTM-IG 3.2", 
        "SDTM-IG 3.3", 
        "SDTM-IG 3.4"
    ];

    public static readonly IReadOnlyList<string> Sources =
        ["", "Investigator", "Sponsor", "Subject", "Vendor"];

    public static readonly IReadOnlyList<string> SdtmOrigins =
    [
        "", "Collected", "Derived", "Assigned", "Protocol", "Predecessor"
    ];

    public static readonly IReadOnlyList<string> AdamOrigins =
    [
        "", "Derived", "Assigned", "Predecessor"
    ];

    public static readonly IReadOnlyList<CodeDescriptionOption> TrialValueNullFlavors =
    [
        new("", ""),
        new("NI", "No Information"),
        new("INV", "Invalid"),
        new("OTH", "Other"),
        new("PINF", "Positive Infinity"),
        new("NINF", "Negative Infinity"),
        new("UNC", "Un-encoded"),
        new("DER", "Derived"),
        new("UNK", "Unknown"),
        new("ASKU", "Asked but Unknown"),
        new("NAV", "Temporarily Unavailable"),
        new("NASK", "Not Asked"),
        new("QS", "Sufficient Quantity"),
        new("TRC", "Trace"),
        new("MSK", "Masked"),
        new("NA", "Not Applicable")
    ];

}
