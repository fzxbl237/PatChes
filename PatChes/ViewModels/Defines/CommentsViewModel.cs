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
using PatChes.Extensions;
using PatChes.Models;
using PatChes.Models.AutoCompleteOption;
using PatChes.Models.Dto;
using PatChes.Models.Enums;
using PatChes.Services;
using PatChes.Services.Interface;
using PatChes.Validations;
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

public partial class CommentsViewModel : ConfirmNavigationViewModelBase
{
    private readonly IMessageService _messageService;
    private readonly INotificationService _notificationService;
    private readonly ICommentService _commentService;
    private readonly IVariableService _variableService;
    private readonly IValueLevelService _valueLevelService;
    private readonly IDocumentService _documentService;
    private readonly IIssueService _issueService;
    private readonly IDialogHostService _dialogHostService;
    private readonly PatChes.Services.IDialogService _dialogService;
    private readonly ICurrentProjectService _currentProjectService;
    private readonly IValidator<CommentDto> _validator;
    private readonly IReferenceDeletionService _referenceDeletionService;
    private readonly ILookupStore _lookupStore;

    [ObservableProperty]
    private bool _hasChanges;

    [ObservableProperty]
    private string? _searchText;

    [ObservableProperty]
    private CommentDto? _scrollTarget;

    [ObservableProperty]
    private bool _isErrorOnly;

    public DocumentOptionsAsyncLoader DocumentOptionsLoader { get; }
    
    private readonly SourceCache<CommentDto, int> _sourceCache = new(o => o.Id);
    private readonly ReadOnlyObservableCollection<CommentDto> _comments;
    private IDisposable? _activeProjectRefresh;
    public ReadOnlyObservableCollection<CommentDto> Comments => _comments;

    public CommentsViewModel(
        IMessageService messageService,
        INotificationService notificationService,
        ICommentService commentService,
        IVariableService variableService,
        IValueLevelService valueLevelService,
        IDocumentService documentService,
        IIssueService issueService,
        IDialogHostService dialogHostService,
        PatChes.Services.IDialogService dialogService,
        ICurrentProjectService currentProjectService,
        IValidator<CommentDto> validator,
        IReferenceDeletionService referenceDeletionService,
        ILookupStore lookupStore)
    {
        _messageService = messageService;
        _notificationService = notificationService;
        _commentService = commentService;
        _variableService = variableService;
        _valueLevelService = valueLevelService;
        _documentService = documentService;
        _issueService = issueService;
        _dialogHostService = dialogHostService;
        _dialogService = dialogService;
        _currentProjectService = currentProjectService;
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
            .SortAndBind(out _comments, SortExpressionComparer<CommentDto>.Ascending(o => o.UniqueId ?? string.Empty))
            .DisposeMany()
            .Subscribe();
    }

    partial void OnIsErrorOnlyChanged(bool value) => _sourceCache.Refresh();

    private Func<CommentDto, bool> BuildFilter()
    {
        var searchFilter = SearchFilterExtensions.BuildSearchFilter<CommentDto>(
            SearchText,
            x => x.UniqueId,
            x => x.Description,
            x => x.DocumentUniqueId,
            x => x.Pages);
        return comment => (!IsErrorOnly || comment.HasErrors) && searchFilter(comment);
    }

