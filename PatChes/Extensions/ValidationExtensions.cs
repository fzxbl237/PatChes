using System;
using System.Collections.Generic;
using System.Linq;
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

    public static async Task ValidateDtoAsync<TDto>(
        this IValidator<TDto> validator,
        TDto dto,
        IReadOnlyDictionary<TemplateVariableKey, TemplateVariableDefinition>? templateVariableDefinitions,
        params string[]? propertyNames)
        where TDto : BaseDto
    {
        var selectedProperties = propertyNames?
            .Where(propertyName => !string.IsNullOrWhiteSpace(propertyName))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var validateAllProperties = selectedProperties is null || selectedProperties.Length == 0;

        if (validateAllProperties)
        {
            dto.ClearErrors();
        }
        else
        {
            foreach (var propertyName in selectedProperties!)
            {
                dto.RemoveError(propertyName);
            }
        }

        var context = ValidationContext<TDto>.CreateWithOptions(dto, options =>
        {
            options.IncludeRulesNotInRuleSet();
            options.IncludeRuleSets("Exclude");
        });
        if (templateVariableDefinitions != null)
        {
            context.RootContextData[Validations.VariableValidator.TemplateVariableDefinitionsContextKey] =
                templateVariableDefinitions;
        }

        var result = await validator.ValidateAsync(context);

        foreach (var failure in result.Errors.Where(failure =>
                     validateAllProperties || selectedProperties!.Contains(failure.PropertyName, StringComparer.Ordinal)))
        {
            dto.SetError(
                failure.PropertyName,
                new DataGridValidationResult(
                    failure.ErrorMessage,
                    failure.Severity == Severity.Error
                        ? DataGridValidationSeverity.Error
                        : DataGridValidationSeverity.Warning));
        }
    }
}
