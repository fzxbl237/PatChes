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
    
    private readonly ReadOnlyObservableCollection<TermDto> _terms;
    private IDisposable? _activeProjectRefresh;
    public ReadOnlyObservableCollection<TermDto> Terms => _terms;
    
    
    [ObservableProperty] private TermOptionsAsyncLoader _termOptionsLoader;

    public TermsViewModel(ITermService termService,
        ISqlSugarClient sqlSugar,
        ICodeListService codeListService,
        ICommentService commentService,
        IIssueService issueService,
        IDialogHostService dialogHostService,
        IMessageService messageService,
        ICurrentProjectService currentProjectService,
        IValidator<TermDto> validator,
        ILookupStore lookupStore)
    {
        _termService = termService;
        _codeListService = codeListService;
        _dialogHostService = dialogHostService;
        _messageService = messageService;
        _currentProjectService = currentProjectService;
        _validator = validator;
        _lookupStore = lookupStore;
        TermOptionsLoader = new TermOptionsAsyncLoader(codeListService);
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
    }

    private void TermDtoOnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not TermDto termDto || e.PropertyName == nameof(TermDto.IsSelected))
            return;

        if (!HasChanges)
            HasChanges = true;

        switch (e.PropertyName)
        {
            case nameof(TermDto.CodeListUniqueId):
                HandleCodeListUniqueIdChanged(termDto);
                break;
            case nameof(TermDto.IsNameDuplicate):
                HandleIsNameDuplicateChanged(termDto);
                break;
            case nameof(TermDto.Name):
                HandleNameChanged(termDto);
                break;
            case nameof(TermDto.DecodedValue):
                UpdateDecodedValueConsistent(_sourceCache.Items);
                break;
            case nameof(TermDto.Order):
                _sourceCache.AddOrUpdate(termDto);
                break;
            case nameof(TermDto.DecodedValueConsistent):
                HandleDecodedValueConsistentChanged(termDto);
                break;
        }
    }

    private void HandleDecodedValueConsistentChanged(TermDto termDto)
    {
        Observable.StartAsync(async () =>
        {
            await _validator.ValidateDtoAsync(termDto, "DecodedValue");
        });
    }

    private void HandleCodeListUniqueIdChanged(TermDto termDto)
    {
        var codeListUniqueId = termDto.CodeListUniqueId;
        if (!string.IsNullOrWhiteSpace(codeListUniqueId))
        {
            _lookupStore.CodeListsByUniqueId.TryGetValue(codeListUniqueId, out CodeList? codeList);
            if (codeList != null)
            {
                termDto.CodeList = codeList;
                termDto.CodeListId = codeList.Id;
            }
            else
            {
                termDto.CodeList = null;
                termDto.CodeListId = 0;
            }
        }

        if(!string.IsNullOrWhiteSpace(termDto.Name))
            termDto.Name = string.Empty;
        Observable.StartAsync(async () =>
        {
            await _validator.ValidateDtoAsync(termDto, "CodeListUniqueId");
            _sourceCache.AddOrUpdate(termDto);
        });
        MarkDuplicates();
    }

    private void HandleIsNameDuplicateChanged(TermDto termDto)
    {
        Observable.StartAsync(async () =>
        {
            await _validator.ValidateDtoAsync(termDto, "Name");
            _sourceCache.AddOrUpdate(termDto);
        });
    }

    private void HandleNameChanged(TermDto termDto)
    {
        Observable.StartAsync(async () =>
        {
            var codeListTerm = await _codeListService.GetCodeListTermByCodeAsync(
                termDto.CodeList?.Code,
                termDto.Name);
            if (codeListTerm != null)
            {
                termDto.Code = codeListTerm.Code;
                termDto.DecodedValue = codeListTerm.DecodedValue;
            }
            else
            {
                termDto.Code = string.Empty;
                termDto.DecodedValue = string.Empty;
            }
            MarkDuplicates();
            await _validator.ValidateDtoAsync(termDto,"Name");
            _sourceCache.AddOrUpdate(termDto);
        });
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
        var list = await Task.Run(async () =>
        {
            var terms = await _termService.GetAllTermDtosAsync();
            cancellationToken.ThrowIfCancellationRequested();
            UpdateDecodedValueConsistent(terms);
            foreach (var termDto in terms)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await _validator.ValidateDtoAsync(termDto);
            }

            return terms;
        }, cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();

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
            { "Title", "Delete Term" },
            { "Message", $"Are you sure you want to delete term {termDto.Name}?" }
        });
        if (result.Result != DialogButtonResult.OK)
            return;

        await _termService.DeleteTermAsync(termDto);
        UnregisterTermDtoPropertyChanged(termDto);
        _sourceCache.Edit(o =>
        {
            o.Remove(termDto);
        });
        MarkDuplicates();
        UpdateDecodedValueConsistent(_sourceCache.Items);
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
            { "Title", "Delete Selected Terms" },
            { "Message", $"Are you sure you want to delete {selectedTerms.Count} selected term(s)?" }
        });
        if (result.Result != DialogButtonResult.OK)
            return;

        foreach (var term in selectedTerms)
        {
            await _termService.DeleteTermAsync(term);
            UnregisterTermDtoPropertyChanged(term);
        }

        _sourceCache.Remove(selectedTerms);
        MarkDuplicates();
        UpdateDecodedValueConsistent(_sourceCache.Items);
        _messageService.Success($"{selectedTerms.Count} term(s) deleted successfully.");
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
        await _validator.ValidateDtoAsync(termDto);
        _sourceCache.AddOrUpdate(termDto);
        ScrollTarget = termDto;
    }
    
    [RelayCommand]
    private async Task SaveAsync()
    {
        var changedTerms = Terms.Where(term => term.HasChanged).ToList();
        if (changedTerms.Count == 0)
            return;

        await _termService.SaveTermsAsync(changedTerms);
        _messageService.Success("Terms saved successfully.");
        await LoadTermsAsync();
        HasChanges = false;
    }
    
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
        if (!string.Equals(e.Column.Header?.ToString(), "Term", StringComparison.Ordinal))
            return;
        if (e.Row.DataContext is not TermDto termDto)
            return;

        TermOptionsLoader.CodeListCode = termDto.CodeList?.Code;
        TermOptionsLoader.CodeListReference = null;
    }

    [RelayCommand]
    private async Task EditTermsAsync(TermDto? term)
    {
        var codeList = term?.CodeList;
        if (codeList == null)
            return;

        var codeListDto = new CodeListDto
        {
            Id = codeList.Id,
            UniqueId = codeList.UniqueId,
            Name = codeList.Name,
            Code = codeList.Code,
            Type = codeList.Type,
            Terminology = codeList.Terminology,
            CommentId = codeList.CommentId,
            Comment = codeList.Comment,
            CommentUniqueId = codeList.CommentUniqueId,
            DeveloperNotes = codeList.DeveloperNotes,
            ProjectId = codeList.ProjectId,
            CdiscDataType = codeList.CdiscDataType
        };

        var result = await _dialogHostService.ShowDialogAsync("EditTermsDialog", new DialogParameters
        {
            { "Model", codeListDto }
        });
        if (result.Result == DialogButtonResult.Yes)
        {
            await LoadTermsAsync();
            _messageService.Success("Terms updated successfully.");
        }
    }

    private void MarkDuplicates()
    {
        _sourceCache.Items.MarkDuplicates(
            o => new {Name=o.Name,
                CodeListId=o.CodeListUniqueId},
            (term, isDuplicate) => term.IsNameDuplicate = isDuplicate,
            key => !string.IsNullOrWhiteSpace(key.Name) && !string.IsNullOrWhiteSpace(key.CodeListId));
    }
    
    
    
    public override async Task OnNavigatedToAsync(NavigationContext navigationContext)
    {
        await base.OnNavigatedToAsync(navigationContext);
        _activeProjectRefresh?.Dispose();
        _activeProjectRefresh = RegisterActiveProjectRefresh(RefreshForCurrentProjectAsync);

        if (!ProjectDataLoadCompleted)
        {
            Dispatcher.UIThread.Post(() => RefreshForCurrentProjectAsync(CancellationToken.None).AwaitWithOpt());
            return;
        }

        foreach (var termDto in _sourceCache.Items)
        {
            UnregisterTermDtoPropertyChanged(termDto);
            RegisterTermDtoPropertyChanged(termDto);
        }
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
        _activeProjectRefresh?.Dispose();
        _activeProjectRefresh = null;
        await base.OnNavigatedFromAsync(navigationContext);
        if(HasChanges)
        {
            var changedTerms = Terms.Where(term => term.HasChanged).ToList();
            if (changedTerms.Count > 0)
            {
                await _termService.SaveTermsAsync(changedTerms);
                _messageService.Success("Terms saved successfully.");
            }
        }
        UnregisterAllTermDtoPropertyChanged();
    }
}
