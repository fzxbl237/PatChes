using AsyncNavigation;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Reactive.Concurrency;
using System.Reactive.Linq;
using System.Threading;
using System.Threading.Tasks;
using AtomUI.Desktop.Controls;
using Avalonia.Collections;
using Avalonia.Threading;
using PatChes.Constants;
using PatChes.Controls.DataGrid;
using PatChes.Extensions;
using PatChes.Models;
using PatChes.Models.Dto;
using PatChes.Models.Enums;
using PatChes.Services;
using PatChes.Services.Interface;
using PatChes.ViewModels.Dialogs;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dm.util;
using DynamicData;
using DynamicData.Binding;
using FluentValidation;
using MapsterMapper;
using AsyncNavigation.Abstractions;
using AsyncNavigation.Core;
using NavigationContext = AsyncNavigation.NavigationContext;

namespace PatChes.ViewModels.Defines;

public partial class CodeListsViewModel:ConfirmNavigationViewModelBase
{
    private readonly ICodeListService _codeListService;
    private readonly ICommentService _commentService;
    private readonly IReferenceDeletionService _referenceDeletionService;
    private readonly IDialogHostService _dialogHostService;
    private readonly PatChes.Services.IDialogService _dialogService;
    private readonly IMessageService _messageService;
    private readonly INotificationService _notificationService;
    private readonly ICurrentProjectService _currentProjectService;
    private readonly IVariableService _variableService;
    private readonly IValueLevelService _valueLevelService;
    private readonly IMapper _mapper;
    private readonly IValidator<CodeListDto> _validator;
    private readonly ILookupStore _lookupStore;
    public AvaloniaList<string> YesNoOptions { get; set; } = [.. ConstantOptions.YesNoOptions];
    public AvaloniaList<string> DataTypeOptions { get; set; } = [.. ConstantOptions.DataTypes];
    public AvaloniaList<string> OriginOptions { get; set; } = [];
    public AvaloniaList<string> SourceOptions { get; set; } = [.. ConstantOptions.Sources];
    
    [ObservableProperty]
    private AvaloniaList<string?> _terminologies = [];

    public CommentOptionsAsyncLoader CommentOptionsLoader { get; }
    

    [ObservableProperty] private string? _searchText;
    [ObservableProperty] private CodeListDto? _scrollTarget;
    [ObservableProperty] private bool _isErrorOnly;
    
    [ObservableProperty] private bool _hasChanges;
    private readonly SourceCache<CodeListDto,int> _sourceCache = new(o=>o.Id);
    
    private readonly ReadOnlyObservableCollection<CodeListDto> _codeLists;
    private IDisposable? _activeProjectRefresh;
    public ReadOnlyObservableCollection<CodeListDto> CodeLists => _codeLists;

    public CodeListsViewModel(ICodeListService codeListService,
        ICommentService commentService,
        IReferenceDeletionService referenceDeletionService,
        IDialogHostService dialogHostService,
        PatChes.Services.IDialogService dialogService,
        IMessageService messageService,
        INotificationService notificationService,
        ICurrentProjectService currentProjectService,
        IVariableService variableService,
        IValueLevelService valueLevelService,
        IMapper mapper,
        IValidator<CodeListDto> validator,
        ILookupStore lookupStore)
    {
        _codeListService = codeListService;
        _commentService = commentService;
        _referenceDeletionService = referenceDeletionService;
        _dialogHostService = dialogHostService;
        _dialogService = dialogService;
        _messageService = messageService;
        _notificationService = notificationService;
        _currentProjectService = currentProjectService;
        _variableService = variableService;
        _valueLevelService = valueLevelService;
        _mapper = mapper;
        _validator = validator;
        _lookupStore = lookupStore;
        CommentOptionsLoader = CommentOptionsAsyncLoader.ForPlain(commentService);

        var filter = this.WhenValueChanged(t => t.SearchText)
            .Throttle(TimeSpan.FromMilliseconds(250))
            .Select(_ => BuildFilter());
        _sourceCache.Connect()
            .AutoRefresh(o => o.HasErrors)
            .Filter(filter)
            .ObserveOn(new SynchronizationContextScheduler(SynchronizationContext.Current!))
            .SortAndBind(out _codeLists,SortExpressionComparer<CodeListDto>.Ascending(o => o.UniqueId??string.Empty))
            .DisposeMany()
            .Subscribe();
    }

