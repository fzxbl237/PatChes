using AsyncNavigation;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Reactive.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using AtomUI.Desktop.Controls;
using Avalonia.Collections;
using PatChes.Extensions;
using PatChes.Models;
using PatChes.Models.Dto;
using PatChes.Models.Enums;
using PatChes.Services;
using PatChes.Services.Interface;
using PatChes.Validations;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FluentValidation;
using AsyncNavigation.Abstractions;
using AsyncNavigation.Core;
using NavigationContext = AsyncNavigation.NavigationContext;

namespace PatChes.ViewModels.Defines;

public partial class DocumentsViewModel : ConfirmNavigationViewModelBase
{
    private readonly IMessageService _messageService;
    private readonly INotificationService _notificationService;
    private readonly IDocumentService _documentService;
    private readonly IIssueService _issueService;
    private readonly IDialogHostService _dialogHostService;
    private readonly PatChes.Services.IDialogService _dialogService;
    private readonly ICurrentProjectService _currentProjectService;
    private readonly IValidator<DocumentDto> _validator;
    private readonly IReferenceDeletionService _referenceDeletionService;

    [ObservableProperty]
    private bool _hasChanges;

    [ObservableProperty]
    private string? _searchText;

    [ObservableProperty]
    private DocumentDto? _scrollTarget;

    [ObservableProperty]
    private bool _isErrorOnly;

    private readonly List<DocumentDto> _allDocuments = [];
    private IDisposable? _activeProjectRefresh;
    public AvaloniaList<DocumentDto> Documents { get; } = [];

    public DocumentsViewModel(
        IMessageService messageService,
        INotificationService notificationService,
        IDocumentService documentService,
        IIssueService issueService,
        IDialogHostService dialogHostService,
        PatChes.Services.IDialogService dialogService,
        ICurrentProjectService currentProjectService,
        IValidator<DocumentDto> validator,
        IReferenceDeletionService referenceDeletionService)
    {
        _messageService = messageService;
        _notificationService = notificationService;
        _documentService = documentService;
        _issueService = issueService;
        _dialogHostService = dialogHostService;
        _dialogService = dialogService;
        _currentProjectService = currentProjectService;
        _validator = validator;
        _referenceDeletionService = referenceDeletionService;

    }

    partial void OnIsErrorOnlyChanged(bool value) => RefreshDocuments();

    private void RefreshDocuments()
    {
        Documents.Clear();
        Documents.AddRange(_allDocuments
            .Where(document => !IsErrorOnly || document.HasErrors)
            .OrderBy(document => document.UniqueId, StringComparer.OrdinalIgnoreCase));
    }

