using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using PatChes.Controls.DataGrid;
using PatChes.Models.Dto;
using PatChes.Models.Settings;
using FluentValidation;

namespace PatChes.Extensions;

public static class ValidationExtensions
{
    public static Task ValidateDtoAsync<TDto>(this IValidator<TDto> validator, TDto dto, params string[]? propertyNames)
        where TDto : BaseDto
    {
        return ValidateDtoAsync(validator, dto, null, propertyNames);
    }

    public static Task ValidateDtoAsync<TDto>(
        this IValidator<TDto> validator,
        TDto dto,
        IReadOnlyDictionary<TemplateVariableKey, TemplateVariableDefinition>? templateVariableDefinitions,
        params string[]? propertyNames)
        where TDto : BaseDto => validator.ValidateMetadataDtoAsync(dto, true, templateVariableDefinitions, propertyNames);

    internal static Task ValidateMetadataDtoAsync<TDto>(this IValidator<TDto> validator, TDto dto,
        bool validateStandardLabels, IReadOnlyDictionary<TemplateVariableKey, TemplateVariableDefinition>? templateVariableDefinitions,
        params string[]? propertyNames)
        where TDto : BaseDto => validator.ValidateDtoWithContextAsync(dto, context =>
        {
            context.SetStandardLabelValidation(validateStandardLabels);
            if (templateVariableDefinitions != null)
                context.RootContextData[Validations.VariableValidator.TemplateVariableDefinitionsContextKey] =
                    templateVariableDefinitions;
        }, propertyNames);

    private const string StandardLabelValidationContextKey = "ValidateStandardLabels";

    internal static void SetStandardLabelValidation(this IValidationContext context, bool enabled) =>
        context.RootContextData[StandardLabelValidationContextKey] = enabled;

    internal static bool ShouldValidateStandardLabels(this IValidationContext context) =>
        !context.RootContextData.TryGetValue(StandardLabelValidationContextKey, out var enabled) || enabled is not false;

    internal static async Task ValidateDtoWithContextAsync<TDto>(this IValidator<TDto> validator, TDto dto,
        Action<ValidationContext<TDto>> configure, string[]? propertyNames = null, CancellationToken cancellationToken = default)
        where TDto : BaseDto
    {
        var selectedProperties = propertyNames?
            .Where(propertyName => !string.IsNullOrWhiteSpace(propertyName))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var validateAllProperties = selectedProperties is null || selectedProperties.Length == 0;

        var context = ValidationContext<TDto>.CreateWithOptions(dto, options =>
        {
            options.IncludeRulesNotInRuleSet();
            options.IncludeRuleSets("Exclude");
        });
        configure(context);
        var result = await validator.ValidateAsync(context, cancellationToken);

        var groupedFailures = result.Errors
            .Where(failure => validateAllProperties || selectedProperties!.Contains(failure.PropertyName, StringComparer.Ordinal))
            .GroupBy(failure => failure.PropertyName, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => group
                    .Select(failure => new DataGridValidationResult(
                        failure.ErrorMessage,
                        failure.Severity == Severity.Error
                            ? DataGridValidationSeverity.Error
                            : DataGridValidationSeverity.Warning))
                    .DistinctBy(item => (item.Message, item.Severity))
                    .ToList(),
                StringComparer.Ordinal);

        if (validateAllProperties)
        {
            dto.SetErrorDictionary(groupedFailures);
            return;
        }

        foreach (var propertyName in selectedProperties!)
        {
            dto.SetErrors(
                propertyName,
                groupedFailures.TryGetValue(propertyName, out var results) ? results : null);
        }
    }
}
