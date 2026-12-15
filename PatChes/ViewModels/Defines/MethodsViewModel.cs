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
using Avalonia.Controls;
using Avalonia.Threading;
using PatChes.Constants;
using PatChes.Extensions;
using PatChes.Models;
using PatChes.Models.AutoCompleteOption;
using PatChes.Models.Dto;
using PatChes.Models.Enums;
using PatChes.Services;
using PatChes.Services.Interface;
using PatChes.ViewModels.Dialogs;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DynamicData;
using DynamicData.Binding;
using FluentValidation;
using AsyncNavigation.Abstractions;
using AsyncNavigation.Core;
using NavigationContext = AsyncNavigation.NavigationContext;

namespace PatChes.ViewModels.Defines;

public partial class MethodsViewModel : ConfirmNavigationViewModelBase
{
    private readonly IMessageService _messageService;
    private readonly INotificationService _notificationService;
    private readonly IMethodService _methodService;
    private readonly IVariableService _variableService;
    private readonly IValueLevelService _valueLevelService;
    private readonly IDocumentService _documentService;
    private readonly ICurrentProjectService _currentProjectService;
    private readonly IDialogHostService _dialogHostService;
    private readonly PatChes.Services.IDialogService _dialogService;
    private readonly IValidator<MethodDto> _validator;
    private readonly IReferenceDeletionService _referenceDeletionService;
    private readonly ILookupStore _lookupStore;

    [ObservableProperty]
    private bool _hasChanges;

    [ObservableProperty]
    private string? _searchText;

    [ObservableProperty]
    private MethodDto? _scrollTarget;

    [ObservableProperty]
    private bool _isErrorOnly;

    public DocumentOptionsAsyncLoader DocumentOptionsLoader { get; }
    
    [ObservableProperty] private AvaloniaList<string> _typeOptions = [.. ConstantOptions.MethodTypes];
    
    private readonly SourceCache<MethodDto, int> _sourceCache = new(o => o.Id);
    private readonly DuplicateKeyTracker<MethodDto, string> _uniqueIdDuplicates = new(
        static method => method.UniqueId?.Trim() ?? string.Empty,
        static method => method.IsUniqueIdDuplicate,
        static (method, isDuplicate) => method.IsUniqueIdDuplicate = isDuplicate,
        static key => key.Length > 0,
        StringComparer.OrdinalIgnoreCase);
    private readonly DuplicateKeyTracker<MethodDto, string> _nameDuplicates = new(
        static method => method.Name?.Trim() ?? string.Empty,
        static method => method.HasNameDuplicate,
        static (method, isDuplicate) => method.HasNameDuplicate = isDuplicate,
        static key => key.Length > 0,
        StringComparer.OrdinalIgnoreCase);
    private readonly ReadOnlyObservableCollection<MethodDto> _methods;
    private IDisposable? _activeProjectRefresh;
    public ReadOnlyObservableCollection<MethodDto> Methods => _methods;

    public MethodsViewModel(
        IMessageService messageService,
        INotificationService notificationService,
        IMethodService methodService,
        IVariableService variableService,
        IValueLevelService valueLevelService,
        IDocumentService documentService,
        ICurrentProjectService currentProjectService,
        IDialogHostService dialogHostService,
        PatChes.Services.IDialogService dialogService,
        IValidator<MethodDto> validator,
        IReferenceDeletionService referenceDeletionService,
        ILookupStore lookupStore)
    {
        _messageService = messageService;
        _notificationService = notificationService;
        _methodService = methodService;
        _variableService = variableService;
        _valueLevelService = valueLevelService;
        _documentService = documentService;
        _currentProjectService = currentProjectService;
        _dialogHostService = dialogHostService;
        _dialogService = dialogService;
        _validator = validator;
        _referenceDeletionService = referenceDeletionService;
        _lookupStore = lookupStore;
        DocumentOptionsLoader = new DocumentOptionsAsyncLoader(documentService);

        var filter = this.WhenValueChanged(t => t.SearchText)
            .Throttle(TimeSpan.FromMilliseconds(250))
            .Select(_ => BuildFilter());

        _sourceCache.Connect()
            .AutoRefresh(o => o.HasErrors)
            .Filter(filter)
            .ObserveOn(new SynchronizationContextScheduler(SynchronizationContext.Current!))
            .SortAndBind(out _methods, SortExpressionComparer<MethodDto>.Ascending(o => o.UniqueId ?? string.Empty)
                .ThenByAscending(o=>o.Name?? string.Empty))
            .DisposeMany()
            .Subscribe();
    }

