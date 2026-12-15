using AsyncNavigation;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Reactive.Concurrency;
using System.Reactive.Linq;
using System.Runtime.InteropServices.JavaScript;
using System.Threading;
using System.Threading.Tasks;
using AtomUI.Controls.Utils;
using AtomUI.Desktop.Controls;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Threading;
using PatChes.Extensions;
using PatChes.Controls.DataGrid;
using PatChes.Models;
using PatChes.Models.AutoCompleteOption;
using PatChes.Models.Dto;
using PatChes.Models.Enums;
using PatChes.Models.Settings;
using PatChes.Services;
using PatChes.Services.Interface;
using PatChes.ViewModels.Dialogs;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dm.util;
using DynamicData;
using DynamicData.Binding;
using FluentValidation;
using AsyncNavigation.Abstractions;
using AsyncNavigation.Core;
using NavigationContext = AsyncNavigation.NavigationContext;
using SqlSugar;
using DataGridPreparingCellForEditEventArgs = PatChes.Controls.DataGrid.DataGridPreparingCellForEditEventArgs;

namespace PatChes.ViewModels.Defines;

public partial class TermsViewModel:ConfirmNavigationViewModelBase
{
    private readonly ITermService _termService;
    private readonly ICodeListService _codeListService;
    private readonly IDialogHostService _dialogHostService;
    private readonly IMessageService _messageService;
    private readonly INotificationService _notificationService;
    private readonly ICurrentProjectService _currentProjectService;
    private readonly IValidator<TermDto> _validator;
    private readonly ILookupStore _lookupStore;
    
    // [ObservableProperty]
    // private AvaloniaList<Comment> _comments = [];
    
    
    public CodeListOptionsAsyncLoader CodeListOptionsLoader { get; }

    [ObservableProperty] private string? _searchText;
    [ObservableProperty] private TermDto? _scrollTarget;
    [ObservableProperty] private bool _isErrorOnly;
    
    [ObservableProperty] private bool _hasChanges;
    
    [ObservableProperty]
    private int _codeListId;
    
    private readonly SourceCache<TermDto,int> _sourceCache = new(o=>o.Id);
    private readonly DuplicateKeyTracker<TermDto, (string CodeListId, string Name)> _termDuplicates = new(
        static term => (term.CodeListUniqueId?.Trim() ?? string.Empty, term.Name?.Trim() ?? string.Empty),
        static term => term.IsNameDuplicate,
        static (term, isDuplicate) => term.IsNameDuplicate = isDuplicate,
        static key => key.CodeListId.Length > 0 && key.Name.Length > 0,
        DuplicateKeyComparers.PairOrdinalIgnoreCase);
    private readonly Dictionary<TermDto, Task> _pendingTermUpdates = [];
    private bool _updatingCodeListId;
    
    private readonly ReadOnlyObservableCollection<TermDto> _terms;
    private IDisposable? _activeProjectRefresh;
    public ReadOnlyObservableCollection<TermDto> Terms => _terms;
    
    
    public TermsViewModel(ITermService termService,
        ISqlSugarClient sqlSugar,
        ICodeListService codeListService,
        ICommentService commentService,
        IIssueService issueService,
        IDialogHostService dialogHostService,
        IMessageService messageService,
        INotificationService notificationService,
        ICurrentProjectService currentProjectService,
        IValidator<TermDto> validator,
        ILookupStore lookupStore)
    {
        _termService = termService;
        _codeListService = codeListService;
        _dialogHostService = dialogHostService;
        _messageService = messageService;
        _notificationService = notificationService;
        _currentProjectService = currentProjectService;
        _validator = validator;
        _lookupStore = lookupStore;
        CodeListOptionsLoader = CodeListOptionsAsyncLoader.ForTerm(codeListService);

        var filter = this.WhenValueChanged(t => t.SearchText)
            .Throttle(TimeSpan.FromMilliseconds(250))
            .Select(_ => BuildFilter());
        
        _sourceCache.Connect()
            .AutoRefresh(o => o.HasErrors)
            .Filter(filter)
            .ObserveOn(new SynchronizationContextScheduler(SynchronizationContext.Current!))
            .SortAndBind(out _terms,SortExpressionComparer<TermDto>
                .Ascending(o => o.CodeListUniqueId??string.Empty)
                .ThenByAscending(o=>o.Order))
            .DisposeMany()
            .Subscribe();

        _sourceCache.Connect()
            .Subscribe(changes =>
            {
                foreach (var change in changes)
                {
                    switch (change.Reason)
                    {
                        case ChangeReason.Add:
                            RegisterTermDtoPropertyChanged(change.Current);
                            break;
                        case ChangeReason.Remove:
                            UnregisterTermDtoPropertyChanged(change.Current);
                            break;
                    }
                }
            });

    }

