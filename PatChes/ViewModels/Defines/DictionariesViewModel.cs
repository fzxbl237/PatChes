using AsyncNavigation;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Reactive.Linq;
using System.Threading;
using System.Threading.Tasks;
using AtomUI.Desktop.Controls;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Threading;
using PatChes.Constants;
using PatChes.Controls.DataGrid;
using PatChes.Extensions;
using PatChes.Models;
using PatChes.Models.Dto;
using PatChes.Models.Enums;
using PatChes.Services;
using PatChes.Services.Interface;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FluentValidation;
using AsyncNavigation.Abstractions;
using AsyncNavigation.Core;
using NavigationContext = AsyncNavigation.NavigationContext;

namespace PatChes.ViewModels.Defines;

public partial class DictionariesViewModel : ConfirmNavigationViewModelBase, IDataGridDynamicEditorProvider
{
    private readonly IDictionaryService _dictionaryService;
    private readonly IMessageService _messageService;
    private readonly INotificationService _notificationService;
    private readonly IDialogHostService _dialogHostService;
    private readonly PatChes.Services.IDialogService _dialogService;
    private readonly ICurrentProjectService _currentProjectService;
    private readonly IValidator<DictionaryDto> _validator;
    private readonly IReferenceDeletionService _referenceDeletionService;

    [ObservableProperty]
    private bool _hasChanges;

    [ObservableProperty]
    private string? _searchText;

    [ObservableProperty]
    private DictionaryDto? _scrollTarget;

    [ObservableProperty]
    private bool _isErrorOnly;

    [ObservableProperty]
    private AvaloniaList<string> _dataTypeOptions = [.. ConstantOptions.DataTypes];

    [ObservableProperty]
    private AvaloniaList<AutoCompleteOption> _dictionaryNameOptions = [];

    private readonly List<DictionaryDto> _allDictionaries = [];
    private readonly DuplicateKeyTracker<DictionaryDto, string> _uniqueIdDuplicates = new(
        static dictionary => dictionary.UniqueId?.Trim() ?? string.Empty,
        static dictionary => dictionary.IsUniqueIdDuplicate,
        static (dictionary, isDuplicate) => dictionary.IsUniqueIdDuplicate = isDuplicate,
        static key => key.Length > 0,
        StringComparer.OrdinalIgnoreCase);
    private readonly DuplicateKeyTracker<DictionaryDto, string> _nameDuplicates = new(
        static dictionary => dictionary.Name?.Trim() ?? string.Empty,
        static dictionary => dictionary.IsNameDuplicate,
        static (dictionary, isDuplicate) => dictionary.IsNameDuplicate = isDuplicate,
        static key => key.Length > 0,
        StringComparer.OrdinalIgnoreCase);
    private readonly DuplicateKeyTracker<DictionaryDto, string> _dictionaryNameDuplicates = new(
        static dictionary => dictionary.DictionaryName?.Trim() ?? string.Empty,
        static dictionary => dictionary.IsDictionaryNameDuplicate,
        static (dictionary, isDuplicate) => dictionary.IsDictionaryNameDuplicate = isDuplicate,
        static key => key.Length > 0,
        StringComparer.OrdinalIgnoreCase);
    private IDisposable? _activeProjectRefresh;
    public AvaloniaList<DictionaryDto> Dictionaries { get; } = [];

    public DictionariesViewModel(
        IDictionaryService dictionaryService,
        IMessageService messageService,
        INotificationService notificationService,
        IDialogHostService dialogHostService,
        PatChes.Services.IDialogService dialogService,
        ICurrentProjectService currentProjectService,
        IValidator<DictionaryDto> validator,
        IReferenceDeletionService referenceDeletionService)
    {
        _dictionaryService = dictionaryService;
        _messageService = messageService;
        _notificationService = notificationService;
        _dialogHostService = dialogHostService;
        _dialogService = dialogService;
        _currentProjectService = currentProjectService;
        _validator = validator;
        _referenceDeletionService = referenceDeletionService;

    }

    partial void OnIsErrorOnlyChanged(bool value) => RefreshDictionaries();

    private void RefreshDictionaries()
    {
        Dictionaries.Clear();
        Dictionaries.AddRange(_allDictionaries
            .Where(dictionary => !IsErrorOnly || dictionary.HasErrors)
            .OrderBy(dictionary => dictionary.UniqueId, StringComparer.OrdinalIgnoreCase));
    }

