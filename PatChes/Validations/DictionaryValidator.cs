using PatChes.Models.Dto;
using FluentValidation;
using FluentValidation.Results;

namespace PatChes.Validations;

public class DictionaryValidator : AbstractValidator<DictionaryDto>
{
    public DictionaryValidator()
    {
        RuleFor(x => x.Name)
            .NotEmpty()
            .WithSeverity(Severity.Error)
            .WithMessage("Dictionary name cannot be empty");

        RuleFor(x => x.UniqueId)
            .NotEmpty()
            .WithSeverity(Severity.Error)
            .WithMessage("Dictionary unique id cannot be empty");
        
        RuleFor(x => x.UniqueId)
            .Empty()
            .When(o => o.IsUniqueIdDuplicate)
            .WithSeverity(Severity.Error)
            .WithMessage("Dictionary unique id is duplicate");

        RuleSet("Exclude", () =>
        {
            RuleFor(x => x.UniqueId)
                .Must((dictionary, _) => dictionary.IsReferenced)
                .When(dictionary => dictionary.Id > 0)
                .WithSeverity(Severity.Warning)
                .WithMessage("Dictionary is not referenced");
        });

        RuleFor(x => x.Name)
            .Empty()
            .When(o => o.IsNameDuplicate)
            .WithSeverity(Severity.Error)
            .WithMessage("Dictionary name is duplicate");
        
        RuleFor(x => x.DictionaryName)
            .NotEmpty()
            .WithSeverity(Severity.Error)
            .WithMessage("Dictionary name cannot be empty");

        RuleFor(x => x.DictionaryName)
            .Empty()
            .When(o => o.IsDictionaryNameDuplicate)
            .WithSeverity(Severity.Error)
            .WithMessage("Dictionary name is duplicate");
        
        RuleFor(x => x.Version)
            .NotEmpty()
            .WithSeverity(Severity.Error)
            .WithMessage("Dictionary version cannot be empty");
    }
}