    private void DocumentDtoOnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not DocumentDto documentDto || string.IsNullOrWhiteSpace(e.PropertyName))
            return;

        if (e.PropertyName == nameof(DocumentDto.HasChanged))
            return;

        if (e.PropertyName == nameof(DocumentDto.HasErrors))
        {
            RefreshDocuments();
            return;
        }

        if (e.PropertyName is not (
            nameof(DocumentDto.UniqueId) or
            nameof(DocumentDto.Title) or
            nameof(DocumentDto.Href)))
        {
            return;
        }

        Observable.StartAsync(async () =>
        {
            switch (e.PropertyName)
            {
                case nameof(DocumentDto.UniqueId):
                {
                    var changed = MarkDuplicates(_allDocuments);
                    await _validator.ValidateDtoAsync(documentDto, nameof(DocumentDto.UniqueId));
                    await RevalidateDuplicateChangesAsync(changed, documentDto, nameof(DocumentDto.UniqueId));
                    break;
                }
                case nameof(DocumentDto.Title):
                {
                    var changed = MarkDuplicates(_allDocuments);
                    await _validator.ValidateDtoAsync(documentDto, nameof(DocumentDto.Title));
                    await RevalidateDuplicateChangesAsync(changed, documentDto, nameof(DocumentDto.Title));
                    break;
                }
                case nameof(DocumentDto.Href):
                {
                    var changed = MarkDuplicates(_allDocuments);
                    await _validator.ValidateDtoAsync(documentDto, nameof(DocumentDto.Href));
                    await RevalidateDuplicateChangesAsync(changed, documentDto, nameof(DocumentDto.Href));
                    break;
                }
                default:
                    return;
            }
        });

        documentDto.HasChanged = true;
        HasChanges = true;
    }

    private void RegisterDocumentDtoPropertyChanged(DocumentDto documentDto)
    {
        documentDto.PropertyChanged += DocumentDtoOnPropertyChanged;
    }

    private void UnregisterDocumentDtoPropertyChanged(DocumentDto documentDto)
    {
        documentDto.PropertyChanged -= DocumentDtoOnPropertyChanged;
    }

    private static (List<DocumentDto> UniqueIdChanged, List<DocumentDto> TitleChanged, List<DocumentDto> HrefChanged)
        MarkDuplicates(IEnumerable<DocumentDto> items)
    {
        var documents = items as IList<DocumentDto> ?? items.ToList();
        var uniqueIdChanged = documents.SyncDuplicates(
            document => document.UniqueId?.Trim() ?? string.Empty,
            document => document.IsUniqueIdDuplicate,
            (document, isDuplicate) => document.IsUniqueIdDuplicate = isDuplicate,
            key => key.Length > 0,
            StringComparer.OrdinalIgnoreCase);
        var titleChanged = documents.SyncDuplicates(
            document => document.Title?.Trim() ?? string.Empty,
            document => document.IsTitleDuplicate,
            (document, isDuplicate) => document.IsTitleDuplicate = isDuplicate,
            key => key.Length > 0,
            StringComparer.OrdinalIgnoreCase);
        var hrefChanged = documents.SyncDuplicates(
            document => document.Href?.Trim() ?? string.Empty,
            document => document.IsHrefDuplicate,
            (document, isDuplicate) => document.IsHrefDuplicate = isDuplicate,
            key => key.Length > 0,
            StringComparer.OrdinalIgnoreCase);
        return (uniqueIdChanged, titleChanged, hrefChanged);
    }

    private async Task RefreshDuplicatesValidationAsync()
    {
        var changed = MarkDuplicates(_allDocuments);
        await RevalidateDuplicateChangesAsync(changed);
    }

    private async Task RevalidateDuplicateChangesAsync(
        (List<DocumentDto> UniqueIdChanged, List<DocumentDto> TitleChanged, List<DocumentDto> HrefChanged) changed,
        DocumentDto? exclude = null,
        string? excludeProperty = null)
    {
        foreach (var affected in changed.UniqueIdChanged)
        {
            if (ReferenceEquals(affected, exclude) && (excludeProperty == null || excludeProperty == nameof(DocumentDto.UniqueId)))
                continue;
            await _validator.ValidateDtoAsync(affected, nameof(DocumentDto.UniqueId));
        }

        foreach (var affected in changed.TitleChanged)
        {
            if (ReferenceEquals(affected, exclude) && (excludeProperty == null || excludeProperty == nameof(DocumentDto.Title)))
                continue;
            await _validator.ValidateDtoAsync(affected, nameof(DocumentDto.Title));
        }

        foreach (var affected in changed.HrefChanged)
        {
            if (ReferenceEquals(affected, exclude) && (excludeProperty == null || excludeProperty == nameof(DocumentDto.Href)))
                continue;
            await _validator.ValidateDtoAsync(affected, nameof(DocumentDto.Href));
        }
    }

    [RelayCommand]
    private async Task ImportSettingDocumentsAsync()
    {
        if (_currentProjectService.CurrentProject == null)
            return;

        var result = await _dialogHostService.ShowDialogAsync("ImportSettingDocumentsDialog", null);
        if (result.Result != DialogButtonResult.Yes ||
            !result.Parameters.TryGetValue<List<int>>("TemplateDocumentIds", out var templateDocumentIds))
        {
            return;
        }

        var importedCount = await _documentService.ImportSettingDocumentsAsync(templateDocumentIds);
        if (importedCount == 0)
        {
            _messageService.Info("No selected documents are available for import.");
            return;
        }

        await LoadDocumentsAsync();
        _notificationService.Success($"{importedCount} document(s) imported from settings successfully.");
    }

    [RelayCommand]
    private async Task AddDocumentAsync()
    {
        if (_currentProjectService.CurrentProject == null)
            return;

        var result = await _dialogService.ShowAddDocumentModelAsync(
            new DocumentDto { ProjectId = _currentProjectService.CurrentProject.Id, CdiscDataType = _currentProjectService.CdiscDataType });
        if (result.Result != DialogButtonResult.Yes ||
            !result.Parameters.TryGetValue<DocumentDto>("Model", out var document))
            return;

        await _documentService.InsertDocumentAsync(document);
        RegisterDocumentDtoPropertyChanged(document);
        _allDocuments.Add(document);
        var addChanged = MarkDuplicates(_allDocuments);
        await _validator.ValidateDtoAsync(document);
        await RevalidateDuplicateChangesAsync(addChanged, document);
        RefreshDocuments();
        ScrollTarget = document;
        //HasChanges = true;
        _messageService.Success("Document added successfully.");
    }

    [RelayCommand]
    private async Task EditDocumentAsync(DocumentDto documentDto)
    {
        var editedDocument = new DocumentDto
        {
            Id = documentDto.Id,
            ProjectId = documentDto.ProjectId,
            CdiscDataType = documentDto.CdiscDataType,
            UniqueId = documentDto.UniqueId,
            Title = documentDto.Title,
            Href = documentDto.Href,
        };

        var result = await _dialogService.ShowEditDocumentModelAsync(editedDocument);
        if (result.Result != DialogButtonResult.Yes ||
            !result.Parameters.TryGetValue<DocumentDto>("Model", out var updatedDocument))
            return;

        await _documentService.UpdateDocumentAsync(updatedDocument);
        UnregisterDocumentDtoPropertyChanged(documentDto);
        RegisterDocumentDtoPropertyChanged(updatedDocument);
        var index = _allDocuments.IndexOf(documentDto);
        if (index >= 0)
            _allDocuments[index] = updatedDocument;
        var editChanged = MarkDuplicates(_allDocuments);
        await _validator.ValidateDtoAsync(updatedDocument);
        await RevalidateDuplicateChangesAsync(editChanged, updatedDocument);
        RefreshDocuments();
        //HasChanges = true;
        _messageService.Success("Document updated successfully.");
    }

    [RelayCommand]
    private async Task DeleteAsync(DocumentDto documentDto)
    {
        var clearReferences = await _referenceDeletionService.ConfirmReferenceDeletionAsync(
            $"Delete document {documentDto.Title}?",
            "Document",
            await _documentService.ConfirmDocumentReferenceAsync(documentDto));
        if (clearReferences == null)
            return;

        await _documentService.DeleteDocumentDtoAsync(documentDto, clearReferences.Value);
        UnregisterDocumentDtoPropertyChanged(documentDto);
        _allDocuments.Remove(documentDto);
        await RefreshDuplicatesValidationAsync();
        RefreshDocuments();
        //HasChanges = true;
        _messageService.Success("Document deleted successfully.");
    }

    [RelayCommand]
    private async Task DeleteSelectedAsync(IReadOnlyList<object>? selectedItems)
    {
        var selectedDocuments = selectedItems?.OfType<DocumentDto>().ToList() ?? [];
        if (selectedDocuments.Count == 0)
        {
            _messageService.Info("Please select at least one document to delete.");
            return;
        }

        var result = await _dialogHostService.ShowDialogAsync("ConfirmDialog", new DialogParameters
        {
            { "Title", UiText.Get(UiTextKey.DeleteSelectedDocumentsTitle) },
            { "Message", string.Format(UiText.Get(UiTextKey.DeleteSelectedDocumentsMessage), selectedDocuments.Count) }
        });
        if (result.Result != DialogButtonResult.OK)
            return;

        foreach (var document in selectedDocuments)
        {
            await _documentService.DeleteDocumentDtoAsync(document);
            UnregisterDocumentDtoPropertyChanged(document);
            _allDocuments.Remove(document);
        }

        await RefreshDuplicatesValidationAsync();
        RefreshDocuments();
        _notificationService.Success($"{selectedDocuments.Count} document(s) deleted successfully.");
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (_currentProjectService.CurrentProject == null)
            return;

        var changedDocuments = _allDocuments.Where(document => document.HasChanged).ToList();
        if (changedDocuments.Count == 0)
            return;

        await _documentService.SaveDocumentsAsync(changedDocuments);
        HasChanges = false;
        _messageService.Success("Documents saved successfully.");
        await LoadDocumentsAsync();
    }

    [RelayCommand]
    private async Task DiscardAsync()
    {
        if (!HasChanges || _currentProjectService.CurrentProject == null)
            return;

        await LoadDocumentsAsync();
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

    public Task LoadDataAsync() => LoadDataAsync(CancellationToken.None);

    public async Task LoadDataAsync(CancellationToken cancellationToken)
    {
        if (_currentProjectService.CurrentProject == null)
            return;

        await LoadDocumentsAsync(cancellationToken);
    }

    public override Task OnNavigatedFromAsync(NavigationContext navigationContext)
    {
        foreach (var documentDto in _allDocuments)
            UnregisterDocumentDtoPropertyChanged(documentDto);

        return base.OnNavigatedFromAsync(navigationContext);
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

    public Task LoadDocumentsAsync() => LoadDocumentsAsync(CancellationToken.None);

    public async Task LoadDocumentsAsync(CancellationToken cancellationToken)
    {
        var dtoList = await Task.Run(async () =>
        {
            var documents = await _documentService.GetAllDocumentDtosAsync();
            cancellationToken.ThrowIfCancellationRequested();
            MarkDuplicates(documents);
            foreach (var document in documents)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await _validator.ValidateDtoAsync(document);
            }

            return documents;
        }, cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();

        foreach (var documentDto in _allDocuments)
            UnregisterDocumentDtoPropertyChanged(documentDto);

        foreach (var document in dtoList)
            RegisterDocumentDtoPropertyChanged(document);

        _allDocuments.Clear();
        _allDocuments.AddRange(dtoList);
        RefreshDocuments();
        HasChanges = false;
    }

    // private async Task ValidateDocumentDto(DocumentDto documentDto)
    // {
    //     documentDto.ClearErrors();
    //     var result = await _validator.ValidateAsync(documentDto);
    //     foreach (var validationFailure in result.Errors)
    //     {
    //         documentDto.SetError(validationFailure.PropertyName,
    //             new Avalonia.Controls.DataGridValidationResult(validationFailure.ErrorMessage,
    //                 validationFailure.Severity == Severity.Error
    //                     ? Avalonia.Controls.DataGridValidationSeverity.Error
    //                     : Avalonia.Controls.DataGridValidationSeverity.Warning));
    //     }
    // }

}
