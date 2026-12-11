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
            Observable.StartAsync(() => _validator.ValidateDtoAsync(dictionaryDto, nameof(DictionaryDto.UniqueId)));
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

        Observable.StartAsync(async () =>
        {
            switch (e.PropertyName)
            {
                case nameof(DictionaryDto.UniqueId):
                {
                    var changed = MarkDuplicates(_allDictionaries);
                    await _validator.ValidateDtoAsync(dictionaryDto, nameof(DictionaryDto.UniqueId));
                    await RevalidateDuplicateChangesAsync(changed, dictionaryDto, nameof(DictionaryDto.UniqueId));
                    break;
                }
                case nameof(DictionaryDto.Name):
                {
                    var changed = MarkDuplicates(_allDictionaries);
                    await _validator.ValidateDtoAsync(dictionaryDto, nameof(DictionaryDto.Name));
                    await RevalidateDuplicateChangesAsync(changed, dictionaryDto, nameof(DictionaryDto.Name));
                    break;
                }
                case nameof(DictionaryDto.DictionaryName):
                {
                    var changed = MarkDuplicates(_allDictionaries);
                    // DictionaryName 变了，Version 的标准写法判断也跟着变，两个一起校验。
                    await _validator.ValidateDtoAsync(dictionaryDto, nameof(DictionaryDto.DictionaryName), nameof(DictionaryDto.Version));
                    await RevalidateDuplicateChangesAsync(changed, dictionaryDto, nameof(DictionaryDto.DictionaryName));
                    break;
                }
                case nameof(DictionaryDto.Version):
                    await _validator.ValidateDtoAsync(dictionaryDto, nameof(DictionaryDto.Version));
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

        await _dictionaryService.InsertDictionaryAsync(dictionary);
        RegisterDictionaryDtoPropertyChanged(dictionary);
        _messageService.Success("Dictionary added successfully.");
        await LoadDictionariesAsync();
        ScrollTarget = Dictionaries.FirstOrDefault(item => item.UniqueId == dictionary.UniqueId);
    }

    [RelayCommand]
    private async Task EditDictionaryAsync(DictionaryDto dictionary)
    {
        var result = await _dialogService.ShowEditDictionaryModelAsync(dictionary);
        if (result.Result != DialogButtonResult.Yes ||
            !result.Parameters.TryGetValue<DictionaryDto>("Model", out var model) ||
            _currentProjectService.CurrentProject == null)
            return;

        await _dictionaryService.UpdateDictionaryAsync(model);
        _messageService.Success("Dictionary updated successfully.");
        await LoadDictionariesAsync();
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
        await RefreshDuplicatesValidationAsync();
        RefreshDictionaries();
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

        foreach (var dictionary in selectedDictionaries)
        {
            await _dictionaryService.DeleteDictionaryAsync(dictionary);
            UnregisterDictionaryDtoPropertyChanged(dictionary);
            _allDictionaries.Remove(dictionary);
        }

        await RefreshDuplicatesValidationAsync();
        RefreshDictionaries();
        _notificationService.Success($"{selectedDictionaries.Count} dictionary item(s) deleted successfully.");
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (_currentProjectService.CurrentProject == null)
            return;

        var changedDictionaries = _allDictionaries.Where(dictionary => dictionary.HasChanged).ToList();
        if (changedDictionaries.Count == 0)
            return;

        await _dictionaryService.SaveDictionariesAsync(changedDictionaries);
        HasChanges = false;
        _messageService.Success("Dictionaries saved successfully.");
        await LoadDictionariesAsync();
    }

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
        var list = await Task.Run(async () =>
        {
            var dictionaries = await _dictionaryService.GetAllDictionaryDtosAsync();
            cancellationToken.ThrowIfCancellationRequested();
            await ApplyReferencedFlagsAsync(dictionaries);
            MarkDuplicates(dictionaries);
            foreach (var dictionaryDto in dictionaries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await _validator.ValidateDtoAsync(dictionaryDto);
            }

            return dictionaries;
        }, cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();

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

    private static (List<DictionaryDto> UniqueIdChanged, List<DictionaryDto> NameChanged, List<DictionaryDto> DictionaryNameChanged)
        MarkDuplicates(IEnumerable<DictionaryDto> items)
    {
        var dictionaries = items as IList<DictionaryDto> ?? items.ToList();
        var uniqueIdChanged = dictionaries.SyncDuplicates(
            o => o.UniqueId?.Trim() ?? string.Empty,
            o => o.IsUniqueIdDuplicate,
            (dictionary, isDuplicate) => dictionary.IsUniqueIdDuplicate = isDuplicate,
            key => key.Length > 0,
            StringComparer.OrdinalIgnoreCase);

        var nameChanged = dictionaries.SyncDuplicates(
            o => o.Name?.Trim() ?? string.Empty,
            o => o.IsNameDuplicate,
            (dictionary, isDuplicate) => dictionary.IsNameDuplicate = isDuplicate,
            key => key.Length > 0,
            StringComparer.OrdinalIgnoreCase);

        var dictionaryNameChanged = dictionaries.SyncDuplicates(
            o => o.DictionaryName?.Trim() ?? string.Empty,
            o => o.IsDictionaryNameDuplicate,
            (dictionary, isDuplicate) => dictionary.IsDictionaryNameDuplicate = isDuplicate,
            key => key.Length > 0,
            StringComparer.OrdinalIgnoreCase);

        return (uniqueIdChanged, nameChanged, dictionaryNameChanged);
    }

    private async Task RefreshDuplicatesValidationAsync()
    {
        var changed = MarkDuplicates(_allDictionaries);
        await RevalidateDuplicateChangesAsync(changed);
    }

    private async Task RevalidateDuplicateChangesAsync(
        (List<DictionaryDto> UniqueIdChanged, List<DictionaryDto> NameChanged, List<DictionaryDto> DictionaryNameChanged) changed,
        DictionaryDto? exclude = null,
        string? excludeProperty = null)
    {
        foreach (var affected in changed.UniqueIdChanged)
        {
            if (ReferenceEquals(affected, exclude) && (excludeProperty == null || excludeProperty == nameof(DictionaryDto.UniqueId)))
                continue;
            await _validator.ValidateDtoAsync(affected, nameof(DictionaryDto.UniqueId));
        }

        foreach (var affected in changed.NameChanged)
        {
            if (ReferenceEquals(affected, exclude) && (excludeProperty == null || excludeProperty == nameof(DictionaryDto.Name)))
                continue;
            await _validator.ValidateDtoAsync(affected, nameof(DictionaryDto.Name));
        }

        foreach (var affected in changed.DictionaryNameChanged)
        {
            if (ReferenceEquals(affected, exclude) && (excludeProperty == null || excludeProperty == nameof(DictionaryDto.DictionaryName)))
                continue;
            await _validator.ValidateDtoAsync(affected, nameof(DictionaryDto.DictionaryName));
        }
    }
}