    private void MarkDuplicates()
    {
        var codeLists = _sourceCache.Items.ToList();
        foreach (var codeList in codeLists)
        {
            codeList.IsUniqueIdDuplicate = false;
            codeList.IsNameDuplicate = false;
        }

        codeLists.MarkDuplicates(
            o => o.UniqueId ?? string.Empty,
            (codeList, isDuplicate) => codeList.IsUniqueIdDuplicate = isDuplicate,
            key => !string.IsNullOrWhiteSpace(key));

        codeLists.MarkDuplicates(
            o => o.Name ?? string.Empty,
            (codeList, isDuplicate) => codeList.IsNameDuplicate = isDuplicate,
            key => !string.IsNullOrWhiteSpace(key));
    }

    partial void OnIsErrorOnlyChanged(bool value) => _sourceCache.Refresh();

    private Func<CodeListDto, bool> BuildFilter()
    {
        var searchText = SearchText;
        if (string.IsNullOrEmpty(searchText)) return o => !IsErrorOnly || o.HasErrors;
        return o => (!IsErrorOnly || o.HasErrors) && (Contains(searchText, o.UniqueId)
                    || Contains(searchText, o.Name)
                    || Contains(searchText,o.Code)
                    || Contains(searchText,o.Type)
                    || Contains(searchText,o.Terminology)
                    || Contains(searchText,o.CommentUniqueId));
    }

    private static bool Contains(string? searchText, string? value)
    {
        return (!string.IsNullOrWhiteSpace(value) && value.Contains(searchText!, StringComparison.OrdinalIgnoreCase));
    }
    
    public Task LoadCodeListsAsync() => LoadCodeListsAsync(CancellationToken.None);

    public async Task LoadCodeListsAsync(CancellationToken cancellationToken)
    {
        var list = await Task.Run(async () =>
        {
            var codeLists = await _codeListService.GetAllCodeListDtosAsync();
            cancellationToken.ThrowIfCancellationRequested();
            await ApplyReferencedFlagsAsync(codeLists);
            foreach (var codeListDto in codeLists)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await _validator.ValidateDtoAsync(codeListDto);
            }

            return codeLists;
        }, cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();

        foreach (var codeListDto in _sourceCache.Items)
            UnregisterCodeListDtoPropertyChanged(codeListDto);

        foreach (var codeListDto in list)
            RegisterCodeListDtoPropertyChanged(codeListDto);

        _sourceCache.Edit(o =>
        {
            o.Clear();
            o.AddOrUpdate(list);
        });
        MarkDuplicates();
    }

