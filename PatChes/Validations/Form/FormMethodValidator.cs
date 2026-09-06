using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AtomUI.Controls;
using PatChes.Models.Dto;
using PatChes.Services.Interface;
using FluentValidation;
using FluentValidation.Internal;

namespace PatChes.Validations.Form;

public class FormMethodValidator(IMethodService methodService) : AbstractFormValidator
{
    public MethodDto? MethodDto { get; set; }
    
    public IValidator<MethodDto>? Validator { get; set; }

    public bool IsInEditMode { get; set; }

    protected override async Task<bool> ValidateCoreAsync(string fieldName, object? value, CancellationToken cancellationToken)
    {
        if (MethodDto == null || Validator == null)
            return true;

        if (fieldName.Equals("UniqueId") && !IsInEditMode)
        {
            var exists = await methodService.MethodExistsAsync(MethodDto.UniqueId ?? string.Empty);
            if (exists)
            {
                Message = "Method Id already exists";
                return false;
            }
        }

        var validationResult = await Validator.ValidateAsync(MethodDto, options =>
        {
            if (!string.IsNullOrWhiteSpace(fieldName))
            {
                var selector = new IntersectingCompositeValidatorSelector([
                    new MemberNameValidatorSelector([fieldName]),
                    new RulesetValidatorSelector([RulesetValidatorSelector.DefaultRuleSetName])
                ]);
                options.UseCustomSelector(selector);
            }
        }, cancellationToken);

        if (validationResult.IsValid)
            return true;

        var validationFailure = validationResult.Errors.FirstOrDefault();
        if (validationFailure != null)
        {
            Message = validationFailure.ErrorMessage;
            WarningOnly = validationFailure.Severity == Severity.Warning;
        }

        return false;
    }
}

public sealed class IntersectingCompositeValidatorSelector(IEnumerable<IValidatorSelector> selectors)
    : IValidatorSelector
{
    public bool CanExecute(IValidationRule rule, string propertyPath, IValidationContext context)
        => selectors.All(s => s.CanExecute(rule, propertyPath, context));
}