    private void RegisterTermDtoPropertyChanged(TermDto termDto)
    {
        termDto.PropertyChanged += TermDtoOnPropertyChanged;
    }

    private void UnregisterTermDtoPropertyChanged(TermDto termDto)
    {
        termDto.PropertyChanged -= TermDtoOnPropertyChanged;
        _pendingTermUpdates.Remove(termDto);
    }

    private void TermDtoOnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not TermDto termDto || string.IsNullOrWhiteSpace(e.PropertyName))
            return;

        if (_updatingCodeListId && e.PropertyName == nameof(TermDto.CodeListUniqueId))
            return;

        if (e.PropertyName == nameof(TermDto.DecodedValueConsistent))
        {
            HandleDecodedValueConsistentChanged(termDto);
            return;
        }

        if (e.PropertyName is not (
                nameof(TermDto.CodeListUniqueId) or
                nameof(TermDto.Name) or
                nameof(TermDto.DecodedValue) or
                nameof(TermDto.Order) or
                nameof(TermDto.Code)))
        {
            return;
        }

        termDto.HasChanged = true;
        if (!HasChanges)
            HasChanges = true;

        switch (e.PropertyName)
        {
            case nameof(TermDto.CodeListUniqueId):
                HandleCodeListUniqueIdChanged(termDto);
                break;
            case nameof(TermDto.Name):
                var update = HandleNameChangedAsync(termDto);
                _pendingTermUpdates[termDto] = update;
                update.AwaitWithOpt();
                break;
            case nameof(TermDto.DecodedValue):
                UpdateDecodedValueConsistent(_sourceCache.Items);
                break;
            case nameof(TermDto.Order):
                _sourceCache.AddOrUpdate(termDto);
                break;
        }
    }

    private void HandleDecodedValueConsistentChanged(TermDto termDto)
    {
        SchedulePropertyValidation(termDto, nameof(TermDto.DecodedValueConsistent), ct =>
            _validator.ValidateDtoAsync(termDto, ct, nameof(TermDto.DecodedValue)));
    }

    private void HandleCodeListUniqueIdChanged(TermDto termDto)
    {
        var codeListUniqueId = termDto.CodeListUniqueId;
        var codeList = !string.IsNullOrWhiteSpace(codeListUniqueId)
            ? _lookupStore.CodeListsByUniqueId.GetValueOrDefault(codeListUniqueId)
            : null;
        termDto.CodeList = codeList;
        termDto.CodeListId = codeList?.Id ?? 0;

        if (!string.IsNullOrWhiteSpace(termDto.Name))
            termDto.Name = string.Empty;

        var changed = _termDuplicates.Update(termDto);
        MarkValidationDirtySiblings(changed, termDto);
        SchedulePropertyValidation(termDto, nameof(TermDto.CodeListUniqueId), async ct =>
        {
            await _validator.ValidateDtoAsync(termDto, ct, nameof(TermDto.CodeListUniqueId), nameof(TermDto.Name));
            await RevalidateDuplicateChangesAsync(changed, termDto, ct);
            _sourceCache.AddOrUpdate(termDto);
        });
    }

    private async Task HandleNameChangedAsync(TermDto termDto)
    {
        var name = termDto.Name;
        var codeList = termDto.CodeList;
        var previousDecode = termDto.DecodedValue;
        var loader = TermOptionsAsyncLoader.ForCodeList(_codeListService, codeList);
        var termDefault = string.IsNullOrWhiteSpace(name) ? null :
            (await loader.LoadTermDefaultsAsync(CancellationToken.None)).FirstOrDefault(term => term.CodeValue == name);
        var current = _sourceCache.Lookup(termDto.Id);
        if (termDto.Name != name || !ReferenceEquals(termDto.CodeList, codeList) ||
            !current.HasValue || !ReferenceEquals(current.Value, termDto))
            return;

        termDto.Code = termDefault == null ? string.Empty : termDefault.Code;
        if (termDto.DecodedValue == previousDecode)
            termDto.DecodedValue = termDefault == null ? string.Empty : termDefault.DecodedValue;
        var changed = _termDuplicates.Update(termDto);
        MarkValidationDirtySiblings(changed, termDto);
        await _validator.ValidateDtoAsync(termDto, nameof(TermDto.Name));
        await RevalidateDuplicateChangesAsync(changed, termDto);
        _sourceCache.AddOrUpdate(termDto);
    }

    private void UnregisterAllTermDtoPropertyChanged()
    {
        foreach (var item in _sourceCache.Items)
            UnregisterTermDtoPropertyChanged(item);
    }
    
    private void UpdateDecodedValueConsistent(IEnumerable<TermDto> list)
    {
        var dictionary = list
            .Where(o=>!string.IsNullOrWhiteSpace(o.CodeListUniqueId))
            .GroupBy(o=>o.CodeListUniqueId??string.Empty)
            .ToDictionary(o=>o.Key,o=>o.ToList());
        foreach (var dictionaryKey in dictionary.Keys)
        {
            var count = dictionary[dictionaryKey].Count;
            var countNoEmpty = dictionary[dictionaryKey].Count(o => !string.IsNullOrWhiteSpace(o.DecodedValue));
            bool isConsistent = countNoEmpty==0 || countNoEmpty==count;
            foreach (var termDto in dictionary[dictionaryKey])
            {
                //todo: need update
                if (termDto.DecodedValueConsistent != isConsistent)
                {
                    termDto.DecodedValueConsistent = isConsistent;
                    //_validator.ValidateDtoAsync(termDto,"DecodedValue").AwaitWithOpt();
                    //list.AddOrUpdate(termDto);
                }
            }
        }
    }
    
    
    

    partial void OnIsErrorOnlyChanged(bool value) => _sourceCache.Refresh();

    private Func<TermDto, bool> BuildFilter()
    {
        var searchFilter = SearchFilterExtensions.BuildSearchFilter<TermDto>(
            SearchText,
            x => x.Order.ToString(CultureInfo.InvariantCulture),
            x => x.Name,
            x => x.Code,
            x => x.DecodedValue,
            x => x.CodeListUniqueId);
        return term => (!IsErrorOnly || term.HasErrors) && searchFilter(term);
    }
    
    
    public Task LoadTermsAsync() => LoadTermsAsync(CancellationToken.None);

    public async Task LoadTermsAsync(CancellationToken cancellationToken)
    {
        var (list, duplicateSnapshot) = await Task.Run(async () =>
        {
            var terms = await _termService.GetAllTermDtosAsync();
            cancellationToken.ThrowIfCancellationRequested();
            UpdateDecodedValueConsistent(terms);
            var snapshot = _termDuplicates.BuildSnapshot(terms);
            foreach (var termDto in terms)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await _validator.ValidateDtoAsync(termDto);
            }

            return (terms, snapshot);
        }, cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();
        CancelPendingPropertyValidations();
        _termDuplicates.Adopt(duplicateSnapshot);

        _sourceCache.Edit(o =>
        {
            o.Clear();
            o.AddOrUpdate(list);
        });
    }

    // private async Task LoadComments(int id, CdiscDataType cdiscDataType)
    // {
    //     var list = await _commentService.GetAllCommentsAsync(id,cdiscDataType);
    //     List<IAutoCompleteOption> res = [];
    //     foreach (var comment in list)
    //     {
    //         var autoCompleteOption = new AutoCompleteOption(){Header = comment.Description,Content = comment.UniqueId};
    //         res.add(autoCompleteOption);
    //     }
    //     Comments.AddRange(list);
    // }
    
    [RelayCommand]
    private async Task DeleteAsync(TermDto termDto)
    {
        var result = await _dialogHostService.ShowDialogAsync("ConfirmDialog", new DialogParameters
        {
            { "Title", UiText.Get(UiTextKey.DeleteTermTitle) },
            { "Message", string.Format(UiText.Get(UiTextKey.DeleteTermMessage), termDto.Name) }
        });
        if (result.Result != DialogButtonResult.OK)
            return;

        await _termService.DeleteTermAsync(termDto);
        UnregisterTermDtoPropertyChanged(termDto);
        _sourceCache.Edit(o =>
        {
            o.Remove(termDto);
        });
        await RevalidateAndPersistDuplicateChangesAsync(_termDuplicates.Remove(termDto));
        UpdateDecodedValueConsistent(_sourceCache.Items);
        HasChanges = _sourceCache.Items.Any(item => item.HasChanged);
        _messageService.Success("Term deleted successfully.");
    }

    [RelayCommand]
    private async Task DeleteSelectedAsync(IReadOnlyList<object>? selectedItems)
    {
        var selectedTerms = selectedItems?.OfType<TermDto>().ToList() ?? [];
        if (selectedTerms.Count == 0)
        {
            _messageService.Info("Please select at least one term to delete.");
            return;
        }

        var result = await _dialogHostService.ShowDialogAsync("ConfirmDialog", new DialogParameters
        {
            { "Title", UiText.Get(UiTextKey.DeleteSelectedTermsTitle) },
            { "Message", string.Format(UiText.Get(UiTextKey.DeleteSelectedTermsMessage), selectedTerms.Count) }
        });
        if (result.Result != DialogButtonResult.OK)
            return;

        await _termService.DeleteTermsAsync(selectedTerms);
        foreach (var term in selectedTerms)
            UnregisterTermDtoPropertyChanged(term);

        _sourceCache.Remove(selectedTerms);
        await RevalidateAndPersistDuplicateChangesAsync(_termDuplicates.RemoveRange(selectedTerms));
        UpdateDecodedValueConsistent(_sourceCache.Items);
        HasChanges = _sourceCache.Items.Any(item => item.HasChanged);
        _notificationService.Success($"{selectedTerms.Count} term(s) deleted successfully.");
    }
    
    [RelayCommand]
    private async Task AddTermAsync()
    {
        if (_currentProjectService.CurrentProject == null)
            return;

        var termDto = await _termService.InsertTermAsync(new TermDto
        {
            Order = 1,
            ProjectId = _currentProjectService.CurrentProject.Id,
            CdiscDataType = _currentProjectService.CdiscDataType
        });
        _termDuplicates.Add(termDto);
        await _validator.ValidateDtoAsync(termDto);
        _sourceCache.AddOrUpdate(termDto);
        ScrollTarget = termDto;
    }
    
    [RelayCommand]
    private Task SaveAsync() => ExecuteSaveAsync(async () =>
    {
        var projectId = _currentProjectService.CurrentProject?.Id;
        var dataType = _currentProjectService.CdiscDataType;
        if (projectId is null)
            return;

        var pendingTargets = _sourceCache.Items.Where(term => term.HasChanged).ToList();
        if (pendingTargets.Count == 0)
        {
            HasChanges = false;
            return;
        }

        await Task.WhenAll(pendingTargets.Select(term => _pendingTermUpdates.GetValueOrDefault(term, Task.CompletedTask)));
        if (_currentProjectService.CurrentProject?.Id != projectId || _currentProjectService.CdiscDataType != dataType)
            return;

        var snapshots = CaptureDirtySnapshots(_sourceCache.Items);
        if (snapshots.Count == 0)
        {
            HasChanges = false;
            return;
        }

        await _termService.SaveTermsAsync(snapshots.Select(static s => s.Dto).ToList());
        if (_currentProjectService.CurrentProject?.Id == projectId && _currentProjectService.CdiscDataType == dataType)
            HasChanges = CommitSavedSnapshots(snapshots, _sourceCache.Items, _sourceCache);

        _messageService.Success("Terms saved successfully.");
    });
    
    [RelayCommand]
    private async Task DiscardAsync()
    {
        if(!HasChanges) return;
        await LoadTermsAsync();
        HasChanges = false;
    }

    [RelayCommand]
    private void PreparingCellForEdit(DataGridPreparingCellForEditEventArgs e)
    {
        if (e.Column is not DataGridAutoCompleteColumn { BindingPath: nameof(TermDto.Name) } ||
            e.Row.DataContext is not TermDto termDto || e.EditingElement is not AutoComplete editor)
            return;

        editor.OptionsAsyncLoader = TermOptionsAsyncLoader.ForCodeList(_codeListService, termDto.CodeList);
        editor.IsAllowClear = true;
    }

    [RelayCommand]
    private async Task EditCodeListAsync(TermDto? term)
    {
        if (term?.CodeList is not { Id: > 0 } codeList || !IsCurrentProject())
            return;

        var result = await _dialogHostService.ShowDialogAsync("CodeListDialog", new DialogParameters
        {
            { "Model", codeList.ToDto() },
            { "ValidateRenamedId", true }
        });
        if (result.Result != DialogButtonResult.Yes ||
            result.Parameters?.TryGetValue<CodeListDto>("Model", out var updatedCodeList) != true ||
            !IsCurrentProject())
            return;

        // Finish any pending defaults that were requested against the original parent.
        await Task.WhenAll(_sourceCache.Items.Where(item => item.CodeListId == codeList.Id)
            .Select(item => _pendingTermUpdates.GetValueOrDefault(item, Task.CompletedTask)).ToArray());
        var renamed = updatedCodeList.UniqueId != codeList.UniqueId;
        if (!IsCurrentProject() ||
            await _codeListService.UpdateCodeListAsync(updatedCodeList, updateReferenceIds: renamed) == 0 || !IsCurrentProject())
            return;

        var updatedParent = updatedCodeList.ToEntity();
        var affected = _sourceCache.Items.Where(item => item.CodeListId == codeList.Id).ToList();
        _updatingCodeListId = true;
        try
        {
            foreach (var item in affected)
            {
                item.CodeList = updatedParent;
                if (renamed)
                    item.CodeListUniqueId = updatedParent.UniqueId;
            }
        }
        finally
        {
            _updatingCodeListId = false;
        }
        if (renamed)
        {
            _sourceCache.AddOrUpdate(affected);
            await RevalidateAndPersistDuplicateChangesAsync(_termDuplicates.UpdateRange(affected));
        }
        _messageService.Success("Code list updated successfully.");

        bool IsCurrentProject() => _currentProjectService.CurrentProject?.Id == codeList.ProjectId &&
                                   _currentProjectService.CdiscDataType == codeList.CdiscDataType;
    }

    [RelayCommand]
    private async Task EditTermsAsync(TermDto? term)
    {
        var codeList = term?.CodeList;
        if (codeList == null)
            return;

        var result = await _dialogHostService.ShowDialogAsync("EditTermsDialog", new DialogParameters
        {
            { "Model", codeList.ToDto() }
        });
        if (result.Result != DialogButtonResult.Yes ||
            result.Parameters?.TryGetValue<CodeListDto>("Model", out var updatedCodeList) != true)
            return;

        await _codeListService.UpdateCodeListWithTermsAsync(updatedCodeList);
        await LoadTermsAsync();
        _messageService.Success("Terms updated successfully.");
    }

    private async Task RevalidateAndPersistDuplicateChangesAsync(List<TermDto> changed)
    {
        if (changed.Count == 0)
            return;

        await RevalidateDuplicateChangesAsync(changed);
        await PersistUnaffectedValidationSiblingsAsync(changed, _termService.SaveTermsAsync);
    }

    private async Task RevalidateDuplicateChangesAsync(
        List<TermDto> changed,
        TermDto? exclude = null,
        CancellationToken cancellationToken = default)
    {
        foreach (var affected in changed)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (ReferenceEquals(affected, exclude))
                continue;
            await _validator.ValidateDtoAsync(affected, cancellationToken, nameof(TermDto.Name));
        }
    }
    
    
    
    public override async Task OnNavigatedToAsync(NavigationContext navigationContext)
    {
        await base.OnNavigatedToAsync(navigationContext);
        _activeProjectRefresh?.Dispose();
        _activeProjectRefresh = RegisterActiveProjectRefresh(RefreshForCurrentProjectAsync);

    }

    private Task RefreshForCurrentProjectAsync(CancellationToken cancellationToken)
        => RefreshProjectDataAsync(LoadTermsAsync, cancellationToken);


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
        UnregisterAllTermDtoPropertyChanged();
    }
}