    private void CodeListDtoOnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not CodeListDto codeListDto) return;

        if (e.PropertyName == nameof(CodeListDto.IsReferenced))
        {
            Observable.StartAsync(async () =>
            {
                await _validator.ValidateDtoAsync(codeListDto, nameof(CodeListDto.UniqueId));
                _sourceCache.AddOrUpdate(codeListDto);
            });
            return;
        }

        var duplicateFlagProperty = e.PropertyName switch
        {
            nameof(CodeListDto.IsUniqueIdDuplicate) => nameof(CodeListDto.UniqueId),
            nameof(CodeListDto.IsNameDuplicate) => nameof(CodeListDto.Name),
            _ => null
        };

        if (duplicateFlagProperty != null)
        {
            Observable.StartAsync(() => _validator.ValidateDtoAsync(codeListDto, duplicateFlagProperty));
            return;
        }

        if (e.PropertyName is nameof(CodeListDto.CommentUniqueId))
            HandleCommentUniqueIdChanged(codeListDto);

        if (e.PropertyName is not (
                nameof(CodeListDto.UniqueId) or
                nameof(CodeListDto.Name) or
                nameof(CodeListDto.Code) or
                nameof(CodeListDto.Type) or
                nameof(CodeListDto.Terminology) or
                nameof(CodeListDto.CommentUniqueId) or
                nameof(CodeListDto.DeveloperNotes)))
        {
            return;
        }
        Observable.StartAsync(async () =>
        {
            if (e.PropertyName is nameof(CodeListDto.UniqueId) or nameof(CodeListDto.Name))
                MarkDuplicates();

            await _validator.ValidateDtoAsync(codeListDto, e.PropertyName);
            _sourceCache.AddOrUpdate(codeListDto);
        });
        codeListDto.HasChanged = true;
        HasChanges = true;
    }

    private void HandleCommentUniqueIdChanged(CodeListDto codeListDto)
    {
        var commentUniqueId = codeListDto.CommentUniqueId;
        if (_lookupStore.CommentsByUniqueId.TryGetValue(commentUniqueId ?? string.Empty, out var comment))
        {
            codeListDto.CommentId = comment.Id;
            codeListDto.Comment = comment;
        }

        if (string.IsNullOrWhiteSpace(commentUniqueId))
        {
            codeListDto.CommentId = 0;
            codeListDto.Comment = null;
        }
        // _sourceCache.AddOrUpdate(codeListDto);
    }

    [RelayCommand]
    private async Task MergeSelectedCodeListsAsync(IReadOnlyList<object>? selectedItems)
    {
        var selectedCodeLists = selectedItems?.OfType<CodeListDto>().ToList() ?? [];
        if (selectedCodeLists.Count < 2)
        {
            _messageService.Error("Please select at least two code lists to merge.");
            return;
        }

        if (selectedCodeLists.Select(o => o.Code).Distinct().Count() != 1)
        {
            _messageService.Error("Selected NCI codes must be identical before merging.");
            return;
        }

        var result = await _dialogHostService.ShowDialogAsync("MergeCodeListsDialog", new DialogParameters
        {
            { "CodeLists", selectedCodeLists }
        });
        if (result.Result != DialogButtonResult.OK
            || !result.Parameters.TryGetValue<CodeListDto>("MergedCodeList", out var mergedCodeList))
        {
            return;
        }

        await _codeListService.MergeCodeListsAsync(mergedCodeList, selectedCodeLists.Select(o => o.Id).ToList());
        await LoadCodeListsAsync();
        HasChanges = false;
        _messageService.Success("Code lists merged successfully.");
    }

    [RelayCommand]
    private async Task EditCodeListAsync(CodeListDto? codeList)
    {
        if (codeList == null)
            return;

        var result = await _dialogHostService.ShowDialogAsync("CodeListDialog", new DialogParameters
        {
            { "Model", _mapper.Map<CodeListDto>(codeList) }
        });
        if (result.Result != DialogButtonResult.Yes ||
            !result.Parameters.TryGetValue<CodeListDto>("Model", out var updatedCodeList))
        {
            return;
        }

        await _codeListService.UpdateCodeListAsync(updatedCodeList);
        _sourceCache.AddOrUpdate(updatedCodeList);
        MarkDuplicates();
        _messageService.Success("Code list updated successfully.");
    }

    [RelayCommand]
    private async Task EditTermsAsync(CodeListDto? codeList)
    {
        if (codeList == null)
            return;

        var result = await _dialogHostService.ShowDialogAsync("EditTermsDialog", new DialogParameters
        {
            { "Model", codeList }
        });
        if (result.Result != DialogButtonResult.Yes ||
            !result.Parameters.TryGetValue<CodeListDto>("Model", out var updatedCodeList))
        {
            return;
        }

        await _codeListService.UpdateCodeListWithTermsAsync(updatedCodeList);
        codeList.Terms = updatedCodeList.Terms;
        await _validator.ValidateDtoAsync(codeList);
        _sourceCache.AddOrUpdate(codeList);
        _messageService.Success("Terms updated successfully.");
    }

    [RelayCommand]
    private async Task DeleteAsync(CodeListDto codeList)
    {
        var clearReferences = await _referenceDeletionService.ConfirmReferenceDeletionAsync(
            $"Delete code list {codeList.Name}?",
            "Code list",
            await _codeListService.ConfirmCodeListReferenceAsync(codeList));
        if (clearReferences == null)
            return;

        await _codeListService.DeleteCodeListAsync(codeList, clearReferences.Value);
        _sourceCache.Edit(o =>
        {
            o.Remove(codeList);
        });
        MarkDuplicates();
        _messageService.Success("Code list deleted successfully.");
    }

    [RelayCommand]
    private async Task DeleteSelectedAsync(IReadOnlyList<object>? selectedItems)
    {
        var selectedCodeLists = selectedItems?.OfType<CodeListDto>().ToList() ?? [];
        if (selectedCodeLists.Count == 0)
        {
            _messageService.Info("Please select at least one code list to delete.");
            return;
        }

        var result = await _dialogHostService.ShowDialogAsync("ConfirmDialog", new DialogParameters
        {
            { "Title", "Delete Selected Code Lists" },
            { "Message", $"Are you sure you want to delete {selectedCodeLists.Count} selected code list(s)?" }
        });
        if (result.Result != DialogButtonResult.OK)
            return;

        foreach (var codeList in selectedCodeLists)
            await _codeListService.DeleteCodeListAsync(codeList);

        _sourceCache.Remove(selectedCodeLists);
        MarkDuplicates();
        _notificationService.Success($"{selectedCodeLists.Count} code list(s) deleted successfully.");
    }
    
    [RelayCommand]
    private async Task AddCommentAsync(CodeListDto codeList)
    {
        var result = await _dialogService.ShowAddCommentModelAsync($"COM.CL.{codeList.UniqueId}");
        if (result.Result != DialogButtonResult.Yes ||
            !result.Parameters.TryGetValue<CommentDto>("Model", out var comment))
            return;

        var entity = await _commentService.InsertCommentAsync(comment);
        codeList.Comment = _mapper.Map<Comment>(entity);
        codeList.CommentId = entity.Id;
        codeList.CommentUniqueId = entity.UniqueId;
        _sourceCache.Edit(o => o.AddOrUpdate(codeList));
        var updateResult = await _codeListService.UpdateCodeListAsync(codeList);
        if (updateResult > 0)
            _messageService.Success("Comment added successfully.");
    }
    
    [RelayCommand]
    private async Task EditCommentAsync(Comment comment)
    {
        var result = await _dialogService.ShowEditCommentModelAsync(_mapper.Map<CommentDto>(comment));
        if (result.Result != DialogButtonResult.Yes ||
            !result.Parameters.TryGetValue<CommentDto>("Model", out var updatedComment))
            return;

        await _commentService.UpdateCommentAsync(updatedComment);
        _messageService.Success("Comment updated successfully.");
    }

    [RelayCommand]
    private async Task AssignCommentVariablesAsync(CodeListDto codeList)
    {
        if (codeList.Comment == null || codeList.CommentId == 0 || string.IsNullOrWhiteSpace(codeList.CommentUniqueId))
            return;

        var result = await _dialogHostService.ShowDialogAsync("AssignCommentVariablesDialog", new DialogParameters
        {
            { "CommentId", codeList.CommentId },
            { "CommentUniqueId", codeList.CommentUniqueId }
        });
        if (result.Result != DialogButtonResult.Yes ||
            !result.Parameters.TryGetValue<List<int>>("VariableIds", out var variableIds))
            return;

        var assignedCount = await _variableService.AssignCommentToVariablesAsync(
            codeList.CommentId,
            codeList.CommentUniqueId,
            variableIds);
        _notificationService.Success($"Assigned comment to {assignedCount} variable(s).");
    }

    [RelayCommand]
    private async Task AssignCommentValueLevelsAsync(CodeListDto codeList)
    {
        if (codeList.Comment == null || codeList.CommentId == 0 || string.IsNullOrWhiteSpace(codeList.CommentUniqueId))
            return;

        var result = await _dialogHostService.ShowDialogAsync("AssignCommentValueLevelsDialog", new DialogParameters
        {
            { "CommentId", codeList.CommentId },
            { "CommentUniqueId", codeList.CommentUniqueId }
        });
        if (result.Result != DialogButtonResult.Yes ||
            !result.Parameters.TryGetValue<List<int>>("ValueLevelIds", out var valueLevelIds))
            return;

        var assignedCount = await _valueLevelService.AssignCommentToValueLevelsAsync(
            codeList.CommentId,
            codeList.CommentUniqueId,
            valueLevelIds);
        _notificationService.Success($"Assigned comment to {assignedCount} value level(s).");
    }

    [RelayCommand]
    private async Task DeleteCommentAsync(Comment? comment)
    {
        if (comment == null || !await _referenceDeletionService.ConfirmAndDeleteCommentAsync(comment))
            return;

        var codeLists = CodeLists.Where(o => o.CommentId == comment.Id).ToList();
        foreach (var codeList in codeLists)
        {
            codeList.CommentId = 0;
            codeList.CommentUniqueId = string.Empty;
            codeList.Comment = null;
        }
        _sourceCache.Edit(o => o.AddOrUpdate(codeLists));
        _messageService.Success("Comment deleted successfully.");
    }
    
    
    [RelayCommand]
    private async Task AddCodeListFromVariableAsync()
    {
        var result = await _dialogHostService.ShowDialogAsync("CodeListDialog", new DialogParameters
        {
            { "SelectVariable", true }
        });
        if (!result.Parameters.TryGetValue<CodeList>("CodeList", out var codeList) || codeList == null)
            return;

        var entity = await _codeListService.InsertCodeListAsync(codeList);
        if (result.Parameters.TryGetValue<VariableDto>("Variable", out var variable) && variable != null)
        {
            variable.CodeListId = entity.Id;
            variable.CodeListUniqueId = entity.UniqueId;
            variable.CodeList = _mapper.Map<CodeList>(entity);
            await _variableService.UpdateVariableAsync(variable);
        }

        await _validator.ValidateDtoAsync(entity);
        RegisterCodeListDtoPropertyChanged(entity);
        _sourceCache.Edit(o => o.AddOrUpdate(entity));
        MarkDuplicates();
        ScrollTarget = entity;
        _messageService.Success("Code list created and linked to the variable successfully.");
    }

    private void RegisterCodeListDtoPropertyChanged(CodeListDto codeListDto)
    {
        codeListDto.PropertyChanged += CodeListDtoOnPropertyChanged;
    }

    private void UnregisterCodeListDtoPropertyChanged(CodeListDto codeListDto)
    {
        codeListDto.PropertyChanged -= CodeListDtoOnPropertyChanged;
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        var changedCodeLists = CodeLists.Where(codeList => codeList.HasChanged).ToList();
        if (changedCodeLists.Count == 0)
            return;

        await _codeListService.SaveCodeListsAsync(changedCodeLists);
        foreach (var codeList in changedCodeLists)
            codeList.HasChanged = false;
        _messageService.Success("Code lists saved successfully.");
        HasChanges = false;
    }
    
    [RelayCommand]
    private async Task DiscardAsync()
    {
        if(!HasChanges) return;
        await LoadCodeListsAsync();
        HasChanges = false;
        
    }
    
    
    public override async Task OnNavigatedToAsync(NavigationContext navigationContext)
    {
        await base.OnNavigatedToAsync(navigationContext);
        _activeProjectRefresh?.Dispose();
        _activeProjectRefresh = RegisterActiveProjectRefresh(RefreshForCurrentProjectAsync);

    }

    private Task RefreshForCurrentProjectAsync(CancellationToken cancellationToken)
        => RefreshProjectDataAsync(LoadCodeListsAsync, cancellationToken);

    private async Task RefreshReferencedFlagsAsync()
    {
        if (_sourceCache.Count == 0)
            return;

        await ApplyReferencedFlagsAsync(_sourceCache.Items);
        foreach (var codeListDto in _sourceCache.Items)
            await _validator.ValidateDtoAsync(codeListDto, nameof(CodeListDto.UniqueId));
    }

    private async Task ApplyReferencedFlagsAsync(IEnumerable<CodeListDto> codeLists)
    {
        var referencedIds = await _codeListService.GetReferencedCodeListIdsAsync();
        foreach (var codeListDto in codeLists)
            codeListDto.IsReferenced = referencedIds.Contains(codeListDto.Id);
    }


    public override void ConfirmNavigationRequest(NavigationContext navigationContext, Action<bool> continuationCallback)
    {
        ContinueNavigationAfterUnsavedChanges(
            navigationContext,
            continuationCallback,
            _dialogHostService,
            HasChanges,
            () => SaveCommand.ExecuteAsync(null),
            () => DiscardCommand.ExecuteAsync(null));
    }

    public override async Task OnNavigatedFromAsync(NavigationContext navigationContext)
    {
        await base.OnNavigatedFromAsync(navigationContext);
        foreach (var codeListDto in _sourceCache.Items)
            UnregisterCodeListDtoPropertyChanged(codeListDto);

        if(!HasChanges) return;
        var changedCodeLists = CodeLists.Where(codeList => codeList.HasChanged).ToList();
        if (changedCodeLists.Count == 0) return;
        await _codeListService.SaveCodeListsAsync(changedCodeLists);
        foreach (var codeList in changedCodeLists)
            codeList.HasChanged = false;
        _messageService.Success("Code lists saved successfully.");
    }
    }
