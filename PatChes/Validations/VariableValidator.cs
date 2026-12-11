using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using PatChes.Extensions;
using PatChes.Models;
using PatChes.Models.Dto;
using PatChes.Models.Enums;
using PatChes.Models.Settings;
using FluentValidation;
using FluentValidation.Results;

namespace PatChes.Validations;

public class VariableValidator : AbstractValidator<VariableDto>
{
    public const string TemplateVariableDefinitionsContextKey = "TemplateVariableDefinitions";

    private static readonly HashSet<string> AllowedTemplateVariableCores = new(StringComparer.OrdinalIgnoreCase)
    {
        "Required",
        "Expected",
        "Permissible",
        "Model Permissible"
    };

    public VariableValidator()
    {
        RuleFor(x => x.DatasetName)
            .NotEmpty()
            .WithSeverity(Severity.Error)
            .WithMessage("Variable dataset cannot be empty");

        RuleFor(x => x.VariableName)
            .NotEmpty()
            .WithSeverity(Severity.Error)
            .WithMessage("Variable name cannot be empty")
            .DependentRules(() =>
            {
                RuleFor(x => x.VariableName).Custom((_, context) =>
                {
                    if (!TryGetTemplateDefinition(context, context.InstanceToValidate, out var definition, out var datasetName, out var variableName))
                    {
                        if (HasTemplateVariableDefinitions(context) &&
                            !string.IsNullOrWhiteSpace(datasetName) &&
                            !string.IsNullOrWhiteSpace(variableName))
                        {
                            context.AddFailure(
                                new ValidationFailure(
                                    nameof(VariableDto.VariableName),
                                    $"Variable '{datasetName}.{variableName}' is not defined in standard variables.")
                                {
                                    Severity = Severity.Error
                                });
                        }

                        return;
                    }

                    var unsupportedCore = definition.Cores.FirstOrDefault(core => !AllowedTemplateVariableCores.Contains(core));
                    if (unsupportedCore != null)
                    {
                        context.AddFailure(
                            new ValidationFailure(
                                nameof(VariableDto.VariableName),
                                $"Variable '{datasetName}.{variableName}' is a '{DisplayCore(unsupportedCore)}' core variable and cannot be used here.")
                            {
                                Severity = Severity.Error
                            });
                        return;
                    }

                    if (definition.Cores.Any(core =>
                            string.Equals(core, "Model Permissible", StringComparison.OrdinalIgnoreCase)))
                    {
                        context.AddFailure(
                            new ValidationFailure(
                                nameof(VariableDto.VariableName),
                                $"Variable '{datasetName}.{variableName}' is a Model Permissible variable.")
                            {
                                Severity = Severity.Warning
                            });
                    }
                });
            });

        RuleFor(x => x.VariableName)
            .Empty()
            .When(x => x.IsDuplicate)
            .WithSeverity(Severity.Error)
            .WithMessage("Variable name is duplicate");

        RuleFor(x => x.Label)
            .NotEmpty()
            .WithSeverity(Severity.Error)
            .WithMessage("Variable label cannot be empty")
            .DependentRules(() =>
            {
                RuleFor(x => x.Label).Custom((label, context) =>
                {
                    if (!context.ShouldValidateStandardLabels())
                        return;

                    if (!TryGetTemplateDefinition(context, context.InstanceToValidate, out var definition, out var datasetName, out var variableName))
                        return;

                    var variableLabel = string.IsNullOrWhiteSpace(label) ? string.Empty : label.Trim();
                    var templateLabel = string.IsNullOrWhiteSpace(definition.Label) ? string.Empty : definition.Label.Trim();
                    if (!string.Equals(variableLabel, templateLabel, StringComparison.Ordinal))
                    {
                        context.AddFailure(
                            new ValidationFailure(
                                nameof(VariableDto.Label),
                                $"Variable '{datasetName}.{variableName}' label does not match standard variable label '{(templateLabel.Length == 0 ? "(empty)" : templateLabel)}'.")
                            {
                                Severity = Severity.Error
                            });
                    }
                });
            });

        RuleFor(x => x.DataType)
            .NotEmpty()
            .WithSeverity(Severity.Error)
            .WithMessage("Variable type cannot be empty");

        RuleFor(x => x.MethodUniqueId)
            .NotEmpty()
            .When(x => !string.IsNullOrWhiteSpace(x.Origin) && x.Origin.Equals("Derived", System.StringComparison.OrdinalIgnoreCase))
            .WithSeverity(Severity.Error)
            .WithMessage("The Method is required when Origin is Derived");

        RuleFor(x => x.Predecessor)
            .NotEmpty()
            .When(x => !string.IsNullOrWhiteSpace(x.Origin) && x.Origin.Equals("Predecessor", System.StringComparison.OrdinalIgnoreCase))
            .WithSeverity(Severity.Error)
            .WithMessage("The Predecessor is required when Origin is Predecessor");

        RuleFor(x => x.Pages)
            .NotEmpty()
            .When(x => string.Equals(x.Origin?.Trim(), "Collected", System.StringComparison.OrdinalIgnoreCase) &&
                       (string.Equals(x.Source?.Trim(), "Investigator", System.StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(x.Source?.Trim(), "Subject", System.StringComparison.OrdinalIgnoreCase)))
            .WithSeverity(Severity.Error)
            .WithMessage("Pages is required when Origin Type is 'Collected' and Source is 'Investigator' or 'Subject'.");

        RuleFor(x => x.Origin)
            .Equal("Protocol")
            .When(x =>
                x.CdiscDataType == CdiscDataType.Sdtm &&
                !string.IsNullOrWhiteSpace(x.VariableName) &&
                x.VariableName.Equals("STUDYID", System.StringComparison.OrdinalIgnoreCase))
            .WithSeverity(Severity.Warning)
            .WithMessage("Origin for STUDYID variable is not set to Protocol");

        RuleFor(x => x.MethodUniqueId)
            .Empty()
            .When(x => x.Method?.UniqueId != x.MethodUniqueId)
            .WithSeverity(Severity.Error)
            .WithMessage("Method is not be defined or has error");

        RuleFor(x => x.CommentUniqueId)
            .NotEmpty()
            .When(x => string.Equals(x.HasNoData?.Trim(), "Yes", StringComparison.OrdinalIgnoreCase))
            .WithSeverity(Severity.Error)
            .WithMessage("Comment is required when HasNoData is Yes");

        RuleFor(x => x.CommentUniqueId)
            .Empty()
            .When(x => !string.IsNullOrWhiteSpace(x.CommentUniqueId) && x.Comment?.UniqueId != x.CommentUniqueId)
            .WithSeverity(Severity.Error)
            .WithMessage("Comment is not be defined or has error");

        RuleFor(x => x.CodeListUniqueId)
            .Empty()
            .When(x => x.CodeList?.UniqueId != x.CodeListUniqueId &&  x.Dictionary?.UniqueId != x.CodeListUniqueId)
            .WithSeverity(Severity.Error)
            .WithMessage("Variable code list or dictionary is not be defined or has error");

        RuleFor(x => x.CodeListUniqueId)
            .Must((x,codeListUniqueId) =>
                !string.IsNullOrWhiteSpace(x.Dictionary?.DictionaryName) &&
                x.Dictionary.DictionaryName.Trim().Equals("MedDRA", System.StringComparison.OrdinalIgnoreCase))
            .When(x =>
            {
                var variableName = x.VariableName?.Trim();
                if (string.IsNullOrWhiteSpace(variableName))
                {
                    return false;
                }

                return Regex.IsMatch(variableName, @"^(AE|MH)(LLT|LLTCD|DECOD|PTCD|HLT|HLTCD|HLGT|HLGTCD|BODSYS|BDSYCD|SOC|SOCCD)$", RegexOptions.IgnoreCase);
            })
            .WithSeverity(Severity.Error)
            .WithMessage("Variables starting with AE or MH and ending with LLT, LLTCD, DECOD, PTCD, HLT, HLTCD, HLGT, HLGTCD, BODSYS, BDSYCD, SOC, or SOCCD must reference MedDRA dictionary");
        
        RuleFor(x => x.Length)
            .Empty()
            .When(x =>
            {
                List<string> types = ["integer", "float", "text"];
                return !string.IsNullOrWhiteSpace(x.DataType) &&
                       !types.Contains(x.DataType.Trim().ToLower());
            })
            .WithSeverity(Severity.Error)
            .WithMessage("The Length attribute must be empty when DataType is not integer, float, or text.");

        RuleFor(x => x.Length)
            .NotEmpty()
            .When(x =>
            {
                List<string> types = ["integer", "float", "text"];
                return !string.IsNullOrWhiteSpace(x.DataType) &&
                       types.Contains(x.DataType.Trim().ToLower());
            })
            .WithSeverity(Severity.Warning)
            .WithMessage("The Length attribute is required when DataType is integer, float, or text.");

        RuleFor(x => x.SignificantDigits)
            .Empty()
            .When(x => !string.IsNullOrWhiteSpace(x.DataType) && x.DataType.Trim().ToLower() != "float")
            .WithSeverity(Severity.Error)
            .WithMessage("The Significant Digits attribute must be empty when DataType is not float.");

        RuleFor(x => x.SignificantDigits)
            .NotEmpty()
            .When(x => !string.IsNullOrWhiteSpace(x.DataType) && x.DataType.Trim().ToLower() == "float")
            .WithSeverity(Severity.Warning)
            .WithMessage("Missing Significant Digits value");

        RuleFor(x => x.Pages)
            .Must(pages =>
            {
                if (string.IsNullOrWhiteSpace(pages))
                {
                    return true;
                }

                var pageNumbers = pages.Split(' ', System.StringSplitOptions.RemoveEmptyEntries);
                if (pageNumbers.Length == 0)
                {
                    return false;
                }

                var previous = int.MinValue;
                var seen = new HashSet<int>();

                foreach (var page in pageNumbers)
                {
                    if (!int.TryParse(page, out var number))
                    {
                        return false;
                    }

                    if (!seen.Add(number) || number <= previous)
                    {
                        return false;
                    }

                    previous = number;
                }

                return true;
            })
            .WithSeverity(Severity.Error)
            .WithMessage("Pages must be a space-separated collection of unique ascending numbers");

        RuleFor(x => x.Format)
            .Must(format => string.IsNullOrWhiteSpace(format) ||
                            !Regex.IsMatch(format.Trim(), @"^(\$\d+|best)", RegexOptions.IgnoreCase))
            .WithSeverity(Severity.Warning)
            .WithMessage("This format is generally redundant.");

        RuleFor(x => x.Length)
            .InclusiveBetween(1, 200)
            .When(x => x.Length.HasValue)
            .WithSeverity(Severity.Error)
            .WithMessage("Length must be between 1 and 200");
        
    }

    private static bool TryGetTemplateDefinition(
        ValidationContext<VariableDto> context,
        VariableDto variableDto,
        out TemplateVariableDefinition definition,
        out string datasetName,
        out string variableName)
    {
        definition = null!;
        datasetName = variableDto.DatasetName?.Trim() ?? string.Empty;
        variableName = variableDto.VariableName?.Trim() ?? string.Empty;
        if (!HasTemplateVariableDefinitions(context) ||
            string.IsNullOrWhiteSpace(datasetName) ||
            string.IsNullOrWhiteSpace(variableName) ||
            context.RootContextData[TemplateVariableDefinitionsContextKey] is not
                IReadOnlyDictionary<TemplateVariableKey, TemplateVariableDefinition> definitions)
        {
            return false;
        }

        var key = new TemplateVariableKey(ResolveStandardDatasetName(datasetName), variableName.ToUpperInvariant());
        return definitions.TryGetValue(key, out definition);
    }

    private static bool HasTemplateVariableDefinitions(ValidationContext<VariableDto> context) =>
        context.RootContextData.TryGetValue(TemplateVariableDefinitionsContextKey, out var value) &&
        value is IReadOnlyDictionary<TemplateVariableKey, TemplateVariableDefinition>;

    private static string ResolveStandardDatasetName(string datasetName) =>
        datasetName.StartsWith("SUPP", StringComparison.OrdinalIgnoreCase)
            ? "SUPPQUAL"
            : datasetName.ToUpperInvariant();

    private static string DisplayCore(string core) => string.IsNullOrWhiteSpace(core) ? "(empty)" : core;
}