    private void DictionaryDtoOnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not DictionaryDto dictionaryDto || string.IsNullOrWhiteSpace(e.PropertyName))
            return;

        if (e.PropertyName == nameof(DictionaryDto.HasChanged))
            return;

        if (e.PropertyName == nameof(DictionaryDto.IsReferenced))
        {
            SchedulePropertyValidation(dictionaryDto, nameof(DictionaryDto.IsReferenced), ct =>
                _validator.ValidateDtoAsync(dictionaryDto, ct, nameof(DictionaryDto.UniqueId)));
            return;
        }

        if (e.PropertyName == nameof(DictionaryDto.HasErrors))
        {
            RefreshDictionaries();
            return;
        }

        if (e.PropertyName is not (
                nameof(DictionaryDto.UniqueId) or
                nameof(DictionaryDto.Name) or
                nameof(DictionaryDto.DataType) or
                nameof(DictionaryDto.DictionaryName) or
                nameof(DictionaryDto.Version)))
        {
            return;
        }

        var propertyName = e.PropertyName!;
        List<DictionaryDto>? uniqueIdChanged = null;
        List<DictionaryDto>? nameChanged = null;
        List<DictionaryDto>? dictionaryNameChanged = null;
        switch (propertyName)
        {
            case nameof(DictionaryDto.UniqueId):
                uniqueIdChanged = _uniqueIdDuplicates.Update(dictionaryDto);
                MarkValidationDirtySiblings(uniqueIdChanged, dictionaryDto);
                break;
            case nameof(DictionaryDto.Name):
                nameChanged = _nameDuplicates.Update(dictionaryDto);
                MarkValidationDirtySiblings(nameChanged, dictionaryDto);
                break;
            case nameof(DictionaryDto.DictionaryName):
                dictionaryNameChanged = _dictionaryNameDuplicates.Update(dictionaryDto);
                MarkValidationDirtySiblings(dictionaryNameChanged, dictionaryDto);
                break;
        }

        SchedulePropertyValidation(dictionaryDto, propertyName, async ct =>
        {
            switch (propertyName)
            {
                case nameof(DictionaryDto.UniqueId):
                    await _validator.ValidateDtoAsync(dictionaryDto, ct, nameof(DictionaryDto.UniqueId));
                    await RevalidateDuplicateChangesAsync(uniqueIdChanged, null, null, dictionaryDto, ct);
                    break;
                case nameof(DictionaryDto.Name):
                    await _validator.ValidateDtoAsync(dictionaryDto, ct, nameof(DictionaryDto.Name));
                    await RevalidateDuplicateChangesAsync(null, nameChanged, null, dictionaryDto, ct);
                    break;
                case nameof(DictionaryDto.DictionaryName):
                    // DictionaryName 变了，Version 的标准写法判断也跟着变，两个一起校验。
                    await _validator.ValidateDtoAsync(dictionaryDto, ct, nameof(DictionaryDto.DictionaryName), nameof(DictionaryDto.Version));
                    await RevalidateDuplicateChangesAsync(null, null, dictionaryNameChanged, dictionaryDto, ct);
                    break;
                case nameof(DictionaryDto.Version):
                    await _validator.ValidateDtoAsync(dictionaryDto, ct, nameof(DictionaryDto.Version));
                    break;
            }
        });

        dictionaryDto.HasChanged = true;
        HasChanges = true;
    }

    private void RegisterDictionaryDtoPropertyChanged(DictionaryDto dictionaryDto)
    {
        dictionaryDto.PropertyChanged += DictionaryDtoOnPropertyChanged;
    }

    private void UnregisterDictionaryDtoPropertyChanged(DictionaryDto dictionaryDto)
    {
        dictionaryDto.PropertyChanged -= DictionaryDtoOnPropertyChanged;
    }

    [RelayCommand]
    private async Task AddDictionaryAsync()
    {
        var result = await _dialogService.ShowAddDictionaryModelAsync();
        if (result.Result != DialogButtonResult.Yes ||
            !result.Parameters.TryGetValue<DictionaryDto>("Model", out var dictionary) ||
            _currentProjectService.CurrentProject == null)
            return;

        var inserted = await _dictionaryService.InsertDictionaryAsync(dictionary);
        var insertedDto = inserted.ToDto();
        RegisterDictionaryDtoPropertyChanged(insertedDto);
        _allDictionaries.Add(insertedDto);
        var uniqueIdChanged = _uniqueIdDuplicates.Add(insertedDto);
        var nameChanged = _nameDuplicates.Add(insertedDto);
        var dictNameChanged = _dictionaryNameDuplicates.Add(insertedDto);
        await _validator.ValidateDtoAsync(insertedDto);
        await RevalidateDuplicateChangesAsync(uniqueIdChanged, nameChanged, dictNameChanged, insertedDto);
        await PersistUnaffectedValidationSiblingsAsync(
            uniqueIdChanged.Concat(nameChanged).Concat(dictNameChanged),
            _dictionaryService.SaveDictionariesAsync,
            insertedDto);
        RefreshDictionaries();
        ScrollTarget = insertedDto;
        _messageService.Success("Dictionary added successfully.");
    }

    [RelayCommand]
    private async Task EditDictionaryAsync(DictionaryDto dictionary)
    {
        var result = await _dialogService.ShowEditDictionaryModelAsync(dictionary);
        if (result.Result != DialogButtonResult.Yes ||
            !result.Parameters.TryGetValue<DictionaryDto>("Model", out var model) ||
            _currentProjectService.CurrentProject == null)
            return;

        var updated = await _dictionaryService.UpdateDictionaryAsync(model);
        var updatedDto = updated.ToDto();
        updatedDto.IsReferenced = dictionary.IsReferenced;
        UnregisterDictionaryDtoPropertyChanged(dictionary);
        RegisterDictionaryDtoPropertyChanged(updatedDto);
        var index = _allDictionaries.IndexOf(dictionary);
        if (index >= 0)
            _allDictionaries[index] = updatedDto;
        var uniqueIdChanged = _uniqueIdDuplicates.Replace(dictionary, updatedDto);
        var nameChanged = _nameDuplicates.Replace(dictionary, updatedDto);
        var dictNameChanged = _dictionaryNameDuplicates.Replace(dictionary, updatedDto);
        await _validator.ValidateDtoAsync(updatedDto);
        await RevalidateDuplicateChangesAsync(uniqueIdChanged, nameChanged, dictNameChanged, updatedDto);
        await PersistUnaffectedValidationSiblingsAsync(
            uniqueIdChanged.Concat(nameChanged).Concat(dictNameChanged),
            _dictionaryService.SaveDictionariesAsync,
            updatedDto);
        RefreshDictionaries();
        HasChanges = _allDictionaries.Any(item => item.HasChanged);
        _messageService.Success("Dictionary updated successfully.");
    }

    [RelayCommand]
    private async Task DeleteAsync(DictionaryDto dictionary)
    {
        var clearReferences = await _referenceDeletionService.ConfirmReferenceDeletionAsync(
            $"Delete dictionary {dictionary.UniqueId}?",
            "Dictionary",
            await _dictionaryService.ConfirmDictionaryReferenceAsync(dictionary));
        if (clearReferences == null)
            return;

        await _dictionaryService.DeleteDictionaryAsync(dictionary, clearReferences.Value);
        UnregisterDictionaryDtoPropertyChanged(dictionary);
        _allDictionaries.Remove(dictionary);
        var uniqueIdChanged = _uniqueIdDuplicates.Remove(dictionary);
        var nameChanged = _nameDuplicates.Remove(dictionary);
        var dictNameChanged = _dictionaryNameDuplicates.Remove(dictionary);
        await RevalidateDuplicateChangesAsync(uniqueIdChanged, nameChanged, dictNameChanged);
        await PersistUnaffectedValidationSiblingsAsync(
            uniqueIdChanged.Concat(nameChanged).Concat(dictNameChanged),
            _dictionaryService.SaveDictionariesAsync);
        RefreshDictionaries();
        HasChanges = _allDictionaries.Any(item => item.HasChanged);
        _messageService.Success("Dictionary deleted successfully.");
    }

    [RelayCommand]
    private async Task DeleteSelectedAsync(IReadOnlyList<object>? selectedItems)
    {
        var selectedDictionaries = selectedItems?.OfType<DictionaryDto>().ToList() ?? [];
        if (selectedDictionaries.Count == 0)
        {
            _messageService.Info("Please select at least one dictionary to delete.");
            return;
        }

        var result = await _dialogHostService.ShowDialogAsync("ConfirmDialog", new DialogParameters
        {
            { "Title", UiText.Get(UiTextKey.DeleteSelectedDictionariesTitle) },
            { "Message", string.Format(UiText.Get(UiTextKey.DeleteSelectedDictionariesMessage), selectedDictionaries.Count) }
        });
        if (result.Result != DialogButtonResult.OK)
            return;

        await _dictionaryService.DeleteDictionariesAsync(selectedDictionaries);
        foreach (var dictionary in selectedDictionaries)
        {
            UnregisterDictionaryDtoPropertyChanged(dictionary);
            _allDictionaries.Remove(dictionary);
        }

        var uniqueIdChanged = _uniqueIdDuplicates.RemoveRange(selectedDictionaries);
        var nameChanged = _nameDuplicates.RemoveRange(selectedDictionaries);
        var dictNameChanged = _dictionaryNameDuplicates.RemoveRange(selectedDictionaries);
        await RevalidateDuplicateChangesAsync(uniqueIdChanged, nameChanged, dictNameChanged);
        await PersistUnaffectedValidationSiblingsAsync(
            uniqueIdChanged.Concat(nameChanged).Concat(dictNameChanged),
            _dictionaryService.SaveDictionariesAsync);
        RefreshDictionaries();
        HasChanges = _allDictionaries.Any(item => item.HasChanged);
        _notificationService.Success($"{selectedDictionaries.Count} dictionary item(s) deleted successfully.");
    }

    [RelayCommand]
    private Task SaveAsync() => ExecuteSaveAsync(async () =>
    {
        var projectId = _currentProjectService.CurrentProject?.Id;
        var dataType = _currentProjectService.CdiscDataType;
        if (projectId is null)
            return;

        var snapshots = CaptureDirtySnapshots(_allDictionaries);
        if (snapshots.Count == 0)
        {
            HasChanges = false;
            return;
        }

        await _dictionaryService.SaveDictionariesAsync(snapshots.Select(static s => s.Dto).ToList());
        if (_currentProjectService.CurrentProject?.Id == projectId && _currentProjectService.CdiscDataType == dataType)
            HasChanges = CommitSavedSnapshots(snapshots, _allDictionaries);

        _messageService.Success("Dictionaries saved successfully.");
    });

    [RelayCommand]
    private async Task DiscardAsync()
    {
        if (!HasChanges || _currentProjectService.CurrentProject == null)
            return;

        await LoadDictionariesAsync();
        HasChanges = false;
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
        if (_allDictionaries.Count == 0)
            return;

        await ApplyReferencedFlagsAsync(_allDictionaries);
        foreach (var dictionaryDto in _allDictionaries)
            await _validator.ValidateDtoAsync(dictionaryDto, nameof(DictionaryDto.UniqueId));
    }

    private async Task ApplyReferencedFlagsAsync(IEnumerable<DictionaryDto> dictionaries)
    {
        var referencedIds = await _dictionaryService.GetReferencedDictionaryIdsAsync();
        foreach (var dictionaryDto in dictionaries)
            dictionaryDto.IsReferenced = referencedIds.Contains(dictionaryDto.Id);
    }

    public Task LoadDataAsync() => LoadDataAsync(CancellationToken.None);

    public async Task LoadDataAsync(CancellationToken cancellationToken)
    {
        if (_currentProjectService.CurrentProject == null)
            return;

        await LoadDictionariesAsync(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        await LoadDictionaryNameOptionsAsync(cancellationToken);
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
        foreach (var dictionaryDto in _allDictionaries)
            UnregisterDictionaryDtoPropertyChanged(dictionaryDto);

        return base.OnNavigatedFromAsync(navigationContext);
    }

    public Task LoadDictionariesAsync() => LoadDictionariesAsync(CancellationToken.None);

    public async Task LoadDictionariesAsync(CancellationToken cancellationToken)
    {
        var (list, uniqueIdSnapshot, nameSnapshot, dictNameSnapshot) = await Task.Run(async () =>
        {
            var dictionaries = await _dictionaryService.GetAllDictionaryDtosAsync();
            cancellationToken.ThrowIfCancellationRequested();
            await ApplyReferencedFlagsAsync(dictionaries);
            var idSnap = _uniqueIdDuplicates.BuildSnapshot(dictionaries);
            var nameSnap = _nameDuplicates.BuildSnapshot(dictionaries);
            var dictNameSnap = _dictionaryNameDuplicates.BuildSnapshot(dictionaries);
            foreach (var dictionaryDto in dictionaries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await _validator.ValidateDtoAsync(dictionaryDto);
            }

            return (dictionaries, idSnap, nameSnap, dictNameSnap);
        }, cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();
        CancelPendingPropertyValidations();
        _uniqueIdDuplicates.Adopt(uniqueIdSnapshot);
        _nameDuplicates.Adopt(nameSnapshot);
        _dictionaryNameDuplicates.Adopt(dictNameSnapshot);

        foreach (var dictionaryDto in _allDictionaries)
            UnregisterDictionaryDtoPropertyChanged(dictionaryDto);

        foreach (var dictionaryDto in list)
            RegisterDictionaryDtoPropertyChanged(dictionaryDto);

        _allDictionaries.Clear();
        _allDictionaries.AddRange(list);
        RefreshDictionaries();
        HasChanges = false;
    }

    public Task LoadDictionaryNameOptionsAsync() => LoadDictionaryNameOptionsAsync(CancellationToken.None);

    public async Task LoadDictionaryNameOptionsAsync(CancellationToken cancellationToken)
    {
        var names = await Task.Run(_dictionaryService.GetAllDictionaryNamesAsync, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        DictionaryNameOptions.Clear();
        DictionaryNameOptions.AddRange(names
            .Where(o => !string.IsNullOrWhiteSpace(o))
            .Select(o => new AutoCompleteOption
            {
                Header = o,
                Content = o
            }));
    }

    public async Task<Control?> CreateEditorAsync(
        DataGridDynamicEditorContext context,
        CancellationToken cancellationToken)
    {
        if (context.DataItem is not DictionaryDto dictionaryDto)
            return null;

        if (string.IsNullOrWhiteSpace(dictionaryDto.DictionaryName))
        {
            return new LineEdit
            {
                PlaceholderText = "Please input version"
            };
        }

        var versions = await _dictionaryService
            .GetDictionaryVersionsByDictionaryNameAsync(dictionaryDto.DictionaryName);
        cancellationToken.ThrowIfCancellationRequested();

        if (versions.Count == 0)
        {
            return new LineEdit
            {
                PlaceholderText = "Please input version"
            };
        }

        if (versions.Count <= 12)
        {
            return new AtomUI.Desktop.Controls.ComboBox
            {
                ItemsSource = versions,
                MaxDropDownHeight = 300
            };
        }

        return new AtomUI.Desktop.Controls.ComboBox
        {
            ItemsSource = versions,
            MaxDropDownHeight = 300
        };

        // return new AutoComplete
        // {
        //     MinimumPrefixLength = 0,
        //     IsPopupMatchSelectWidth = true,
        //     OptionsSource = versions.Select(version => new AutoCompleteOption
        //     {
        //         Header = version,
        //         Content = version
        //     })
        // };
    }

    private async Task RevalidateDuplicateChangesAsync(
        List<DictionaryDto>? uniqueIdChanged,
        List<DictionaryDto>? nameChanged,
        List<DictionaryDto>? dictionaryNameChanged,
        DictionaryDto? exclude = null,
        CancellationToken cancellationToken = default)
    {
        if (uniqueIdChanged != null)
        {
            foreach (var affected in uniqueIdChanged)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!ReferenceEquals(affected, exclude))
                    await _validator.ValidateDtoAsync(affected, cancellationToken, nameof(DictionaryDto.UniqueId));
            }
        }

        if (nameChanged != null)
        {
            foreach (var affected in nameChanged)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!ReferenceEquals(affected, exclude))
                    await _validator.ValidateDtoAsync(affected, cancellationToken, nameof(DictionaryDto.Name));
            }
        }

        if (dictionaryNameChanged != null)
        {
            foreach (var affected in dictionaryNameChanged)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!ReferenceEquals(affected, exclude))
                    await _validator.ValidateDtoAsync(affected, cancellationToken, nameof(DictionaryDto.DictionaryName));
            }
        }
    }
}
