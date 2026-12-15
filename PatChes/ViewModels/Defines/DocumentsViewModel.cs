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
    private readonly DuplicateKeyTracker<DocumentDto, string> _uniqueIdDuplicates = new(
        static document => document.UniqueId?.Trim() ?? string.Empty,
        static document => document.IsUniqueIdDuplicate,
        static (document, isDuplicate) => document.IsUniqueIdDuplicate = isDuplicate,
        static key => key.Length > 0,
        StringComparer.OrdinalIgnoreCase);
    private readonly DuplicateKeyTracker<DocumentDto, string> _titleDuplicates = new(
        static document => document.Title?.Trim() ?? string.Empty,
        static document => document.IsTitleDuplicate,
        static (document, isDuplicate) => document.IsTitleDuplicate = isDuplicate,
        static key => key.Length > 0,
        StringComparer.OrdinalIgnoreCase);
    private readonly DuplicateKeyTracker<DocumentDto, string> _hrefDuplicates = new(
        static document => document.Href?.Trim() ?? string.Empty,
        static document => document.IsHrefDuplicate,
        static (document, isDuplicate) => document.IsHrefDuplicate = isDuplicate,
        static key => key.Length > 0,
        StringComparer.OrdinalIgnoreCase);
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

        var propertyName = e.PropertyName!;
        List<DocumentDto>? uniqueIdChanged = null;
        List<DocumentDto>? titleChanged = null;
        List<DocumentDto>? hrefChanged = null;
        switch (propertyName)
        {
            case nameof(DocumentDto.UniqueId):
                uniqueIdChanged = _uniqueIdDuplicates.Update(documentDto);
                MarkValidationDirtySiblings(uniqueIdChanged, documentDto);
                break;
            case nameof(DocumentDto.Title):
                titleChanged = _titleDuplicates.Update(documentDto);
                MarkValidationDirtySiblings(titleChanged, documentDto);
                break;
            case nameof(DocumentDto.Href):
                hrefChanged = _hrefDuplicates.Update(documentDto);
                MarkValidationDirtySiblings(hrefChanged, documentDto);
                break;
        }

        SchedulePropertyValidation(documentDto, propertyName, async ct =>
        {
            switch (propertyName)
            {
                case nameof(DocumentDto.UniqueId):
                    await _validator.ValidateDtoAsync(documentDto, ct, nameof(DocumentDto.UniqueId));
                    await RevalidateDuplicateChangesAsync(uniqueIdChanged, null, null, documentDto, ct);
                    break;
                case nameof(DocumentDto.Title):
                    await _validator.ValidateDtoAsync(documentDto, ct, nameof(DocumentDto.Title));
                    await RevalidateDuplicateChangesAsync(null, titleChanged, null, documentDto, ct);
                    break;
                case nameof(DocumentDto.Href):
                    await _validator.ValidateDtoAsync(documentDto, ct, nameof(DocumentDto.Href));
                    await RevalidateDuplicateChangesAsync(null, null, hrefChanged, documentDto, ct);
                    break;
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

    private async Task RevalidateDuplicateChangesAsync(
        List<DocumentDto>? uniqueIdChanged,
        List<DocumentDto>? titleChanged,
        List<DocumentDto>? hrefChanged,
        DocumentDto? exclude = null,
        CancellationToken cancellationToken = default)
    {
        if (uniqueIdChanged != null)
        {
            foreach (var affected in uniqueIdChanged)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!ReferenceEquals(affected, exclude))
                    await _validator.ValidateDtoAsync(affected, cancellationToken, nameof(DocumentDto.UniqueId));
            }
        }

        if (titleChanged != null)
        {
            foreach (var affected in titleChanged)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!ReferenceEquals(affected, exclude))
                    await _validator.ValidateDtoAsync(affected, cancellationToken, nameof(DocumentDto.Title));
            }
        }

        if (hrefChanged != null)
        {
            foreach (var affected in hrefChanged)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!ReferenceEquals(affected, exclude))
                    await _validator.ValidateDtoAsync(affected, cancellationToken, nameof(DocumentDto.Href));
            }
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
        var uniqueIdChanged = _uniqueIdDuplicates.Add(document);
        var titleChanged = _titleDuplicates.Add(document);
        var hrefChanged = _hrefDuplicates.Add(document);
        await _validator.ValidateDtoAsync(document);
        await RevalidateDuplicateChangesAsync(uniqueIdChanged, titleChanged, hrefChanged, document);
        await PersistUnaffectedValidationSiblingsAsync(
            uniqueIdChanged.Concat(titleChanged).Concat(hrefChanged),
            _documentService.SaveDocumentsAsync,
            document);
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
        var uniqueIdChanged = _uniqueIdDuplicates.Replace(documentDto, updatedDocument);
        var titleChanged = _titleDuplicates.Replace(documentDto, updatedDocument);
        var hrefChanged = _hrefDuplicates.Replace(documentDto, updatedDocument);
        await _validator.ValidateDtoAsync(updatedDocument);
        await RevalidateDuplicateChangesAsync(uniqueIdChanged, titleChanged, hrefChanged, updatedDocument);
        await PersistUnaffectedValidationSiblingsAsync(
            uniqueIdChanged.Concat(titleChanged).Concat(hrefChanged),
            _documentService.SaveDocumentsAsync,
            updatedDocument);
        RefreshDocuments();
        HasChanges = _allDocuments.Any(item => item.HasChanged);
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
        var uniqueIdChanged = _uniqueIdDuplicates.Remove(documentDto);
        var titleChanged = _titleDuplicates.Remove(documentDto);
        var hrefChanged = _hrefDuplicates.Remove(documentDto);
        await RevalidateDuplicateChangesAsync(uniqueIdChanged, titleChanged, hrefChanged);
        await PersistUnaffectedValidationSiblingsAsync(
            uniqueIdChanged.Concat(titleChanged).Concat(hrefChanged),
            _documentService.SaveDocumentsAsync);
        RefreshDocuments();
        HasChanges = _allDocuments.Any(item => item.HasChanged);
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

        var deletedCount = await _documentService.DeleteDocumentsAsync(selectedDocuments);
        if (deletedCount == 0)
            return;

        foreach (var document in selectedDocuments)
        {
            UnregisterDocumentDtoPropertyChanged(document);
            _allDocuments.Remove(document);
        }

        var uniqueIdChanged = _uniqueIdDuplicates.RemoveRange(selectedDocuments);
        var titleChanged = _titleDuplicates.RemoveRange(selectedDocuments);
        var hrefChanged = _hrefDuplicates.RemoveRange(selectedDocuments);
        await RevalidateDuplicateChangesAsync(uniqueIdChanged, titleChanged, hrefChanged);
        await PersistUnaffectedValidationSiblingsAsync(
            uniqueIdChanged.Concat(titleChanged).Concat(hrefChanged),
            _documentService.SaveDocumentsAsync);
        RefreshDocuments();
        HasChanges = _allDocuments.Any(item => item.HasChanged);
        _notificationService.Success($"{selectedDocuments.Count} document(s) deleted successfully.");
    }

    [RelayCommand]
    private Task SaveAsync() => ExecuteSaveAsync(async () =>
    {
        var projectId = _currentProjectService.CurrentProject?.Id;
        var dataType = _currentProjectService.CdiscDataType;
        if (projectId is null)
            return;

        var snapshots = CaptureDirtySnapshots(_allDocuments);
        if (snapshots.Count == 0)
        {
            HasChanges = false;
            return;
        }

        await _documentService.SaveDocumentsAsync(snapshots.Select(static s => s.Dto).ToList());
        if (_currentProjectService.CurrentProject?.Id == projectId && _currentProjectService.CdiscDataType == dataType)
            HasChanges = CommitSavedSnapshots(snapshots, _allDocuments);

        _messageService.Success("Documents saved successfully.");
    });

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
        var (dtoList, uniqueIdSnapshot, titleSnapshot, hrefSnapshot) = await Task.Run(async () =>
        {
            var documents = await _documentService.GetAllDocumentDtosAsync();
            cancellationToken.ThrowIfCancellationRequested();
            var idSnap = _uniqueIdDuplicates.BuildSnapshot(documents);
            var titleSnap = _titleDuplicates.BuildSnapshot(documents);
            var hrefSnap = _hrefDuplicates.BuildSnapshot(documents);
            foreach (var document in documents)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await _validator.ValidateDtoAsync(document);
            }

            return (documents, idSnap, titleSnap, hrefSnap);
        }, cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();
        CancelPendingPropertyValidations();
        _uniqueIdDuplicates.Adopt(uniqueIdSnapshot);
        _titleDuplicates.Adopt(titleSnapshot);
        _hrefDuplicates.Adopt(hrefSnapshot);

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
