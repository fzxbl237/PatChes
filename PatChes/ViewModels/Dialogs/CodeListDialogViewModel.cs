using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AtomUI.Controls.Utils;
using AtomUI.Desktop.Controls;
using Avalonia.Collections;
using PatChes.Extensions;
using PatChes.Models;
using PatChes.Models.SelectOption;
using PatChes.Models.Dto;
using PatChes.Models.Settings;
using PatChes.Services;
using PatChes.Services.Interface;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AsyncNavigation.Abstractions;
using AsyncNavigation.Core;
using SqlSugar;

namespace PatChes.ViewModels.Dialogs;

public partial class CodeListDialogViewModel: DialogViewModelBase
{
    private readonly ISqlSugarClient _sqlSugar;
    private readonly ICurrentProjectService _currentProjectService;
    private readonly ICommentService _commentService;
    private readonly IVariableService _variableService;
    private readonly ICodeListService _codeListService;
    private string? _originalIdToValidateOnRename;
    
    public AvaloniaList<string> Types { get; set; } = ["text", "integer", "float","datetime","date","time",
        "partialDate","partialTime","partialDateTime","incompleteDatetime","durationDatetime","intervalDatetime"];

    [ObservableProperty] private IReadOnlyList<string> _terminologies = [string.Empty];

    [ObservableProperty]
    private AvaloniaList<CodeListOption> _codeLists = [];
    
    [ObservableProperty] private CodeListOption? _selectedCodeList;
    
    [ObservableProperty]
    private AvaloniaList<ISelectOption> _comments = [];
    
    [ObservableProperty]
    private ISelectOption? _selectedComment;
    
    public AvaloniaList<VariableOption> Variables { get; } = [];

    [ObservableProperty] private VariableOption? _selectedVariable;
    [ObservableProperty] private bool _isVariableSelectionVisible;

    [ObservableProperty] private CodeListDto _codeListDto = new();

