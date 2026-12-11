using System.Threading.Tasks;
using System.Threading;
using System.Collections.Generic;
using System.Linq;
using AtomUI.Controls;
using PatChes.Extensions;
using PatChes.Models.Dto;
using PatChes.Services;
using PatChes.Validations.Form;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FluentValidation;
using AsyncNavigation.Abstractions;
using AsyncNavigation.Core;

namespace PatChes.ViewModels.Dialogs;

public partial class EditProjectViewModel : DialogViewModelBase
{
    private readonly IValidator<ProjectDto> _validator;
    private readonly FormProjectValidator _formProjectValidator;

    [ObservableProperty]
    private ProjectDto _project = new();
    
    
    [ObservableProperty] 
    private IList<IFormValidator>  _validators = [];

    public EditProjectViewModel(IValidator<ProjectDto> validator,FormProjectValidator formProjectValidator)
    {
        _validator = validator;
        _formProjectValidator = formProjectValidator;
    }

    [ObservableProperty]
    private bool _isNotEditMode = true;

    [ObservableProperty]
    private string? _title;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasValidationError))]
    private string? _validationError;

    public bool HasValidationError => !string.IsNullOrWhiteSpace(ValidationError);

    public override Task OnDialogOpenedAsync(IDialogParameters? parameters, CancellationToken cancellationToken)
    {
        parameters ??= new DialogParameters();
        if (parameters.ContainsKey("Title"))
            Title = parameters.GetValue<string>("Title");

        if (parameters.ContainsKey("Project"))
        {
            Project = parameters.GetValue<ProjectDto>("Project").CopyForEdit();
        }

        if (parameters.ContainsKey("IsNotEditMode"))
            IsNotEditMode = parameters.GetValue<bool>("IsNotEditMode");

        _formProjectValidator.IsInEditMode = !IsNotEditMode;
        _formProjectValidator.Validator = _validator;
        _formProjectValidator.ProjectDto = Project;
        
        Validators.Clear();
        Validators.Add(_formProjectValidator);
        ValidationError = null;
        return Task.CompletedTask;
    }

    [RelayCommand]
    private async Task ConfirmAsync()
    {
        ValidationError = null;
        var validation = await _validator.ValidateAsync(Project);
        if (!validation.IsValid)
        {
            ValidationError = validation.Errors.First().ErrorMessage;
            return;
        }

        Close(new DialogHostResult
        {
            Result = DialogButtonResult.Yes,
            Parameters = new DialogParameters
            {
                { "Project", Project }
            }
        });
    }

    [RelayCommand]
    private void Cancel()
    {
        Close(new DialogHostResult { Result = DialogButtonResult.Cancel });
    }
}