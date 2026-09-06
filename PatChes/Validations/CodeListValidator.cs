using PatChes.Models.Dto;
using FluentValidation;

namespace PatChes.Validations;

public class CodeListValidator : AbstractValidator<CodeListDto>
{
    public CodeListValidator()
    {
        
        RuleFor(x => x.CommentUniqueId)
            .Must((x, s) => string.IsNullOrWhiteSpace(s) 
                            || s.Equals(x.Comment?.UniqueId))
            .WithSeverity(Severity.Warning)
            .WithMessage("Comment unique id is not exist");
        
        RuleFor(x => x.UniqueId)
            .Empty()
            .When(o=>o.Terms==null||o.Terms.Count==0)
            .WithSeverity(Severity.Warning)
            .WithMessage("Count of terms in this codelist cannot be 0");
        
        RuleFor(x=>x.UniqueId).NotEmpty()
            .WithSeverity(severity:Severity.Error).WithMessage("CodeList Id cannot be empty");
        
        RuleFor(x=>x.Name).NotEmpty()
            .WithSeverity(severity:Severity.Error).WithMessage("CodeList Name cannot be empty");
        
        RuleFor(x=>x.UniqueId).Empty()
            .When(o=>o.IsUniqueIdDuplicate)
            .WithSeverity(Severity.Error)
            .WithMessage("CodeList Id is duplicate");

        RuleSet("Exclude", () =>
        {
            RuleFor(x => x.UniqueId)
                .Must((codeList, _) => codeList.IsReferenced)
                .When(codeList => codeList.Id > 0)
                .WithSeverity(Severity.Warning)
                .WithMessage("CodeList is not referenced");
        });
        
        RuleFor(x=>x.Name).Empty()
            .When(o=>o.IsNameDuplicate)
            .WithSeverity(Severity.Warning)
            .WithMessage("CodeList Name is duplicate");
        
        RuleFor(x=>x.Terminology).NotEmpty()
            .When(o=>!string.IsNullOrWhiteSpace(o.Code))
            .WithSeverity(Severity.Error)
            .WithMessage("Terminology cannot be empty when Code is not empty");
        
        RuleFor(x=>x.Terminology).Empty()
            .When(o=>string.IsNullOrWhiteSpace(o.Code))
            .WithSeverity(Severity.Error)
            .WithMessage("Terminology should be empty when Code is empty");
        
        
    }
}