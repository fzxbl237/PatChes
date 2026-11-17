using System;
using System.Linq;
using PatChes.Models.Dto;
using PatChes.Services.Interface;
using FluentValidation;
using FluentValidation.Results;

namespace PatChes.Validations;

public class DictionaryValidator : AbstractValidator<DictionaryDto>
{
    public DictionaryValidator(IDictionaryService dictionaryService)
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
        
        //RuleFor(x => x.Version)
        //    .NotEmpty()
        //    .WithSeverity(Severity.Error)
        //    .WithMessage("Dictionary version cannot be empty");

        // Version 必须是该 dictionary 的标准写法，标准版本来自 config_dictionary_version。
        RuleFor(x => x.Version).CustomAsync(async (version, context, cancellationToken) =>
        {
            if (string.IsNullOrWhiteSpace(version))
                return;

            var dictionaryName = context.InstanceToValidate.DictionaryName ?? string.Empty;
            var standardVersions = await dictionaryService.GetDictionaryVersionsByDictionaryNameAsync(dictionaryName);
            if (standardVersions.Count == 0)
                return;

            if (standardVersions.Contains(version, StringComparer.OrdinalIgnoreCase))
                return;

            context.AddFailure(new ValidationFailure("Version",
                $"Version is not standard, standard version of [{dictionaryName}] should be [{string.Join(", ", standardVersions)}]")
            {
                Severity = Severity.Warning
            });
        });
    }
}