    private void CommentDtoOnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not CommentDto commentDto || string.IsNullOrWhiteSpace(e.PropertyName))
            return;

        if (e.PropertyName == nameof(CommentDto.HasChanged))
            return;

        if (e.PropertyName == nameof(CommentDto.IsReferenced))
        {
            Observable.StartAsync(async () =>
            {
                await _validator.ValidateDtoAsync(commentDto, nameof(CommentDto.UniqueId));
                _sourceCache.AddOrUpdate(commentDto);
            });
            return;
        }

        if (e.PropertyName is not (
                nameof(CommentDto.UniqueId) or
                nameof(CommentDto.Description) or
                nameof(CommentDto.DocumentUniqueId) or
                nameof(CommentDto.Pages)))
        {
            return;
        }

        Observable.StartAsync(async () =>
        {
            switch (e.PropertyName)
            {
                case nameof(CommentDto.UniqueId):
                {
                    var (uniqueIdChanged, descriptionChanged) = MarkDuplicates(_sourceCache.Items);
                    await _validator.ValidateDtoAsync(commentDto, nameof(CommentDto.UniqueId));
                    await RevalidateDuplicateChangesAsync(uniqueIdChanged, descriptionChanged, commentDto, nameof(CommentDto.UniqueId));
                    break;
                }
                case nameof(CommentDto.Description):
                {
                    var (uniqueIdChanged, descriptionChanged) = MarkDuplicates(_sourceCache.Items);
                    await _validator.ValidateDtoAsync(commentDto, nameof(CommentDto.Description));
                    await RevalidateDuplicateChangesAsync(uniqueIdChanged, descriptionChanged, commentDto, nameof(CommentDto.Description));
                    break;
                }
                case nameof(CommentDto.DocumentUniqueId):
                    ApplyDocument(commentDto, commentDto.DocumentUniqueId);
                    await _validator.ValidateDtoAsync(commentDto, nameof(CommentDto.Pages),nameof(CommentDto.DocumentUniqueId));
                    break;
                case nameof(CommentDto.Pages):
                    await _validator.ValidateDtoAsync(commentDto, nameof(CommentDto.Pages), nameof(CommentDto.DocumentUniqueId));
                    break;
            }
            _sourceCache.AddOrUpdate(commentDto);
        });

        commentDto.HasChanged = true;
        HasChanges = true;
    }

    private void RegisterCommentDtoPropertyChanged(CommentDto commentDto)
    {
        commentDto.PropertyChanged += CommentDtoOnPropertyChanged;
    }

    private void UnregisterCommentDtoPropertyChanged(CommentDto commentDto)
    {
        commentDto.PropertyChanged -= CommentDtoOnPropertyChanged;
    }

    [RelayCommand]
    private async Task AddDocumentAsync(CommentDto commentDto)
    {
        var result = await _dialogService.ShowAddDocumentModelAsync(new DocumentDto());
        if (result.Result != DialogButtonResult.Yes ||
            !result.Parameters.TryGetValue<DocumentDto>("Model", out var documentDto))
            return;

        var inserted = await _documentService.InsertDocumentAsync(documentDto);
        commentDto.Document = inserted.ToEntity();
        commentDto.DocumentId = inserted.Id;
        commentDto.DocumentUniqueId = inserted.UniqueId;
        await _commentService.UpdateCommentAsync(commentDto);
    }

    [RelayCommand]
    private async Task EditDocumentAsync(CommentDto commentDto)
    {
        if (commentDto.Document == null)
            return;

        var result = await _dialogService.ShowEditDocumentModelAsync(commentDto.Document.ToDto());
        if (result.Result != DialogButtonResult.Yes ||
            !result.Parameters.TryGetValue<DocumentDto>("Model", out var documentDto))
            return;

        await _documentService.UpdateDocumentAsync(documentDto);
        commentDto.Document = documentDto.ToEntity();
        commentDto.DocumentId = documentDto.Id;
        commentDto.DocumentUniqueId = documentDto.UniqueId;
    }

    private void ApplyDocument(CommentDto commentDto, string? documentUniqueId)
    {
        if (documentUniqueId == commentDto.Document?.UniqueId) return;
        if (string.IsNullOrWhiteSpace(documentUniqueId) ||
            !_lookupStore.DocumentsByUniqueId.TryGetValue(documentUniqueId, out var document))
        {
            commentDto.Document = null;
            commentDto.DocumentId = 0;
            return;
        }

        commentDto.Document = document;
        commentDto.DocumentId = document.Id;
        commentDto.DocumentUniqueId = document.UniqueId;
    }

    [RelayCommand]
    private async Task AddCommentAsync()
    {
        var dialogParameters = new DialogParameters
        {
            { "Title", UiText.Get(UiTextKey.AddCommentTitle) }
        };


        var result = await _dialogHostService.ShowDialogAsync("CommentDialog", dialogParameters);
        if (!result.Parameters.TryGetValue<CommentDto>("Model", out var commentDto) || _currentProjectService.CurrentProject == null)
            return;

        commentDto.ProjectId = _currentProjectService.CurrentProject.Id;
        commentDto.CdiscDataType = _currentProjectService.CdiscDataType;
        var insertedComment = await _commentService.InsertCommentAsync(commentDto);
        RegisterCommentDtoPropertyChanged(insertedComment);
        _sourceCache.AddOrUpdate(insertedComment);
        var (addUniqueChanged, addDescChanged) = MarkDuplicates(_sourceCache.Items);
        await _validator.ValidateDtoAsync(insertedComment);
        await RevalidateDuplicateChangesAsync(addUniqueChanged, addDescChanged, insertedComment);
        ScrollTarget = insertedComment;
        _messageService.Success("Comment added successfully.");
    }
    
    [RelayCommand]
    private async Task EditCommentAsync(CommentDto comment)
    {
        var dialogParameters = new DialogParameters
        {
            { "Title", UiText.Get(UiTextKey.ModifyCommentTitle) },
            { "Model", comment.CopyForEdit() }
        };
        var result = await _dialogHostService.ShowDialogAsync("CommentDialog",dialogParameters);
        if (!result.Parameters.TryGetValue<CommentDto>("Model", out var commentDto) || _currentProjectService.CurrentProject == null)
            return;
        await _commentService.UpdateCommentAsync(commentDto);
        UnregisterCommentDtoPropertyChanged(comment);
        RegisterCommentDtoPropertyChanged(commentDto);
        _sourceCache.AddOrUpdate(commentDto);
        var (editUniqueChanged, editDescChanged) = MarkDuplicates(_sourceCache.Items);
        await _validator.ValidateDtoAsync(commentDto);
        await RevalidateDuplicateChangesAsync(editUniqueChanged, editDescChanged, commentDto);
        HasChanges = false;
        _messageService.Success("Comment updated successfully.");
    }

    [RelayCommand]
    private async Task AssignCommentVariablesAsync(CommentDto commentDto)
    {
        if (commentDto.Id == 0 || string.IsNullOrWhiteSpace(commentDto.UniqueId))
        {
            _messageService.Error("Please save the comment before assigning variables.");
            return;
        }

        var result = await _dialogHostService.ShowDialogAsync("AssignCommentVariablesDialog", new DialogParameters());
        if (result.Result != DialogButtonResult.Yes ||
            !result.Parameters.TryGetValue<List<int>>("VariableIds", out var variableIds))
        {
            return;
        }

        var assignedCount = await _variableService.AssignCommentToVariablesAsync(
            commentDto.Id,
            commentDto.UniqueId,
            variableIds);
        _notificationService.Success($"Assigned comment to {assignedCount} variable(s).");
    }

    [RelayCommand]
    private async Task AssignCommentValueLevelsAsync(CommentDto commentDto)
    {
        if (commentDto.Id == 0 || string.IsNullOrWhiteSpace(commentDto.UniqueId))
        {
            _messageService.Error("Please save the comment before assigning value levels.");
            return;
        }

        var result = await _dialogHostService.ShowDialogAsync("AssignCommentValueLevelsDialog", new DialogParameters());
        if (result.Result != DialogButtonResult.Yes ||
            !result.Parameters.TryGetValue<List<int>>("ValueLevelIds", out var valueLevelIds))
        {
            return;
        }

        var assignedCount = await _valueLevelService.AssignCommentToValueLevelsAsync(
            commentDto.Id,
            commentDto.UniqueId,
            valueLevelIds);
        _notificationService.Success($"Assigned comment to {assignedCount} value level(s).");
    }

    [RelayCommand]
    private async Task DeleteAsync(CommentDto commentDto)
    {
        if (_currentProjectService.CurrentProject == null)
            return;

        var comment = (await _commentService.GetAllCommentsAsync())
            .FirstOrDefault(o => o.Id == commentDto.Id);
        if (comment == null)
            return;

        var clearReferences = await _referenceDeletionService.ConfirmReferenceDeletionAsync(
            $"Delete comment {commentDto.UniqueId}?",
            "Comment",
            await _commentService.ConfirmCommentRefenceAsync(comment));
        if (clearReferences == null)
            return;

        await _commentService.DeleteCommentAsync(comment, clearReferences.Value);
        UnregisterCommentDtoPropertyChanged(commentDto);
        _sourceCache.Remove(commentDto);
        await RefreshDuplicatesValidationAsync();
        _messageService.Success("Comment deleted successfully.");
    }

    [RelayCommand]
    private async Task DeleteSelectedAsync(IReadOnlyList<object>? selectedItems)
    {
        var selectedComments = selectedItems?.OfType<CommentDto>().ToList() ?? [];
        if (selectedComments.Count == 0)
        {
            _messageService.Info("Please select at least one comment to delete.");
            return;
        }

        var result = await _dialogHostService.ShowDialogAsync("ConfirmDialog", new DialogParameters
        {
            { "Title", UiText.Get(UiTextKey.DeleteSelectedCommentsTitle) },
            { "Message", string.Format(UiText.Get(UiTextKey.DeleteSelectedCommentsMessage), selectedComments.Count) }
        });
        if (result.Result != DialogButtonResult.OK || _currentProjectService.CurrentProject == null)
            return;

        var selectedIds = selectedComments.Select(o => o.Id).ToHashSet();
        var comments = (await _commentService.GetAllCommentsAsync())
            .Where(o => selectedIds.Contains(o.Id))
            .ToList();
        foreach (var comment in comments)
            await _commentService.DeleteCommentAsync(comment);

        foreach (var commentDto in selectedComments)
            UnregisterCommentDtoPropertyChanged(commentDto);
        _sourceCache.Remove(selectedComments);
        await RefreshDuplicatesValidationAsync();
        _notificationService.Success($"{selectedComments.Count} comment(s) deleted successfully.");
    }

    private static (List<CommentDto> UniqueIdChanged, List<CommentDto> DescriptionChanged) MarkDuplicates(IEnumerable<CommentDto> items)
    {
        var comments = items as IList<CommentDto> ?? items.ToList();
        var uniqueIdChanged = comments.SyncDuplicates(
            o => o.UniqueId?.Trim() ?? string.Empty,
            o => o.IsUniqueIdDuplicate,
            (comment, isDuplicate) => comment.IsUniqueIdDuplicate = isDuplicate,
            key => key.Length > 0,
            StringComparer.OrdinalIgnoreCase);

        var descriptionChanged = comments.SyncDuplicates(
            o => o.Description?.Trim() ?? string.Empty,
            o => o.IsDescriptionDuplicate,
            (comment, isDuplicate) => comment.IsDescriptionDuplicate = isDuplicate,
            key => key.Length > 0,
            StringComparer.OrdinalIgnoreCase);

        return (uniqueIdChanged, descriptionChanged);
    }

    private async Task RefreshDuplicatesValidationAsync()
    {
        var (uniqueIdChanged, descriptionChanged) = MarkDuplicates(_sourceCache.Items);
        await RevalidateDuplicateChangesAsync(uniqueIdChanged, descriptionChanged);
    }

    private async Task RevalidateDuplicateChangesAsync(
        List<CommentDto> uniqueIdChanged,
        List<CommentDto> descriptionChanged,
        CommentDto? exclude = null,
        string? excludeProperty = null)
    {
        foreach (var affected in uniqueIdChanged)
        {
            if (ReferenceEquals(affected, exclude) && (excludeProperty == null || excludeProperty == nameof(CommentDto.UniqueId)))
                continue;
            await _validator.ValidateDtoAsync(affected, nameof(CommentDto.UniqueId));
        }

        foreach (var affected in descriptionChanged)
        {
            if (ReferenceEquals(affected, exclude) && (excludeProperty == null || excludeProperty == nameof(CommentDto.Description)))
                continue;
            await _validator.ValidateDtoAsync(affected, nameof(CommentDto.Description));
        }
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (_currentProjectService.CurrentProject == null)
            return;
        var changedComments = _sourceCache.Items.Where(comment => comment.HasChanged).ToList();
        if (changedComments.Count == 0)
            return;

        await _commentService.SaveCommentsAsync(changedComments);
        HasChanges = false;
        _messageService.Success("Comments saved successfully.");
        await LoadCommentsAsync();
    }

    [RelayCommand]
    private async Task DiscardAsync()
    {
        if (!HasChanges || _currentProjectService.CurrentProject == null)
            return;

        await LoadCommentsAsync();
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
        if (_sourceCache.Count == 0)
            return;

        await ApplyReferencedFlagsAsync(_sourceCache.Items);
        foreach (var commentDto in _sourceCache.Items)
            await _validator.ValidateDtoAsync(commentDto, nameof(CommentDto.UniqueId));
    }

    private async Task ApplyReferencedFlagsAsync(IEnumerable<CommentDto> comments)
    {
        var referencedIds = await _commentService.GetReferencedCommentIdsAsync();
        foreach (var commentDto in comments)
            commentDto.IsReferenced = referencedIds.Contains(commentDto.Id);
    }

    public Task LoadDataAsync() => LoadDataAsync(CancellationToken.None);

    public async Task LoadDataAsync(CancellationToken cancellationToken)
    {
        if (_currentProjectService.CurrentProject == null)
            return;

        await LoadCommentsAsync(cancellationToken);
    }

    public override async Task OnNavigatedFromAsync(NavigationContext navigationContext)
    {
        await base.OnNavigatedFromAsync(navigationContext);
        foreach (var commentDto in _sourceCache.Items)
            UnregisterCommentDtoPropertyChanged(commentDto);

        if (!HasChanges || _currentProjectService.CurrentProject == null)
            return;

        var dialogParameters = new DialogParameters
        {
            { "Title", UiText.Get(UiTextKey.UnsavedChangesTitle) },
            { "Message", UiText.Get(UiTextKey.UnsavedChangesMessage) }
        };

        var result = await _dialogHostService.ShowDialogAsync("UnsavedChangesDialog", dialogParameters);
        if (result.Result == DialogButtonResult.OK)
        {
            await SaveCommand.ExecuteAsync(null);
            return;
        }

        if (result.Result == DialogButtonResult.No)
        {
            await DiscardCommand.ExecuteAsync(null);
        }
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

    public Task LoadCommentsAsync() => LoadCommentsAsync(CancellationToken.None);

    public async Task LoadCommentsAsync(CancellationToken cancellationToken)
    {
        var list = await Task.Run(async () =>
        {
            var comments = await _commentService.GetAllCommentDtosAsync();
            cancellationToken.ThrowIfCancellationRequested();
            await ApplyReferencedFlagsAsync(comments);
            MarkDuplicates(comments);
            foreach (var commentDto in comments)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await _validator.ValidateDtoAsync(commentDto);
            }

            return comments;
        }, cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();

        foreach (var commentDto in _sourceCache.Items)
            UnregisterCommentDtoPropertyChanged(commentDto);

        foreach (var commentDto in list)
            RegisterCommentDtoPropertyChanged(commentDto);

        _sourceCache.Edit(cache =>
        {
            cache.Clear();
            cache.AddOrUpdate(list);
        });
        HasChanges = false;
    }
}
