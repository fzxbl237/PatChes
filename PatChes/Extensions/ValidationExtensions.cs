using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using PatChes.Controls.DataGrid;
using PatChes.Models.Dto;
using PatChes.Models.Settings;
using FluentValidation;
using FluentValidation.Internal;

namespace PatChes.Extensions;

public static class ValidationExtensions
{
    public static Task ValidateDtoAsync<TDto>(this IValidator<TDto> validator, TDto dto, params string[]? propertyNames)
        where TDto : BaseDto
    {
        return ValidateDtoAsync(validator, dto, null, propertyNames);
    }

    internal static Task ValidateDtoAsync<TDto>(
        this IValidator<TDto> validator,
        TDto dto,
        CancellationToken cancellationToken,
        params string[]? propertyNames)
        where TDto : BaseDto =>
        validator.ValidateMetadataDtoAsync(dto, true, null, cancellationToken, propertyNames);

    public static Task ValidateDtoAsync<TDto>(
        this IValidator<TDto> validator,
        TDto dto,
        IReadOnlyDictionary<TemplateVariableKey, TemplateVariableDefinition>? templateVariableDefinitions,
        params string[]? propertyNames)
        where TDto : BaseDto => validator.ValidateMetadataDtoAsync(dto, true, templateVariableDefinitions, CancellationToken.None, propertyNames);

    internal static Task ValidateMetadataDtoAsync<TDto>(this IValidator<TDto> validator, TDto dto,
        bool validateStandardLabels, IReadOnlyDictionary<TemplateVariableKey, TemplateVariableDefinition>? templateVariableDefinitions,
        params string[]? propertyNames)
        where TDto : BaseDto => validator.ValidateMetadataDtoAsync(dto, validateStandardLabels, templateVariableDefinitions, CancellationToken.None, propertyNames);

    internal static Task ValidateMetadataDtoAsync<TDto>(this IValidator<TDto> validator, TDto dto,
        bool validateStandardLabels, IReadOnlyDictionary<TemplateVariableKey, TemplateVariableDefinition>? templateVariableDefinitions,
        CancellationToken cancellationToken,
        params string[]? propertyNames)
        where TDto : BaseDto => validator.ValidateDtoWithContextAsync(dto, context =>
        {
            context.SetStandardLabelValidation(validateStandardLabels);
            if (templateVariableDefinitions != null)
                context.RootContextData[Validations.VariableValidator.TemplateVariableDefinitionsContextKey] =
                    templateVariableDefinitions;
        }, propertyNames, cancellationToken);

    private const string StandardLabelValidationContextKey = "ValidateStandardLabels";

    internal static void SetStandardLabelValidation(this IValidationContext context, bool enabled) =>
        context.RootContextData[StandardLabelValidationContextKey] = enabled;

    internal static bool ShouldValidateStandardLabels(this IValidationContext context) =>
        !context.RootContextData.TryGetValue(StandardLabelValidationContextKey, out var enabled) || enabled is not false;

    private static readonly IValidatorSelector DefaultAndExcludeRuleSets =
        new RulesetValidatorSelector(["default", "Exclude"]);

    internal static async Task ValidateDtoWithContextAsync<TDto>(this IValidator<TDto> validator, TDto dto,
        Action<ValidationContext<TDto>> configure, string[]? propertyNames = null, CancellationToken cancellationToken = default)
        where TDto : BaseDto
    {
        var selectedProperties = propertyNames?
            .Where(propertyName => !string.IsNullOrWhiteSpace(propertyName))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var validateAllProperties = selectedProperties is null || selectedProperties.Length == 0;

        // FluentValidation's built-in CompositeValidatorSelector uses OR semantics when combining rulesets
        // and properties; intersect them so targeted revalidation skips unrelated rules and DB queries.
        var selector = validateAllProperties
            ? DefaultAndExcludeRuleSets
            : new IntersectionValidatorSelector(
                DefaultAndExcludeRuleSets,
                new MemberNameValidatorSelector(selectedProperties!));

        var context = ValidationContext<TDto>.CreateWithOptions(dto, options =>
        {
            options.UseCustomSelector(selector);
        });
        configure(context);
        var result = await validator.ValidateAsync(context, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();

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

    private sealed class IntersectionValidatorSelector(IValidatorSelector first, IValidatorSelector second) : IValidatorSelector
    {
        public bool CanExecute(IValidationRule rule, string propertyPath, IValidationContext context) =>
            first.CanExecute(rule, propertyPath, context) && second.CanExecute(rule, propertyPath, context);
    }
}
