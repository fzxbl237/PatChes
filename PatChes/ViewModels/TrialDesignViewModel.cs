using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AsyncNavigation;
using AsyncNavigation.Abstractions;
using AsyncNavigation.Core;
using AtomUI.Desktop.Controls;
using AtomUI.Localization;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PatChes.Models;
using PatChes.Services;
using PatChes.Services.Interface;
using PatChes.Validations;

namespace PatChes.ViewModels;

public partial class TrialDesignViewModel(ICurrentProjectService projects, TrialDesignStore store,
    TrialDesignCatalogService catalogs, IMessageService messages, IDialogHostService? dialogHostService = null,
    ILanguageManager? languageManager = null) : ViewModelBase
{
    private sealed record DeletedTrialDesignRow(IReadOnlyDictionary<string, string> Values, bool IsOptionalPreset);

    private Project? _project;
    private TrialDesignCatalog? _catalog;
    private CancellationTokenSource? _load;
    private bool _active;
    private bool _dirty;
    private bool _sorting;
    private int _editorSession;
    private readonly Dictionary<int, TrialDesignDraft> _unsaved = new();
    private readonly Dictionary<string, DeletedTrialDesignRow> _deletedRowsByCode = new(TrialDesignCatalog.IgnoreCase);
    private readonly BatchObservableCollection<TrialDesignRow> _rows = [];
    private readonly BatchObservableCollection<TrialDesignRow> _filteredRows = [];
    private readonly BatchObservableCollection<TrialDesignValidationIssue> _validationIssues = [];

    internal event Action? CommittingCellEdit;
    internal event Action<TrialDesignRow>? RowRevealed;
    public ICompleteOptionsAsyncLoader ReferenceOptionsLoader { get; } = catalogs.CreateReferenceOptionsLoader();
    public ObservableCollection<TrialDesignRow> Rows => _rows;
    public ObservableCollection<TrialDesignRow> DisplayedRows => IsErrorOnly ? _filteredRows : _rows;
    public bool CanReorderRows => !IsErrorOnly;
    public ObservableCollection<TrialDesignValidationIssue> ValidationIssues => _validationIssues;
    public TrialDesignValidationReport LastValidationReport { get; private set; } = TrialDesignValidationReport.Empty;
    public bool HasProject => _project != null;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanDeleteSelectedRow)), NotifyCanExecuteChangedFor(nameof(AddRowCommand), nameof(RemoveRowCommand), nameof(CopyRowCommand), nameof(SaveCommand), nameof(ExportCommand), nameof(ExportExcelCommand), nameof(ValidateCommand))]
    private bool _isReady;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanDeleteSelectedRow))]
    private TrialDesignRow? _selectedRow;
    public bool CanDeleteSelectedRow => CanRemoveRow(SelectedRow);
    [ObservableProperty] private string _statusText = string.Empty;
    [ObservableProperty] private bool _isErrorOnly;
    [ObservableProperty] private int _errorCount;
    [ObservableProperty] private int _warningCount;
    [ObservableProperty] private bool _hasValidationIssues;
    [ObservableProperty] private bool _hasValidationErrors;
    [ObservableProperty] private bool _hasOnlyValidationWarnings;
    [ObservableProperty] private string _validationSummaryText = string.Empty;

    partial void OnIsErrorOnlyChanged(bool value)
    {
        RefreshFilteredRows();
        OnPropertyChanged(nameof(DisplayedRows));
        OnPropertyChanged(nameof(CanReorderRows));
    }

    public override Task OnNavigatedToAsync(NavigationContext context)
    {
        if (!_active)
        {
            projects.Changed += ProjectChanged;
            if (languageManager != null)
                languageManager.LanguageChanged += OnLanguageChanged;
        }
        _active = true;
        return LoadAsync();
    }

    public override Task OnNavigatedFromAsync(NavigationContext context)
    {
        _active = false;
        projects.Changed -= ProjectChanged;
        if (languageManager != null)
            languageManager.LanguageChanged -= OnLanguageChanged;
        LeaveProject();
        return Task.CompletedTask;
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => OnLanguageChanged(sender, e));
            return;
        }

        if (HasProject && IsReady)
            UpdateValidationSummaryText(LastValidationReport);
    }

    private void ProjectChanged()
    {
        if (!Dispatcher.UIThread.CheckAccess()) { Dispatcher.UIThread.Post(ProjectChanged); return; }
        if (_active && _project?.Id != projects.CurrentProject?.Id) _ = LoadAsync();
    }

    private void LeaveProject()
    {
        CommittingCellEdit?.Invoke();
        _editorSession++;
        _load?.Cancel();
        _load = null;
        if (_dirty && _project is { } previous)
        {
            var pending = SnapshotDraft();
            try { store.SaveDraft(previous.Id, pending); _unsaved.Remove(previous.Id); }
            catch (Exception ex) { _unsaved[previous.Id] = pending; messages.Error(ex.Message); }
        }
        IsReady = false;
        SelectedRow = null;
        _dirty = false;
        _catalog = null;
        _deletedRowsByCode.Clear();
        foreach (var row in Rows) DetachRow(row);
        Rows.Clear();
        ClearValidationState();
    }

    private async Task LoadAsync()
    {
        LeaveProject();
        _project = projects.CurrentProject;
        OnPropertyChanged(nameof(HasProject));
        if (_project is not { } project) { StatusText = string.Empty; return; }
        using var cts = new CancellationTokenSource();
        _load = cts;
        StatusText = UiText.Get(UiTextKey.TrialLoading);
        try
        {
            var recovered = _unsaved.TryGetValue(project.Id, out var unsavedDraft);
            var study = project.ProjectCode ?? string.Empty;
            var token = cts.Token;

            async Task<LoadedTrialDesign> PrepareAsync()
            {
                var draft = unsavedDraft ?? store.ReadDraftRecords(project.Id);
                IReadOnlyList<IReadOnlyDictionary<string, string>>? source = null;
                string? sourceWarning = null;
                // A damaged/replaced project attachment must not make an existing draft inaccessible.
                try { source = await store.ReadSourceAsync(project.Id, token).ConfigureAwait(false); }
                catch (Exception ex) when (draft != null && !token.IsCancellationRequested) { sourceWarning = ex.Message; }
                token.ThrowIfCancellationRequested();

                var catalog = await catalogs.LoadAsync(project.Id, source ?? [], token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();

                var initial = draft?.Rows ?? source ?? [];
                var migratedDraftReference = false;
                var loadedRows = new List<TrialDesignRow>(initial.Count + catalog.Presets.Count);
                for (var i = 0; i < initial.Count; i++)
                {
                    var row = new TrialDesignRow(catalog, initial[i], draft?.OptionalPresetIndices.Contains(i) == true);
                    if (draft != null && TrialDesignCatalog.IgnoreCase.Equals(row.Ref.Trim(), "CDISC"))
                    {
                        row.Ref = "CDISC CT";
                        migratedDraftReference = true;
                    }
                    row.ApplyDefaultTerminologyIfBlank();
                    loadedRows.Add(row);
                }

                var isNew = draft is null && source is null;
                var missing = catalog.MissingPresetRows(initial, study, includeOptional: isNew);
                foreach (var values in missing)
                    loadedRows.Add(new TrialDesignRow(catalog, values, isOptionalPreset: isNew));

                loadedRows.Sort(RowOrderComparer.Instance);
                var validationReport = TrialDesignValidator.Validate(loadedRows, catalog, study);
                foreach (var row in loadedRows)
                {
                    validationReport.RowErrors.TryGetValue(row, out var errors);
                    row.SetErrorDictionary(errors, notify: false);
                }

                return new LoadedTrialDesign(catalog, loadedRows, validationReport, draft != null, source != null, migratedDraftReference, sourceWarning);
            }

            var loaded = catalogs.CanLoadInBackground
                ? await Task.Run(PrepareAsync, token)
                : await PrepareAsync();

            token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(_load, cts))
                return;

            if (loaded.SourceWarning != null)
                messages.Warning(loaded.SourceWarning);

            _catalog = loaded.Catalog;
            foreach (var row in loaded.Rows)
                AttachRow(row);
            _dirty = recovered || loaded.MigratedDraftReference;
            IsReady = true;
            ApplyValidationReport(loaded.ValidationReport, applyToRows: false);
            _rows.ReplaceAll(loaded.Rows);
            if (IsErrorOnly)
                RefreshFilteredRows();
            StatusText = string.Format(UiText.Get(recovered ? UiTextKey.TrialModified : loaded.HasDraft ? UiTextKey.TrialDraftLoaded :
                loaded.HasSource ? UiTextKey.TrialSourceLoaded : UiTextKey.TrialNoSource), Rows.Count);
        }
        catch (Exception) when (cts.IsCancellationRequested) { }
        catch (Exception ex) { StatusText = ex.Message; messages.Error(ex.Message); }
        finally { if (ReferenceEquals(_load, cts)) _load = null; }
    }

    private sealed record LoadedTrialDesign(
        TrialDesignCatalog Catalog,
        List<TrialDesignRow> Rows,
        TrialDesignValidationReport ValidationReport,
        bool HasDraft,
        bool HasSource,
        bool MigratedDraftReference,
        string? SourceWarning);

    private sealed class BatchObservableCollection<T> : ObservableCollection<T>
    {
        public void ReplaceAll(IReadOnlyList<T> items)
        {
            CheckReentrancy();
            Items.Clear();
            for (var i = 0; i < items.Count; i++)
                Items.Add(items[i]);
            OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
            OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
            OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
        }
    }

    private TrialDesignDraft SnapshotDraft() => new(Rows.Select(row => row.Snapshot()).ToArray(),
        Rows.Select((row, index) => (row, index)).Where(entry => entry.row.IsOptionalPreset).Select(entry => entry.index).ToHashSet());

    private void AttachRow(TrialDesignRow row)
    {
        row.AllocateSequence = item => NextSequence(item.StudyId, item.ParmCode, item);
        row.OrderKeyChanged += OnRowOrderKeyChanged;
        row.DataChanged += MarkDirty;
    }

    private void AddToGrid(TrialDesignRow row, int? insertIndex = null)
    {
        AttachRow(row);
        if (insertIndex is { } index && index >= 0 && index <= Rows.Count)
            Rows.Insert(index, row);
        else
            Rows.Add(row);
    }

    private void DetachRow(TrialDesignRow row)
    {
        row.DataChanged -= MarkDirty;
        row.OrderKeyChanged -= OnRowOrderKeyChanged;
        row.AllocateSequence = null;
    }

    private void OnRowOrderKeyChanged(TrialDesignRow row)
    {
        if (_sorting) return;
        if (KeepRowSorted(row))
            RowRevealed?.Invoke(row);
    }

    private bool KeepRowSorted(TrialDesignRow row)
    {
        var index = Rows.IndexOf(row);
        if (index < 0) return false;

        var target = index;
        if (index > 0 && CompareRows(Rows[index - 1], row) > 0)
        {
            while (target > 0 && CompareRows(Rows[target - 1], row) > 0)
                target--;
        }
        else if (index + 1 < Rows.Count && CompareRows(row, Rows[index + 1]) > 0)
        {
            while (target + 1 < Rows.Count && CompareRows(row, Rows[target + 1]) > 0)
                target++;
        }

        if (target == index) return false;

        _sorting = true;
        try
        {
            Rows.Move(index, target);
        }
        finally
        {
            _sorting = false;
        }
        return true;
    }

    internal static int CompareRows(TrialDesignRow left, TrialDesignRow right)
    {
        if (ReferenceEquals(left, right)) return 0;

        var leftCode = left.ParmCode.Trim();
        var rightCode = right.ParmCode.Trim();
        var leftEmpty = leftCode.Length == 0;
        var rightEmpty = rightCode.Length == 0;
        if (leftEmpty != rightEmpty)
            return leftEmpty ? 1 : -1;

        var codeComparison = TrialDesignCatalog.IgnoreCase.Compare(leftCode, rightCode);
        if (codeComparison != 0)
            return codeComparison;

        var leftSeqText = left.Seq.Trim();
        var rightSeqText = right.Seq.Trim();
        var leftHasNumber = long.TryParse(leftSeqText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var leftSeq);
        var rightHasNumber = long.TryParse(rightSeqText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var rightSeq);
        if (leftHasNumber && rightHasNumber)
        {
            var numberComparison = leftSeq.CompareTo(rightSeq);
            if (numberComparison != 0)
                return numberComparison;
        }
        else if (leftHasNumber != rightHasNumber)
        {
            return leftHasNumber ? -1 : 1;
        }

        return TrialDesignCatalog.IgnoreCase.Compare(leftSeqText, rightSeqText);
    }

    private sealed class RowOrderComparer : IComparer<TrialDesignRow>
    {
        public static readonly RowOrderComparer Instance = new();
        public int Compare(TrialDesignRow? x, TrialDesignRow? y) =>
            ReferenceEquals(x, y) ? 0 : x is null ? -1 : y is null ? 1 : CompareRows(x, y);
    }

    private long NextSequence(string study, string parameter, TrialDesignRow? except = null)
    {
        study = study.TrimEnd(' ');
        parameter = parameter.TrimEnd(' ');
        return TrialDesignCatalog.NextSequence(Rows.Where(row => !ReferenceEquals(row, except) &&
            row.StudyId.TrimEnd(' ') == study && row.ParmCode.TrimEnd(' ') == parameter).Select(row => row.Seq));
    }

    private void MarkDirty()
    {
        _dirty = true;
        ValidateAll();
        StatusText = string.Format(UiText.Get(UiTextKey.TrialModified), Rows.Count);
    }

    internal TrialDesignValidationReport ValidateAll(bool commitPendingEdit = false)
    {
        if (commitPendingEdit)
            CommittingCellEdit?.Invoke();

        var report = TrialDesignValidator.Validate(_rows, _catalog, _project?.ProjectCode ?? string.Empty);
        ApplyValidationReport(report, applyToRows: true);
        if (IsErrorOnly)
            RefreshFilteredRows();

        return report;
    }

    private void ApplyValidationReport(TrialDesignValidationReport report, bool applyToRows)
    {
        LastValidationReport = report;
        if (applyToRows)
        {
            foreach (var row in _rows)
            {
                report.RowErrors.TryGetValue(row, out var errors);
                row.SetErrorDictionary(errors);
            }
        }

        ErrorCount = report.ErrorCount;
        WarningCount = report.WarningCount;
        HasValidationIssues = report.HasIssues;
        HasValidationErrors = report.ErrorCount > 0;
        HasOnlyValidationWarnings = report.ErrorCount == 0 && report.WarningCount > 0;
        UpdateValidationSummaryText(report);
        _validationIssues.ReplaceAll(report.Issues);
    }

    private void UpdateValidationSummaryText(TrialDesignValidationReport report)
    {
        ValidationSummaryText = report.HasIssues
            ? string.Format(UiText.Get(UiTextKey.TrialValidationSummary), report.ErrorCount, report.WarningCount)
            : UiText.Get(UiTextKey.TrialValidationPassed);
    }

    private void ClearValidationState()
    {
        LastValidationReport = TrialDesignValidationReport.Empty;
        ErrorCount = 0;
        WarningCount = 0;
        HasValidationIssues = false;
        HasValidationErrors = false;
        HasOnlyValidationWarnings = false;
        ValidationSummaryText = string.Empty;
        _validationIssues.ReplaceAll([]);
        _filteredRows.ReplaceAll([]);
        if (IsErrorOnly)
            IsErrorOnly = false;
    }

    private void RefreshFilteredRows()
    {
        if (!IsErrorOnly)
        {
            if (_filteredRows.Count > 0)
                _filteredRows.ReplaceAll([]);
            return;
        }

        var filtered = new List<TrialDesignRow>();
        foreach (var row in _rows)
        {
            if (row.HasIssues)
                filtered.Add(row);
        }
        _filteredRows.ReplaceAll(filtered);
    }

    [RelayCommand(CanExecute = nameof(IsReady))]
    private void Validate()
    {
        if (!IsReady) return;
        ValidateAll(commitPendingEdit: true);
        if (HasValidationErrors)
            messages.Error(ValidationSummaryText);
        else if (WarningCount > 0)
            messages.Warning(ValidationSummaryText);
        else
            messages.Success(ValidationSummaryText);
    }

    [RelayCommand]
    private void NavigateToIssue(TrialDesignValidationIssue? issue)
    {
        if (issue?.Row is not { } row || !_rows.Contains(row))
            return;

        if (IsErrorOnly && !row.HasIssues)
            IsErrorOnly = false;

        RowRevealed?.Invoke(row);
    }

    internal IReadOnlyList<TrialDesignParameter> GetRestorableParameters()
    {
        if (_catalog == null)
            return [];

        var existingCodes = Rows
            .Select(row => row.ParmCode.Trim())
            .Where(code => code.Length > 0)
            .ToHashSet(TrialDesignCatalog.IgnoreCase);

        var restorable = new Dictionary<string, TrialDesignParameter>(TrialDesignCatalog.IgnoreCase);
        foreach (var preset in _catalog.Presets)
        {
            if (!preset.IsRequired && !existingCodes.Contains(preset.Code))
                restorable[preset.Code] = preset;
        }

        foreach (var (code, deleted) in _deletedRowsByCode)
        {
            if (existingCodes.Contains(code) || restorable.ContainsKey(code) || _catalog.IsRequired(code))
                continue;

            var name = TrialDesignCatalog.Cell(deleted.Values, "TSPARM");
            if (string.IsNullOrWhiteSpace(name))
                name = _catalog.ParameterName(code) ?? code;

            restorable[code] = new TrialDesignParameter(code, name, IsRequired: false);
        }

        return restorable.Values
            .OrderBy(parameter => parameter.Code, TrialDesignCatalog.IgnoreCase)
            .ToArray();
    }

    internal IReadOnlyList<TrialDesignRow> RestoreParameters(IEnumerable<string> codes)
    {
        if (!IsReady || _catalog == null || _project == null)
            return [];

        var defaultStudy = (Rows.LastOrDefault(r => !string.IsNullOrWhiteSpace(r.StudyId))?.StudyId
            ?? _project.ProjectCode
            ?? string.Empty).TrimEnd(' ');
        var existingCodes = Rows
            .Select(row => row.ParmCode.Trim())
            .Where(code => code.Length > 0)
            .ToHashSet(TrialDesignCatalog.IgnoreCase);
        var presetsByCode = _catalog.Presets.ToDictionary(p => p.Code, TrialDesignCatalog.IgnoreCase);

        var restoredRows = new List<TrialDesignRow>();
        foreach (var rawCode in codes)
        {
            var code = rawCode?.Trim() ?? string.Empty;
            if (code.Length == 0 || existingCodes.Contains(code) || _catalog.IsRequired(code))
                continue;

            TrialDesignRow? restored = null;
            if (_deletedRowsByCode.TryGetValue(code, out var deleted))
            {
                var values = new Dictionary<string, string>(deleted.Values, StringComparer.OrdinalIgnoreCase);
                var study = TrialDesignCatalog.Cell(values, "STUDYID").TrimEnd(' ');
                if (study.Length == 0)
                {
                    study = defaultStudy;
                    values["STUDYID"] = study;
                }
                if (string.IsNullOrWhiteSpace(TrialDesignCatalog.Cell(values, "DOMAIN")))
                    values["DOMAIN"] = "TS";
                values["TSSEQ"] = NextSequence(study, code).ToString(CultureInfo.InvariantCulture);
                restored = new TrialDesignRow(_catalog, values, deleted.IsOptionalPreset);
                _deletedRowsByCode.Remove(code);
            }
            else if (presetsByCode.TryGetValue(code, out var preset) && !preset.IsRequired)
            {
                var values = _catalog.CreatePresetRow(defaultStudy, NextSequence(defaultStudy, preset.Code), preset);
                restored = new TrialDesignRow(_catalog, values, isOptionalPreset: true);
            }

            if (restored == null)
                continue;

            existingCodes.Add(code);
            AddToGrid(restored);
            KeepRowSorted(restored);
            restoredRows.Add(restored);
        }

        if (restoredRows.Count == 0)
            return restoredRows;

        MarkDirty();
        ExportCommand.NotifyCanExecuteChanged();
        ExportExcelCommand.NotifyCanExecuteChanged();
        RowRevealed?.Invoke(restoredRows[0]);
        return restoredRows;
    }

    private void AddBlankRow()
    {
        if (!IsReady || _catalog == null || _project == null) return;
        var study = (Rows.LastOrDefault(r => !string.IsNullOrWhiteSpace(r.StudyId))?.StudyId
            ?? _project.ProjectCode
            ?? string.Empty).TrimEnd(' ');
        var added = new TrialDesignRow(_catalog, TrialDesignCatalog.NewRow(study, NextSequence(study, "")));
        AddToGrid(added);
        KeepRowSorted(added);
        MarkDirty();
        ExportCommand.NotifyCanExecuteChanged();
        ExportExcelCommand.NotifyCanExecuteChanged();
        RowRevealed?.Invoke(added);
    }

    [RelayCommand(CanExecute = nameof(IsReady))]
    private async Task AddRowAsync()
    {
        if (!IsReady || _catalog == null || _project == null) return;
        CommittingCellEdit?.Invoke();

        var restorable = GetRestorableParameters();
        if (dialogHostService != null && restorable.Count > 0)
        {
            var session = _editorSession;
            var result = await dialogHostService.ShowDialogAsync(
                "RestoreTrialDesignParametersDialog",
                new DialogParameters
                {
                    { "Title", UiText.Get(UiTextKey.TrialAddParametersTitle) },
                    { "Items", restorable }
                });

            if (!IsReady || _catalog == null || _project == null || _editorSession != session)
                return;

            if (result.Result != DialogButtonResult.Yes)
                return;

            if (result.Parameters.TryGetValue<bool>("AddBlankRow", out var addBlankRow) && addBlankRow)
            {
                AddBlankRow();
                return;
            }

            if (result.Parameters.TryGetValue<List<string>>("ParameterCodes", out var parameterCodes) &&
                parameterCodes.Count > 0)
            {
                RestoreParameters(parameterCodes);
            }

            return;
        }

        AddBlankRow();
    }

    private bool CanCopyRow(TrialDesignRow? row) => CanRemoveRow(row) && Rows.Contains(row!);

    [RelayCommand(CanExecute = nameof(CanCopyRow))]
    private void CopyRow(TrialDesignRow? row)
    {
        // Required parameters are locked by code, so a duplicate would also be undeletable.
        if (row == null || !CanCopyRow(row)) return;
        CommittingCellEdit?.Invoke();
        if (_catalog == null || !CanCopyRow(row)) return;

        var sourceIndex = Rows.IndexOf(row);
        if (sourceIndex < 0) return;

        const long maxSequence = 9_007_199_254_740_992L;
        long copySequence;
        if (long.TryParse(row.Seq.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var currentSequence) &&
            currentSequence is > 0 and < maxSequence)
        {
            copySequence = currentSequence + 1;
            ShiftCollidingSequences(row.StudyId, row.ParmCode, copySequence);
        }
        else
        {
            copySequence = NextSequence(row.StudyId, row.ParmCode);
        }

        var values = new Dictionary<string, string>(row.Snapshot(), StringComparer.OrdinalIgnoreCase)
        {
            ["TSSEQ"] = copySequence.ToString(CultureInfo.InvariantCulture)
        };
        var copy = new TrialDesignRow(_catalog, values, row.IsOptionalPreset);
        AddToGrid(copy, sourceIndex + 1);
        KeepRowSorted(copy);
        MarkDirty();
        ExportCommand.NotifyCanExecuteChanged();
        ExportExcelCommand.NotifyCanExecuteChanged();
        RowRevealed?.Invoke(copy);
    }

    private void ShiftCollidingSequences(string study, string parameter, long startingSequence)
    {
        const long maxSequence = 9_007_199_254_740_992L;
        study = study.TrimEnd(' ');
        parameter = parameter.TrimEnd(' ');

        var candidates = Rows
            .Select(candidate => (Row: candidate,
                Valid: long.TryParse(candidate.Seq.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var seq),
                Sequence: seq))
            .Where(entry => entry.Valid &&
                entry.Sequence >= startingSequence &&
                entry.Sequence < maxSequence &&
                entry.Row.StudyId.TrimEnd(' ') == study &&
                TrialDesignCatalog.IgnoreCase.Equals(entry.Row.ParmCode.TrimEnd(' '), parameter))
            .OrderBy(entry => entry.Sequence)
            .ToArray();

        var expected = startingSequence;
        foreach (var entry in candidates)
        {
            if (entry.Sequence > expected)
                break;
            if (entry.Sequence == expected)
            {
                entry.Row.SetSequenceSilently(expected + 1);
                expected++;
            }
        }
    }

    internal void HandleRowReordered(TrialDesignRow row)
    {
        if (!IsReady || !Rows.Contains(row))
            return;

        var study = row.StudyId.TrimEnd(' ');
        var parameter = row.ParmCode.TrimEnd(' ');
        var group = Rows.Where(candidate =>
                candidate.StudyId.TrimEnd(' ') == study &&
                TrialDesignCatalog.IgnoreCase.Equals(candidate.ParmCode.TrimEnd(' '), parameter))
            .ToArray();

        var changed = false;
        for (var i = 0; i < group.Length; i++)
            changed |= group[i].SetSequenceSilently(i + 1);

        foreach (var candidate in group)
            KeepRowSorted(candidate);

        if (changed)
            MarkDirty();
    }

    private bool CanRemoveRow(TrialDesignRow? row) => IsReady && row is { IsRequired: false };

    [RelayCommand(CanExecute = nameof(CanRemoveRow))]
    private void RemoveRow(TrialDesignRow? row)
    {
        if (!CanRemoveRow(row)) return;
        CommittingCellEdit?.Invoke();
        if (!Rows.Remove(row!)) return;
        var code = row!.ParmCode.Trim();
        if (code.Length > 0)
            _deletedRowsByCode[code] = new DeletedTrialDesignRow(row.Snapshot(), row.IsOptionalPreset);
        DetachRow(row!);
        MarkDirty();
        ExportCommand.NotifyCanExecuteChanged();
        ExportExcelCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(IsReady))]
    private void Save()
    {
        CommittingCellEdit?.Invoke();
        TrySave();
    }

    internal bool TrySaveBeforeClose()
    {
        CommittingCellEdit?.Invoke();
        return !_dirty || TrySave();
    }

    private bool TrySave()
    {
        if (!IsReady || _project == null) return false;
        try
        {
            store.SaveDraft(_project.Id, SnapshotDraft());
            _unsaved.Remove(_project.Id);
            _dirty = false;
            StatusText = string.Format(UiText.Get(UiTextKey.TrialDraftSaved), Rows.Count);
            return true;
        }
        catch (Exception ex)
        {
            StatusText = ex.Message;
            messages.Error(ex.Message);
            return false;
        }
    }

    private bool CanExport() => IsReady && Rows.Count > 0;

    internal IReadOnlyDictionary<string, string>[] GetExportRows()
    {
        if (!IsReady || _catalog == null || _project == null) throw new InvalidOperationException();
        var rows = Rows.Where(row => !row.IsUnfilledOptionalPreset).Select(row => row.Snapshot()).ToArray();
        var missing = _catalog.MissingPresetRows(rows, _project.ProjectCode ?? "", includeOptional: false)
            .Select(row => $"{row["STUDYID"]}: {row["TSPARMCD"]}").ToArray();
        if (missing.Length != 0)
            throw new InvalidOperationException(string.Format(UiText.Get(UiTextKey.TrialMissingRequired), string.Join(", ", missing)));
        var unfilled = Rows.Where(row => row.IsRequired && string.IsNullOrWhiteSpace(row.Val) && string.IsNullOrWhiteSpace(row.ValNF))
            .Select(row => row.ParmCode).Distinct(TrialDesignCatalog.IgnoreCase).ToArray();
        if (unfilled.Length != 0)
            throw new InvalidOperationException(string.Format(UiText.Get(UiTextKey.TrialUnfilledRequired), string.Join(", ", unfilled)));
        return rows;
    }

    internal IReadOnlyDictionary<string, string>[] GetExcelExportRows()
    {
        if (!IsReady || _catalog == null || _project == null) throw new InvalidOperationException();
        var rows = Rows.Where(row => !row.IsUnfilledOptionalPreset).Select(row => row.Snapshot()).ToArray();
        return rows.Length > 0 ? rows : Rows.Select(row => row.Snapshot()).ToArray();
    }

    [RelayCommand(CanExecute = nameof(CanExport))]
    private async Task ExportExcelAsync()
    {
        if (!CanExport()) return;
        var session = _editorSession;
        try
        {
            CommittingCellEdit?.Invoke();
            var rows = GetExcelExportRows();
            var bytes = TrialDesignExcelWriter.Write(rows);
            var window = TopLevel.GetTopLevel(AtomUI.Desktop.Controls.Window.GetMainWindow());
            if (window == null) return;
            var file = await window.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = UiText.Get(UiTextKey.ExportTsExcel),
                SuggestedFileName = "ts.xlsx",
                DefaultExtension = "xlsx",
                FileTypeChoices = [new FilePickerFileType("Excel Workbook") { Patterns = ["*.xlsx"] }]
            });
            if (file == null || !_active || _editorSession != session) return;
            await using (var stream = await file.OpenWriteAsync())
            {
                if (stream.CanSeek) stream.SetLength(0);
                await stream.WriteAsync(bytes);
            }
            if (_active && _editorSession == session)
                StatusText = string.Format(UiText.Get(UiTextKey.TrialExported), rows.Length, file.Name);
        }
        catch (Exception ex)
        {
            if (_active && _editorSession == session)
            {
                StatusText = ex.Message;
                messages.Error(ex.Message);
            }
        }
    }

    [RelayCommand(CanExecute = nameof(CanExport))]
    private async Task ExportAsync()
    {
        if (!CanExport()) return;
        var session = _editorSession;
        try
        {
            CommittingCellEdit?.Invoke();
            // Validate before opening a file (particularly before truncating an existing export).
            var rows = GetExportRows();
            var bytes = TrialDesignXptWriter.Write(rows);
            var window = TopLevel.GetTopLevel(AtomUI.Desktop.Controls.Window.GetMainWindow());
            if (window == null) return;
            var file = await window.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = UiText.Get(UiTextKey.ExportTsXpt), SuggestedFileName = "ts.xpt", DefaultExtension = "xpt",
                FileTypeChoices = [new FilePickerFileType("SAS XPORT v5") { Patterns = ["*.xpt"] }]
            });
            if (file == null || !_active || _editorSession != session) return;
            await using (var stream = await file.OpenWriteAsync())
            {
                if (stream.CanSeek) stream.SetLength(0);
                await stream.WriteAsync(bytes);
            }
            if (_active && _editorSession == session)
                StatusText = string.Format(UiText.Get(UiTextKey.TrialExported), rows.Length, file.Name);
        }
        catch (Exception ex) { if (_active && _editorSession == session) { StatusText = ex.Message; messages.Error(ex.Message); } }
    }
}
