using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AtomUI.Controls;
using PatChes.Models.Dto;
using PatChes.Services.Interface;
using FluentValidation;

namespace PatChes.Validations.Form;

public class FormProjectValidator : AbstractFormValidator
{
    private readonly IProjectService _projectService;

    public FormProjectValidator(IProjectService projectService)
    {
        _projectService = projectService;
    }

    public ProjectDto? ProjectDto { get; set; }

    public IValidator<ProjectDto>? Validator { get; set; }

    public bool IsInEditMode { get; set; }

    protected override async Task<bool> ValidateCoreAsync(string fieldName, object? value, CancellationToken cancellationToken)
    {
        if (ProjectDto == null)
        {
            return true;
        }

        if (fieldName.Equals("ProjectCode") && !IsInEditMode)
        {
            bool exist = await _projectService.ProjectCodeExistsAsync(ProjectDto.ProjectCode ?? string.Empty);
            if (exist)
            {
                Message = "Project Code already exists";
                return false;
            }
        }

        if (Validator != null)
        {
            var validationResult = await Validator.ValidateAsync(ProjectDto, options =>
            {
                if (!string.IsNullOrWhiteSpace(fieldName))
                {
                    options.IncludeProperties(fieldName);
                }
            }, cancellationToken);

            if (!validationResult.IsValid)
            {
                var validationFailure = validationResult.Errors.FirstOrDefault();
                if (validationFailure != null)
                {
                    Message = validationFailure.ErrorMessage;
                    WarningOnly = validationFailure.Severity == Severity.Warning;
                }

                return false;
            }
        }

        return true;
    }
}