    [ObservableProperty] private bool _isInEditMode;
    
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSubmissionError))]
    private string? _submissionError;

    [ObservableProperty] private bool _isSubmitting;

    public bool HasSubmissionError => !string.IsNullOrEmpty(SubmissionError);
    
    public CodeListDialogViewModel(
        ISqlSugarClient sqlSugar,
        ICurrentProjectService currentProjectService,
        ICommentService commentService,
        IVariableService variableService,
        ICodeListService codeListService)
    {
        _sqlSugar = sqlSugar;
        _currentProjectService = currentProjectService;
        _commentService = commentService;
        _variableService = variableService;
        _codeListService = codeListService;
    }

    private void CodeListDtoOnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(CodeListDto.UniqueId) or nameof(CodeListDto.Name))
            SubmissionError = null;

        if (e.PropertyName == nameof(CodeListDto.Terminology) && string.IsNullOrWhiteSpace(CodeListDto.Terminology))
        {
            CodeLists.Clear();
            SelectedCodeList = null;
        }
    }

    public override async Task OnDialogOpenedAsync(IDialogParameters? parameters, CancellationToken cancellationToken)
    {
        parameters ??= new DialogParameters();
        CodeListDto.PropertyChanged -= CodeListDtoOnPropertyChanged;
        SelectedVariable = null;
        SubmissionError = null;
        IsInEditMode = parameters.TryGetValue<CodeListDto>("Model", out var model);
        _originalIdToValidateOnRename = IsInEditMode && parameters.TryGetValue<bool>("ValidateRenamedId", out var validateRenamedId) && validateRenamedId
            ? model?.UniqueId ?? string.Empty
            : null;
        EnsureTitle(parameters, IsInEditMode ? UiText.Get(UiTextKey.ModifyCodeListTitle) : UiText.Get(UiTextKey.AddCodeList));
        IsVariableSelectionVisible = !IsInEditMode &&
                                     (parameters.ContainsKey("Variable") ||
                                      (parameters.TryGetValue<bool>("SelectVariable", out var selectVariable) && selectVariable));

        // Populate the items before binding the edit model's selection.
        var versions = await _codeListService.GetSdtmCtVersionsAsync();
        cancellationToken.ThrowIfCancellationRequested();
        List<string> terminologies = [string.Empty, .. versions.Select(version => $"SDTM {version}")];
        var savedTerminology = model is null ? CodeListDto.Terminology : model.Terminology;
        if (!string.IsNullOrWhiteSpace(savedTerminology) && !terminologies.Contains(savedTerminology))
            terminologies.Add(savedTerminology);
        Terminologies = terminologies;

        if (IsInEditMode && model != null)
        {
            CodeListDto = model;
        }
        else if (IsVariableSelectionVisible)
        {
            parameters.TryGetValue<VariableDto>("Variable", out var defaultVariable);
            await LoadVariablesAsync(defaultVariable);
        }
        else
        {
            await LoadAllCodeListsAsync();
        }
        await LoadComments();
        if (IsInEditMode && CodeListDto.CommentId > 0)
        {
            SelectedComment = Comments.FirstOrDefault(o => o.Content is Comment comment && comment.Id == CodeListDto.CommentId);
        }

        CodeListDto.PropertyChanged += CodeListDtoOnPropertyChanged;
        if (string.IsNullOrWhiteSpace(CodeListDto.Type))
            CodeListDto.Type = Types[0];
    }

    private async Task LoadVariablesAsync(VariableDto? defaultVariable)
    {
        var variables = await _variableService.GetAllVariableDtosAsync();
        Variables.Clear();
        Variables.AddRange(variables
            .OrderBy(o => o.DatasetName)
            .ThenBy(o => o.VariableName)
            .Select(o => new VariableOption
            {
                Header = $"{o.DatasetName}.{o.VariableName}",
                Content = $"{o.DatasetName}.{o.VariableName} {o.Label}",
                Variable = o
            }));

        if (defaultVariable == null)
        {
            await LoadAllCodeListsAsync();
            return;
        }

        SelectedVariable = Variables.FirstOrDefault(o => o.Variable.Id == defaultVariable.Id);
    }

    partial void OnSelectedVariableChanged(VariableOption? value)
    {
        var variable = value?.Variable;
        SubmissionError = null;
        SelectedCodeList = null;
        CodeLists.Clear();

        if (variable == null)
        {
            LoadAllCodeListsAsync().AwaitWithOpt();
            return;
        }

        CodeListDto.Type = variable.DataType ?? Types[0];
        LoadCodeListsForVariableAsync(variable).AwaitWithOpt();
    }

    partial void OnSelectedCodeListChanged(CodeListOption? value)
    {
        
        var codeListReference = value?.CodeListReference;
        CodeListDto.CodeListRef = codeListReference?.CodeListRef;
        CodeListDto.Code = codeListReference?.CodeListCode;
        CodeListDto.Name = codeListReference?.CodeListName;
        CodeListDto.UniqueId = codeListReference?.CodeListRef?.Split(".").LastOrDefault();
    }

    partial void OnSelectedCommentChanged(ISelectOption? value)
    {
        if (value == null)
        {
            CodeListDto.CommentId = 0;
            CodeListDto.Comment = null;
            CodeListDto.CommentUniqueId = string.Empty;
            return;
        }
        if (value.Content is not Comment comment) return;
        CodeListDto.CommentId =  comment.Id;
        CodeListDto.Comment =  comment;
        CodeListDto.CommentUniqueId =  comment.UniqueId;
    }
    
    private async Task LoadComments()
    {
        if(_currentProjectService.CurrentProject==null) return;
        var comments =  await _commentService.GetAllCommentsAsync();
        List<ISelectOption> res = [];
        foreach (var comment in comments)
        {
            if(string.IsNullOrWhiteSpace(comment.UniqueId) || string.IsNullOrWhiteSpace(comment.Description))
                continue;
            var selectOption = new SelectOption() { Header = comment.UniqueId,Content = comment };
            res.Add(selectOption);
        }
        Comments.Clear();
        Comments.AddRange(res);
    }
    

    private async Task LoadAllCodeListsAsync()
    {
        var codeListReferences = await _codeListService.GetAllCodeListReferencesAsync();
        CodeLists.AddRange(codeListReferences.Select(CreateCodeListOption));
    }

    private async Task LoadCodeListsForVariableAsync(VariableDto variable)
    {
        var codeListRef = await _codeListService.GetCodeListRefByVariableAsync(variable.VariableName?.ToUpperInvariant());
        if (codeListRef != null && !string.IsNullOrWhiteSpace(codeListRef.CodeListRef))
        {
            var codeListReference = await _codeListService.GetCodeListReferenceByOidAsync(codeListRef.CodeListRef);
            if (codeListReference != null)
            {
                var codeListOption = CreateCodeListOption(codeListReference);
                CodeLists.Add(codeListOption);
                SelectedCodeList = codeListOption;
            }

            return;
        }

        var codeListReferences = await _codeListService.GetAllCodeListReferencesAsync();
        CodeLists.AddRange(codeListReferences.Select(CreateCodeListOption));
        CodeListDto.Code = string.Empty;
        CodeListDto.Name = variable.Label;
        CodeListDto.UniqueId = variable.VariableName;
    }

    private static CodeListOption CreateCodeListOption(CodeListReference codeListReference)
    {
        var display = $"{codeListReference.CodeListRef} {codeListReference.CodeListCode} {codeListReference.CodeListName}";
        return new CodeListOption
        {
            Header =  codeListReference.CodeListRef,
            Content = display,
            CodeListReference = codeListReference
        };
    }

    [RelayCommand]
    private async Task Save()
    {
        if (IsSubmitting)
            return;

        SubmissionError = null;
        var project = _currentProjectService.CurrentProject;
        if (project is null)
        {
            SubmissionError = UiText.Get(UiTextKey.CodeListSelectProjectError);
            return;
        }

        var variable = SelectedVariable?.Variable;
        if (IsVariableSelectionVisible && variable is null)
        {
            SubmissionError = UiText.Get(UiTextKey.CodeListSelectVariableError);
            return;
        }

        var codeList = CodeListDto.ToEntity();
        if (string.IsNullOrWhiteSpace(codeList.UniqueId))
        {
            SubmissionError = UiText.Get(UiTextKey.CodeListEnterIdError);
            return;
        }
        if (string.IsNullOrWhiteSpace(codeList.Name))
        {
            SubmissionError = UiText.Get(UiTextKey.CodeListEnterNameError);
            return;
        }

        codeList.ProjectId = project.Id;
        codeList.CdiscDataType = _currentProjectService.CdiscDataType;
        IsSubmitting = true;
        try
        {
            var validateRename = _originalIdToValidateOnRename != null && codeList.UniqueId != _originalIdToValidateOnRename;
            if (!IsInEditMode ? await CodeListIdExistsAsync(codeList) : validateRename && await RenamedCodeListIdExistsAsync(codeList))
            {
                SubmissionError = string.Format(UiText.Get(UiTextKey.CodeListIdExistsError), codeList.UniqueId);
                return;
            }

            CodeListDto.PropertyChanged -= CodeListDtoOnPropertyChanged;
            Close(new DialogHostResult
            {
                Result = DialogButtonResult.Yes,
                Parameters = new DialogParameters
                {
                    { "CodeList", codeList },
                    { "Model", IsInEditMode ? CodeListDto : null },
                    { "Variable", variable }
                }
            });
        }
        catch (Exception ex)
        {
            SubmissionError = string.Format(UiText.Get(UiTextKey.CodeListSubmitFailedError), ex.Message);
        }
        finally
        {
            IsSubmitting = false;
        }
    }

    private async Task<bool> CodeListIdExistsAsync(CodeList codeList)
    {
        // Do not let SqlSugar dynamically compile captured member expressions under Native AOT.
        const string sql = """
            SELECT 1 FROM [CodeList]
            WHERE ProjectId = @projectId AND CdiscDataType = @dataType AND UniqueId = @uniqueId
            LIMIT 1
            """;
        using var reader = await _sqlSugar.AsTenant().GetConnectionScope("project").Ado.GetDataReaderAsync(sql,
            new SugarParameter("@projectId", codeList.ProjectId),
            new SugarParameter("@dataType", (int)codeList.CdiscDataType),
            new SugarParameter("@uniqueId", codeList.UniqueId));
        return reader.Read();
    }
    
    private async Task<bool> RenamedCodeListIdExistsAsync(CodeList codeList)
    {
        const string sql = """
            SELECT UniqueId FROM [CodeList]
            WHERE ProjectId = @projectId AND CdiscDataType = @dataType AND Id <> @id AND UniqueId IS NOT NULL
            """;
        using var reader = await _sqlSugar.AsTenant().GetConnectionScope("project").Ado.GetDataReaderAsync(sql,
            new SugarParameter("@projectId", codeList.ProjectId),
            new SugarParameter("@dataType", (int)codeList.CdiscDataType),
            new SugarParameter("@id", codeList.Id));
        var id = codeList.UniqueId?.Trim();
        while (reader.Read())
        {
            if (string.Equals(reader.GetString(0).Trim(), id, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    [RelayCommand]
    private void Cancel()
    {
        if (IsSubmitting)
            return;

        CodeListDto.PropertyChanged -= CodeListDtoOnPropertyChanged;
        Close(new DialogHostResult { Result = DialogButtonResult.Cancel });
    }
}