    private void MethodDtoOnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not MethodDto methodDto || string.IsNullOrWhiteSpace(e.PropertyName))
            return;

        if (e.PropertyName is nameof(MethodDto.HasChanged) or nameof(MethodDto.IsSelected))
            return;

        if (e.PropertyName == nameof(MethodDto.IsReferenced))
        {
            SchedulePropertyValidation(methodDto, nameof(MethodDto.IsReferenced), async ct =>
            {
                await _validator.ValidateDtoAsync(methodDto, ct, nameof(MethodDto.UniqueId));
                _sourceCache.AddOrUpdate(methodDto);
            });
            return;
        }

        if (e.PropertyName is not (
                nameof(MethodDto.UniqueId) or
                nameof(MethodDto.Name) or
                nameof(MethodDto.Type) or
                nameof(MethodDto.Description) or
                nameof(MethodDto.DocumentUniqueId) or
                nameof(MethodDto.Pages) or
                nameof(MethodDto.ExpressionContext) or
                nameof(MethodDto.ExpressionCode)))
        {
            return;
        }

        var propertyName = e.PropertyName!;
        List<MethodDto>? uniqueIdChanged = null;
        List<MethodDto>? nameChanged = null;
        if (propertyName == nameof(MethodDto.UniqueId))
        {
            uniqueIdChanged = _uniqueIdDuplicates.Update(methodDto);
            MarkValidationDirtySiblings(uniqueIdChanged, methodDto);
        }
        else if (propertyName == nameof(MethodDto.Name))
        {
            nameChanged = _nameDuplicates.Update(methodDto);
            MarkValidationDirtySiblings(nameChanged, methodDto);
        }

        SchedulePropertyValidation(methodDto, propertyName, async ct =>
        {
            switch (propertyName)
            {
                case nameof(MethodDto.UniqueId):
                    await _validator.ValidateDtoAsync(methodDto, ct, nameof(MethodDto.UniqueId));
                    await RevalidateDuplicateChangesAsync(uniqueIdChanged, null, methodDto, ct);
                    break;
                case nameof(MethodDto.Name):
                    await _validator.ValidateDtoAsync(methodDto, ct, nameof(MethodDto.Name));
                    await RevalidateDuplicateChangesAsync(null, nameChanged, methodDto, ct);
                    break;
                case nameof(MethodDto.Type):
                    await _validator.ValidateDtoAsync(methodDto, ct, nameof(MethodDto.Type));
                    break;
                case nameof(MethodDto.Description):
                    await _validator.ValidateDtoAsync(methodDto, ct, nameof(MethodDto.Description));
                    break;
                case nameof(MethodDto.DocumentUniqueId):
                    ApplyDocument(methodDto, methodDto.DocumentUniqueId);
                    await _validator.ValidateDtoAsync(methodDto, ct, nameof(MethodDto.Pages), nameof(MethodDto.DocumentUniqueId));
                    break;
                case nameof(MethodDto.Pages):
                    await _validator.ValidateDtoAsync(methodDto, ct, nameof(MethodDto.Pages), nameof(MethodDto.DocumentUniqueId));
                    break;
                default:
                    return;
            }

            _sourceCache.AddOrUpdate(methodDto);
        });

        methodDto.HasChanged = true;
        HasChanges = true;
    }

    private void RegisterMethodDtoPropertyChanged(MethodDto methodDto)
    {
        methodDto.PropertyChanged += MethodDtoOnPropertyChanged;
    }

    private void UnregisterMethodDtoPropertyChanged(MethodDto methodDto)
    {
        methodDto.PropertyChanged -= MethodDtoOnPropertyChanged;
    }

    partial void OnIsErrorOnlyChanged(bool value) => _sourceCache.Refresh();

    private Func<MethodDto, bool> BuildFilter()
    {
        var searchFilter = SearchFilterExtensions.BuildSearchFilter<MethodDto>(
            SearchText,
            x => x.UniqueId,
            x => x.Name,
            x => x.Type,
            x => x.Description,
            x => x.ExpressionContext,
            x => x.ExpressionCode,
            x => x.Pages,
            x => x.DocumentUniqueId);
        return method => (!IsErrorOnly || method.HasErrors) && searchFilter(method);
    }
    
    public Task LoadMethodsAsync() => LoadMethodsAsync(CancellationToken.None);

    public async Task LoadMethodsAsync(CancellationToken cancellationToken)
    {
        var (list, uniqueIdSnapshot, nameSnapshot) = await Task.Run(async () =>
        {
            var methods = await _methodService.GetAllMethodDtosAsync();
            cancellationToken.ThrowIfCancellationRequested();
            await ApplyReferencedFlagsAsync(methods);
            var idSnap = _uniqueIdDuplicates.BuildSnapshot(methods);
            var nameSnap = _nameDuplicates.BuildSnapshot(methods);
            foreach (var methodDto in methods)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await _validator.ValidateDtoAsync(methodDto);
            }

            return (methods, idSnap, nameSnap);
        }, cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();
        CancelPendingPropertyValidations();
        _uniqueIdDuplicates.Adopt(uniqueIdSnapshot);
        _nameDuplicates.Adopt(nameSnapshot);

        foreach (var methodDto in _sourceCache.Items)
            UnregisterMethodDtoPropertyChanged(methodDto);

        foreach (var methodDto in list)
            RegisterMethodDtoPropertyChanged(methodDto);

        _sourceCache.Edit(o =>
        {
            o.Clear();
            o.AddOrUpdate(list);
        });
        HasChanges = false;
    }

    private async Task RevalidateDuplicateChangesAsync(
        List<MethodDto>? uniqueIdChanged,
        List<MethodDto>? nameChanged,
        MethodDto? exclude = null,
        CancellationToken cancellationToken = default)
    {
        if (uniqueIdChanged != null)
        {
            foreach (var affected in uniqueIdChanged)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!ReferenceEquals(affected, exclude))
                    await _validator.ValidateDtoAsync(affected, cancellationToken, nameof(MethodDto.UniqueId));
            }
        }

        if (nameChanged != null)
        {
            foreach (var affected in nameChanged)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!ReferenceEquals(affected, exclude))
                    await _validator.ValidateDtoAsync(affected, cancellationToken, nameof(MethodDto.Name));
            }
        }
    }

    [RelayCommand]
    private async Task AddDocumentAsync(MethodDto methodDto)
    {
        var result = await _dialogService.ShowAddDocumentModelAsync(new DocumentDto());
        if (result.Result != DialogButtonResult.Yes ||
            !result.Parameters.TryGetValue<DocumentDto>("Model", out var documentDto))
            return;

        var inserted = await _documentService.InsertDocumentAsync(documentDto);
        methodDto.Document = inserted.ToEntity();
        methodDto.DocumentId = inserted.Id;
        methodDto.DocumentUniqueId = inserted.UniqueId;
    }

    [RelayCommand]
    private async Task EditDocumentAsync(MethodDto methodDto)
    {
        if (methodDto.Document == null)
            return;

        var result = await _dialogService.ShowEditDocumentModelAsync(methodDto.Document.ToDto());
        if (result.Result != DialogButtonResult.Yes ||
            !result.Parameters.TryGetValue<DocumentDto>("Model", out var documentDto))
            return;

        await _documentService.UpdateDocumentAsync(documentDto);
        methodDto.Document = documentDto.ToEntity();
        methodDto.DocumentId = documentDto.Id;
        methodDto.DocumentUniqueId = documentDto.UniqueId;
    }

    private void ApplyDocument(MethodDto methodDto, string? documentUniqueId)
    {
        if (documentUniqueId == methodDto.Document?.UniqueId) return;
        if (string.IsNullOrWhiteSpace(documentUniqueId) ||
            !_lookupStore.DocumentsByUniqueId.TryGetValue(documentUniqueId, out var document))
        {
            methodDto.Document = null;
            methodDto.DocumentId = 0;
            return;
        }

        methodDto.Document = document;
        methodDto.DocumentId = document.Id;
        methodDto.DocumentUniqueId = document.UniqueId;
    }

    [RelayCommand]
    private async Task AddMethodAsync()
    {
        if (_currentProjectService.CurrentProject == null)
            return;

        var dto = new MethodDto
        {
            ProjectId = _currentProjectService.CurrentProject.Id,
            CdiscDataType = _currentProjectService.CdiscDataType,
        };

        var result = await _dialogService.ShowAddMethodModelAsync(dto);
        if (result.Result != DialogButtonResult.Yes ||
            !result.Parameters.TryGetValue<MethodDto>("Model", out var method))
            return;
        var methodDto = await _methodService.InsertMethodAsync(method.ToEntity());

        RegisterMethodDtoPropertyChanged(methodDto);
        _sourceCache.AddOrUpdate(methodDto);
        var uniqueIdChanged = _uniqueIdDuplicates.Add(methodDto);
        var nameChanged = _nameDuplicates.Add(methodDto);
        await _validator.ValidateDtoAsync(methodDto);
        await RevalidateDuplicateChangesAsync(uniqueIdChanged, nameChanged, methodDto);
        await PersistUnaffectedValidationSiblingsAsync(
            uniqueIdChanged.Concat(nameChanged),
            _methodService.SaveMethodsAsync,
            methodDto);
        ScrollTarget = methodDto;
        //HasChanges = true;
    }

    [RelayCommand]
    private async Task EditMethodAsync(MethodDto methodDto)
    {
        if (_currentProjectService.CurrentProject == null)
            return;
        
        var result = await _dialogService.ShowEditMethodModelAsync(methodDto.CopyForEdit());
        if (result.Result != DialogButtonResult.Yes ||
            !result.Parameters.TryGetValue<MethodDto>("Model", out var editedMethod))
            return;

        await _methodService.UpdateMethodAsync(editedMethod);
        UnregisterMethodDtoPropertyChanged(methodDto);
        RegisterMethodDtoPropertyChanged(editedMethod);
        _sourceCache.AddOrUpdate(editedMethod);
        var uniqueIdChanged = _uniqueIdDuplicates.Replace(methodDto, editedMethod);
        var nameChanged = _nameDuplicates.Replace(methodDto, editedMethod);
        await _validator.ValidateDtoAsync(editedMethod);
        await RevalidateDuplicateChangesAsync(uniqueIdChanged, nameChanged, editedMethod);
        await PersistUnaffectedValidationSiblingsAsync(
            uniqueIdChanged.Concat(nameChanged),
            _methodService.SaveMethodsAsync,
            editedMethod);
        HasChanges = _sourceCache.Items.Any(item => item.HasChanged);
        //HasChanges = true;
    }

    [RelayCommand]
    private async Task AssignMethodVariablesAsync(MethodDto methodDto)
    {
        if (methodDto.Id == 0 || string.IsNullOrWhiteSpace(methodDto.UniqueId))
        {
            _messageService.Error("Please save the method before assigning variables.");
            return;
        }

        var result = await _dialogHostService.ShowDialogAsync("AssignVariablesDialog", new DialogParameters());
        if (result.Result != DialogButtonResult.Yes ||
            !result.Parameters.TryGetValue<List<int>>("VariableIds", out var variableIds))
        {
            return;
        }

        var assignedCount = await _variableService.AssignMethodToVariablesAsync(
            methodDto.Id,
            methodDto.UniqueId,
            variableIds);
        _notificationService.Success($"Assigned method to {assignedCount} variable(s).");
    }

    [RelayCommand]
    private async Task AssignMethodValueLevelsAsync(MethodDto methodDto)
    {
        if (methodDto.Id == 0 || string.IsNullOrWhiteSpace(methodDto.UniqueId))
        {
            _messageService.Error("Please save the method before assigning value levels.");
            return;
        }

        var result = await _dialogHostService.ShowDialogAsync("AssignValueLevelsDialog", new DialogParameters());
        if (result.Result != DialogButtonResult.Yes ||
            !result.Parameters.TryGetValue<List<int>>("ValueLevelIds", out var valueLevelIds))
        {
            return;
        }

        var assignedCount = await _valueLevelService.AssignMethodToValueLevelsAsync(
            methodDto.Id,
            methodDto.UniqueId,
            valueLevelIds);
        _notificationService.Success($"Assigned method to {assignedCount} value level(s).");
    }

    [RelayCommand]
    private async Task DeleteAsync(MethodDto methodDto)
    {
        var clearReferences = await _referenceDeletionService.ConfirmReferenceDeletionAsync(
            $"Delete method {methodDto.Name}?",
            "Method",
            await _methodService.ConfirmMethodReferenceAsync(methodDto));
        if (clearReferences == null)
            return;

        await _methodService.DeleteMethodAsync(methodDto, clearReferences.Value);
        UnregisterMethodDtoPropertyChanged(methodDto);
        _sourceCache.Remove(methodDto);
        var uniqueIdChanged = _uniqueIdDuplicates.Remove(methodDto);
        var nameChanged = _nameDuplicates.Remove(methodDto);
        await RevalidateDuplicateChangesAsync(uniqueIdChanged, nameChanged);
        await PersistUnaffectedValidationSiblingsAsync(uniqueIdChanged.Concat(nameChanged), _methodService.SaveMethodsAsync);
        HasChanges = _sourceCache.Items.Any(item => item.HasChanged);
        //HasChanges = true;
        _messageService.Success("Method deleted successfully.");
    }

    [RelayCommand]
    private async Task DeleteSelectedAsync(IReadOnlyList<object>? selectedItems)
    {
        var selectedMethods = selectedItems?.OfType<MethodDto>().ToList() ?? [];
        if (selectedMethods.Count == 0)
        {
            _messageService.Info("Please select at least one method to delete.");
            return;
        }

        var result = await _dialogHostService.ShowDialogAsync("ConfirmDialog", new DialogParameters
        {
            { "Title", UiText.Get(UiTextKey.DeleteSelectedMethodsTitle) },
            { "Message", string.Format(UiText.Get(UiTextKey.DeleteSelectedMethodsMessage), selectedMethods.Count) }
        });
        if (result.Result != DialogButtonResult.OK)
            return;

        await _methodService.DeleteMethodsAsync(selectedMethods);
        foreach (var method in selectedMethods)
            UnregisterMethodDtoPropertyChanged(method);

        _sourceCache.Remove(selectedMethods);
        var uniqueIdChanged = _uniqueIdDuplicates.RemoveRange(selectedMethods);
        var nameChanged = _nameDuplicates.RemoveRange(selectedMethods);
        await RevalidateDuplicateChangesAsync(uniqueIdChanged, nameChanged);
        await PersistUnaffectedValidationSiblingsAsync(uniqueIdChanged.Concat(nameChanged), _methodService.SaveMethodsAsync);
        HasChanges = _sourceCache.Items.Any(item => item.HasChanged);
        _notificationService.Success($"{selectedMethods.Count} method(s) deleted successfully.");
    }

    [RelayCommand]
    private Task SaveAsync() => ExecuteSaveAsync(async () =>
    {
        var projectId = _currentProjectService.CurrentProject?.Id;
        var dataType = _currentProjectService.CdiscDataType;
        if (projectId is null)
            return;

        var snapshots = CaptureDirtySnapshots(_sourceCache.Items);
        if (snapshots.Count == 0)
        {
            HasChanges = false;
            return;
        }

        await _methodService.SaveMethodsAsync(snapshots.Select(static s => s.Dto).ToList());
        if (_currentProjectService.CurrentProject?.Id == projectId && _currentProjectService.CdiscDataType == dataType)
            HasChanges = CommitSavedSnapshots(snapshots, _sourceCache.Items, _sourceCache);

        _messageService.Success("Methods saved successfully.");
    });

    [RelayCommand]
    private async Task DiscardAsync()
    {
        if (!HasChanges || _currentProjectService.CurrentProject == null)
            return;

        await LoadMethodsAsync();
    }

    public override async Task OnNavigatedToAsync(NavigationContext navigationContext)
    {
        await base.OnNavigatedToAsync(navigationContext);
        _activeProjectRefresh?.Dispose();
        _activeProjectRefresh = RegisterActiveProjectRefresh(RefreshForCurrentProjectAsync);

    }

    private Task RefreshForCurrentProjectAsync(CancellationToken cancellationToken)
        => RefreshProjectDataAsync(LoadDataAsync, cancellationToken);

    private async Task RefreshReferencedFlagsAsync()
    {
        if (_sourceCache.Count == 0)
            return;

        await ApplyReferencedFlagsAsync(_sourceCache.Items);
        foreach (var methodDto in _sourceCache.Items)
            await _validator.ValidateDtoAsync(methodDto, nameof(MethodDto.UniqueId));
    }

    private async Task ApplyReferencedFlagsAsync(IEnumerable<MethodDto> methods)
    {
        var referencedIds = await _methodService.GetReferencedMethodIdsAsync();
        foreach (var methodDto in methods)
            methodDto.IsReferenced = referencedIds.Contains(methodDto.Id);
    }

    public Task LoadDataAsync() => LoadDataAsync(CancellationToken.None);

    public async Task LoadDataAsync(CancellationToken cancellationToken)
    {
        if (_currentProjectService.CurrentProject == null)
            return;

        await LoadMethodsAsync(cancellationToken);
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

    public override Task OnNavigatedFromAsync(NavigationContext navigationContext)
    {
        foreach (var methodDto in _sourceCache.Items)
            UnregisterMethodDtoPropertyChanged(methodDto);

        return base.OnNavigatedFromAsync(navigationContext);
    }
    
}
