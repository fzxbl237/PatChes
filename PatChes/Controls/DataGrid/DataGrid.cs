using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.VisualTree;
using AtomLineEdit = AtomUI.Desktop.Controls.LineEdit;
using AtomButton = AtomUI.Desktop.Controls.Button;
using AtomIconButton = AtomUI.Desktop.Controls.IconButton;

using AtomEmpty = AtomUI.Desktop.Controls.Empty;
using AtomUI.Icons.AntDesign;
using Avalonia.Threading;
using PatChes.Controls.Arc;
using PatChes.Controls.DataGrid.Searching;
using PatChes.Services;
using ArcTooltip = PatChes.Controls.Arc.Tooltip;

namespace PatChes.Controls.DataGrid;

public enum DataGridGridLinesVisibility
{
    None,
    Horizontal,
    Vertical,
    Both
}

public enum DataGridSelectionUnit
{
    FullRow,
    Cell
}

public enum DataGridSelectionMode
{
    Single,
    Extended
}

public class DataGrid : TemplatedControl
{
    // Change sets retain row identity and property accessors, never virtualized row indices.
    private sealed record CellChange(object Item, PropertyInfo Property, object? Before, object? After);
    private sealed record HistoryEntry(List<CellChange> Cells, Action? Undo = null, Action? Redo = null, object? RestoredItem = null);
    private readonly LinkedList<HistoryEntry> _past = new();
    private readonly Stack<HistoryEntry> _future = new();
    private List<CellChange>? _pendingChanges;
    private List<(object Item, PropertyInfo Property, object? Before)>? _editingSnapshot;
    private bool _replayingHistory;
    private bool _canUndo;
    private bool _canRedo;
    private AtomIconButton? _undoButton;
    private AtomIconButton? _redoButton;
    private DataGridSelectionOverlay? _selectionOverlay;

    public static readonly StyledProperty<int> UndoLimitProperty =
        AvaloniaProperty.Register<DataGrid, int>(nameof(UndoLimit), 100, coerce: (_, value) => Math.Max(0, value));
    public static readonly DirectProperty<DataGrid, bool> CanUndoProperty =
        AvaloniaProperty.RegisterDirect<DataGrid, bool>(nameof(CanUndo), grid => grid.CanUndo);
    public static readonly DirectProperty<DataGrid, bool> CanRedoProperty =
        AvaloniaProperty.RegisterDirect<DataGrid, bool>(nameof(CanRedo), grid => grid.CanRedo);

    public int UndoLimit { get => GetValue(UndoLimitProperty); set => SetValue(UndoLimitProperty, value); }
    public bool CanUndo => _canUndo;
    public bool CanRedo => _canRedo;

    private sealed class HistoryScope(DataGrid grid) : IDisposable
    {
        public void Dispose()
        {
            var changes = grid._pendingChanges;
            grid._pendingChanges = null;
            if (changes is { Count: > 0 })
                grid.PushHistory(changes);
        }
    }

    private IDisposable BeginHistory()
    {
        _pendingChanges = new List<CellChange>();
        return new HistoryScope(this);
    }

    private static PropertyInfo? GetItemProperty(object item, string path) =>
        item.GetType().GetProperty(path);

    private static bool PropertiesMatch(PropertyInfo? left, PropertyInfo? right) =>
        left != null && right != null &&
        (ReferenceEquals(left, right) ||
         (string.Equals(left.Name, right.Name, StringComparison.Ordinal) &&
          left.DeclaringType == right.DeclaringType));

    private void RecordChange(object item, PropertyInfo property, object? before)
    {
        var after = property.GetValue(item);
        if (_replayingHistory || Equals(before, after)) return;
        var change = new CellChange(item, property, before, after);
        if (_pendingChanges != null) _pendingChanges.Add(change);
        else PushHistory(new List<CellChange> { change });
    }

    private void WriteValue(object item, PropertyInfo property, object? value)
    {
        var before = property.GetValue(item);
        property.SetValue(item, value);
        RecordChange(item, property, before);
    }

    private void PushHistory(List<CellChange> changes) => PushHistory(new HistoryEntry(changes));

    private void PushHistory(HistoryEntry entry)
    {
        _future.Clear();
        if (UndoLimit > 0) _past.AddLast(entry);
        TrimHistory();
    }

    // The owner performs collection and domain-specific changes; they share the cell-edit timeline.
    public void RecordUndoableAction(Action undo, Action redo, object? restoredItem = null)
    {
        if (_replayingHistory) return;
        PushHistory(new HistoryEntry(new List<CellChange>(), undo, redo, restoredItem));
    }

    private void TrimHistory()
    {
        while (_past.Count > UndoLimit) _past.RemoveFirst();
        if (UndoLimit == 0) _future.Clear();
        UpdateUndoState();
    }

    private void UpdateUndoState()
    {
        SetAndRaise(CanUndoProperty, ref _canUndo, _past.Count > 0);
        SetAndRaise(CanRedoProperty, ref _canRedo, _future.Count > 0);
        if (_undoButton != null) _undoButton.IsEnabled = CanUndo && !IsReadOnly;
        if (_redoButton != null) _redoButton.IsEnabled = CanRedo && !IsReadOnly;
    }

    public void ClearHistory()
    {
        _past.Clear();
        _future.Clear();
        UpdateUndoState();
    }

    public void Undo() => ReplayHistory(true);
    public void Redo() => ReplayHistory(false);

    private void ReplayHistory(bool undo)
    {
        if (IsReadOnly) return;
        CancelEdit();
        var entry = undo ? _past.Last?.Value : _future.Count > 0 ? _future.Peek() : null;
        if (entry == null) return;
        var changes = entry.Cells;
        var appliedChanges = new List<CellChange>();
        _replayingHistory = true;
        try
        {
            // Domain actions mutate values behind our back (drag, restore); snapshot the bound
            // columns so those edits still identify the cells they changed.
            var beforeAction = entry.Undo != null ? SnapshotBoundValues(entry.RestoredItem) : null;
            (undo ? entry.Undo : entry.Redo)?.Invoke();
            InvalidateItemsCache();
            if (beforeAction != null)
            {
                foreach (var (item, property, before) in beforeAction)
                {
                    if (FindItemIndex(item) < 0) continue;
                    var after = property.GetValue(item);
                    if (!Equals(before, after)) appliedChanges.Add(new CellChange(item, property, before, after));
                }
            }
            foreach (var change in undo ? changes.AsEnumerable().Reverse() : changes)
            {
                if (FindItemIndex(change.Item) >= 0)
                {
                    var before = change.Property.GetValue(change.Item);
                    change.Property.SetValue(change.Item, undo ? change.Before : change.After);
                    if (!Equals(before, change.Property.GetValue(change.Item)))
                        appliedChanges.Add(change);
                }
            }
        }
        catch
        {
            // A rejecting model setter invalidates the remaining replay assumptions.
            ClearHistory();
            throw;
        }
        finally
        {
            _replayingHistory = false;
        }
        if (undo)
        {
            _past.RemoveLast();
            _future.Push(entry);
        }
        else
        {
            _future.Pop();
            _past.AddLast(entry);
        }
        TrimHistory();
        foreach (var row in _realizedRows)
            foreach (var cell in row.Cells)
                cell.ResetDisplay();
        RefreshSearchResults();
        UpdateReplaceStatus();
        RevealHistoryChanges(appliedChanges);
        if (entry.Undo != null)
        {
            ClearSelectedCells();
            ClearPendingCurrentCellRestore();
            _currentCell = null;
            _currentRow = null;
            if (undo && entry.RestoredItem is { } item && FindItemIndex(item) is var index && index >= 0)
            {
                SelectedItem = item;
                SelectedIndex = index;
                ScrollIntoView(item);
                var column = Columns.Select((value, i) => (value, i)).FirstOrDefault(pair => pair.value.IsVisible);
                if (column.value != null) FocusCell(index, column.i);
                else Focus();
            }
            else
            {
                SelectedIndex = SelectedItem is { } selected ? FindItemIndex(selected) : -1;
                Focus();
            }
        }
        // Queue after all history-specific scrolling. The target row is then realized before the
        // overlay starts, including a restored row that was outside the viewport.
        ScheduleHistoryFlash(entry, appliedChanges);
    }

    private HashSet<DataGridCellPosition> GetHistoryChangePositions(IReadOnlyList<CellChange> changes)
    {
        var items = GetItemsList();
        var rowIndices = new Dictionary<object, int>(ReferenceEqualityComparer.Instance);
        for (var row = 0; row < items.Count; row++)
            if (items[row] is { } item) rowIndices.TryAdd(item, row);

        var positions = new HashSet<DataGridCellPosition>();
        foreach (var change in changes)
        {
            if (!rowIndices.TryGetValue(change.Item, out var row)) continue;
            for (var column = 0; column < Columns.Count; column++)
            {
                if (Columns[column] is DataGridBoundColumn { IsVisible: true, BindingPath: { } path } &&
                    PropertiesMatch(GetItemProperty(change.Item, path), change.Property))
                    positions.Add(new DataGridCellPosition(row, column));
            }
        }
        return positions;
    }

    private void RevealHistoryChanges(IReadOnlyList<CellChange> changes)
    {
        if (SelectionUnit != DataGridSelectionUnit.Cell || changes.Count == 0) return;

        // Resolve after search refresh: history retains item identity, not filtered row indices.
        var items = GetItemsList();
        var selection = GetHistoryChangePositions(changes);
        if (selection.Count == 0) return;

        var anchor = selection.OrderBy(position => position.RowIndex).ThenBy(position => position.ColumnIndex).First();
        ClearPendingCurrentCellRestore();
        _currentCell = null;
        _currentRow = null;
        SelectedIndex = anchor.RowIndex;
        SelectedItem = items[anchor.RowIndex];
        EnsureRowVisible(anchor.RowIndex);
        EnsureHistoryColumnVisible(anchor.ColumnIndex);
        UpdateScrollBars();
        SyncHorizontalOffset();
        RefreshRealizedRowColumnsIfNeeded();
        UpdateViewport();

        _cellSelectionAnchor = anchor;
        ReplaceCellSelection(selection);
        _selectionOverlay?.SelectionChanged();
        _currentRow = _realizedRows.FirstOrDefault(row => row.Index == anchor.RowIndex);
        _currentCell = _currentRow?.Cells.FirstOrDefault(cell => ReferenceEquals(cell.Column, Columns[anchor.ColumnIndex]));
        if (_currentCell != null) _currentCell.Focus();
        else Focus();
    }

    // The wash is independent of cell selection: it also covers full-row mode, undo of a delete and
    // undo of a moved record, where the change is a restored record rather than a bound value.
    private void ScheduleHistoryFlash(HistoryEntry entry, IReadOnlyList<CellChange> changes)
    {
        Dispatcher.UIThread.Post(() => FlashHistoryChanges(entry, changes), DispatcherPriority.Render);
    }

    private void FlashHistoryChanges(HistoryEntry entry, IReadOnlyList<CellChange> changes)
    {
        if (SelectionUnit == DataGridSelectionUnit.Cell && _selectionOverlay is { } overlay)
        {
            // Resolve by item/property instead of realized controls. The target row may have been
            // outside the viewport when the replay started, but RevealHistoryChanges has already
            // scrolled it into view before this callback runs.
            var positions = GetHistoryChangePositions(changes);
            if (positions.Count == 0 && entry.RestoredItem is { } restored)
            {
                var items = GetItemsList();
                var row = items.IndexOf(restored);
                var column = Columns
                    .Select((value, index) => (value, index))
                    .FirstOrDefault(pair => pair.value is DataGridBoundColumn { IsVisible: true });
                if (row >= 0 && column.value != null)
                    positions.Add(new DataGridCellPosition(row, column.index));
            }

            if (positions.Count > 0)
            {
                // Draw the wash in the grid overlay so adjacent cells share one continuous
                // surface and the normal cell separators cannot show through.
                overlay.Flash(positions);
                return;
            }
        }

        var flashed = new HashSet<DataGridCell>();
        foreach (var change in changes)
        {
            foreach (var row in _realizedRows)
            {
                if (!ReferenceEquals(row.DataContext, change.Item)) continue;
                foreach (var cell in row.Cells)
                {
                    if (cell.Column is DataGridBoundColumn { BindingPath: { } path } &&
                        PropertiesMatch(GetItemProperty(change.Item, path), change.Property))
                        flashed.Add(cell);
                }
            }
        }
        foreach (var cell in flashed) cell.FlashHistoryChange();
    }

    // Items touched by a domain undo action: the restored row, the selection, or both.
    private List<(object Item, PropertyInfo Property, object? Before)> SnapshotBoundValues(object? item)
    {
        var result = new List<(object, PropertyInfo, object?)>();
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        foreach (var candidate in new[] { item, SelectedItem })
        {
            if (candidate is null || !seen.Add(candidate)) continue;
            foreach (var column in Columns)
            {
                if (column is not DataGridBoundColumn { IsVisible: true, BindingPath: { } path }) continue;
                var property = GetItemProperty(candidate, path);
                if (property?.CanRead != true) continue;
                result.Add((candidate, property, property.GetValue(candidate)));
            }
        }
        return result;
    }

    private void EnsureHistoryColumnVisible(int columnIndex)
    {
        if (IsColumnFrozen(columnIndex)) return;
        var left = LeftFrozenColumnCount > 0 ? GetLeftFrozenWidth() + RowDragHandleOffset : 0;
        var right = GetViewportWidth() - GetRightFrozenWidth();
        if (right <= left) return;
        var columnLeft = RowDragHandleOffset;
        for (var column = 0; column < columnIndex; column++)
            columnLeft += Columns[column].GetEffectiveWidth();
        var width = Columns[columnIndex].GetEffectiveWidth();
        var visibleLeft = columnLeft - _horizontalOffset;
        if (visibleLeft < left || width > right - left)
            _horizontalOffset = Math.Max(0, columnLeft - left);
        else if (visibleLeft + width > right)
            _horizontalOffset = Math.Max(0, columnLeft + width - right);
    }

    private int FindItemIndex(object rowModel)
    {
        var items = GetItemsList();
        for (var index = 0; index < items.Count; index++)
        {
            if (ReferenceEquals(items[index], rowModel))
                return index;
        }

        return -1;
    }

    private bool _viewportUpdateScheduled;
    private bool _columnRefreshScheduled;
    private bool _horizontalOffsetUpdateScheduled;
    private double _pendingHorizontalOffset;
    private double _lastRealizedHorizontalOffset = double.NaN;
    private double _lastViewportWidth;
    private int? _realizedColumnSignature;
    private int _realizedFirstIndex = -1;
    private int _realizedLastIndex = -1;
    private DataGridScrollPanel? _scrollPanel;
    private DataGridColumnHeadersPresenter? _headersPresenter;
    private Border? _headerClipper;
    private Border? _tableBorder;
    private Grid? _tableGrid;
    private Border? _statusBarBorder;
    private ScrollBar? _vScrollBar;
    private ScrollBar? _hScrollBar;
    private bool _updatingScrollBars;
    private readonly List<DataGridRow> _realizedRows = new();
    private readonly List<DataGridRow> _rowPool = new();
    private readonly HashSet<object> _selectedItems = new(ReferenceEqualityComparer.Instance);
    private readonly ObservableCollection<object> _selectedItemsCollection = new();
    private readonly ReadOnlyObservableCollection<object> _selectedItemsView;
    private const int MaxRowPoolSize = 128;
    private DataGridRow? _currentRow;
    private DataGridCell? _currentCell;
    private int? _pendingCurrentCellRowIndex;
    private DataGridColumn? _pendingCurrentCellColumn;
    private bool _pendingCurrentCellHadFocus;
    private int _selectionAnchorIndex = -1;
    private readonly HashSet<DataGridCellPosition> _selectedCells = new();
    private DataGridCellPosition? _cellSelectionAnchor;
    private bool _isCellSelectionDragging;
    private bool _cellSelectionDidDrag;
    private bool _cellSelectionAppend;
    private Point _cellSelectionStartPoint;
    private IPointer? _cellSelectionPointer;
    private DataGridCell? _pendingClickEditCell;
    private bool _isEditing;
    private bool _templateApplied;
    private TopLevel? _attachedTopLevel;
    private double _verticalOffset;
    private double _horizontalOffset;
    private double _lastArrangeHeight;
    private bool _itemsDirty = true;
    private List<object>? _cachedItems;
    private TextBlock? _statusBar;

    private AtomEmpty? _emptyState;
    private AtomButton? _emptyClearButton;
    private DataGridRow? _draggedRow;
    private DataGridRow? _dragPreviewRow;
    private RowDragAnimation? _dragPreviewAnimation;
    private double? _dragPreviewVisualY;
    private double _dragPreviewTargetY;
    private Control? _rowDragFeedback;
    private Point _rowDragStartPosition;
    private Point _rowDragPosition;
    private bool _isRowDragging;
    private int _rowDropIndex = -1;
    private const double RowDragHandleWidth = 36;
    private static readonly TimeSpan RowDragAnimationDuration = TimeSpan.FromMilliseconds(360);
    private static readonly TimeSpan RowDragAnimationInterval = TimeSpan.FromMilliseconds(16);
    private readonly Dictionary<DataGridRow, RowDragAnimation> _rowDragAnimations = new();
    private DispatcherTimer? _rowDragAnimationTimer;

    private sealed class RowDragAnimation
    {
        public double StartOffset { get; init; }
        public double TargetOffset { get; init; }
        public DateTime StartTime { get; init; }
    }

    // Validation tracking
    private readonly HashSet<INotifyDataErrorInfo> _validationTrackedItems = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<INotifyDataErrorInfo, HashSet<string>?> _pendingValidationUpdates = new(ReferenceEqualityComparer.Instance);
    private bool _validationBatchScheduled;
    private bool _isValid = true;

    // Search support
    private SearchModel? _searchModel;
    private DataGridSearchAdapter? _searchAdapter;
    private AtomLineEdit? _searchTextBox;
    private DispatcherTimer? _searchDebounceTimer;
    private string? _pendingSearchQuery;
    private const int SearchDebounceMilliseconds = 200;
    private TextBlock? _searchCountText;
    private Border? _searchBarBorder;
    private AtomLineEdit? _replaceFindTextBox;
    private AtomLineEdit? _replaceTextBox;
    private TextBlock? _replaceStatusText;
    private Window? _replaceDialog;
    private bool _replaceMode;
    private readonly List<ReplaceCellTarget> _replaceScope = new();
    private int _replaceCurrentIndex;
    private bool _usesExternalSearchModel;
    private sealed record ReplaceCellTarget(object Item, int ColumnIndex);
    private sealed record ReplaceMatch(ReplaceCellTarget Target, PropertyInfo Property, string Text);

    public static readonly StyledProperty<bool> IsSearchBarVisibleProperty =
        AvaloniaProperty.Register<DataGrid, bool>(nameof(IsSearchBarVisible), true);

    public static readonly StyledProperty<SearchHighlightMode> SearchHighlightModeProperty =
        AvaloniaProperty.Register<DataGrid, SearchHighlightMode>(nameof(SearchHighlightMode), SearchHighlightMode.Cell);
    public static readonly StyledProperty<SearchModel?> SearchModelProperty =
        AvaloniaProperty.Register<DataGrid, SearchModel?>(nameof(SearchModel));
    public static readonly StyledProperty<object?> SearchBarRightContentProperty =
        AvaloniaProperty.Register<DataGrid, object?>(nameof(SearchBarRightContent));

    public bool IsSearchBarVisible { get => GetValue(IsSearchBarVisibleProperty); set => SetValue(IsSearchBarVisibleProperty, value); }
    public SearchHighlightMode SearchHighlightMode { get => GetValue(SearchHighlightModeProperty); set => SetValue(SearchHighlightModeProperty, value); }
    public SearchModel? SearchModel { get => GetValue(SearchModelProperty); set => SetValue(SearchModelProperty, value); }
    public object? SearchBarRightContent { get => GetValue(SearchBarRightContentProperty); set => SetValue(SearchBarRightContentProperty, value); }

    public static readonly StyledProperty<string?> EmptyMessageProperty =
        AvaloniaProperty.Register<DataGrid, string?>(nameof(EmptyMessage));

    /// <summary>没有数据时显示的文案，为空时使用内置的“暂无数据”。</summary>
    public string? EmptyMessage { get => GetValue(EmptyMessageProperty); set => SetValue(EmptyMessageProperty, value); }

    public static readonly StyledProperty<IEnumerable?> ItemsSourceProperty =
        AvaloniaProperty.Register<DataGrid, IEnumerable?>(nameof(ItemsSource));
    public static readonly StyledProperty<object?> SelectedItemProperty =
        AvaloniaProperty.Register<DataGrid, object?>(nameof(SelectedItem));
    public static readonly StyledProperty<object?> ScrollIntoViewItemProperty =
        AvaloniaProperty.Register<DataGrid, object?>(nameof(ScrollIntoViewItem));
    public static readonly StyledProperty<bool> SelectScrollIntoViewItemProperty =
        AvaloniaProperty.Register<DataGrid, bool>(nameof(SelectScrollIntoViewItem));
    public static readonly StyledProperty<int> SelectedIndexProperty =
        AvaloniaProperty.Register<DataGrid, int>(nameof(SelectedIndex), -1);
    public static readonly StyledProperty<double> RowHeightProperty =
        AvaloniaProperty.Register<DataGrid, double>(nameof(RowHeight), 28);
    public static readonly StyledProperty<double> ColumnHeaderHeightProperty =
        AvaloniaProperty.Register<DataGrid, double>(nameof(ColumnHeaderHeight), 30);
    public static readonly StyledProperty<IBrush?> HeaderBackgroundProperty =
        AvaloniaProperty.Register<DataGrid, IBrush?>(nameof(HeaderBackground),
            ThemeBrushes.Header);
    public static readonly StyledProperty<IBrush?> RowBackgroundProperty =
        AvaloniaProperty.Register<DataGrid, IBrush?>(nameof(RowBackground),
            ThemeBrushes.Surface);
    public static readonly StyledProperty<IBrush?> AlternatingRowBackgroundProperty =
        AvaloniaProperty.Register<DataGrid, IBrush?>(nameof(AlternatingRowBackground),
            ThemeBrushes.Subtle);
    public static readonly StyledProperty<IBrush?> RowHoverBackgroundProperty =
        AvaloniaProperty.Register<DataGrid, IBrush?>(nameof(RowHoverBackground),
            ThemeBrushes.Hover);
    public static readonly StyledProperty<IBrush?> RowSelectedBackgroundProperty =
        AvaloniaProperty.Register<DataGrid, IBrush?>(nameof(RowSelectedBackground),
            ThemeBrushes.Selected);
    public static readonly StyledProperty<int> LeftFrozenColumnCountProperty =
        AvaloniaProperty.Register<DataGrid, int>(nameof(LeftFrozenColumnCount), 0);
    public static readonly StyledProperty<int> RightFrozenColumnCountProperty =
        AvaloniaProperty.Register<DataGrid, int>(nameof(RightFrozenColumnCount), 0);
    public static readonly StyledProperty<bool> IsReadOnlyProperty =
        AvaloniaProperty.Register<DataGrid, bool>(nameof(IsReadOnly));
    public static readonly StyledProperty<DataGridGridLinesVisibility> GridLinesVisibilityProperty =
        AvaloniaProperty.Register<DataGrid, DataGridGridLinesVisibility>(nameof(GridLinesVisibility), DataGridGridLinesVisibility.Both);
    public static readonly StyledProperty<bool> CanUserReorderRowsProperty =
        AvaloniaProperty.Register<DataGrid, bool>(nameof(CanUserReorderRows));
    public static readonly StyledProperty<DataGridSelectionUnit> SelectionUnitProperty =
        AvaloniaProperty.Register<DataGrid, DataGridSelectionUnit>(nameof(SelectionUnit), DataGridSelectionUnit.FullRow);
    public static readonly StyledProperty<DataGridSelectionMode> SelectionModeProperty =
        AvaloniaProperty.Register<DataGrid, DataGridSelectionMode>(nameof(SelectionMode), DataGridSelectionMode.Single);
    public static readonly StyledProperty<IDataTemplate?> RowDragFeedbackTemplateProperty =
        AvaloniaProperty.Register<DataGrid, IDataTemplate?>(nameof(RowDragFeedbackTemplate));

    public IEnumerable? ItemsSource { get => GetValue(ItemsSourceProperty); set => SetValue(ItemsSourceProperty, value); }
    public object? SelectedItem { get => GetValue(SelectedItemProperty); set => SetValue(SelectedItemProperty, value); }
    public object? ScrollIntoViewItem { get => GetValue(ScrollIntoViewItemProperty); set => SetValue(ScrollIntoViewItemProperty, value); }
    public bool SelectScrollIntoViewItem { get => GetValue(SelectScrollIntoViewItemProperty); set => SetValue(SelectScrollIntoViewItemProperty, value); }
    public int SelectedIndex { get => GetValue(SelectedIndexProperty); set => SetValue(SelectedIndexProperty, value); }
    public double RowHeight { get => GetValue(RowHeightProperty); set => SetValue(RowHeightProperty, value); }
    public double ColumnHeaderHeight { get => GetValue(ColumnHeaderHeightProperty); set => SetValue(ColumnHeaderHeightProperty, value); }
    public IBrush? HeaderBackground { get => GetValue(HeaderBackgroundProperty); set => SetValue(HeaderBackgroundProperty, value); }
    public IBrush? RowBackground { get => GetValue(RowBackgroundProperty); set => SetValue(RowBackgroundProperty, value); }

    /// <summary>
    /// 单元格底下的行底色（行选中 / 悬停优先），供单元格在需要"露出行底色"时使用
    /// （编辑态圆角露出的四个角、选中格的背景）。复用行底色笔刷以跟随主题切换。
    /// </summary>
    internal IBrush GetRowSurfaceBrush(bool isRowSelected, bool isPointerOver)
    {
        if (isRowSelected)
            return RowSelectedBackground ?? ThemeBrushes.Selected;

        if (isPointerOver && RowHoverBackground is { } hover)
            return hover;

        return RowBackground ?? (isPointerOver ? Brushes.Transparent : ThemeBrushes.Surface);
    }

    public IBrush? AlternatingRowBackground { get => GetValue(AlternatingRowBackgroundProperty); set => SetValue(AlternatingRowBackgroundProperty, value); }
    public IBrush? RowHoverBackground { get => GetValue(RowHoverBackgroundProperty); set => SetValue(RowHoverBackgroundProperty, value); }
    public IBrush? RowSelectedBackground { get => GetValue(RowSelectedBackgroundProperty); set => SetValue(RowSelectedBackgroundProperty, value); }
    public int LeftFrozenColumnCount { get => GetValue(LeftFrozenColumnCountProperty); set => SetValue(LeftFrozenColumnCountProperty, value); }
    public int RightFrozenColumnCount { get => GetValue(RightFrozenColumnCountProperty); set => SetValue(RightFrozenColumnCountProperty, value); }
    public bool IsReadOnly { get => GetValue(IsReadOnlyProperty); set => SetValue(IsReadOnlyProperty, value); }
    public DataGridGridLinesVisibility GridLinesVisibility { get => GetValue(GridLinesVisibilityProperty); set => SetValue(GridLinesVisibilityProperty, value); }
    public bool CanUserReorderRows { get => GetValue(CanUserReorderRowsProperty); set => SetValue(CanUserReorderRowsProperty, value); }
    public DataGridSelectionUnit SelectionUnit { get => GetValue(SelectionUnitProperty); set => SetValue(SelectionUnitProperty, value); }
    public DataGridSelectionMode SelectionMode { get => GetValue(SelectionModeProperty); set => SetValue(SelectionModeProperty, value); }
    public IDataTemplate? RowDragFeedbackTemplate { get => GetValue(RowDragFeedbackTemplateProperty); set => SetValue(RowDragFeedbackTemplateProperty, value); }

    public ObservableCollection<DataGridColumn> Columns { get; } = new();
    public IReadOnlyList<object> SelectedItems => _selectedItemsView;
    public IReadOnlyCollection<DataGridCellPosition> SelectedCells => _selectedCells;
    public DataGridRow? CurrentRow => _currentRow;
    internal DataGridRow? DragPreviewRow => _dragPreviewRow;
    public DataGridCell? CurrentCell => _currentCell;
    internal DataGridCellPosition? ActiveSelectionCell => _cellSelectionAnchor;
    public bool IsEditing => _isEditing;
    internal double HorizontalOffset => _horizontalOffset;
    internal double VerticalOffset => _verticalOffset;
    internal DataGridColumnHeadersPresenter? HeadersPresenter => _headersPresenter;
    internal double RowDragHandleOffset => CanUserReorderRows ? RowDragHandleWidth : 0;

    internal double GetLeftFrozenWidth()
    {
        double w = 0;
        int stop = Math.Min(LeftFrozenColumnCount, Columns.Count);
        for (int i = 0; i < stop; i++)
            w += Columns[i].GetEffectiveWidth();
        return w;
    }

    internal double GetRightFrozenWidth()
    {
        double w = 0;
        int start = Math.Max(0, Columns.Count - RightFrozenColumnCount);
        for (int i = start; i < Columns.Count; i++)
            w += Columns[i].GetEffectiveWidth();
        return w;
    }

    internal bool IsColumnFrozen(int columnIndex)
    {
        return columnIndex < LeftFrozenColumnCount
            || columnIndex >= Columns.Count - RightFrozenColumnCount;
    }

    public static readonly RoutedEvent<DataGridPreparingCellForEditEventArgs> PreparingCellForEditEvent =
        RoutedEvent.Register<DataGrid, DataGridPreparingCellForEditEventArgs>(
            nameof(PreparingCellForEdit), RoutingStrategies.Bubble);

    public event EventHandler<DataGridColumnEventArgs>? ColumnHeaderClick;
    public event EventHandler? SelectionChanged;
    public event EventHandler? SelectedCellsChanged;
    public event EventHandler<DataGridPreparingCellForEditEventArgs> PreparingCellForEdit
    {
        add => AddHandler(PreparingCellForEditEvent, value);
        remove => RemoveHandler(PreparingCellForEditEvent, value);
    }
    public event EventHandler<DataGridCellEditEndingEventArgs>? CellEditEnding;
    public event EventHandler<DataGridRowReorderedEventArgs>? RowReordered;

    public bool IsValid
    {
        get => _isValid;
        internal set
        {
            _isValid = value;
            PseudoClasses.Set(":invalid", !value);
        }
    }

    protected override Type StyleKeyOverride => typeof(DataGrid);

    internal bool ShowsVerticalGridLines =>
        GridLinesVisibility is DataGridGridLinesVisibility.Vertical or DataGridGridLinesVisibility.Both;

    static DataGrid()
    {
        BorderThicknessProperty.OverrideDefaultValue<DataGrid>(new Thickness(1));
        CornerRadiusProperty.OverrideDefaultValue<DataGrid>(new CornerRadius(8));
        BorderBrushProperty.OverrideDefaultValue<DataGrid>(ThemeBrushes.Border);
    }

    internal double GridLineThickness => DataGridHairline.GetThickness(this);

    private Thickness EffectiveTableBorderThickness =>
        IsSet(BorderThicknessProperty) ? BorderThickness : new Thickness(GridLineThickness);

    public DataGrid()
    {
        _selectedItemsView = new ReadOnlyObservableCollection<object>(_selectedItemsCollection);
        Columns.CollectionChanged += OnColumnsChanged;
        AddHandler(InputElement.PointerPressedEvent, OnPointerPressedRouted, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(InputElement.KeyDownEvent, OnKeyDownRouted, RoutingStrategies.Tunnel, handledEventsToo: true);
        PointerMoved += OnCellSelectionPointerMoved;
        PointerReleased += OnCellSelectionPointerReleased;
    }

    internal void InvalidateCellOutline() => _selectionOverlay?.InvalidateVisual();

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        EnsureDefaultVisualTree();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        DataGridHairline.AttachScalingListener(this, ref _attachedTopLevel, OnTopLevelScalingChanged);
        RefreshGridLineThickness();
        RefreshRows();
        SyncRealizedValidationSubscriptions();
        foreach (var row in _realizedRows)
            RestoreRowValidationState(row);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _validationCard?.Dismiss();
        DataGridHairline.DetachScalingListener(ref _attachedTopLevel, OnTopLevelScalingChanged);
        if (_subscribedSource != null)
        {
            _subscribedSource.CollectionChanged -= OnItemsSourceCollectionChanged;
            _subscribedSource = null;
        }
        UnsubscribeAllItemValidation();
        base.OnDetachedFromVisualTree(e);
    }

    private void OnTopLevelScalingChanged(object? sender, EventArgs e) => RefreshGridLineThickness();

    private void RefreshGridLineThickness()
    {
        var hairline = GridLineThickness;
        if (_searchBarBorder != null)
            _searchBarBorder.BorderThickness = new Thickness(hairline);
        if (_headerClipper != null)
            _headerClipper.BorderThickness = new Thickness(0, 0, 0, hairline);
        if (_statusBarBorder != null)
            _statusBarBorder.BorderThickness = new Thickness(0, hairline, 0, 0);
        SyncTableBorder();
        SyncHeaderSeparators();
        foreach (var row in _realizedRows)
        {
            row.RefreshVisuals();
            row.InvalidateVisual();
        }
        foreach (var row in _rowPool)
            row.RefreshVisuals();
        _scrollPanel?.UpdateFrozenShadowVisibility();
        _headersPresenter?.UpdateFrozenShadowVisibility();
    }

    private Border BuildSearchBar()
    {
        _usesExternalSearchModel = SearchModel != null;
        AttachSearchModel(SearchModel ?? new SearchModel
        {
            HighlightMode = SearchHighlightMode,
        });

        _searchTextBox = new AtomLineEdit
        {
            PlaceholderText = "搜索...",
            Width = 240,
            Margin = new Thickness(4),
            VerticalContentAlignment = Avalonia.Layout.VerticalAlignment.Center,
            FontSize = 13,
            IsAllowClear = true,
            InnerLeftContent = new SearchOutlined(),
        };

        if (_usesExternalSearchModel)
        {
            _searchTextBox.Bind(TextBox.TextProperty, new Binding("Query")
            {
                Mode = BindingMode.TwoWay,
                UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged,
            });
        }
        _searchTextBox.TextChanged += OnSearchTextChanged;
        _searchTextBox.KeyDown += OnSearchKeyDown;

        var prevBtn = new AtomIconButton
        {
            Icon = new ArrowUpOutlined(),
            Width = 26,
            Height = 26,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            FontSize = 14,
            Margin = new Thickness(2, 0),
            Padding = new Thickness(0),
            MinWidth = 0,
        };
        prevBtn.Click += (_, _) => _searchModel?.MovePrevious();

        var nextBtn = new AtomIconButton
        {
            Icon = new ArrowDownOutlined(),
            Width = 26,
            Height = 26,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            FontSize = 14,
            Margin = new Thickness(2, 0),
            Padding = new Thickness(0),
            MinWidth = 0,
        };
        nextBtn.Click += (_, _) => _searchModel?.MoveNext();

        _searchCountText = new TextBlock
        {
            FontSize = 12,
            Foreground = ThemeBrushes.MutedText,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0),
        };

        var searchControls = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
        };
        searchControls.Children.Add(_searchTextBox);
        searchControls.Children.Add(prevBtn);
        searchControls.Children.Add(nextBtn);
        searchControls.Children.Add(_searchCountText);
        _undoButton = new AtomIconButton
        {
            Icon = new UndoOutlined(),
            IconWidth = 18,
            IconHeight = 18,
            Foreground = ThemeBrushes.Text,
            Width = 26,
            Height = 26,
            Margin = new Thickness(8, 0, 2, 0),
            Padding = new Thickness(0),
            MinWidth = 0,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            Focusable = false
        };
        _redoButton = new AtomIconButton
        {
            Icon = new RedoOutlined(),
            IconWidth = 18,
            IconHeight = 18,
            Foreground = ThemeBrushes.Text,
            Width = 26,
            Height = 26,
            Margin = new Thickness(2, 0),
            Padding = new Thickness(0),
            MinWidth = 0,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            Focusable = false
        };
        ArcTooltip.SetTip(_undoButton, "撤销 (Ctrl+Z)");
        ArcTooltip.SetTip(_redoButton, "重做 (Ctrl+Y / Ctrl+Shift+Z)");
        Avalonia.Automation.AutomationProperties.SetName(_undoButton, "撤销");
        Avalonia.Automation.AutomationProperties.SetName(_redoButton, "重做");
        _undoButton.Click += (_, _) => Undo();
        _redoButton.Click += (_, _) => Redo();
        searchControls.Children.Add(_undoButton);
        searchControls.Children.Add(_redoButton);
        UpdateUndoState();

        var content = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
        };
        content.Children.Add(searchControls);

        var rightContent = new ContentControl
        {
            Content = SearchBarRightContent,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
        };
        Grid.SetColumn(rightContent, 1);
        content.Children.Add(rightContent);

        return new Border
        {
            //Background = new SolidColorBrush(Color.Parse("#F5F5F5")),
            Background = ThemeBrushes.Surface,
            BorderBrush = ThemeBrushes.Border,
            BorderThickness = new Thickness(GridLineThickness),
            CornerRadius = new CornerRadius(6),
            Margin = new Thickness(0, 8, 0, 6),
            Padding = new Thickness(4, 2),
            Child = content,
        };
    }

    private void AttachSearchModel(SearchModel searchModel)
    {
        if (ReferenceEquals(_searchModel, searchModel)) return;

        if (_searchModel != null)
        {
            _searchModel.ResultsChanged -= OnSearchResultsChanged;
            _searchModel.CurrentChanged -= OnSearchCurrentChanged;
        }
        _searchAdapter?.Dispose();

        _searchModel = searchModel;
        _searchAdapter = new DataGridSearchAdapter(_searchModel, this);
        _searchModel.ResultsChanged += OnSearchResultsChanged;
        _searchModel.CurrentChanged += OnSearchCurrentChanged;
    }

    private void UpdateSearchBarVisibility()
    {
        if (_searchBarBorder == null) return;
        _searchBarBorder.IsVisible = IsSearchBarVisible;
        if (!IsSearchBarVisible)
        {
            _searchModel?.Clear();
            _replaceMode = false;
            _replaceScope.Clear();
            _replaceCurrentIndex = 0;
        }
    }

    private void OpenFindBar(bool replaceMode)
    {
        IsSearchBarVisible = true;
        _searchTextBox?.Focus();
    }

    private async void OpenReplaceDialog()
    {
        if (_replaceDialog != null)
        {
            _replaceDialog.Activate();
            return;
        }

        var owner = TopLevel.GetTopLevel(this) as Window;
        if (owner == null)
            return;

        CommitEdit();
        _replaceMode = true;
        CaptureReplaceScope();

        _replaceFindTextBox = new AtomLineEdit
        {
            PlaceholderText = "查找内容",
            MinWidth = 280,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
        };
        _replaceTextBox = new AtomLineEdit
        {
            PlaceholderText = "替换为",
            MinWidth = 280,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
            IsAllowClear = true,
        };
        _replaceStatusText = new TextBlock
        {
            Foreground = ThemeBrushes.MutedText,
            Margin = new Thickness(0, 4, 0, 0),
        };

        _replaceFindTextBox.TextChanged += (_, _) => UpdateReplaceStatus();
        _replaceFindTextBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                ReplaceCurrentMatch();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                _replaceDialog?.Close();
                e.Handled = true;
            }
        };
        _replaceTextBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                ReplaceAllMatches();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                _replaceDialog?.Close();
                e.Handled = true;
            }
        };

        var replaceButton = new AtomButton { Content = "替换", MinWidth = 84 };
        replaceButton.Click += (_, _) => ReplaceCurrentMatch();
        var replaceAllButton = new AtomButton { Content = "全部替换", MinWidth = 84 };
        replaceAllButton.Click += (_, _) => ReplaceAllMatches();
        var closeButton = new AtomButton { Content = "关闭", MinWidth = 84 };
        closeButton.Click += (_, _) => _replaceDialog?.Close();

        var form = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto"),
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            RowSpacing = 8,
            ColumnSpacing = 10,
            Margin = new Thickness(18),
        };
        AddReplaceDialogRow(form, 0, "查找：", _replaceFindTextBox);
        AddReplaceDialogRow(form, 1, "替换：", _replaceTextBox);
        Grid.SetRow(_replaceStatusText, 2);
        Grid.SetColumn(_replaceStatusText, 1);
        form.Children.Add(_replaceStatusText);

        var buttons = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
            Spacing = 8,
        };
        buttons.Children.Add(replaceButton);
        buttons.Children.Add(replaceAllButton);
        buttons.Children.Add(closeButton);
        Grid.SetRow(buttons, 3);
        Grid.SetColumn(buttons, 1);
        form.Children.Add(buttons);

        var dialog = new Window
        {
            Title = "查找和替换",
            Width = 440,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new Border
            {
                Background = ThemeBrushes.Surface,
                Child = form,
            },
        };
        _replaceDialog = dialog;
        dialog.Closed += (_, _) =>
        {
            _replaceDialog = null;
            _replaceFindTextBox = null;
            _replaceTextBox = null;
            _replaceStatusText = null;
            _replaceMode = false;
            _replaceScope.Clear();
            _replaceCurrentIndex = 0;
        };
        dialog.Opened += (_, _) =>
        {
            _replaceFindTextBox?.Focus();
            UpdateReplaceStatus();
        };

        try
        {
            await dialog.ShowDialog(owner);
        }
        catch (InvalidOperationException)
        {
            dialog.Close();
        }
    }

    private static void AddReplaceDialogRow(Grid form, int row, string label, Control editor)
    {
        var labelControl = new TextBlock
        {
            Text = label,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
        };
        Grid.SetRow(labelControl, row);
        Grid.SetColumn(labelControl, 0);
        form.Children.Add(labelControl);
        Grid.SetRow(editor, row);
        Grid.SetColumn(editor, 1);
        form.Children.Add(editor);
    }

    private void CloseFindBar()
    {
        IsSearchBarVisible = false;
        if (_searchTextBox != null) _searchTextBox.Text = string.Empty;
        if (_replaceTextBox != null) _replaceTextBox.Text = string.Empty;
    }

    private void CaptureReplaceScope()
    {
        _replaceScope.Clear();
        _replaceCurrentIndex = 0;
        if (SelectionUnit != DataGridSelectionUnit.Cell || _selectedCells.Count == 0)
            return;

        var items = GetItemsList();
        foreach (var position in _selectedCells.OrderBy(p => p.RowIndex).ThenBy(p => p.ColumnIndex))
        {
            if (position.RowIndex < 0 || position.RowIndex >= items.Count ||
                position.ColumnIndex < 0 || position.ColumnIndex >= Columns.Count)
                continue;
            _replaceScope.Add(new ReplaceCellTarget(items[position.RowIndex], position.ColumnIndex));
        }
    }

    private List<ReplaceMatch> GetReplaceMatches()
    {
        var query = _replaceFindTextBox?.Text;
        if (string.IsNullOrEmpty(query) || _replaceScope.Count == 0)
            return new List<ReplaceMatch>();

        var result = new List<ReplaceMatch>();
        foreach (var target in _replaceScope)
        {
            if (target.ColumnIndex < 0 || target.ColumnIndex >= Columns.Count)
                continue;
            var column = Columns[target.ColumnIndex];
            if (!column.CanEditItem(target.Item) || column is not DataGridBoundColumn boundColumn ||
                string.IsNullOrWhiteSpace(boundColumn.BindingPath))
                continue;

            var property = target.Item.GetType().GetProperty(boundColumn.BindingPath);
            if (property?.CanRead != true || property.PropertyType == typeof(bool))
                continue;
            var text = property.GetValue(target.Item)?.ToString();
            if (string.IsNullOrEmpty(text))
                continue;
            if (text.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0)
                result.Add(new ReplaceMatch(target, property, text));
        }
        return result;
    }

    private void UpdateReplaceStatus()
    {
        if (!_replaceMode || _replaceStatusText == null)
            return;
        var matches = GetReplaceMatches();
        _replaceCurrentIndex = matches.Count == 0 ? 0 : Math.Clamp(_replaceCurrentIndex, 0, matches.Count - 1);
        _replaceStatusText.Text = matches.Count == 0 ? "0 个匹配" : $"{matches.Count} 个匹配";
    }

    private void ReplaceCurrentMatch()
    {
        if (!_replaceMode) return;
        CommitEdit();
        var matches = GetReplaceMatches();
        if (matches.Count == 0)
        {
            UpdateReplaceStatus();
            return;
        }

        var match = matches[Math.Clamp(_replaceCurrentIndex, 0, matches.Count - 1)];
        var query = _replaceFindTextBox?.Text ?? string.Empty;
        var replacement = _replaceTextBox?.Text ?? string.Empty;
        var index = match.Text.IndexOf(query, StringComparison.CurrentCultureIgnoreCase);
        if (index >= 0 && TrySetReplacementValue(match, index, query.Length, replacement))
        {
            RefreshReplacedCell(match.Target);
            _replaceCurrentIndex = (_replaceCurrentIndex + 1) % matches.Count;
            RefreshSearchResults();
        }
        UpdateReplaceStatus();
    }

    private void ReplaceAllMatches()
    {
        if (!_replaceMode) return;
        CommitEdit();
        var matches = GetReplaceMatches();
        if (matches.Count == 0)
        {
            UpdateReplaceStatus();
            return;
        }

        var query = _replaceFindTextBox?.Text ?? string.Empty;
        var replacement = _replaceTextBox?.Text ?? string.Empty;
        var replaced = 0;
        using var history = BeginHistory();
        foreach (var match in matches)
        {
            var updated = ReplaceText(match.Text, query, replacement, out var count);
            if (count == 0 || !TrySetBoundValue(match.Target.Item, match.Property, updated))
                continue;
            replaced += count;
            RefreshReplacedCell(match.Target);
        }

        _replaceCurrentIndex = 0;
        RefreshSearchResults();
        if (_replaceStatusText != null)
            _replaceStatusText.Text = $"已替换 {replaced} 处";
    }

    private bool TrySetReplacementValue(ReplaceMatch match, int index, int length, string replacement)
    {
        var updated = match.Text.Remove(index, length).Insert(index, replacement);
        return TrySetBoundValue(match.Target.Item, match.Property, updated);
    }

    private static string ReplaceText(string text, string query, string replacement, out int count)
    {
        count = 0;
        if (string.IsNullOrEmpty(query)) return text;
        var builder = new System.Text.StringBuilder();
        var start = 0;
        while (start < text.Length)
        {
            var index = text.IndexOf(query, start, StringComparison.CurrentCultureIgnoreCase);
            if (index < 0) break;
            builder.Append(text, start, index - start);
            builder.Append(replacement);
            start = index + query.Length;
            count++;
        }
        if (count == 0) return text;
        builder.Append(text, start, text.Length - start);
        return builder.ToString();
    }

    private bool TrySetBoundValue(object item, PropertyInfo property, string text)
    {
        if (IsReadOnly || property.CanWrite != true) return false;
        if (!TryConvertClipboardValue(text, property.PropertyType, out var converted))
            return false;
        if (Equals(property.GetValue(item), converted)) return false;
        WriteValue(item, property, converted);
        return true;
    }

    private void RefreshReplacedCell(ReplaceCellTarget target)
    {
        var cell = _realizedRows
            .Where(row => ReferenceEquals(row.DataContext, target.Item))
            .SelectMany(row => row.Cells)
            .FirstOrDefault(candidate => Columns.IndexOf(candidate.Column!) == target.ColumnIndex);
        cell?.ResetDisplay();
    }

    private void RefreshSearchResults()
    {
        InvalidateItemsCache();
        UpdateViewport();
        _searchAdapter?.RefreshResults();
    }

    private void OnSearchTextChanged(object? sender, TextChangedEventArgs e)
    {
        if (_searchTextBox == null || _searchModel == null) return;

        var query = _searchTextBox.Text ?? string.Empty;
        if (_searchTextBox.InnerRightContent is Control clearButton)
            clearButton.IsVisible = !string.IsNullOrWhiteSpace(query);

        if (_usesExternalSearchModel) return;

        if (string.IsNullOrWhiteSpace(query))
        {
            _searchDebounceTimer?.Stop();
            _pendingSearchQuery = null;
            _searchModel.Clear();
            return;
        }

        // Debounce: keep typing without re-running the full grid scan on every keystroke.
        if (_searchDebounceTimer == null)
        {
            _searchDebounceTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(SearchDebounceMilliseconds),
            };
            _searchDebounceTimer.Tick += (_, _) =>
            {
                _searchDebounceTimer.Stop();
                var pending = _pendingSearchQuery;
                _pendingSearchQuery = null;
                if (pending != null)
                    _searchModel.Apply(new[] { new SearchDescriptor(pending) });
            };
        }

        _pendingSearchQuery = query;
        _searchDebounceTimer.Stop();
        _searchDebounceTimer.Start();
    }

    private void OnSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (_searchModel == null) return;
        if (e.Key == Key.Enter)
        {
            if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
                _searchModel.MovePrevious();
            else
                _searchModel.MoveNext();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            CloseFindBar();
            e.Handled = true;
        }
    }

    private void OnSearchResultsChanged(object? sender, SearchResultsChangedEventArgs e)
    {
        if (_searchCountText == null || _searchModel == null) return;
        var count = _searchModel.Results.Select(result => result.RowIndex).Distinct().Count();
        _searchCountText.Text = count > 0 ? $"{count} 行结果" : "无结果";

        ClearRows();
        InvalidateItemsCache();
        RefreshRows();
        _scrollPanel?.InvalidateMeasure();
        _scrollPanel?.InvalidateArrange();
    }

    private void OnSearchCurrentChanged(object? sender, SearchCurrentChangedEventArgs e)
    {
        if (_searchModel?.CurrentResult == null) return;
        var result = _searchModel.CurrentResult;
        var items = GetItemsList();
        int filteredIndex = items.IndexOf(result.Item);
        if (filteredIndex >= 0)
        {
            EnsureRowVisible(filteredIndex);
            UpdateScrollBars();
            UpdateViewport();

            var row = _realizedRows.FirstOrDefault(realizedRow => realizedRow.Index == filteredIndex);
            var cell = row?.Cells.FirstOrDefault(candidate => Columns.IndexOf(candidate.Column!) == result.ColumnIndex);
            if (row != null && cell != null)
            {
                SetRowSelection(row, clearOthers: true);
                _selectionAnchorIndex = filteredIndex;
                SelectedIndex = filteredIndex;
                SelectedItem = row.DataContext;

                if (_currentCell != null && _currentCell != cell) _currentCell.IsSelected = false;
                ClearPendingCurrentCellRestore();
                cell.IsSelected = true;
                _currentCell = cell;
                InvalidateCellOutline();
            }
        }

        foreach (var row in _realizedRows)
            row.RefreshSearchHighlights();
    }

    internal SearchHighlightMode EffectiveSearchHighlightMode => _searchModel?.HighlightMode ?? SearchHighlightMode.None;

    internal SearchResult? GetCellSearchResult(DataGridCell cell)
    {
        if (_searchModel == null || _searchModel.Results.Count == 0) return null;
        if (cell.Column == null || cell.DataItem == null) return null;

        var columnIndex = Columns.IndexOf(cell.Column);
        var result = _searchModel.CurrentResult;
        if (result != null && result.Item == cell.DataItem && result.ColumnIndex == columnIndex)
            return result;

        return null;
    }

    internal IReadOnlyList<SearchMatch>? GetCellSearchMatches(DataGridCell cell)
    {
        if (_searchModel == null || _searchModel.Results.Count == 0) return null;
        if (cell.Column == null || cell.DataItem == null) return null;

        var columnIndex = Columns.IndexOf(cell.Column);
        foreach (var result in _searchModel.Results)
        {
            if (result.Item == cell.DataItem && result.ColumnIndex == columnIndex && result.Matches.Count > 0)
                return result.Matches;
        }
        return null;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        EnsureDefaultVisualTree();
        return base.MeasureOverride(availableSize);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        EnsureDefaultVisualTree();
        _lastArrangeHeight = finalSize.Height;
        var r = base.ArrangeOverride(finalSize);
        UpdateStarColumnWidths(GetViewportWidth());
        UpdateScrollBars();
        UpdateViewport();
        RefreshRealizedRowColumnsIfNeeded();
        return r;
    }

    private void EnsureDefaultVisualTree()
    {
        if (_templateApplied) return;

        _headersPresenter = new DataGridColumnHeadersPresenter { OwningGrid = this };
        var hairline = GridLineThickness;
        _headerClipper = new Border
        {
            ClipToBounds = true,
            BorderBrush = ThemeBrushes.Divider,
            BorderThickness = new Thickness(0, 0, 0, hairline),
            Background = HeaderBackground,
            ZIndex = 10,
        };
        _headerClipper.Child = _headersPresenter;

        _scrollPanel = new DataGridScrollPanel
        {
            OwningGrid = this,
            ClipToBounds = true,
        };

        _selectionOverlay = new DataGridSelectionOverlay(this) { IsHitTestVisible = false, ZIndex = 40 };
        _scrollPanel.Children.Add(_selectionOverlay);

        _vScrollBar = new ScrollBar
        {
            Orientation = Avalonia.Layout.Orientation.Vertical,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
        };
        _vScrollBar.ValueChanged += OnVScrollBarChanged;

        _hScrollBar = new ScrollBar
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Stretch,
            Margin = new Thickness(4, 2, 4, 3),
        };
        _hScrollBar.ValueChanged += OnHScrollBarChanged;

        _tableGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            RowDefinitions = new RowDefinitions("Auto,*,Auto,Auto"),
            ClipToBounds = true,
        };
        _tableGrid.SizeChanged += (_, _) => UpdateTableClip();

        Grid.SetRow(_headerClipper, 0);
        Grid.SetColumn(_headerClipper, 0);
        _tableGrid.Children.Add(_headerClipper);

        Grid.SetRow(_scrollPanel, 1);
        Grid.SetColumn(_scrollPanel, 0);
        _tableGrid.Children.Add(_scrollPanel);

        // 空状态与行区域同格，不随行的虚拟化和滚动偏移移动
        _emptyState = BuildEmptyState();
        Grid.SetRow(_emptyState, 1);
        Grid.SetColumn(_emptyState, 0);
        _tableGrid.Children.Add(_emptyState);

        Grid.SetRow(_vScrollBar, 1);
        Grid.SetColumn(_vScrollBar, 1);
        _tableGrid.Children.Add(_vScrollBar);

        Grid.SetRow(_hScrollBar, 2);
        Grid.SetColumn(_hScrollBar, 0);
        _tableGrid.Children.Add(_hScrollBar);

        _statusBar = new TextBlock
        {
            FontSize = 12,
            Foreground = ThemeBrushes.MutedText,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
        };
        _statusBarBorder = new Border
        {
            Background = HeaderBackground ?? ThemeBrushes.Header,
            BorderBrush = ThemeBrushes.Divider,
            BorderThickness = new Thickness(0, hairline, 0, 0),
            Padding = new Thickness(12, 8),
            Child = _statusBar,
        };
        Grid.SetRow(_statusBarBorder, 3);
        Grid.SetColumn(_statusBarBorder, 0);
        Grid.SetColumnSpan(_statusBarBorder, 2);
        _tableGrid.Children.Add(_statusBarBorder);

        _tableBorder = new Border
        {
            Background = Background ?? ThemeBrushes.Surface,
            BorderBrush = BorderBrush,
            BorderThickness = EffectiveTableBorderThickness,
            CornerRadius = CornerRadius,
            ClipToBounds = true,
            Child = _tableGrid,
        };

        var root = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,*"),
            ClipToBounds = true,
        };

        // Search bar
        _searchBarBorder = BuildSearchBar();
        Grid.SetRow(_searchBarBorder, 0);
        root.Children.Add(_searchBarBorder);
        UpdateSearchBarVisibility();

        Grid.SetRow(_tableBorder, 1);
        root.Children.Add(_tableBorder);

        ClipToBounds = true;
        LogicalChildren.Clear();
        VisualChildren.Clear();
        LogicalChildren.Add(root);
        VisualChildren.Add(root);

        _templateApplied = true;
        BuildHeaders();
        RefreshRows();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (_validationCard?.Contains(e.Source) == true)
            return;

        double vpH = GetViewportHeight();
        double vpW = Bounds.Width;
        int itemCount = GetItemCount();
        double totalH = itemCount * RowHeight;
        double totalW = Columns.Sum(c => c.GetEffectiveWidth()) + RowDragHandleOffset;
        double maxV = Math.Max(0, totalH - vpH);
        double maxH = Math.Max(0, totalW - vpW);

        if (e.Delta.Y != 0)
            _verticalOffset = Math.Clamp(_verticalOffset - e.Delta.Y * RowHeight * 3, 0, maxV);
        if (e.Delta.X != 0)
        {
            _horizontalOffset = Math.Clamp(_horizontalOffset - e.Delta.X * 30, 0, maxH);
            ScheduleRealizedRowColumnRefresh();
            SyncHorizontalOffset();
        }

        UpdateScrollBars();
        UpdateViewport();
        e.Handled = true;
    }

    private AtomEmpty BuildEmptyState()
    {
        _emptyClearButton = new AtomButton
        {
            Content = new StackPanel
            {
                Orientation = Avalonia.Layout.Orientation.Horizontal,
                Spacing = 6,
                Children =
                {
                    new Avalonia.Controls.Shapes.Path
                    {
                        Data = Geometry.Parse(
                            "M12.531 3H3a1 1 0 0 0-.742 1.67l7.225 7.989A2 2 0 0 1 10 14v6a1 1 0 0 0 .553.895l2 1A1 1 0 0 0 14 21v-7a2 2 0 0 1 .517-1.341l.427-.473 M16.5 3.5l5 5 M21.5 3.5l-5 5"),
                        Stroke = ThemeBrushes.MutedText,
                        StrokeThickness = 1.75,
                        Stretch = Stretch.Uniform,
                        Width = 16,
                        Height = 16,
                        VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                    },
                    new TextBlock
                    {
                        Text = "清除筛选",
                        VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                    },
                },
            },
            FontSize = 12,
            Padding = new Thickness(10, 4),
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
            IsVisible = false,
        };
        Avalonia.Automation.AutomationProperties.SetName(_emptyClearButton, "清除筛选");
        _emptyClearButton.Click += (_, _) =>
        {
            _searchDebounceTimer?.Stop();
            _pendingSearchQuery = null;
            if (_searchTextBox != null) _searchTextBox.Text = string.Empty;
            _searchModel?.Clear();
            ClearAllFilters();
            Focus();
        };

        return new AtomEmpty
        {
            IsVisible = false,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            Description = "暂无数据",
            Footer = _emptyClearButton,
        };
    }

    /// <summary>行数为零时显示空状态；筛选或搜索导致无结果时给出清除入口。</summary>
    private void UpdateEmptyState()
    {
        if (_emptyState == null) return;

        var empty = GetItemCount() == 0;
        PseudoClasses.Set(":empty", empty);
        _emptyState.IsVisible = empty;
        if (!empty) return;

        var filtering = Columns.Any(column => column.IsFiltered) || HasSearchDescriptors();
        _emptyState.Description = filtering ? "没有匹配的行" : EmptyMessage ?? "暂无数据";
        if (_emptyClearButton != null)
            _emptyClearButton.IsVisible = filtering;
    }

    private void UpdateStatusBar()
    {
        UpdateEmptyState();

        if (_statusBar == null) return;
        int total = GetTotalItemCount();
        int filtered = GetItemCount();
        _statusBar.Text = total == filtered
            ? string.Format(UiText.Get(UiTextKey.RowsCount), total)
            : string.Format(UiText.Get(UiTextKey.RowsCountFiltered), filtered, total);
    }

    private int GetTotalItemCount()
    {
        if (ItemsSource == null) return 0;
        if (ItemsSource is ICollection collection) return collection.Count;
        if (ItemsSource is IReadOnlyCollection<object> readOnly) return readOnly.Count;
        return ItemsSource.Cast<object>().Count();
    }

    private double GetViewportHeight()
    {
        if (_scrollPanel != null && _scrollPanel.Bounds.Height > 1)
            return _scrollPanel.Bounds.Height;

        double vpH = _lastArrangeHeight > 0 ? _lastArrangeHeight : Bounds.Height;
        vpH -= ColumnHeaderHeight;
        if (_statusBar != null) vpH -= 26;
        if (_hScrollBar != null && _hScrollBar.IsVisible) vpH -= _hScrollBar.DesiredSize.Height;
        return Math.Max(0, vpH);
    }

    private double GetViewportWidth()
    {
        double vpW;
        if (_scrollPanel != null && _scrollPanel.Bounds.Width > 1)
        {
            vpW = _scrollPanel.Bounds.Width;
        }
        else
        {
            vpW = Bounds.Width;
            if (_vScrollBar != null && _vScrollBar.IsVisible)
                vpW -= _vScrollBar.DesiredSize.Width;
            if (double.IsNaN(vpW) || double.IsInfinity(vpW) || vpW < 0)
                vpW = 0;
        }

        if (vpW > 1)
            _lastViewportWidth = vpW;
        else if (_lastViewportWidth > 1)
            return _lastViewportWidth;

        return Math.Max(0, vpW);
    }

    private void SyncHorizontalOffset()
    {
        _validationCard?.DismissIfScrolled();
        if (_headersPresenter != null)
        {
            _headersPresenter.HorizontalOffset = _horizontalOffset;
            _headersPresenter.InvalidateArrange();
        }
        foreach (var row in _realizedRows)
        {
            row.InvalidateArrange();
            row.InvalidateVisual();
        }
        // 冻结列阴影的可见性是在 DataGridScrollPanel.ArrangeOverride 里按 HorizontalOffset 算的，
        // 所以这里必须让面板重新 arrange。否则拖水平滚动条回到最左边时，如果已实现的列集合没有变化
        // （有 overscan），RefreshRealizedRowColumnsIfNeeded 会直接返回，阴影就一直留在屏幕上。
        _scrollPanel?.InvalidateArrange();
        _scrollPanel?.UpdateFrozenShadowVisibility();
        _headersPresenter?.UpdateFrozenShadowVisibility();
        _selectionOverlay?.InvalidateVisual();
    }

    private void OnVScrollBarChanged(object? sender, RoutedEventArgs e)
    {
        if (_updatingScrollBars) return;
        _verticalOffset = _vScrollBar!.Value;
        ScheduleViewportUpdate();
    }

    private void ScheduleViewportUpdate()
    {
        if (_viewportUpdateScheduled)
            return;

        _viewportUpdateScheduled = true;
        Dispatcher.UIThread.Post(() =>
        {
            _viewportUpdateScheduled = false;
            if (_templateApplied)
            {
                UpdateViewport();
            }
        }, DispatcherPriority.Render);
    }

    private void OnHScrollBarChanged(object? sender, RoutedEventArgs e)
    {
        if (_updatingScrollBars) return;
        ScheduleHorizontalOffsetUpdate(_hScrollBar!.Value);
    }

    private void ScheduleHorizontalOffsetUpdate(double offset)
    {
        _pendingHorizontalOffset = offset;
        if (_horizontalOffsetUpdateScheduled)
            return;

        _horizontalOffsetUpdateScheduled = true;
        Dispatcher.UIThread.Post(() =>
        {
            _horizontalOffsetUpdateScheduled = false;
            if (!_templateApplied)
                return;

            var nextOffset = _pendingHorizontalOffset;
            if (Math.Abs(_horizontalOffset - nextOffset) < 0.01)
            {
                _scrollPanel?.UpdateFrozenShadowVisibility();
                _headersPresenter?.UpdateFrozenShadowVisibility();
                return;
            }

            _horizontalOffset = nextOffset;
            SyncHorizontalOffset();
            RefreshRealizedRowColumnsIfNeeded();
            _scrollPanel?.UpdateFrozenShadowVisibility();
            _headersPresenter?.UpdateFrozenShadowVisibility();
        }, DispatcherPriority.Render);
    }

    private void UpdateScrollBars()
    {
        if (_vScrollBar == null || _hScrollBar == null) return;
        if (_lastArrangeHeight <= 0 && Bounds.Height <= 0) return;
        double previousVerticalOffset = _verticalOffset;
        double previousHorizontalOffset = _horizontalOffset;
        _updatingScrollBars = true;

        int itemCount = GetItemCount();
        double totalH = itemCount * RowHeight;
        double totalW = Columns.Sum(c => c.GetEffectiveWidth()) + RowDragHandleOffset;

        // First pass: determine which scrollbars are needed
        double vpH = GetViewportHeight();
        double vpW = GetViewportWidth();
        bool vNeeded = totalH > vpH + 1;
        bool hNeeded = totalW > vpW + 1;

        // Show/hide scrollbars
        _vScrollBar.IsVisible = vNeeded;
        _hScrollBar.IsVisible = hNeeded;

        // Second pass: recalculate with actual scrollbar visibility
        if (vNeeded)
        {
            vpH = GetViewportHeight();
            _hScrollBar.IsVisible = totalW > vpW;
            hNeeded = _hScrollBar.IsVisible;
        }
        if (hNeeded)
        {
            vpH = GetViewportHeight();
        }

        if (vNeeded)
        {
            _vScrollBar.Minimum = 0;
            _vScrollBar.Maximum = Math.Max(0, totalH - vpH);
            _vScrollBar.ViewportSize = vpH;
            _vScrollBar.LargeChange = vpH;
            _vScrollBar.SmallChange = RowHeight;
            _verticalOffset = Math.Clamp(_verticalOffset, 0, _vScrollBar.Maximum);
            _vScrollBar.Value = _verticalOffset;
        }
        else
        {
            _verticalOffset = 0;
            _vScrollBar.Value = 0;
        }

        double finalVpW = vNeeded ? GetViewportWidth() : Bounds.Width;
        if (hNeeded)
        {
            _hScrollBar.Minimum = 0;
            _hScrollBar.Maximum = Math.Max(0, totalW - finalVpW);
            _hScrollBar.ViewportSize = finalVpW;
            _hScrollBar.LargeChange = finalVpW;
            _hScrollBar.SmallChange = 50;
            _horizontalOffset = Math.Clamp(_horizontalOffset, 0, _hScrollBar.Maximum);
            _hScrollBar.Value = _horizontalOffset;
        }
        else
        {
            _horizontalOffset = 0;
            _hScrollBar.Value = 0;
        }

        _updatingScrollBars = false;

        if (Math.Abs(_horizontalOffset - previousHorizontalOffset) > 0.01 ||
            (_headersPresenter != null && Math.Abs(_headersPresenter.HorizontalOffset - _horizontalOffset) > 0.01))
        {
            _pendingHorizontalOffset = _horizontalOffset;
            SyncHorizontalOffset();
            RefreshRealizedRowColumnsIfNeeded();
        }

        if (Math.Abs(_verticalOffset - previousVerticalOffset) > 0.01)
        {
            ScheduleViewportUpdate();
        }
    }

    private void UpdateStarColumnWidths(double viewportWidth)
    {
        var stars = Columns.Where(column => column.IsVisible && column.Width.IsStar).ToList();
        if (stars.Count == 0) return;

        double fixedWidth = Columns
            .Where(column => column.IsVisible && !column.Width.IsStar)
            .Sum(column => column.GetEffectiveWidth());
        double remainingWidth = Math.Max(0, viewportWidth - fixedWidth);
        var unresolved = new List<DataGridColumn>(stars);

        while (unresolved.Count > 0)
        {
            double totalWeight = unresolved.Sum(column => column.Width.Value);
            bool constrained = false;
            foreach (var column in unresolved.ToList())
            {
                double targetWidth = totalWeight > 0
                    ? remainingWidth * column.Width.Value / totalWeight
                    : 0;
                double constrainedWidth = Math.Clamp(targetWidth, column.GetLayoutMinWidth(), column.MaxWidth);
                if (Math.Abs(constrainedWidth - targetWidth) < 0.01) continue;

                column.SetActualWidth(constrainedWidth);
                remainingWidth = Math.Max(0, remainingWidth - constrainedWidth);
                unresolved.Remove(column);
                constrained = true;
            }

            if (constrained) continue;
            foreach (var column in unresolved)
            {
                double width = totalWeight > 0
                    ? remainingWidth * column.Width.Value / totalWeight
                    : 0;
                column.SetActualWidth(width);
            }
            break;
        }

        _headersPresenter?.InvalidateArrange();
        foreach (var row in _realizedRows)
        {
            row.InvalidateArrange();
            row.InvalidateVisual();
        }
    }

    private void OnColumnsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        CancelEdit();
        ClearHistory();
        _rowPool.Clear();
        for (int i = 0; i < Columns.Count; i++) { Columns[i].Index = i; Columns[i].DataGridOwner = this; }
        if (_templateApplied) { BuildHeaders(); RefreshRows(); }
    }

    private void BuildHeaders()
    {
        if (_headersPresenter == null) return;
        _headersPresenter.Children.Clear();
        if (CanUserReorderRows)
        {
            _headersPresenter.Children.Add(new Border
            {
                Width = RowDragHandleWidth,
                Height = ColumnHeaderHeight,
                Background = HeaderBackground ?? ThemeBrushes.Header,
                IsHitTestVisible = false,
            });
        }

        int leftFrozen = Math.Min(LeftFrozenColumnCount, Columns.Count);
        int rightFrozen = Math.Min(RightFrozenColumnCount, Columns.Count);
        int totalCount = Columns.Count;

        for (int ci = 0; ci < Columns.Count; ci++)
        {
            if (!Columns[ci].IsVisible) continue;
            if (ci >= leftFrozen && ci < totalCount - rightFrozen)
            {
                var header = new DataGridColumnHeader { OwningColumn = Columns[ci], Height = ColumnHeaderHeight };
                _headersPresenter.Children.Add(header);
            }
        }
        for (int ci = 0; ci < Columns.Count; ci++)
        {
            if (!Columns[ci].IsVisible) continue;
            if (ci < leftFrozen || ci >= totalCount - rightFrozen)
            {
                var header = new DataGridColumnHeader { OwningColumn = Columns[ci], Height = ColumnHeaderHeight };
                _headersPresenter.Children.Add(header);
            }
        }
        if (_headerClipper != null)
            _headerClipper.BorderThickness = new Thickness(0, 0, 0, GridLineThickness);

        _headersPresenter.EnsureFrozenEdgeOverlay();
        _headersPresenter.InvalidateMeasure();
        _headersPresenter.InvalidateArrange();
    }

    internal void OnColumnHeaderClick(DataGridColumn column)
    {
        ColumnHeaderClick?.Invoke(this, new DataGridColumnEventArgs(column));
    }

    internal void OnColumnWidthChanged(DataGridColumn column)
    {
        foreach (var row in _realizedRows)
        {
            foreach (var cell in row.Cells)
            {
                if (cell.Column != null)
                    cell.Width = cell.Column.GetEffectiveWidth();
            }
            row.InvalidateMeasure();
            row.InvalidateArrange();
        }

        _headersPresenter?.InvalidateMeasure();
        _headersPresenter?.InvalidateArrange();
        _scrollPanel?.InvalidateMeasure();
        _scrollPanel?.InvalidateArrange();
        UpdateScrollBars();
        UpdateViewport();
        ScheduleRealizedRowColumnRefresh();
    }

    internal void OnColumnVisibilityChanged(DataGridColumn column)
    {
        if (!_templateApplied) return;
        _rowPool.Clear();
        UpdateStarColumnWidths(GetViewportWidth());
        BuildHeaders();
        foreach (var row in _realizedRows)
        {
            row.UpdateCells();
            row.InvalidateMeasure();
            row.InvalidateArrange();
        }
        _headersPresenter?.InvalidateMeasure();
        _headersPresenter?.InvalidateArrange();
        _scrollPanel?.InvalidateMeasure();
        _scrollPanel?.InvalidateArrange();
        UpdateScrollBars();
        UpdateViewport();
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (!_templateApplied) return;
            UpdateScrollBars();
            UpdateViewport();
            _scrollPanel?.InvalidateArrange();
        }, Avalonia.Threading.DispatcherPriority.Loaded);
    }

    internal bool ShouldRealizeColumn(int columnIndex)
    {
        if (columnIndex < 0 || columnIndex >= Columns.Count || !Columns[columnIndex].IsVisible)
            return false;

        int leftFrozen = Math.Min(LeftFrozenColumnCount, Columns.Count);
        int rightFrozen = Math.Min(RightFrozenColumnCount, Columns.Count - leftFrozen);
        if (columnIndex < leftFrozen || columnIndex >= Columns.Count - rightFrozen)
            return true;

        double leftFrozenWidth = 0;
        for (var i = 0; i < leftFrozen; i++)
            leftFrozenWidth += Columns[i].GetEffectiveWidth();

        double rightFrozenWidth = 0;
        for (var i = Columns.Count - rightFrozen; i < Columns.Count; i++)
            rightFrozenWidth += Columns[i].GetEffectiveWidth();

        var viewportWidth = GetViewportWidth();
        if (viewportWidth <= leftFrozenWidth + rightFrozenWidth)
            return true;

        var viewportLeft = Math.Max(0, HorizontalOffset);
        var scrollableViewportWidth = viewportWidth - leftFrozenWidth - rightFrozenWidth;
        var viewportRight = viewportLeft + scrollableViewportWidth;
        var columnLeft = 0d;
        for (var i = leftFrozen; i < columnIndex; i++)
            columnLeft += Columns[i].GetEffectiveWidth();
        var columnRight = columnLeft + Columns[columnIndex].GetEffectiveWidth();

        // Keep one column of overscan on either side to avoid rebuilding on every pixel of scrolling.
        var overscan = Math.Max(Columns[columnIndex].GetEffectiveWidth(), 120);
        return columnRight >= viewportLeft - overscan && columnLeft <= viewportRight + overscan;
    }

    private int ComputeRealizedColumnSignature()
    {
        unchecked
        {
            var hash = 17;
            for (var i = 0; i < Columns.Count; i++)
            {
                if (ShouldRealizeColumn(i))
                    hash = hash * 31 + (i + 1);
            }
            return hash * 31 + Columns.Count;
        }
    }

    private void RefreshRealizedRowColumnsIfNeeded()
    {
        if (!_templateApplied)
            return;

        var signature = ComputeRealizedColumnSignature();
        if (_realizedColumnSignature == signature)
            return;

        _lastRealizedHorizontalOffset = HorizontalOffset;
        _realizedColumnSignature = signature;
        foreach (var row in _realizedRows)
            row.UpdateCells();
        _scrollPanel?.InvalidateMeasure();
        _scrollPanel?.InvalidateArrange();
    }

    private void ScheduleRealizedRowColumnRefresh()
    {
        if (_columnRefreshScheduled)
            return;

        _columnRefreshScheduled = true;
        Dispatcher.UIThread.Post(() =>
        {
            _columnRefreshScheduled = false;
            RefreshRealizedRowColumnsIfNeeded();
        }, DispatcherPriority.Render);
    }

    private void UpdateViewport()
    {
        var sourceCount = (ItemsSource as System.Collections.ICollection)?.Count ?? -1;
        var cachedCount = _cachedItems?.Count ?? -1;
        if (sourceCount != cachedCount || (_realizedRows.Count == 0 && sourceCount > 0 && _templateApplied))
        {
        }
        if (_scrollPanel == null || ItemsSource == null)
        {
            ClearRows();
            _realizedFirstIndex = -1;
            _realizedLastIndex = -1;
            ClearPendingCurrentCellRestore();
            return;
        }
        int itemCount = GetItemCount();
        if (itemCount <= 0)
        {
            ClearRows();
            _realizedFirstIndex = -1;
            _realizedLastIndex = -1;
            ClearPendingCurrentCellRestore();
            return;
        }
        double vpH = GetViewportHeight();
        if (vpH <= 0) vpH = 600;

        double maxVerticalOffset = Math.Max(0, itemCount * RowHeight - vpH);
        if (_verticalOffset > maxVerticalOffset)
            _verticalOffset = maxVerticalOffset;
        _validationCard?.DismissIfScrolled();

        int first = Math.Max(0, (int)Math.Floor(_verticalOffset / RowHeight) - 2);
        int last = Math.Min(itemCount - 1, (int)Math.Ceiling((_verticalOffset + vpH) / RowHeight) + 2);
        var items = GetItemsList();
        if (first == _realizedFirstIndex && last == _realizedLastIndex)
        {
            foreach (var row in _realizedRows)
            {
                var item = row.Index < items.Count ? items[row.Index] : null;
                if (!ReferenceEquals(row.DataContext, item))
                {
                    ReuseRow(row, row.Index, item);
                    RestoreRowValidationState(row);
                }
                var selected = IsItemSelected(item);
                if (row.IsSelected != selected)
                    row.IsSelected = selected;
            }
            SyncRealizedValidationSubscriptions();
            _scrollPanel.InvalidateArrange();
            _scrollPanel.UpdateFrozenShadowVisibility();
            _headersPresenter?.UpdateFrozenShadowVisibility();
            if (SelectionUnit == DataGridSelectionUnit.Cell)
                ApplyCellSelectionVisuals();
            RestorePendingCurrentCell();
            return;
        }

        var realizedByIndex = new Dictionary<int, DataGridRow>(_realizedRows.Count);
        foreach (var row in _realizedRows)
            realizedByIndex[row.Index] = row;
        for (var index = _realizedRows.Count - 1; index >= 0; index--)
        {
            var row = _realizedRows[index];
            if (row.Index >= first && row.Index <= last)
                continue;

            _realizedRows.RemoveAt(index);
            ReturnRowToPool(row);
        }

        for (int i = first; i <= last; i++)
        {
            if (realizedByIndex.TryGetValue(i, out var existing) && _realizedRows.Contains(existing))
            {
                var item = i < items.Count ? items[i] : null;
                if (!ReferenceEquals(existing.DataContext, item))
                {
                    ReuseRow(existing, i, item);
                    RestoreRowValidationState(existing);
                }
                var selected = IsItemSelected(item);
                if (existing.IsSelected != selected)
                    existing.IsSelected = selected;
                continue;
            }

            var row = ReuseOrCreateRow(i, items);
            _realizedRows.Add(row);
            realizedByIndex[i] = row;
            if (!_scrollPanel.Children.Contains(row))
                _scrollPanel.Children.Add(row);
        }

        SyncRealizedValidationSubscriptions();
        _realizedFirstIndex = first;
        _realizedLastIndex = last;
        _scrollPanel.InvalidateArrange();
        if (SelectionUnit == DataGridSelectionUnit.Cell)
            ApplyCellSelectionVisuals();
        RestorePendingCurrentCell();
    }

    private DataGridRow ReuseOrCreateRow(int index, IList items)
    {
        object? item = index < items.Count ? items[index] : null;

        DataGridRow row;
        if (_rowPool.Count > 0)
        {
            row = _rowPool[^1];
            _rowPool.RemoveAt(_rowPool.Count - 1);
            row.IsVisible = true;
            ReuseRow(row, index, item);
            row.UpdateCells();
            if (!_scrollPanel!.Children.Contains(row))
                _scrollPanel.Children.Add(row);
        }
        else
        {
            row = new DataGridRow { Height = RowHeight, OwningGrid = this };
            row.PointerPressed += OnRowPointerPressed;
            ReuseRow(row, index, item);
            row.UpdateCells();
        }

        bool sel = IsItemSelected(item);
        if (row.IsSelected != sel)
            row.IsSelected = sel;
        if (sel && index == SelectedIndex) _currentRow = row;
        return row;
    }

    private void ReuseRow(DataGridRow row, int index, object? item)
    {
        row.Index = index;
        row.DataContext = item;
        foreach (var cell in row.Cells)
        {
            cell.DataItem = item;
            if (cell.Column != null)
            {
                cell.Width = cell.Column.GetEffectiveWidth();
                if (!cell.TryReuseDisplay())
                {
                    cell.ResetDisplay();
                }
            }
        }
    }

    private void ReturnRowToPool(DataGridRow row)
    {
        var currentCellInRow = row.Cells.Any(cell => ReferenceEquals(cell, _currentCell));
        foreach (var cell in row.Cells)
        {
            if (cell.IsEditing)
                cell.CancelEdit();
        }

        if (currentCellInRow)
            _isEditing = false;

        if (currentCellInRow && _currentCell?.Column is { } column)
        {
            _pendingCurrentCellRowIndex = row.Index;
            _pendingCurrentCellColumn = column;
            _pendingCurrentCellHadFocus = _currentCell.IsFocused;
            _currentCell.IsSelected = false;
            _currentCell = null;
        }

        row.Index = -1;
        row.IsVisible = false;
        if (_rowPool.Count >= MaxRowPoolSize)
        {
            _scrollPanel?.Children.Remove(row);
            return;
        }

        _rowPool.Add(row);
    }

    private void RestorePendingCurrentCell()
    {
        if (_pendingCurrentCellRowIndex is not { } rowIndex || _pendingCurrentCellColumn is not { } column)
            return;

        var row = _realizedRows.FirstOrDefault(candidate => candidate.Index == rowIndex);
        var cell = row?.Cells.FirstOrDefault(candidate => ReferenceEquals(candidate.Column, column));
        if (cell == null)
            return;

        var restoreFocus = _pendingCurrentCellHadFocus;
        ClearPendingCurrentCellRestore();
        cell.IsSelected = true;
        _currentCell = cell;
        if (restoreFocus)
            cell.Focus();
    }

    private void ClearPendingCurrentCellRestore()
    {
        _pendingCurrentCellRowIndex = null;
        _pendingCurrentCellColumn = null;
        _pendingCurrentCellHadFocus = false;
    }

    private void ClearRows()
    {
        foreach (var row in _realizedRows)
        {
            ReturnRowToPool(row);
        }
        UnsubscribeAllItemValidation();

        if (_scrollPanel != null)
        {
            // Remove only realized rows, keeping the frozen-column shadows intact.
            for (int i = _scrollPanel.Children.Count - 1; i >= 0; i--)
            {
                if (_scrollPanel.Children[i] is DataGridRow)
                    _scrollPanel.Children.RemoveAt(i);
            }
        }
        _realizedRows.Clear();
        _realizedFirstIndex = -1;
        _realizedLastIndex = -1;
        _realizedColumnSignature = null;
        _lastRealizedHorizontalOffset = double.NaN;
    }

    private void InvalidateItemsCache()
    {
        _itemsDirty = true;
        _cachedItems = null;
    }

    private IList GetItemsList()
    {
        if (_itemsDirty)
        {
            if (ItemsSource == null) { _cachedItems = new List<object>(); }
            else
            {
                var source = ItemsSource.Cast<object>();
                foreach (var col in Columns.Where(c => c.IsFiltered))
                    source = source.Where(item => col.PassesFilter(item));
                if (_searchModel is { Results.Count: > 0 })
                {
                    var matched = new HashSet<object>(_searchModel.Results.Select(r => r.Item));
                    source = source.Where(item => matched.Contains(item));
                }
                _cachedItems = source.ToList();
            }
            _itemsDirty = false;
        }
        return _cachedItems!;
    }

    internal IEnumerable<object> GetFilterContextItems(DataGridColumn currentColumn)
    {
        if (ItemsSource == null) return Array.Empty<object>();

        IEnumerable<object> source = ItemsSource.Cast<object>();
        foreach (var column in Columns.Where(column => column != currentColumn && column.IsFiltered))
            source = source.Where(column.PassesFilter);

        if (_searchModel is { Results.Count: > 0 })
        {
            var matched = new HashSet<object>(_searchModel.Results.Select(result => result.Item));
            source = source.Where(matched.Contains);
        }

        return source;
    }

    internal int GetItemCount() => GetItemsList().Count;

    internal void OnFilterChanged(DataGridColumn column) => RefreshAfterFilterChange();

    internal void ClearAllFilters()
    {
        var any = false;
        foreach (var column in Columns)
        {
            if (column is not { IsFiltered: true }) continue;
            column.ResetFilterSilent();
            any = true;
        }

        if (any)
            RefreshAfterFilterChange();
    }

    private void RefreshAfterFilterChange()
    {
        if (_isEditing && _currentCell != null)
        {
            var editingCell = _currentCell;
            CommitEdit();
            if (editingCell.IsEditing)
            {
                editingCell.CancelEdit();
                _isEditing = false;
            }
        }

        ResetScrollOffsets();
        SelectedIndex = -1;
        _selectionAnchorIndex = -1;
        _currentRow = null;
        ClearPendingCurrentCellRestore();
        _currentCell = null;
        ClearSelectedCells();
        ClearRows();
        _selectionOverlay?.Reset();
        InvalidateItemsCache();
        UpdateStatusBar();
        UpdateScrollBars();
        UpdateViewport();
        SyncHeaderFilterIcons();
    }

    /// <summary>
    /// 筛选结果变化时把横纵向偏移一起归零，并让已实现的行按新的列实现状态重建单元格。
    /// 不能只把 HorizontalOffset 置零：行和表头只在 offset 差值超过半个像素时才会收到对应的
    /// 重排，而带动画地拖滚动条回到 0 产生的正是这种零点几像素的差值，于是行会停在上一轮的
    /// 偏移上。列实现签名一起失效，取消筛选后的第一帧就能重建出正确的列集合。
    /// </summary>
    private void ResetScrollOffsets()
    {
        _verticalOffset = 0;
        _horizontalOffset = 0;
        _pendingHorizontalOffset = 0;
        _realizedColumnSignature = null;
        _lastRealizedHorizontalOffset = double.NaN;
        if (_hScrollBar != null)
            _hScrollBar.Value = 0;
        if (_vScrollBar != null)
            _vScrollBar.Value = 0;
        SyncHorizontalOffset();
    }

    private void SyncHeaderFilterIcons()
    {
        if (_headersPresenter == null) return;
        foreach (var child in _headersPresenter.Children)
        {
            if (child is not DataGridColumnHeader header) continue;
            header.SyncFilterIcon();
            header.InvalidateArrange();
        }
    }

    private void OnRowPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        // Popup presses can bubble through the row even when the option is outside the cell's bounds.
        if (sender is not DataGridRow row || FloatingBar.IsPopupSource(e.Source))
            return;

        var cell = HitTestCell(row, e.GetPosition(row).X);
        HandlePointerSelection(row, cell, e);
    }

    private void HandlePointerSelection(DataGridRow row, DataGridCell? cell, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;

        var modifiers = e.KeyModifiers;
        var isShift = modifiers.HasFlag(KeyModifiers.Shift);
        var isCtrl = modifiers.HasFlag(KeyModifiers.Control);
        var isCheckBox = cell?.Column is DataGridCheckBoxColumn;

        if (_isEditing && cell != null && cell != _currentCell)
            CommitEdit();

        if (SelectionUnit == DataGridSelectionUnit.Cell && cell != null && !isCheckBox)
        {
            var isPageLink = cell.Column is DataGridPagesColumn && DataGridPagesColumn.IsPageLinkSource(e.Source);
            var isValidationIndicator = cell.IsValidationIndicatorSource(e.Source);
            HandleCellSelection(cell, e, isPageLink, isValidationIndicator);
            if (isValidationIndicator)
                ShowValidationCard(cell, immediate: true);
            // The link still needs to receive the press/release to activate.
            if (!isPageLink) e.Handled = true;
            return;
        }

        if (SelectionUnit == DataGridSelectionUnit.FullRow && !isCheckBox)
            return;

        if (isShift)
        {
            if (_selectionAnchorIndex < 0)
                _selectionAnchorIndex = _currentRow?.Index ?? row.Index;
            SelectRange(_selectionAnchorIndex, row.Index);
        }
        else if (isCtrl)
        {
            SetRowSelection(row, clearOthers: false, selected: !IsItemSelected(row.DataContext));
            _selectionAnchorIndex = row.Index;
        }
        else
        {
            SetRowSelection(row, clearOthers: true, selected: true);
            _selectionAnchorIndex = row.Index;
        }

        row.IsSelected = IsItemSelected(row.DataContext);
        _currentRow = row;
        SelectedIndex = row.Index;
        SelectedItem = row.DataContext;

        if (cell != null)
        {
            if (_currentCell != null && _currentCell != cell)
                _currentCell.IsSelected = false;
            ClearPendingCurrentCellRestore();
            cell.IsSelected = true;
            _currentCell = cell;
        }

        SelectionChanged?.Invoke(this, EventArgs.Empty);

        if (SelectionUnit == DataGridSelectionUnit.Cell && cell != null)
            HandleCellSelection(cell, e);

        e.Handled = true;
    }

    private void HandleCellSelection(DataGridCell cell, PointerPressedEventArgs e, bool isPageLink = false,
        bool isValidationIndicator = false)
    {
        var rowIndex = cell.OwningRow!.Index;
        var columnIndex = Columns.IndexOf(cell.Column!);
        if (rowIndex < 0 || columnIndex < 0)
            return;

        var position = new DataGridCellPosition(rowIndex, columnIndex);
        var modifiers = e.KeyModifiers;
        var isCtrl = modifiers.HasFlag(KeyModifiers.Control);
        var isShift = modifiers.HasFlag(KeyModifiers.Shift);
        var anchor = _cellSelectionAnchor ?? position;
        var wasSingleSelectedCurrentCell = !isCtrl && !isShift &&
            e.ClickCount == 1 &&
            ReferenceEquals(_currentCell, cell) &&
            _selectedCells.Count == 1 &&
            _selectedCells.Contains(position);
        var shouldSingleClickEdit = !isCtrl && !isShift &&
            e.ClickCount == 1 &&
            cell.Column?.ShouldBeginEditOnSingleClick(cell, e) == true;
        _pendingClickEditCell = !isPageLink && !isValidationIndicator && (wasSingleSelectedCurrentCell || shouldSingleClickEdit)
            ? cell : null;

        if (isShift)
        {
            ApplyCellSelectionRange(anchor, position, append: isCtrl);
        }
        else if (isCtrl)
        {
            ToggleCellSelection(position);
            _cellSelectionAnchor = position;
        }
        else
        {
            ApplyCellSelectionRange(position, position, append: false);
            _cellSelectionAnchor = position;
        }

        _currentRow = cell.OwningRow;
        SelectedIndex = rowIndex;
        SelectedItem = cell.DataItem;
        ClearPendingCurrentCellRestore();
        if (_currentCell != null && _currentCell != cell)
            _currentCell.IsSelected = false;
        _currentCell = cell;
        cell.IsSelected = true;
        InvalidateCellOutline();
        if (isPageLink) return;
        var focused = cell.Focus();
        _isCellSelectionDragging = true;
        _cellSelectionDidDrag = false;
        _cellSelectionAppend = isCtrl;
        _cellSelectionStartPoint = e.GetPosition(this);
        _cellSelectionPointer = e.Pointer;
    }

    internal bool TryBeginRowDrag(DataGridRow row, PointerPressedEventArgs e)
    {
        if (!CanUserReorderRows
            || IsReadOnly
            || _isEditing
            || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed
            || Columns.Any(column => column.IsFiltered)
            || (_searchModel?.Results.Count ?? 0) != 0)
        {
            return false;
        }

        _draggedRow = row;
        _rowDragStartPosition = e.GetPosition(this);
        _rowDragPosition = _rowDragStartPosition;
        _rowDropIndex = row.Index;
        return true;
    }

    internal void UpdateRowDrag(DataGridRow row, PointerEventArgs e)
    {
        if (_draggedRow == null || !ReferenceEquals(row, _draggedRow))
            return;

        var position = e.GetPosition(this);
        _rowDragPosition = position;
        if (!_isRowDragging)
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed
                || Math.Abs(position.Y - _rowDragStartPosition.Y) < 4)
                return;

            _isRowDragging = true;
            _draggedRow.Opacity = 0;
            _draggedRow.ZIndex = 0;
            CreateDragPreview();
        }

        UpdateDragLayout(position);
        e.Handled = true;
    }

    internal void CompleteRowDrag(DataGridRow row, PointerReleasedEventArgs e)
    {
        if (_draggedRow == null || !ReferenceEquals(row, _draggedRow))
            return;

        if (_isRowDragging)
        {
            CompleteRowDrag();
            e.Handled = true;
        }

        ResetRowDrag(e.Pointer);
    }

    internal void CancelRowDrag(DataGridRow row, IPointer pointer)
    {
        if (_draggedRow != null && ReferenceEquals(row, _draggedRow))
            ResetRowDrag(pointer);
    }

    private void CreateDragPreview()
    {
        if (_scrollPanel == null || _draggedRow == null || _dragPreviewRow != null)
            return;

        _dragPreviewRow = new DataGridRow
        {
            Index = _draggedRow.Index,
            DataContext = _draggedRow.DataContext,
            Height = RowHeight,
            OwningGrid = this,
            IsHitTestVisible = false,
            ZIndex = 35,
            Opacity = 0.98
        };
        _dragPreviewRow.UpdateCells();
        _dragPreviewRow.SetDragVisualState(true);
        _scrollPanel.Children.Add(_dragPreviewRow);
        CreateRowDragFeedback();
    }

    private void CreateRowDragFeedback()
    {
        if (_scrollPanel == null || _draggedRow == null || RowDragFeedbackTemplate == null || _rowDragFeedback != null)
            return;

        var content = RowDragFeedbackTemplate.Build(_draggedRow.DataContext) as Control;
        if (content == null)
            return;

        content.DataContext = _draggedRow.DataContext;
        content.IsHitTestVisible = false;
        content.ZIndex = 60;
        content.Opacity = 0.98;
        _rowDragFeedback = content;
        _scrollPanel.Children.Add(content);
        content.Measure(new Size(Math.Min(420, Math.Max(0, _scrollPanel.Bounds.Width)), 120));
    }

    private void UpdateDragLayout(Point position)
    {
        UpdateRowDropIndex(position);
        _scrollPanel?.InvalidateArrange();
    }

    private void ApplyDragRowOffsets()
    {
        if (!_isRowDragging || _draggedRow == null)
            return;

        var sourceIndex = _draggedRow.Index;
        var targetIndex = _rowDropIndex;
        foreach (var row in _realizedRows)
        {
            if (row == _draggedRow || row == _dragPreviewRow)
                continue;

            var targetOffset = 0d;
            if (sourceIndex < targetIndex && row.Index > sourceIndex && row.Index <= targetIndex)
                targetOffset = -RowHeight;
            else if (sourceIndex > targetIndex && row.Index >= targetIndex && row.Index < sourceIndex)
                targetOffset = RowHeight;

            AnimateRowDragOffset(row, targetOffset);
        }
    }

    private void AnimateRowDragOffset(DataGridRow row, double targetOffset)
    {
        var now = DateTime.UtcNow;
        var currentOffset = GetCurrentRowDragOffset(row, now);
        if (Math.Abs(currentOffset - targetOffset) < 0.01)
            return;

        _rowDragAnimations[row] = new RowDragAnimation
        {
            StartOffset = currentOffset,
            TargetOffset = targetOffset,
            StartTime = now
        };
        EnsureRowDragAnimationTimer();
    }

    private double GetCurrentRowDragOffset(DataGridRow row, DateTime now)
    {
        if (!_rowDragAnimations.TryGetValue(row, out var animation))
            return row.RenderTransform is TranslateTransform transform ? transform.Y : 0;

        var progress = Math.Clamp(
            (now - animation.StartTime).TotalMilliseconds / RowDragAnimationDuration.TotalMilliseconds,
            0,
            1);
        var easedProgress = 1 - Math.Pow(1 - progress, 3);
        return animation.StartOffset + (animation.TargetOffset - animation.StartOffset) * easedProgress;
    }

    private void EnsureRowDragAnimationTimer()
    {
        _rowDragAnimationTimer ??= new DispatcherTimer
        {
            Interval = RowDragAnimationInterval
        };
        if (!_rowDragAnimationTimer.IsEnabled)
        {
            _rowDragAnimationTimer.Tick += OnRowDragAnimationTick;
            _rowDragAnimationTimer.Start();
        }
    }

    private void OnRowDragAnimationTick(object? sender, EventArgs e)
    {
        var now = DateTime.UtcNow;
        foreach (var pair in _rowDragAnimations.ToArray())
        {
            var row = pair.Key;
            var animation = pair.Value;
            var progress = Math.Clamp(
                (now - animation.StartTime).TotalMilliseconds / RowDragAnimationDuration.TotalMilliseconds,
                0,
                1);
            var easedProgress = 1 - Math.Pow(1 - progress, 3);
            var offset = animation.StartOffset + (animation.TargetOffset - animation.StartOffset) * easedProgress;

            if (Math.Abs(offset) < 0.01 && animation.TargetOffset == 0 && progress >= 1)
                row.RenderTransform = null;
            else
                row.RenderTransform = new TranslateTransform(0, offset);

            if (progress >= 1)
                _rowDragAnimations.Remove(row);
        }

        if (_dragPreviewAnimation != null && _dragPreviewRow != null)
        {
            var animation = _dragPreviewAnimation;
            var progress = Math.Clamp(
                (now - animation.StartTime).TotalMilliseconds / RowDragAnimationDuration.TotalMilliseconds,
                0,
                1);
            var easedProgress = 1 - Math.Pow(1 - progress, 3);
            _dragPreviewVisualY = animation.StartOffset +
                (animation.TargetOffset - animation.StartOffset) * easedProgress;
            SetDragPreviewVisualOffset();

            if (progress >= 1)
            {
                _dragPreviewVisualY = animation.TargetOffset;
                _dragPreviewAnimation = null;
                SetDragPreviewVisualOffset();
            }
        }

        if (_rowDragAnimations.Count == 0 && _dragPreviewAnimation == null && _rowDragAnimationTimer != null)
        {
            _rowDragAnimationTimer.Stop();
            _rowDragAnimationTimer.Tick -= OnRowDragAnimationTick;
        }
    }

    internal void ArrangeDragPreview(DataGridScrollPanel panel, Size finalSize, double verticalOffset)
    {
        if (_dragPreviewRow == null || _rowDropIndex < 0)
            return;

        var targetY = _rowDropIndex * RowHeight - verticalOffset;
        var now = DateTime.UtcNow;
        var currentY = GetCurrentDragPreviewY(now, targetY);
        if (_dragPreviewVisualY == null)
        {
            _dragPreviewVisualY = targetY;
        }
        else if (_dragPreviewAnimation == null || Math.Abs(_dragPreviewAnimation.TargetOffset - targetY) > 0.01)
        {
            _dragPreviewAnimation = new RowDragAnimation
            {
                StartOffset = currentY,
                TargetOffset = targetY,
                StartTime = now
            };
            EnsureRowDragAnimationTimer();
        }

        _dragPreviewTargetY = targetY;
        _dragPreviewVisualY = GetCurrentDragPreviewY(now, targetY);
        _dragPreviewRow.Arrange(new Rect(0, targetY, finalSize.Width, RowHeight));
        SetDragPreviewVisualOffset();
    }

    private double GetCurrentDragPreviewY(DateTime now, double fallbackTargetY)
    {
        if (_dragPreviewAnimation == null)
            return _dragPreviewVisualY ?? fallbackTargetY;

        var progress = Math.Clamp(
            (now - _dragPreviewAnimation.StartTime).TotalMilliseconds / RowDragAnimationDuration.TotalMilliseconds,
            0,
            1);
        var easedProgress = 1 - Math.Pow(1 - progress, 3);
        return _dragPreviewAnimation.StartOffset +
            (_dragPreviewAnimation.TargetOffset - _dragPreviewAnimation.StartOffset) * easedProgress;
    }

    private void SetDragPreviewVisualOffset()
    {
        if (_dragPreviewRow == null || _dragPreviewVisualY == null)
            return;

        var offset = _dragPreviewVisualY.Value - _dragPreviewTargetY;
        _dragPreviewRow.RenderTransform = Math.Abs(offset) < 0.01
            ? null
            : new TranslateTransform(0, offset);
    }

    internal void ArrangeRowDragFeedback(DataGridScrollPanel panel, Size finalSize)
    {
        if (_rowDragFeedback == null || !_isRowDragging)
            return;

        var panelOrigin = panel.TranslatePoint(default, this);
        if (panelOrigin == null)
            return;

        var pointer = _rowDragPosition - panelOrigin.Value;
        var desired = _rowDragFeedback.DesiredSize;
        var x = Math.Clamp(pointer.X + 18, 0, Math.Max(0, finalSize.Width - desired.Width));
        var y = pointer.Y - desired.Height - 10;
        if (y < 4)
            y = Math.Min(finalSize.Height - desired.Height - 4, pointer.Y + 10);
        y = Math.Clamp(y, 4, Math.Max(4, finalSize.Height - desired.Height - 4));
        _rowDragFeedback.Arrange(new Rect(x, y, desired.Width, desired.Height));
    }

    private void UpdateRowDropIndex(Point position)
    {
        if (_scrollPanel == null || _draggedRow == null)
            return;

        var itemCount = GetItemCount();
        if (itemCount == 0)
            return;

        var panelPosition = position - _scrollPanel.TranslatePoint(default, this)!.Value;
        _rowDropIndex = Math.Clamp(
            (int)Math.Floor((panelPosition.Y + _verticalOffset) / RowHeight),
            0,
            itemCount - 1);

        ApplyDragRowOffsets();
        _scrollPanel.InvalidateArrange();
    }

    private void CompleteRowDrag()
    {
        if (_draggedRow == null || _rowDropIndex < 0)
            return;

        var oldIndex = _draggedRow.Index;
        var newIndex = _rowDropIndex;
        if (newIndex == oldIndex)
            return;

        var item = _draggedRow.DataContext;
        var moved = false;
        if (ItemsSource is IList sourceList && !sourceList.IsReadOnly && !sourceList.IsFixedSize
            && oldIndex >= 0 && oldIndex < sourceList.Count)
        {
            sourceList.RemoveAt(oldIndex);
            sourceList.Insert(newIndex, item);
            moved = true;
        }

        RowReordered?.Invoke(this, new DataGridRowReorderedEventArgs(item, oldIndex, newIndex, moved));
        if (moved)
        {
            InvalidateItemsCache();
            UpdateViewport();
        }
    }

    private void ResetRowDrag(IPointer? pointer)
    {
        _rowDragAnimationTimer?.Stop();
        if (_rowDragAnimationTimer != null)
            _rowDragAnimationTimer.Tick -= OnRowDragAnimationTick;
        _rowDragAnimations.Clear();
        _dragPreviewAnimation = null;
        _dragPreviewVisualY = null;
        _dragPreviewTargetY = 0;

        foreach (var row in _realizedRows)
            row.RenderTransform = null;

        if (_dragPreviewRow != null)
        {
            _dragPreviewRow.RenderTransform = null;
            _dragPreviewRow.SetDragVisualState(false);
            _scrollPanel?.Children.Remove(_dragPreviewRow);
            _dragPreviewRow = null;
        }

        if (_rowDragFeedback != null)
        {
            _scrollPanel?.Children.Remove(_rowDragFeedback);
            _rowDragFeedback = null;
        }

        if (_draggedRow != null)
        {
            _draggedRow.Opacity = 1;
            _draggedRow.ZIndex = 0;
            pointer?.Capture(null);
        }

        _draggedRow = null;
        _isRowDragging = false;
        _rowDragPosition = default;
        _rowDropIndex = -1;
    }

    internal bool? GetCheckBoxColumnState(DataGridCheckBoxColumn column)
    {
        var items = GetItemsList();
        if (items.Count == 0)
            return false;

        var selectedCount = items.Cast<object>().Count(item => _selectedItems.Contains(item));
        return selectedCount == 0 ? false : selectedCount == items.Count ? true : null;
    }

    internal void SetCheckBoxColumnValues(DataGridCheckBoxColumn column, bool isChecked)
    {
        var items = GetItemsList().Cast<object>().ToList();
        if (isChecked)
        {
            foreach (var item in items)
                _selectedItems.Add(item);
        }
        else
        {
            foreach (var item in items)
                _selectedItems.Remove(item);
        }

        SyncSelectedItemsCollection();
        RefreshRealizedRowSelection();
        RefreshCheckBoxColumnHeaders(column);
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private void RefreshCheckBoxColumnHeaders(DataGridCheckBoxColumn column)
    {
        if (_headersPresenter == null)
            return;

        foreach (var header in _headersPresenter.Children.OfType<DataGridColumnHeader>())
        {
            if (ReferenceEquals(header.OwningColumn, column))
                header.SyncCheckBoxState();
        }
    }

    private void RefreshAllCheckBoxColumnHeaders()
    {
        if (_headersPresenter == null)
            return;

        foreach (var header in _headersPresenter.Children.OfType<DataGridColumnHeader>())
        {
            if (header.OwningColumn is DataGridCheckBoxColumn)
                header.SyncCheckBoxState();
        }
    }

    internal bool IsItemSelected(object? item)
    {
        return item != null && _selectedItems.Contains(item);
    }

    private void SyncSelectedItemsCollection()
    {
        for (var index = _selectedItemsCollection.Count - 1; index >= 0; index--)
        {
            if (!_selectedItems.Contains(_selectedItemsCollection[index]))
                _selectedItemsCollection.RemoveAt(index);
        }

        foreach (var item in ItemsSource?.Cast<object>() ?? Enumerable.Empty<object>())
        {
            if (_selectedItems.Contains(item) && !_selectedItemsCollection.Contains(item))
                _selectedItemsCollection.Add(item);
        }
    }

    private void PruneSelectedItems()
    {
        var sourceItems = ItemsSource?.Cast<object>().ToHashSet(ReferenceEqualityComparer.Instance)
            ?? new HashSet<object>(ReferenceEqualityComparer.Instance);
        _selectedItems.RemoveWhere(item => !sourceItems.Contains(item));
        SyncSelectedItemsCollection();
    }

    private void RefreshRealizedRowSelection()
    {
        foreach (var realizedRow in _realizedRows)
        {
            realizedRow.IsSelected = IsItemSelected(realizedRow.DataContext);
            foreach (var cell in realizedRow.Cells)
                cell.RefreshCheckBoxState();
        }
    }

    private void SetRowSelection(DataGridRow row, bool clearOthers, bool selected = true)
    {
        if (clearOthers)
            _selectedItems.Clear();

        if (row.DataContext != null)
        {
            if (selected)
                _selectedItems.Add(row.DataContext);
            else
                _selectedItems.Remove(row.DataContext);
        }

        SyncSelectedItemsCollection();
        RefreshRealizedRowSelection();
        RefreshAllCheckBoxColumnHeaders();
    }

    private void SelectItem(object item)
    {
        _selectedItems.Clear();
        _selectedItems.Add(item);
        SyncSelectedItemsCollection();
        RefreshRealizedRowSelection();
        RefreshAllCheckBoxColumnHeaders();
        SelectedItem = item;
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private void SelectRange(int firstIndex, int lastIndex)
    {
        var items = GetItemsList();
        if (items.Count == 0) return;
        int start = Math.Clamp(Math.Min(firstIndex, lastIndex), 0, items.Count - 1);
        int end = Math.Clamp(Math.Max(firstIndex, lastIndex), 0, items.Count - 1);

        _selectedItems.Clear();
        for (int i = start; i <= end; i++)
            _selectedItems.Add(items[i]);

        SyncSelectedItemsCollection();
        RefreshRealizedRowSelection();
        RefreshAllCheckBoxColumnHeaders();
    }

    private DataGridCell? HitTestCell(DataGridRow row, double x)
    {
        foreach (var cell in row.Cells)
        {
            var bounds = cell.Bounds;
            if (x >= bounds.X && x < bounds.X + bounds.Width)
                return cell;
        }
        return null;
    }

    public void OnCellPressed(DataGridCell cell, PointerPressedEventArgs e)
    {
        if (cell.OwningRow == null || !e.GetCurrentPoint(cell).Properties.IsLeftButtonPressed)
            return;

        HandlePointerSelection(cell.OwningRow, cell, e);
    }

    private void OnCellSelectionPointerMoved(object? sender, PointerEventArgs e)
    {
        _validationCard?.OnGridPointerMoved(e);
        if (!_isCellSelectionDragging || !ReferenceEquals(e.Pointer, _cellSelectionPointer))
            return;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;

        var point = e.GetPosition(this);
        if (Math.Abs(point.X - _cellSelectionStartPoint.X) < 3 &&
            Math.Abs(point.Y - _cellSelectionStartPoint.Y) < 3)
            return;

        _cellSelectionDidDrag = true;
        e.Pointer.Capture(this);
        var target = FindCellAtPoint(point);
        if (target?.OwningRow == null)
            return;

        var targetPosition = new DataGridCellPosition(
            target.OwningRow.Index,
            Columns.IndexOf(target.Column!));
        if (targetPosition.RowIndex < 0 || targetPosition.ColumnIndex < 0)
            return;

        ApplyCellSelectionRange(_cellSelectionAnchor ?? targetPosition, targetPosition, append: _cellSelectionAppend);
        _currentRow = target.OwningRow;
        SelectedIndex = targetPosition.RowIndex;
        SelectedItem = target.DataItem;
        _currentCell = target;
        target.IsSelected = true;
        e.Handled = true;
    }

    private void OnCellSelectionPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_isCellSelectionDragging || !ReferenceEquals(e.Pointer, _cellSelectionPointer))
            return;

        var target = FindCellAtPoint(e.GetPosition(this));
        if (_cellSelectionDidDrag && target?.OwningRow != null)
        {
            var targetPosition = new DataGridCellPosition(
                target.OwningRow.Index,
                Columns.IndexOf(target.Column!));
            if (targetPosition.RowIndex >= 0 && targetPosition.ColumnIndex >= 0)
                ApplyCellSelectionRange(_cellSelectionAnchor ?? targetPosition, targetPosition, append: false);
        }

        var didDrag = _cellSelectionDidDrag;
        var pendingClickEditCell = _pendingClickEditCell;
        _pendingClickEditCell = null;
        e.Pointer.Capture(null);
        _cellSelectionPointer = null;
        _cellSelectionAppend = false;
        _isCellSelectionDragging = false;
        _cellSelectionDidDrag = false;
        if (didDrag)
        {
            e.Handled = true;
        }
        else if (!_isEditing &&
            e.InitialPressMouseButton == MouseButton.Left &&
            pendingClickEditCell != null &&
            ReferenceEquals(pendingClickEditCell, target) &&
            ReferenceEquals(pendingClickEditCell, _currentCell) &&
            pendingClickEditCell.Column is not DataGridCheckBoxColumn &&
            pendingClickEditCell.Column?.CanEditItem(pendingClickEditCell.DataItem) == true)
        {
            BeginEdit(pendingClickEditCell);
        }
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (ReferenceEquals(e.Pointer, _cellSelectionPointer))
        {
            _cellSelectionPointer = null;
            _pendingClickEditCell = null;
            _cellSelectionAppend = false;
            _isCellSelectionDragging = false;
            _cellSelectionDidDrag = false;
        }
    }

    private bool IsScrollBarEvent(object? source)
    {
        var visual = source as Visual;
        while (visual != null && !ReferenceEquals(visual, this))
        {
            if (visual is ScrollBar)
                return true;
            visual = visual.GetVisualParent();
        }

        return false;
    }

    private bool IsScrollPanelEvent(object? source)
    {
        var visual = source as Visual;
        while (visual != null && !ReferenceEquals(visual, this))
        {
            if (ReferenceEquals(visual, _scrollPanel))
                return true;
            visual = visual.GetVisualParent();
        }

        return false;
    }

    private DataGridCell? FindCellFromEventSource(object? source)
    {
        var visual = source as Visual;
        while (visual != null && !ReferenceEquals(visual, this))
        {
            if (visual is DataGridCell cell)
                return cell;
            visual = visual.GetVisualParent();
        }

        return null;
    }

    private DataGridCell? FindCellAtPoint(Point point)
    {
        foreach (var row in _realizedRows)
        {
            var rowOrigin = row.TranslatePoint(default, this);
            if (rowOrigin is not { } rowPoint ||
                point.Y < rowPoint.Y || point.Y >= rowPoint.Y + row.Bounds.Height)
                continue;

            foreach (var cell in row.Cells)
            {
                var cellOrigin = cell.TranslatePoint(default, this);
                if (cellOrigin is not { } cellPoint)
                    continue;
                if (point.X >= cellPoint.X && point.X < cellPoint.X + cell.Bounds.Width)
                    return cell;
            }
        }
        return null;
    }

    private DataGridRow? FindRowFromEventSource(object? source)
    {
        var visual = source as Visual;
        while (visual != null && !ReferenceEquals(visual, this))
        {
            if (visual is DataGridRow row)
                return row;
            visual = visual.GetVisualParent();
        }

        return null;
    }

    private DataGridRow? FindRowAtPoint(Point point)
    {
        foreach (var row in _realizedRows)
        {
            var rowOrigin = row.TranslatePoint(default, this);
            if (rowOrigin is { } rowPoint &&
                point.Y >= rowPoint.Y && point.Y < rowPoint.Y + row.Bounds.Height)
                return row;
        }

        return null;
    }

    public void SelectCells(DataGridCellPosition anchor, DataGridCellPosition target, bool append = false)
    {
        ApplyCellSelectionRange(anchor, target, append);
        _cellSelectionAnchor = anchor;
        _selectionOverlay?.SelectionChanged();
    }

    public void ClearSelectedCells()
    {
        if (_selectedCells.Count == 0)
            return;
        _selectedCells.Clear();
        ApplyCellSelectionVisuals();
        _selectionOverlay?.SelectionChanged();
        SelectedCellsChanged?.Invoke(this, EventArgs.Empty);
    }

    private static readonly DataFormat<byte[]> HtmlClipboardFormat = DataFormat.CreateBytesPlatformFormat(
        OperatingSystem.IsWindows() ? "HTML Format" : OperatingSystem.IsMacOS() ? "public.html" : "text/html");

    private async Task CopySelectedCellsAsync()
    {
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard == null || _selectedCells.Count == 0)
            return;

        var minRow = _selectedCells.Min(position => position.RowIndex);
        var maxRow = _selectedCells.Max(position => position.RowIndex);
        var minColumn = _selectedCells.Min(position => position.ColumnIndex);
        var maxColumn = _selectedCells.Max(position => position.ColumnIndex);
        var items = GetItemsList();
        var matrix = new List<IReadOnlyList<string>>(maxRow - minRow + 1);
        var copiedSelection = new HashSet<DataGridCellPosition>(_selectedCells);
        var source = ItemsSource;

        for (var rowIndex = minRow; rowIndex <= maxRow; rowIndex++)
        {
            var values = new List<string>(maxColumn - minColumn + 1);
            for (var columnIndex = minColumn; columnIndex <= maxColumn; columnIndex++)
            {
                var position = new DataGridCellPosition(rowIndex, columnIndex);
                if (!_selectedCells.Contains(position) || rowIndex < 0 || rowIndex >= items.Count ||
                    columnIndex < 0 || columnIndex >= Columns.Count)
                {
                    values.Add(string.Empty);
                    continue;
                }

                values.Add(GetCellClipboardText(items[rowIndex], Columns[columnIndex]));
            }
            matrix.Add(values);
        }

        var tsv = DataGridClipboardText.ToTsv(matrix);
        try
        {
            try
            {
                var item = new DataTransferItem();
                item.SetText(tsv);
                var html = DataGridClipboardText.ToHtml(matrix);
                item.Set(HtmlClipboardFormat, Encoding.UTF8.GetBytes(html));
                var transfer = new DataTransfer();
                transfer.Add(item);
                await clipboard.SetDataAsync(transfer);
            }
            catch (Exception)
            {
                await clipboard.SetTextAsync(tsv);
            }
            if (ReferenceEquals(source, ItemsSource)) _selectionOverlay?.Flash(copiedSelection);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"DataGrid copy failed: {ex.Message}");
        }
    }

    private async Task PasteSelectedCellsAsync()
    {
        var topLevel = TopLevel.GetTopLevel(this);
        var clipboard = topLevel?.Clipboard;
        if (clipboard == null || IsReadOnly || _collectionRefreshQueued)
            return;

        var source = ItemsSource;
        var selection = new HashSet<DataGridCellPosition>(_selectedCells);
        var startBeforeRead = GetClipboardStartPosition();
        if (startBeforeRead == null) return;
        var items = GetItemsList();
        List<List<string>>? matrix = null;
        try
        {
            using var data = await clipboard.TryGetDataAsync();
            if (data != null)
            {
                if (data.Contains(HtmlClipboardFormat) && await data.TryGetValueAsync(HtmlClipboardFormat) is { Length: > 0 } bytes)
                    matrix = DataGridClipboardText.ParseHtml(Encoding.UTF8.GetString(bytes));
                if (matrix != null && !matrix.Any(row => row.Count > 0))
                    matrix = null;
                if (matrix == null && await data.TryGetTextAsync() is { Length: > 0 } text)
                    matrix = DataGridClipboardText.ParseTsv(text);
            }
            if (matrix == null && await clipboard.TryGetTextAsync() is { Length: > 0 } fallbackText)
                matrix = DataGridClipboardText.ParseTsv(fallbackText);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"DataGrid paste failed: {ex.Message}");
            return;
        }
        // Collection notifications are applied in a queued refresh; positions are stale even before it runs.
        if (matrix is not { Count: > 0 } || IsReadOnly || _isEditing || _collectionRefreshQueued ||
            !ReferenceEquals(topLevel, TopLevel.GetTopLevel(this)) || !ReferenceEquals(source, ItemsSource) ||
            !ReferenceEquals(items, GetItemsList()) || !selection.SetEquals(_selectedCells) ||
            startBeforeRead != GetClipboardStartPosition()) return;
        var start = startBeforeRead;
        var sourceRows = matrix.Select(row => row.ToArray()).ToArray();
        var sourceColumnCount = sourceRows.Max(row => row.Length);
        if (sourceColumnCount == 0) return;
        var selectionRows = selection.Count > 0 ? selection.Max(p => p.RowIndex) - start.Value.RowIndex + 1 : 1;
        var selectionColumns = selection.Count > 0 ? selection.Max(p => p.ColumnIndex) - start.Value.ColumnIndex + 1 : 1;
        var isRectangularSelection = selection.Count == (long)selectionRows * selectionColumns;
        var rowsFit = selectionRows % sourceRows.Length == 0;
        var columnsFit = selectionColumns % sourceColumnCount == 0;
        // A rectangular selection can repeat along one axis even when the source is wider or taller.
        var targetRowCount = rowsFit && (isRectangularSelection || columnsFit) ? selectionRows : sourceRows.Length;
        var targetColumnCount = columnsFit && (isRectangularSelection || rowsFit) ? selectionColumns : sourceColumnCount;
        var fillSparseSelection = !isRectangularSelection &&
            (targetRowCount > sourceRows.Length || targetColumnCount > sourceColumnCount);
        using var history = BeginHistory();
        var changedPositions = new List<DataGridCellPosition>();

        for (var rowOffset = 0; rowOffset < targetRowCount; rowOffset++)
        {
            var sourceValues = sourceRows[rowOffset % sourceRows.Length];
            for (var columnOffset = 0; columnOffset < targetColumnCount; columnOffset++)
            {
                var rowIndex = start.Value.RowIndex + rowOffset;
                var columnIndex = start.Value.ColumnIndex + columnOffset;
                var position = new DataGridCellPosition(rowIndex, columnIndex);
                if (fillSparseSelection && !selection.Contains(position))
                    continue;
                if (rowIndex < 0 || rowIndex >= items.Count || columnIndex < 0 || columnIndex >= Columns.Count)
                    continue;

                var item = items[rowIndex];
                var column = Columns[columnIndex];
                if (item == null || !column.CanEditItem(item) ||
                    column is not DataGridBoundColumn boundColumn ||
                    string.IsNullOrWhiteSpace(boundColumn.BindingPath))
                    continue;

                var property = GetItemProperty(item, boundColumn.BindingPath);
                var sourceColumnIndex = columnOffset % sourceColumnCount;
                var clipboardValue = sourceColumnIndex < sourceValues.Length
                    ? sourceValues[sourceColumnIndex]
                    : string.Empty;
                if (property?.CanWrite != true ||
                    !TryConvertClipboardValue(clipboardValue, property.PropertyType, out var convertedValue))
                    continue;

                if (Equals(property.GetValue(item), convertedValue))
                    continue;

                WriteValue(item, property, convertedValue);
                changedPositions.Add(position);
            }
        }

        foreach (var position in changedPositions)
        {
            var cell = _realizedRows
                .Where(row => row.Index == position.RowIndex)
                .SelectMany(row => row.Cells)
                .FirstOrDefault(cell => Columns.IndexOf(cell.Column!) == position.ColumnIndex);
            cell?.ResetDisplay();
        }
        var target = new DataGridCellPosition(
            Math.Min(items.Count - 1, start.Value.RowIndex + targetRowCount - 1),
            Math.Min(Columns.Count - 1, start.Value.ColumnIndex + targetColumnCount - 1));
        // Search refresh resets the overlay and can change displayed row indices.
        // Keep the pasted rows by identity, then select and flash their new positions.
        var pastedRows = new List<object>();
        for (var row = start.Value.RowIndex; row <= target.RowIndex; row++)
            if (items[row] is { } item) pastedRows.Add(item);
        RefreshSearchResults();
        UpdateReplaceStatus();
        var refreshedItems = GetItemsList();
        var rowIndices = new Dictionary<object, int>(ReferenceEqualityComparer.Instance);
        for (var row = 0; row < refreshedItems.Count; row++)
            if (refreshedItems[row] is { } item) rowIndices.TryAdd(item, row);
        var pastedSelection = new HashSet<DataGridCellPosition>();
        foreach (var item in pastedRows)
        {
            if (!rowIndices.TryGetValue(item, out var row)) continue;
            for (var column = start.Value.ColumnIndex; column <= target.ColumnIndex; column++)
                pastedSelection.Add(new DataGridCellPosition(row, column));
        }
        if (pastedSelection.Count > 0)
        {
            _cellSelectionAnchor = pastedSelection.OrderBy(p => p.RowIndex).ThenBy(p => p.ColumnIndex).First();
            ReplaceCellSelection(pastedSelection);
            _selectionOverlay?.SelectionChanged();
            _selectionOverlay?.Flash(pastedSelection);
        }
    }

    private DataGridCellPosition? GetClipboardStartPosition()
    {
        if (_selectedCells.Count > 0)
        {
            return new DataGridCellPosition(
                _selectedCells.Min(position => position.RowIndex),
                _selectedCells.Min(position => position.ColumnIndex));
        }

        if (_currentCell?.OwningRow != null && _currentCell.Column != null)
        {
            var columnIndex = Columns.IndexOf(_currentCell.Column);
            if (_currentCell.OwningRow.Index >= 0 && columnIndex >= 0)
                return new DataGridCellPosition(_currentCell.OwningRow.Index, columnIndex);
        }

        return null;
    }

    private static string GetCellClipboardText(object? item, DataGridColumn column)
    {
        if (item == null || column is not DataGridBoundColumn boundColumn ||
            string.IsNullOrWhiteSpace(boundColumn.BindingPath))
            return string.Empty;

        return GetItemProperty(item, boundColumn.BindingPath)?.GetValue(item)?.ToString() ?? string.Empty;
    }

    private static bool TryConvertClipboardValue(string text, Type targetType, out object? convertedValue)
    {
        convertedValue = null;
        var valueType = Nullable.GetUnderlyingType(targetType) ?? targetType;
        if (valueType == typeof(string))
        {
            convertedValue = text;
            return true;
        }

        if (string.IsNullOrWhiteSpace(text))
            return !targetType.IsValueType || Nullable.GetUnderlyingType(targetType) != null;

        if (valueType.IsEnum)
            return Enum.TryParse(valueType, text, ignoreCase: true, out convertedValue);

        try
        {
            convertedValue = Convert.ChangeType(text, valueType, CultureInfo.CurrentCulture);
            return convertedValue != null;
        }
        catch (InvalidCastException)
        {
            return false;
        }
        catch (FormatException)
        {
            return false;
        }
        catch (OverflowException)
        {
            return false;
        }
    }

    private void ToggleCellSelection(DataGridCellPosition position)
    {
        var next = new HashSet<DataGridCellPosition>(_selectedCells);
        if (!next.Add(position))
            next.Remove(position);
        ReplaceCellSelection(next);
    }

    private void ApplyCellSelectionRange(DataGridCellPosition anchor, DataGridCellPosition target, bool append)
    {
        var minRow = Math.Min(anchor.RowIndex, target.RowIndex);
        var maxRow = Math.Max(anchor.RowIndex, target.RowIndex);
        var minColumn = Math.Min(anchor.ColumnIndex, target.ColumnIndex);
        var maxColumn = Math.Max(anchor.ColumnIndex, target.ColumnIndex);
        var next = append
            ? new HashSet<DataGridCellPosition>(_selectedCells)
            : new HashSet<DataGridCellPosition>();

        for (var row = minRow; row <= maxRow; row++)
        {
            for (var column = minColumn; column <= maxColumn; column++)
                next.Add(new DataGridCellPosition(row, column));
        }
        ReplaceCellSelection(next);
    }

    private void ReplaceCellSelection(HashSet<DataGridCellPosition> next)
    {
        if (_selectedCells.SetEquals(next))
            return;
        _selectedCells.Clear();
        _selectedCells.UnionWith(next);
        ApplyCellSelectionVisuals();
        _selectionOverlay?.SelectionChanged();
        SelectedCellsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ApplyCellSelectionVisuals()
    {
        foreach (var row in _realizedRows)
        {
            foreach (var cell in row.Cells)
            {
                var position = new DataGridCellPosition(row.Index, Columns.IndexOf(cell.Column!));
                cell.IsSelected = SelectionUnit == DataGridSelectionUnit.Cell && _selectedCells.Contains(position);
            }
        }
    }

    private List<(object Item, PropertyInfo Property, object? Before)>? CaptureEditingSnapshot(DataGridCell cell)
    {
        if (cell.DataItem == null) return null;
        var list = new List<(object Item, PropertyInfo Property, object? Before)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (cell.Column is DataGridBoundColumn primary && !string.IsNullOrWhiteSpace(primary.BindingPath) &&
            GetItemProperty(cell.DataItem, primary.BindingPath) is { CanRead: true, CanWrite: true } primaryProp &&
            seen.Add(primaryProp.Name))
        {
            list.Add((cell.DataItem, primaryProp, primaryProp.GetValue(cell.DataItem)));
        }
        foreach (var column in Columns)
        {
            if (column is not DataGridBoundColumn bound || string.IsNullOrWhiteSpace(bound.BindingPath))
                continue;
            if (GetItemProperty(cell.DataItem, bound.BindingPath) is { CanRead: true, CanWrite: true } prop &&
                seen.Add(prop.Name))
            {
                list.Add((cell.DataItem, prop, prop.GetValue(cell.DataItem)));
            }
        }
        return list.Count > 0 ? list : null;
    }

    public void BeginEdit(DataGridCell cell) => BeginEdit(cell, null);

    private bool BeginEdit(DataGridCell cell, TextInputEventArgs? textInput)
    {
        if (IsReadOnly || cell.Column?.CanEditItem(cell.DataItem) != true || cell.DataItem == null || _isEditing)
            return false;

        _pendingClickEditCell = null;
        _isEditing = true;
        ClearPendingCurrentCellRestore();
        _currentCell = cell;
        _editingSnapshot = CaptureEditingSnapshot(cell);
        cell.BeginEdit(textInput);
        _isEditing = cell.IsEditing;
        if (!_isEditing)
        {
            _editingSnapshot = null;
            return false;
        }
        if (cell.Column != null && cell.OwningRow != null && cell.ContentControl != null)
        {
            RaiseEvent(new DataGridPreparingCellForEditEventArgs(
                cell.Column,
                cell.OwningRow,
                textInput ?? (RoutedEventArgs)new RoutedEventArgs(),
                cell.ContentControl)
            {
                RoutedEvent = PreparingCellForEditEvent,
                Source = this
            });
        }

        if (textInput?.Text is { Length: > 0 } text)
            cell.ApplyInitialTextInput(text);
        return true;
    }

    public void CommitEdit()
    {
        _pendingClickEditCell = null;
        if (!_isEditing)
            return;
        if (_currentCell == null)
        {
            _isEditing = false;
            return;
        }
        var cell = _currentCell;
        var dropDown = DataGridComboBoxColumn.GetDropDownEdit(cell.ContentControl);
        if (dropDown != null)
        {
            // An outside click or a save may reach here before the popup's deferred close handler.
            if (!dropDown.HasNewSelection || IsReadOnly || cell.Column?.CanEditItem(cell.DataItem) != true)
            {
                CancelEdit();
                return;
            }
            // The combo is staged, so only record changes made during the actual commit.
            _editingSnapshot = CaptureEditingSnapshot(cell);
        }
        var args = new DataGridCellEditEndingEventArgs(cell, cell.Column, DataGridEditAction.Commit);
        CellEditEnding?.Invoke(this, args);
        if (args.Cancel) return;
        _isEditing = false;
        var value = cell.CommitEdit();
        CommitCellValue(cell, value, preserveEmptyString: dropDown != null);
        if (_editingSnapshot is { } snapshot)
        {
            _editingSnapshot = null;
            using var history = BeginHistory();
            foreach (var (item, property, before) in snapshot)
                RecordChange(item, property, before);
        }
        cell.ResetDisplay();
        if (SelectionUnit == DataGridSelectionUnit.Cell)
            SetCurrentCell(cell);
        else
            cell.IsSelected = false;
    }

    internal void EndComboBoxEdit(DataGridCell cell, Control editingElement, bool selectionChanged)
    {
        if (!_isEditing || !ReferenceEquals(_currentCell, cell) || !cell.IsEditing ||
            !ReferenceEquals(cell.ContentControl, editingElement) || !cell.IsAttachedToVisualTree())
            return;

        if (selectionChanged)
        {
            CommitEdit();
        }
        else
        {
            var restoreFocus = editingElement.IsKeyboardFocusWithin;
            CancelEdit();
            if (restoreFocus)
                cell.Focus();
        }
    }

    private static void CommitCellValue(DataGridCell cell, object? value, bool preserveEmptyString)
    {
        if (cell.DataItem == null || cell.Column is not DataGridBoundColumn boundColumn
            || string.IsNullOrWhiteSpace(boundColumn.BindingPath))
            return;

        var property = GetItemProperty(cell.DataItem, boundColumn.BindingPath);
        if (property?.CanWrite != true)
            return;

        var targetType = property.PropertyType;
        var convertedValue = ConvertCellValue(value, targetType);
        if (convertedValue == null && targetType.IsValueType && Nullable.GetUnderlyingType(targetType) == null)
            return;
        if (value != null && convertedValue == null)
            return;

        var currentValue = property.GetValue(cell.DataItem);
        if (Equals(currentValue, convertedValue) ||
            !preserveEmptyString && targetType == typeof(string) &&
            string.IsNullOrEmpty(currentValue as string) &&
            string.IsNullOrEmpty(convertedValue as string))
        {
            return;
        }

        property.SetValue(cell.DataItem, convertedValue);
    }

    private void ClearSelectedCellValues()
    {
        if (IsReadOnly) return;
        using var history = BeginHistory();
        var items = GetItemsList();
        foreach (var position in _selectedCells)
        {
            if (position.RowIndex < 0 || position.RowIndex >= items.Count ||
                position.ColumnIndex < 0 || position.ColumnIndex >= Columns.Count)
                continue;

            var item = items[position.RowIndex];
            var column = Columns[position.ColumnIndex];
            if (item == null || !column.CanEditItem(item) || column is not DataGridBoundColumn boundColumn ||
                string.IsNullOrWhiteSpace(boundColumn.BindingPath))
                continue;

            var property = GetItemProperty(item, boundColumn.BindingPath);
            if (property?.CanWrite != true)
                continue;

            var clearedValue = GetClearedCellValue(property.PropertyType);
            if (Equals(property.GetValue(item), clearedValue))
                continue;

            WriteValue(item, property, clearedValue);

            var realizedCell = _realizedRows
                .Where(row => row.Index == position.RowIndex)
                .SelectMany(row => row.Cells)
                .FirstOrDefault(cell => Columns.IndexOf(cell.Column!) == position.ColumnIndex);
            realizedCell?.ResetDisplay();
        }
    }

    private static object? GetClearedCellValue(Type targetType)
    {
        if (targetType == typeof(string))
            return string.Empty;
        if (!targetType.IsValueType || Nullable.GetUnderlyingType(targetType) != null)
            return null;
        return Activator.CreateInstance(targetType);
    }

    private static object? ConvertCellValue(object? value, Type targetType)
    {
        if (value == null)
            return null;

        var valueType = Nullable.GetUnderlyingType(targetType) ?? targetType;
        if (valueType.IsInstanceOfType(value))
            return value;

        try
        {
            return Convert.ChangeType(value, valueType);
        }
        catch (InvalidCastException)
        {
            return null;
        }
        catch (FormatException)
        {
            return null;
        }
        catch (OverflowException)
        {
            return null;
        }
    }

    public void CancelEdit()
    {
        _pendingClickEditCell = null;
        if (!_isEditing)
            return;
        if (_currentCell == null)
        {
            _isEditing = false;
            return;
        }
        // A staged combo has nothing to roll back on the model, including sibling properties.
        var restoreRowSnapshot = DataGridComboBoxColumn.GetDropDownEdit(_currentCell.ContentControl) == null;
        var args = new DataGridCellEditEndingEventArgs(_currentCell, _currentCell.Column, DataGridEditAction.Cancel);
        CellEditEnding?.Invoke(this, args);
        _currentCell.CancelEdit();
        _isEditing = false;
        if (_editingSnapshot is { } snapshot)
        {
            _editingSnapshot = null;
            if (restoreRowSnapshot)
            {
                foreach (var (item, property, before) in snapshot)
                {
                    if (!Equals(property.GetValue(item), before))
                        property.SetValue(item, before);
                }
            }
            _currentCell.ResetDisplay();
        }
    }

    protected override void OnTextInput(TextInputEventArgs e)
    {
        base.OnTextInput(e);
        if (e.Handled || _isEditing || IsReadOnly || string.IsNullOrEmpty(e.Text) || e.Text.Any(char.IsControl) ||
            _currentCell is not { IsEditing: false, IsEffectivelyEnabled: true,
                Column: { IsReadOnly: false, IsVisible: true, SupportsTextInput: true } column, OwningRow: { } row } cell)
            return;

        // Don't treat input from search, headers or other child controls as cell editing.
        if ((!ReferenceEquals(e.Source, this) && !ReferenceEquals(e.Source, cell)) ||
            row.OwningGrid != this || row.Index < 0 || !cell.IsAttachedToVisualTree())
            return;

        var isSelected = SelectionUnit == DataGridSelectionUnit.Cell
            ? _selectedCells.Contains(new DataGridCellPosition(row.Index, column.Index))
            : row.IsSelected;
        if (isSelected && BeginEdit(cell, e))
            e.Handled = true;
    }

    private void OnKeyDownRouted(object? sender, KeyEventArgs e)
    {
        var cell = FindCellFromEventSource(e.Source);
        var inScrollPanel = IsScrollPanelEvent(e.Source);

        if (e.Handled || _isEditing || _validationCard?.Contains(e.Source) == true || cell == null && !inScrollPanel)
        {
            return;
        }

        var isControl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        if (!isControl)
            return;

        if (e.Key is Key.Z or Key.Y)
        {
            if (e.Key == Key.Y || e.KeyModifiers.HasFlag(KeyModifiers.Shift)) Redo();
            else Undo();
            e.Handled = true;
        }
    }

    private bool IsGridClipboardSource(object? source) =>
        ReferenceEquals(source, this) || source is DataGridCell cell && cell.OwningRow?.OwningGrid == this;

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || _validationCard?.Contains(e.Source) == true)
            return;
        if (_isEditing)
        {
            if (_currentCell?.Column is DataGridPopupColumn)
                return;

            if (e.Key == Key.Escape) { CancelEdit(); _currentCell?.Focus(); e.Handled = true; }
            else if (e.Key == Key.Enter) { CommitEdit(); Navigate(0, 1); e.Handled = true; }
            else if (e.Key == Key.Tab) { CommitEdit(); Navigate(e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1, 0); e.Handled = true; }
            return;
        }
        var isSearchInputFocused = _searchTextBox?.IsKeyboardFocusWithin == true;
        if (!e.Handled && !isSearchInputFocused && IsKeyboardFocusWithin &&
            e.KeyModifiers.HasFlag(KeyModifiers.Control) && e.Key is Key.Z or Key.Y)
        {
            if (e.Key == Key.Y || e.KeyModifiers.HasFlag(KeyModifiers.Shift)) Redo();
            else Undo();
            e.Handled = true;
            return;
        }
        switch (e.Key)
        {
            case Key.C when IsGridClipboardSource(e.Source) && e.KeyModifiers.HasFlag(KeyModifiers.Control)
                && SelectionUnit == DataGridSelectionUnit.Cell && _selectedCells.Count > 0:
                _ = CopySelectedCellsAsync();
                e.Handled = true;
                break;
            case Key.V when IsGridClipboardSource(e.Source) && e.KeyModifiers.HasFlag(KeyModifiers.Control)
                && SelectionUnit == DataGridSelectionUnit.Cell && !IsReadOnly:
                _ = PasteSelectedCellsAsync();
                e.Handled = true;
                break;
            case Key.Delete when SelectionUnit == DataGridSelectionUnit.Cell && _selectedCells.Count > 0:
                ClearSelectedCellValues();
                e.Handled = true;
                break;
            case Key.F2:
            case Key.Enter:
                if (_currentCell is { } cell && cell.Column?.CanEditItem(cell.DataItem) == true)
                {
                    BeginEdit(cell);
                    e.Handled = true;
                }
                break;
            case Key.F when e.KeyModifiers.HasFlag(KeyModifiers.Control):
                OpenFindBar(false);
                e.Handled = true;
                break;
            case Key.H when e.KeyModifiers.HasFlag(KeyModifiers.Control):
                OpenReplaceDialog();
                e.Handled = true;
                break;
            case Key.Escape when IsSearchBarVisible:
                CloseFindBar();
                e.Handled = true;
                break;
            case Key.Up: Navigate(0, -1); e.Handled = true; break;
            case Key.Down: Navigate(0, 1); e.Handled = true; break;
            case Key.Left: Navigate(-1, 0); e.Handled = true; break;
            case Key.Right: Navigate(1, 0); e.Handled = true; break;
            case Key.PageDown: Navigate(0, Math.Max(1, (int)(Bounds.Height / RowHeight))); e.Handled = true; break;
            case Key.PageUp: Navigate(0, -Math.Max(1, (int)(Bounds.Height / RowHeight))); e.Handled = true; break;
        }
    }

    private void Navigate(int colDelta, int rowDelta)
    {
        var items = GetItemsList();
        if (items.Count == 0) return;

        var currentIndex = SelectedIndex;
        if (currentIndex < 0 && _currentCell?.DataItem != null)
            currentIndex = items.IndexOf(_currentCell.DataItem);
        if (currentIndex < 0)
            currentIndex = 0;

        int newIdx = Math.Clamp(currentIndex + rowDelta, 0, items.Count - 1);
        int colIdx = _currentCell?.Column != null ? Columns.IndexOf(_currentCell.Column) : 0;
        colIdx = Math.Clamp(colIdx + colDelta, 0, Math.Max(0, Columns.Count - 1));

        SelectedIndex = newIdx;
        SelectedItem = items[newIdx];
        EnsureRowVisible(newIdx);
        UpdateScrollBars();
        UpdateViewport();
        FocusCell(newIdx, colIdx);
    }

    private void FocusCell(int rowIndex, int columnIndex)
    {
        var row = _realizedRows.FirstOrDefault(candidate => candidate.Index == rowIndex);
        var targetCell = row?.Cells.FirstOrDefault(candidate => Columns.IndexOf(candidate.Column!) == columnIndex);
        if (targetCell != null)
        {
            SetCurrentCell(targetCell);
            return;
        }

        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            UpdateViewport();
            var realizedRow = _realizedRows.FirstOrDefault(candidate => candidate.Index == rowIndex);
            var realizedCell = realizedRow?.Cells.FirstOrDefault(candidate => Columns.IndexOf(candidate.Column!) == columnIndex);
            if (realizedCell != null)
                SetCurrentCell(realizedCell);
        }, Avalonia.Threading.DispatcherPriority.Loaded);
    }

    private void SetCurrentCell(DataGridCell cell)
    {
        if (_currentCell != null && _currentCell != cell)
            _currentCell.IsSelected = false;

        ClearPendingCurrentCellRestore();
        _currentCell = cell;
        if (SelectionUnit == DataGridSelectionUnit.Cell && cell.OwningRow != null && cell.Column != null)
        {
            var position = new DataGridCellPosition(cell.OwningRow.Index, Columns.IndexOf(cell.Column));
            ApplyCellSelectionRange(position, position, append: false);
            _cellSelectionAnchor = position;
        }
        else
        {
            cell.IsSelected = true;
        }
        InvalidateCellOutline();
        cell.Focus();
    }

    private void EnsureRowVisible(int rowIndex)
    {
        double vpH = GetViewportHeight();
        if (vpH <= 0) return;
        double rowTop = rowIndex * RowHeight;
        double rowBottom = rowTop + RowHeight;
        if (rowTop < _verticalOffset)
            _verticalOffset = rowTop;
        else if (rowBottom > _verticalOffset + vpH)
            _verticalOffset = rowBottom - vpH;
        double maxV = Math.Max(0, GetItemCount() * RowHeight - vpH);
        _verticalOffset = Math.Clamp(_verticalOffset, 0, maxV);
    }

    public void ScrollIntoView(object? item)
    {
        if (item == null)
            return;

        void Scroll()
        {
            var items = GetItemsList();
            var index = items.IndexOf(item);
            if (index < 0) return;

            UpdateScrollBars();
            EnsureRowVisible(index);
            UpdateScrollBars();
            UpdateViewport();
            if (SelectScrollIntoViewItem)
                SelectItem(item);
        }

        Scroll();
        Dispatcher.UIThread.Post(Scroll, DispatcherPriority.Loaded);
    }

    private void ScrollToFirstSelectedItem(IEnumerable<object>? candidates)
    {
        var item = candidates?.FirstOrDefault(IsItemSelected)
            ?? (candidates == null ? GetItemsList().Cast<object>().FirstOrDefault(IsItemSelected) : null);
        if (item != null)
            ScrollIntoView(item);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        if (FloatingBar.IsPopupSource(e.Source) || _validationCard?.Contains(e.Source) == true)
            return;

        base.OnPointerPressed(e);
        Focus();
    }

    private void OnPointerPressedRouted(object? sender, PointerPressedEventArgs e)
    {
        if (FloatingBar.IsPopupSource(e.Source) || _validationCard?.Contains(e.Source) == true)
            return;

        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed ||
            IsScrollBarEvent(e.Source) ||
            !IsScrollPanelEvent(e.Source))
            return;

        var sourceCell = FindCellFromEventSource(e.Source);
        if (_isEditing && ReferenceEquals(sourceCell, _currentCell))
            return;

        var point = e.GetPosition(this);
        var cell = sourceCell ?? FindCellAtPoint(point);
        var row = cell?.OwningRow ?? FindRowFromEventSource(e.Source) ?? FindRowAtPoint(point);
        if (row == null || e.Source is DataGridRowDragHandle)
            return;

        HandlePointerSelection(row, cell, e);
    }

    private INotifyCollectionChanged? _subscribedSource;
    private bool _searchRefreshQueued;

    private void SubscribeCollectionChanged()
    {
        if (ReferenceEquals(_subscribedSource, ItemsSource)) return;

        if (_subscribedSource != null)
        {
            _subscribedSource.CollectionChanged -= OnItemsSourceCollectionChanged;
            _subscribedSource = null;
        }
        if (ItemsSource is INotifyCollectionChanged incc)
        {
            _subscribedSource = incc;
            _subscribedSource.CollectionChanged += OnItemsSourceCollectionChanged;
        }
    }

    private bool _collectionRefreshQueued;
    private bool _pendingClearCellSelection;
    private bool _pendingResetScroll;
    private bool _pendingAllReplayingHistory = true;
    private List<object>? _pendingAddedItems;

    private void OnItemsSourceCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (!_replayingHistory)
            _pendingAllReplayingHistory = false;
        if (!_replayingHistory && SelectionUnit == DataGridSelectionUnit.Cell && e.Action != NotifyCollectionChangedAction.Add)
            _pendingClearCellSelection = true;

        if (e.Action == NotifyCollectionChangedAction.Reset)
        {
            _pendingResetScroll = true;
            _pendingAddedItems = null;
        }
        else if (e.NewItems is { Count: > 0 } && !_pendingResetScroll)
        {
            _pendingAddedItems ??= [];
            foreach (var item in e.NewItems)
            {
                if (item != null)
                    _pendingAddedItems.Add(item);
            }
        }

        if (_collectionRefreshQueued)
            return;
        _collectionRefreshQueued = true;

        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            _collectionRefreshQueued = false;
            var clearCellSelection = _pendingClearCellSelection;
            var resetScroll = _pendingResetScroll;
            var replayingHistory = _pendingAllReplayingHistory;
            var newItems = _pendingAddedItems;

            _pendingClearCellSelection = false;
            _pendingResetScroll = false;
            _pendingAllReplayingHistory = true;
            _pendingAddedItems = null;

            if (clearCellSelection)
            {
                // Cell selection is position-based; a removed or moved row can leave it pointing at a different item.
                CancelEdit();
                _currentCell = null;
                _currentRow = null;
                ClearPendingCurrentCellRestore();
                ClearSelectedCells();
                _cellSelectionAnchor = null;
                SelectedIndex = -1;
                SelectedItem = null;
            }
            PruneSelectedItems();
            RefreshAllCheckBoxColumnHeaders();
            InvalidateItemsCache();
            UpdateStatusBar();
            UpdateScrollBars();
            UpdateViewport();
            if (!replayingHistory)
            {
                ScrollToFirstSelectedItem(newItems ?? (resetScroll ? GetItemsList().Cast<object>() : null));
                ScrollIntoView(ScrollIntoViewItem);
            }

            if (_searchRefreshQueued || _searchAdapter == null) return;
            _searchRefreshQueued = true;
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                _searchRefreshQueued = false;
                if (!HasSearchDescriptors())
                {
                    // Nothing is being searched for, so search can neither highlight nor hide a row.
                    // RefreshResults would still raise ResultsChanged, and the handler clears every
                    // realized row, which leaves the viewport empty right after a collection reset.
                    return;
                }

                _searchAdapter?.RefreshResults();
            }, Avalonia.Threading.DispatcherPriority.Background);
        });
    }

    private bool HasSearchDescriptors()
    {
        foreach (var descriptor in _searchModel?.Descriptors ?? Array.Empty<SearchDescriptor>())
        {
            if (!string.IsNullOrEmpty(descriptor.Query) || descriptor.AllowEmpty)
                return true;
        }

        return false;
    }

    public void RefreshRows()
    {
        _validationCard?.Dismiss();
        SubscribeCollectionChanged();
        ClearSelectedCells();
        _cellSelectionAnchor = null;
        InvalidateItemsCache();
        UpdateStatusBar();
        UpdateViewport();
    }

    internal void OnColumnBindingChanged(DataGridColumn column) { }

    internal void SetVerticalOffset(double offset)
    {
        _verticalOffset = offset;
        UpdateScrollBars();
        UpdateViewport();
    }

    internal void SetHorizontalOffset(double offset)
    {
        _horizontalOffset = Math.Max(0, offset);
        if (_hScrollBar != null)
            _hScrollBar.Value = Math.Clamp(_horizontalOffset, 0, _hScrollBar.Maximum);
        SyncHorizontalOffset();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ItemsSourceProperty)
        {
            CancelEdit();
            ClearHistory();
            _selectionOverlay?.Reset();
            _selectedItems.Clear();
            _selectedItemsCollection.Clear();
            _verticalOffset = 0;
            InvalidateItemsCache();
            UpdateStatusBar();
            UpdateScrollBars();
            RefreshRows();
            ScrollToFirstSelectedItem(GetItemsList().Cast<object>());
            ScrollIntoView(ScrollIntoViewItem);
        }
        else if (change.Property == EmptyMessageProperty)
        {
            UpdateEmptyState();
        }
        else if (change.Property == UndoLimitProperty) TrimHistory();
        else if (change.Property == IsReadOnlyProperty) UpdateUndoState();
        else if (change.Property == ScrollIntoViewItemProperty)
        {
            ScrollIntoView(ScrollIntoViewItem);
        }
        else if (change.Property == SearchModelProperty)
        {
            _usesExternalSearchModel = SearchModel != null;
            AttachSearchModel(SearchModel ?? new SearchModel { HighlightMode = SearchHighlightMode });
        }
        else if (change.Property == IsSearchBarVisibleProperty)
        {
            UpdateSearchBarVisibility();
        }
        else if (change.Property == SelectionUnitProperty)
        {
            ClearSelectedCells();
            _cellSelectionAnchor = null;
            UpdateViewport();
            InvalidateCellOutline();
        }
        else if (change.Property == SelectionModeProperty)
        {
            _cellSelectionAnchor = null;
            InvalidateCellOutline();
        }
        else if (change.Property == SelectedIndexProperty) UpdateViewport();
        else if (change.Property == GridLinesVisibilityProperty)
        {
            SyncHeaderSeparators();
            foreach (var row in _realizedRows) row.RefreshVisuals();
        }
        else if (change.Property == CanUserReorderRowsProperty)
        {
            OnCanUserReorderRowsChanged();
        }
        else if (change.Property == BorderBrushProperty
                 || change.Property == BorderThicknessProperty
                 || change.Property == CornerRadiusProperty
                 || change.Property == BackgroundProperty)
        {
            SyncTableBorder();
        }
        else if (change.Property == HeaderBackgroundProperty)
        {
            var headerBg = HeaderBackground ?? ThemeBrushes.Header;
            if (_headerClipper != null)
                _headerClipper.Background = headerBg;
            if (_statusBarBorder != null)
                _statusBarBorder.Background = headerBg;
        }
    }

    private void OnCanUserReorderRowsChanged()
    {
        if (!_templateApplied)
            return;

        if (!CanUserReorderRows && _draggedRow != null)
            ResetRowDrag(null);

        BuildHeaders();
        foreach (var row in _realizedRows)
        {
            row.InvalidateMeasure();
            row.InvalidateArrange();
            row.InvalidateVisual();
        }
        foreach (var row in _rowPool)
        {
            row.InvalidateMeasure();
            row.InvalidateArrange();
            row.InvalidateVisual();
        }

        _scrollPanel?.InvalidateMeasure();
        _scrollPanel?.InvalidateArrange();
        _scrollPanel?.UpdateFrozenShadowVisibility();
        _headersPresenter?.UpdateFrozenShadowVisibility();
        _selectionOverlay?.InvalidateVisual();
        UpdateScrollBars();
        ScheduleRealizedRowColumnRefresh();
    }

    private void SyncTableBorder()
    {
        if (_tableBorder == null) return;
        _tableBorder.Background = Background ?? ThemeBrushes.Surface;
        _tableBorder.BorderBrush = BorderBrush;
        _tableBorder.BorderThickness = EffectiveTableBorderThickness;
        _tableBorder.CornerRadius = CornerRadius;
        UpdateTableClip();
    }

    private void UpdateTableClip()
    {
        if (_tableGrid == null) return;
        var width = _tableGrid.Bounds.Width;
        var height = _tableGrid.Bounds.Height;
        var borderThickness = EffectiveTableBorderThickness;
        var radius = Math.Max(0, CornerRadius.TopLeft - Math.Max(borderThickness.Left, borderThickness.Top));
        if (radius <= 0 || width <= 0 || height <= 0)
        {
            _tableGrid.Clip = null;
            return;
        }
        _tableGrid.Clip = new RectangleGeometry(new Rect(0, 0, width, height), radius, radius);
    }

    private void SyncHeaderSeparators()
    {
        if (_headersPresenter == null) return;
        foreach (var header in _headersPresenter.Children.OfType<DataGridColumnHeader>())
            header.SyncSeparators();
    }

    private static void ApplyScrollBarTheme(ScrollBar scrollbar)
    {
        try
        {
            var resourceKey = scrollbar.Orientation == Avalonia.Layout.Orientation.Vertical
                ? "SemiVerticalScrollBar"
                : "SemiScrollBar";
            if (Application.Current?.TryGetResource(resourceKey, null, out var value) == true
                && value is Avalonia.Styling.ControlTheme ct)
            {
                scrollbar.Theme = ct;
                scrollbar.InvalidateVisual();
            }
        }
        catch { }
    }

    #region Validation

    private ValidationHoverCard? _validationCard;
    internal ArcPopup? ValidationCardPopup => _validationCard?.Popup;

    internal void ShowValidationCard(DataGridCell cell, bool immediate = false)
    {
        if (cell.CanShowValidationCard)
            (_validationCard ??= new ValidationHoverCard(this)).Show(cell, immediate);
    }

    internal void LeaveValidationCardAnchor(DataGridCell cell) => _validationCard?.LeaveAnchor(cell);
    internal void DismissValidationCard(DataGridCell cell) => _validationCard?.Dismiss(cell);

    // One popup and two reusable timers per grid, regardless of the number of invalid cells.
    private sealed class ValidationHoverCard(DataGrid grid)
    {
        private DispatcherTimer? _openTimer;
        private DispatcherTimer? _closeTimer;
        private DataGridCell? _pending;
        private DataGridCell? _anchor;
        private Border? _surface;
        private TopLevel? _topLevel;
        private IInputElement? _previousFocus;
        private IPointer? _cardPointer;
        private Vector _offset;
        private bool _suppressHoverUntilPointerMove;

        internal ArcPopup? Popup { get; private set; }

        private Vector Offset => new(grid._horizontalOffset, grid._verticalOffset);
        private bool HasPointerCapture => Contains(_cardPointer?.Captured);

        internal void Show(DataGridCell cell, bool immediate)
        {
            DismissIfScrolled();
            if (immediate)
            {
                _suppressHoverUntilPointerMove = false;
                CancelOpen();
                Open(cell);
            }
            else if (_suppressHoverUntilPointerMove)
            {
                return;
            }
            else if (ReferenceEquals(cell, _anchor))
            {
                _closeTimer?.Stop();
            }
            else if (!HasPointerCapture)
            {
                _pending = cell;
                _offset = Offset;
                _openTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Input, OnOpenTick);
                _openTimer.Stop();
                _openTimer.Start();
            }
        }

        internal void OnGridPointerMoved(PointerEventArgs e)
        {
            if (!_suppressHoverUntilPointerMove || e.Pointer.Type == PointerType.Touch)
                return;

            _suppressHoverUntilPointerMove = false;
            if (grid.FindCellFromEventSource(e.Source) is { IsPointerOver: true } cell &&
                ReferenceEquals(cell.OwningRow?.OwningGrid, grid))
                grid.ShowValidationCard(cell);
        }

        internal void LeaveAnchor(DataGridCell cell)
        {
            if (ReferenceEquals(cell, _pending))
                CancelOpen();
            if (ReferenceEquals(cell, _anchor))
                ScheduleClose();
        }

        internal void DismissIfScrolled()
        {
            if ((_anchor != null || _pending != null) && _offset != Offset)
                Dismiss();
        }

        internal void Dismiss(DataGridCell? cell = null)
        {
            if (cell == null || ReferenceEquals(cell, _pending))
                CancelOpen();
            if (cell == null || ReferenceEquals(cell, _anchor))
                Close();
        }

        internal bool Contains(object? source) => _surface is { } surface && source is Visual visual &&
            (ReferenceEquals(surface, visual) || surface.IsVisualAncestorOf(visual));

        private void OnOpenTick(object? sender, EventArgs e)
        {
            var cell = _pending;
            CancelOpen();
            if (cell?.IsPointerOver == true && _offset == Offset && !HasPointerCapture)
                Open(cell);
        }

        private void CancelOpen()
        {
            _openTimer?.Stop();
            _pending = null;
        }

        private void Open(DataGridCell cell)
        {
            _closeTimer?.Stop();
            if (ReferenceEquals(cell, _anchor))
                return;

            Close();
            if (TopLevel.GetTopLevel(cell) is not { } topLevel || cell.CreateValidationCard() is not { } surface)
                return;

            Popup ??= new ArcPopup
            {
                RequestedPlacement = PlacementMode.BottomEdgeAlignedLeft,
                MarginToAnchor = 4,
                IsMotionEnabled = false,
                IsLightDismissEnabled = false,
                TakesFocusFromNativeControl = false,
            };

            _anchor = cell;
            _surface = surface;
            _offset = Offset;
            _topLevel = topLevel;
            _previousFocus = topLevel.FocusManager?.GetFocusedElement();
            surface.PointerEntered += OnCardEntered;
            surface.PointerExited += OnCardExited;
            surface.AddHandler(PointerPressedEvent, OnCardPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
            surface.AddHandler(PointerCaptureLostEvent, OnCardCaptureLost, RoutingStrategies.Direct, handledEventsToo: true);
            surface.AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel, handledEventsToo: true);
            topLevel.AddHandler(PointerPressedEvent, OnOutsidePressed, RoutingStrategies.Tunnel, handledEventsToo: true);
            topLevel.AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel, handledEventsToo: true);
            if (topLevel is Window window)
                window.Deactivated += OnWindowDeactivated;

            Popup.PlacementTarget = cell;
            Popup.Child = surface;
            ((ISetLogicalParent)Popup).SetParent(grid);
            Popup.IsOpen = true;
        }

        private void OnCardEntered(object? sender, PointerEventArgs e)
        {
            CancelOpen();
            _closeTimer?.Stop();
        }

        private void OnCardExited(object? sender, PointerEventArgs e) => ScheduleClose();

        private void OnCardPressed(object? sender, PointerPressedEventArgs e) => _cardPointer = e.Pointer;

        private void OnCardCaptureLost(object? sender, PointerCaptureLostEventArgs e)
        {
            if (!ReferenceEquals(e.Pointer, _cardPointer) || HasPointerCapture)
                return;

            _cardPointer = null;
            // Recheck when a drag ends outside without another move. Touch release is not hover exit.
            if (e.Pointer.Type != PointerType.Touch)
                ScheduleClose();
        }

        private void ScheduleClose()
        {
            _closeTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(220), DispatcherPriority.Input, OnCloseTick);
            _closeTimer.Stop();
            _closeTimer.Start();
        }

        private void OnCloseTick(object? sender, EventArgs e)
        {
            _closeTimer!.Stop();
            // Keep an active drag, not a focused selection, alive when the pointer leaves.
            if (HasPointerCapture || _anchor?.IsPointerOver == true || _surface is not { IsPointerOver: false } surface)
                return;

            var previousFocus = surface.IsKeyboardFocusWithin ? _previousFocus : null;
            Close();
            previousFocus?.Focus();
        }

        private void OnOutsidePressed(object? sender, PointerPressedEventArgs e)
        {
            if (!Contains(e.Source))
                Dismiss();
        }

        private void OnKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape || _surface is not { } surface)
                return;

            var cardHasFocus = surface.IsKeyboardFocusWithin;
            var previousFocus = cardHasFocus ? _previousFocus : null;
            // Escape in an active cell editor still belongs to the editor.
            var shouldHandle = cardHasFocus || (!grid._isEditing && grid.IsGridClipboardSource(e.Source));
            // Closing changes the hit test and can fire PointerEntered on the cell below the card.
            _suppressHoverUntilPointerMove = true;
            Dismiss();
            previousFocus?.Focus();
            if (shouldHandle)
                e.Handled = true;
        }

        private void OnWindowDeactivated(object? sender, EventArgs e) => Dismiss();

        private void Close()
        {
            _closeTimer?.Stop();
            if (_surface is not { } surface || _topLevel is not { } topLevel || Popup is not { } popup)
                return;

            _anchor = null;
            _surface = null;
            _topLevel = null;
            _previousFocus = null;
            _cardPointer = null;
            surface.PointerEntered -= OnCardEntered;
            surface.PointerExited -= OnCardExited;
            surface.RemoveHandler(PointerPressedEvent, OnCardPressed);
            surface.RemoveHandler(PointerCaptureLostEvent, OnCardCaptureLost);
            surface.RemoveHandler(KeyDownEvent, OnKeyDown);
            topLevel.RemoveHandler(PointerPressedEvent, OnOutsidePressed);
            topLevel.RemoveHandler(KeyDownEvent, OnKeyDown);
            if (topLevel is Window window)
                window.Deactivated -= OnWindowDeactivated;
            popup.IsOpen = false;
            popup.Child = null;
            popup.PlacementTarget = null;
            ((ISetLogicalParent)popup).SetParent(null);
        }
    }

    internal static string? GetColumnBindingPath(DataGridColumn column)
    {
        if (column is DataGridBoundColumn bound && !string.IsNullOrEmpty(bound.BindingPath))
            return bound.BindingPath;
        return null;
    }

    internal static void ClearCellValidation(DataGridCell cell) => cell.ClearValidation();

    internal void RestoreRowValidationState(DataGridRow row, string? propertyName = null)
    {
        if (row.DataContext is not INotifyDataErrorInfo indei)
        {
            foreach (var cell in row.Cells)
                cell.ClearValidation();
            row.IsValid = true;
            row.ValidationSeverity = DataGridValidationSeverity.None;
            UpdateGridValidationState();
            return;
        }

        var filterByProperty = !string.IsNullOrWhiteSpace(propertyName);
        foreach (var cell in row.Cells)
        {
            var col = cell.Column;
            if (col == null)
            {
                if (!filterByProperty)
                    cell.ClearValidation();
                continue;
            }

            var path = GetColumnBindingPath(col);
            if (string.IsNullOrWhiteSpace(path))
            {
                if (!filterByProperty)
                    cell.ClearValidation();
                continue;
            }

            if (filterByProperty && !string.Equals(path, propertyName, StringComparison.Ordinal))
                continue;

            var summary = ValidationUtil.ExtractResults(indei.GetErrors(path));
            cell.SetValidationState(summary.Results, summary.MaxSeverity);
        }

        var rowMaxSeverity = DataGridValidationSeverity.None;
        foreach (var cell in row.Cells)
        {
            if (cell.ValidationSeverity > rowMaxSeverity)
                rowMaxSeverity = cell.ValidationSeverity;
        }

        var hasError = rowMaxSeverity is DataGridValidationSeverity.Error or DataGridValidationSeverity.InValid;
        row.IsValid = !hasError;
        row.ValidationSeverity = rowMaxSeverity;
        UpdateGridValidationState();
    }

    private bool ItemHasErrorSeverity(INotifyDataErrorInfo indei)
    {
        if (!indei.HasErrors)
            return false;

        foreach (var col in Columns)
        {
            var path = GetColumnBindingPath(col);
            if (string.IsNullOrWhiteSpace(path))
                continue;
            if (ValidationUtil.HasErrorSeverity(indei.GetErrors(path)))
                return true;
        }

        return false;
    }

    internal void UpdateGridValidationState()
    {
        bool hasError = false;
        foreach (var row in _realizedRows)
        {
            if (!row.IsValid || row.ValidationSeverity is DataGridValidationSeverity.Error or DataGridValidationSeverity.InValid)
            {
                hasError = true;
                break;
            }
        }

        if (!hasError && ItemsSource != null)
        {
            var items = GetItemsList();
            for (var i = 0; i < items.Count; i++)
            {
                if (items[i] is not INotifyDataErrorInfo indei || !indei.HasErrors)
                    continue;
                if (IsRealizedDataItem(indei))
                    continue;
                if (ItemHasErrorSeverity(indei))
                {
                    hasError = true;
                    break;
                }
            }
        }

        IsValid = !hasError;
    }

    private bool IsRealizedDataItem(object item)
    {
        for (var i = 0; i < _realizedRows.Count; i++)
        {
            if (ReferenceEquals(_realizedRows[i].DataContext, item))
                return true;
        }
        return false;
    }

    private void SyncRealizedValidationSubscriptions()
    {
        HashSet<INotifyDataErrorInfo>? activeItems = null;
        for (var i = 0; i < _realizedRows.Count; i++)
        {
            if (_realizedRows[i].DataContext is INotifyDataErrorInfo indei)
            {
                activeItems ??= new HashSet<INotifyDataErrorInfo>(ReferenceEqualityComparer.Instance);
                activeItems.Add(indei);
            }
        }

        if (activeItems == null)
        {
            UnsubscribeAllItemValidation();
            return;
        }

        List<INotifyDataErrorInfo>? staleItems = null;
        foreach (var tracked in _validationTrackedItems)
        {
            if (!activeItems.Contains(tracked))
            {
                staleItems ??= new List<INotifyDataErrorInfo>();
                staleItems.Add(tracked);
            }
        }

        if (staleItems != null)
        {
            for (var i = 0; i < staleItems.Count; i++)
                UnsubscribeItemValidation(staleItems[i]);
        }

        foreach (var item in activeItems)
            SubscribeItemValidation(item);
    }

    internal void SubscribeItemValidation(object? item)
    {
        if (item is INotifyDataErrorInfo indei)
        {
            if (_validationTrackedItems.Add(indei))
                indei.ErrorsChanged += OnItemErrorsChanged;
        }
    }

    internal void UnsubscribeItemValidation(object? item)
    {
        if (item is INotifyDataErrorInfo indei)
        {
            if (_validationTrackedItems.Remove(indei))
            {
                indei.ErrorsChanged -= OnItemErrorsChanged;
                _pendingValidationUpdates.Remove(indei);
            }
        }
    }

    private void UnsubscribeAllItemValidation()
    {
        foreach (var indei in _validationTrackedItems)
            indei.ErrorsChanged -= OnItemErrorsChanged;
        _validationTrackedItems.Clear();
        _pendingValidationUpdates.Clear();
        _validationBatchScheduled = false;
    }

    private void OnItemErrorsChanged(object? sender, DataErrorsChangedEventArgs e)
    {
        if (sender is not INotifyDataErrorInfo indei)
            return;

        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => EnqueueValidationUpdate(indei, e.PropertyName), DispatcherPriority.Render);
            return;
        }

        if (!_validationTrackedItems.Contains(indei))
            return;

        ApplyValidationUpdate(indei, e.PropertyName);
    }

    private void EnqueueValidationUpdate(INotifyDataErrorInfo indei, string? propertyName)
    {
        if (!_validationTrackedItems.Contains(indei))
            return;

        if (string.IsNullOrWhiteSpace(propertyName))
        {
            _pendingValidationUpdates[indei] = null;
        }
        else if (_pendingValidationUpdates.TryGetValue(indei, out var props))
        {
            props?.Add(propertyName);
        }
        else
        {
            _pendingValidationUpdates[indei] = new HashSet<string>(StringComparer.Ordinal) { propertyName };
        }

        if (_validationBatchScheduled)
            return;

        _validationBatchScheduled = true;
        Dispatcher.UIThread.Post(FlushPendingValidationUpdates, DispatcherPriority.Render);
    }

    private void FlushPendingValidationUpdates()
    {
        _validationBatchScheduled = false;
        if (_pendingValidationUpdates.Count == 0)
            return;

        var batch = _pendingValidationUpdates.ToArray();
        _pendingValidationUpdates.Clear();

        foreach (var (indei, properties) in batch)
        {
            if (!_validationTrackedItems.Contains(indei))
                continue;

            if (properties == null)
            {
                ApplyValidationUpdate(indei, null);
            }
            else
            {
                foreach (var propertyName in properties)
                    ApplyValidationUpdate(indei, propertyName);
            }
        }
    }

    private void ApplyValidationUpdate(INotifyDataErrorInfo indei, string? propertyName)
    {
        var updated = false;
        foreach (var row in _realizedRows)
        {
            if (ReferenceEquals(row.DataContext, indei))
            {
                RestoreRowValidationState(row, propertyName);
                updated = true;
            }
        }

        if (!updated)
            UpdateGridValidationState();
    }

    #endregion
}

// Paint outlines and feedback over the cells without affecting layout or hit testing.
internal sealed class DataGridSelectionOverlay : Control
{
    private readonly DataGrid _grid;
    private readonly DispatcherTimer _timer;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private HashSet<DataGridCellPosition> _flash = new();
    private double _flashStart = -1000;
    private bool _selectionBoundsDirty = true;
    private (int Top, int Bottom, int Left, int Right)? _rectangularSelection;
    private static readonly Pen SelectionPen = new(Brushes.Black, 1);
    private static readonly Pen ActivePen = new(Brushes.Black, 2);

    // Shared gray clipboard/history wash.
    private const double FlashFadeInMilliseconds = 120;
    internal const double FlashDurationMilliseconds = 900;
    internal static readonly IBrush WashFill = new Avalonia.Media.Immutable.ImmutableSolidColorBrush(Color.Parse("#663A3A3A"));
    private static readonly Avalonia.Animation.Easings.SplineEasing WashEasing = new(0, 0, 0.58, 1);

    internal static double GetFlashWash(double elapsed) => elapsed < FlashFadeInMilliseconds
        ? WashEasing.Ease(Math.Clamp(elapsed / FlashFadeInMilliseconds, 0, 1))
        : 1 - WashEasing.Ease(Math.Clamp(
            (elapsed - FlashFadeInMilliseconds) / (FlashDurationMilliseconds - FlashFadeInMilliseconds), 0, 1));

    public DataGridSelectionOverlay(DataGrid grid)
    {
        _grid = grid;
        ClipToBounds = true;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        _timer.Tick += (_, _) =>
        {
            InvalidateVisual();
            var flashExpired = _clock.Elapsed.TotalMilliseconds - _flashStart >= FlashDurationMilliseconds;
            if (flashExpired)
            {
                _flash.Clear();
                _timer.Stop();
            }
        };
    }

    public void SelectionChanged()
    {
        _selectionBoundsDirty = true;
        InvalidateVisual();
    }

    public void Flash(HashSet<DataGridCellPosition> cells)
    {
        if (PatChes.Controls.Arc.ArcMotion.GetEffectiveLevel(_grid) == PatChes.Controls.Arc.ArcMotionLevel.Off)
            return;

        _flash = cells;
        _flashStart = _clock.Elapsed.TotalMilliseconds;
        if (TopLevel.GetTopLevel(this) != null) _timer.Start();
        InvalidateVisual();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _timer.Stop();
        _flash.Clear();
        base.OnDetachedFromVisualTree(e);
    }

    internal void Reset()
    {
        _timer.Stop();
        _flash.Clear();
        SelectionChanged();
    }

    public override void Render(DrawingContext context)
    {
        var now = _clock.Elapsed.TotalMilliseconds;
        if (now - _flashStart >= FlashDurationMilliseconds)
            _flash.Clear();

        var cellMode = _grid.SelectionUnit == DataGridSelectionUnit.Cell;
        var selected = _grid.SelectedCells;
        var current = _grid.CurrentCell;
        var editing = current?.IsEditing == true;
        DataGridCellPosition? active = cellMode ? _grid.ActiveSelectionCell : null;
        if (active is { } anchor && !selected.Contains(anchor))
            active = null;
        if ((editing || !cellMode && current?.IsSelected == true) &&
            current?.OwningRow is { Index: >= 0 } currentRow && current.Column is { } currentColumn &&
            ReferenceEquals(current.GetVisualParent(), currentRow))
        {
            active = new DataGridCellPosition(currentRow.Index, _grid.Columns.IndexOf(currentColumn));
        }
        if (active == null && (!cellMode || selected.Count == 0 && _flash.Count == 0))
            return;

        var wash = cellMode && _flash.Count > 0 ? GetFlashWash(Math.Max(0, now - _flashStart)) : 0;
        var columnRects = new Dictionary<int, (double X, double Width, int Region)>();
        var x = _grid.RowDragHandleOffset;
        var totalWidth = _grid.Columns.Sum(column => column.GetEffectiveWidth());
        var rightStart = Math.Max(0, _grid.Columns.Count - _grid.RightFrozenColumnCount);
        var rightWidth = _grid.GetRightFrozenWidth();
        var rightX = Math.Min(x + totalWidth - rightWidth - _grid.HorizontalOffset,
            Math.Max(0, Bounds.Width - rightWidth - x) + x);
        var scale = Avalonia.Layout.LayoutHelper.GetLayoutScale(this);
        double Snap(double value) => Avalonia.Layout.LayoutHelper.RoundLayoutValue(value, scale);
        var leftEdge = _grid.LeftFrozenColumnCount > 0 ? Snap(_grid.GetLeftFrozenWidth() + x) : 0;
        var rightEdge = rightWidth > 0 ? Snap(rightX) : Bounds.Width;
        for (var index = 0; index < _grid.Columns.Count; index++)
        {
            var width = _grid.Columns[index].GetEffectiveWidth();
            var region = index < _grid.LeftFrozenColumnCount ? 0 : index >= rightStart ? 2 : 1;
            var bodyX = region == 0 ? x : region == 2 ? rightX : x - _grid.HorizontalOffset;
            var left = Snap(bodyX);
            var right = Snap(bodyX + width);
            if (_grid.Columns[index].IsVisible && right > left) columnRects[index] = (left, right - left, region);
            x += width;
            if (index >= rightStart) rightX += width;
        }

        var itemCount = _grid.GetItemCount();
        var rowHeight = _grid.RowHeight;
        var firstVisibleRow = 0;
        var lastVisibleRow = -1;
        if (itemCount > 0 && rowHeight > 0 && Bounds.Height > 0)
        {
            firstVisibleRow = Math.Max(0, (int)Math.Floor(_grid.VerticalOffset / rowHeight));
            lastVisibleRow = Math.Min(itemCount - 1,
                (int)Math.Ceiling((_grid.VerticalOffset + Bounds.Height) / rowHeight) - 1);
        }

        leftEdge = Math.Clamp(leftEdge, 0, Bounds.Width);
        rightEdge = Math.Clamp(rightEdge, leftEdge, Bounds.Width);
        var clips = new[]
        {
            new Rect(0, 0, leftEdge, Bounds.Height),
            new Rect(leftEdge, 0, rightEdge - leftEdge, Bounds.Height),
            new Rect(rightEdge, 0, Bounds.Width - rightEdge, Bounds.Height)
        };

        if (wash > 0 && firstVisibleRow <= lastVisibleRow)
        {
            foreach (var row in Enumerable.Range(firstVisibleRow, lastVisibleRow - firstVisibleRow + 1))
            {
                var y = row * rowHeight - _grid.VerticalOffset;
                var runColumn = -1;
                var previousColumn = -1;
                var runX = 0d;
                var runRight = 0d;
                var runRegion = 0;

                void DrawRun()
                {
                    if (runColumn < 0)
                        return;

                    var rect = new Rect(runX, y, runRight - runX, rowHeight);
                    using var clip = context.PushClip(clips[runRegion]);
                    using var opacity = context.PushOpacity(wash);
                    context.DrawRectangle(WashFill, null, rect);
                    runColumn = -1;
                }

                foreach (var column in columnRects.Keys.OrderBy(index => index))
                {
                    if (!_flash.Contains(new DataGridCellPosition(row, column)))
                    {
                        DrawRun();
                        previousColumn = -1;
                        continue;
                    }

                    var geometry = columnRects[column];
                    if (runColumn < 0 || column != previousColumn + 1 || geometry.Region != runRegion)
                    {
                        DrawRun();
                        runColumn = column;
                        runX = geometry.X;
                        runRegion = geometry.Region;
                    }

                    runRight = geometry.X + geometry.Width;
                    previousColumn = column;
                }

                DrawRun();
            }
        }

        if (cellMode && selected.Count > 0)
        {
            if (_selectionBoundsDirty)
                CacheSelectionBounds(selected);
            if (_rectangularSelection is { } range)
            {
                var top = Math.Max(0, range.Top);
                var bottom = Math.Min(itemCount - 1, range.Bottom);
                if (top <= lastVisibleRow && bottom >= firstVisibleRow && top <= bottom)
                {
                    var regions = new Rect?[3];
                    foreach (var (index, geometry) in columnRects)
                    {
                        if (index < range.Left || index > range.Right)
                            continue;
                        var rect = new Rect(geometry.X, top * rowHeight - _grid.VerticalOffset,
                            geometry.Width, (bottom - top + 1d) * rowHeight);
                        regions[geometry.Region] = regions[geometry.Region]?.Union(rect) ?? rect;
                    }
                    for (var region = 0; region < regions.Length; region++)
                        if (regions[region] is { } rect)
                            DrawOutline(rect, region, SelectionPen);
                }
            }
            else
            {
                // Sparse selections must not outline unselected cells inside their bounding rectangle.
                for (var row = firstVisibleRow; row <= lastVisibleRow; row++)
                    foreach (var (index, geometry) in columnRects)
                        if (selected.Contains(new DataGridCellPosition(row, index)))
                            DrawOutline(CellRect(row, geometry), geometry.Region, SelectionPen);
            }
        }

        if (active is { } position && position.RowIndex >= firstVisibleRow && position.RowIndex <= lastVisibleRow &&
            columnRects.TryGetValue(position.ColumnIndex, out var activeGeometry))
        {
            DrawOutline(CellRect(position.RowIndex, activeGeometry), activeGeometry.Region,
                editing || cellMode ? ActivePen : SelectionPen);
        }

        Rect CellRect(int row, (double X, double Width, int Region) column) =>
            new(column.X, row * rowHeight - _grid.VerticalOffset, column.Width, rowHeight);

        void DrawOutline(Rect rect, int region, Pen pen)
        {
            if (rect.Width <= pen.Thickness || rect.Height <= pen.Thickness || !rect.Intersects(clips[region]))
                return;
            using var clip = context.PushClip(clips[region]);
            context.DrawRectangle(null, pen, rect.Deflate(pen.Thickness / 2), 2, 2);
        }
    }

    private void CacheSelectionBounds(IReadOnlyCollection<DataGridCellPosition> selected)
    {
        _selectionBoundsDirty = false;
        int top = int.MaxValue, bottom = int.MinValue, left = int.MaxValue, right = int.MinValue;
        foreach (var position in selected)
        {
            top = Math.Min(top, position.RowIndex);
            bottom = Math.Max(bottom, position.RowIndex);
            left = Math.Min(left, position.ColumnIndex);
            right = Math.Max(right, position.ColumnIndex);
        }
        var rows = (long)bottom - top + 1;
        var columns = (long)right - left + 1;
        _rectangularSelection = rows <= selected.Count && columns <= selected.Count && rows * columns == selected.Count
            ? (top, bottom, left, right) : null;
    }
}

internal class DataGridScrollPanel : Panel
{
    internal DataGrid? OwningGrid { get; set; }

    private DataGridFrozenEdgeOverlay? _frozenEdgeOverlay;

    protected override Size MeasureOverride(Size availableSize) => availableSize;

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (OwningGrid == null) return base.ArrangeOverride(finalSize);
        double rowH = OwningGrid.RowHeight;
        double vpW = finalSize.Width;

        double vpH = finalSize.Height;
        int itemCount = OwningGrid.GetItemCount();
        double totalH = itemCount * rowH;
        double vOff = OwningGrid.VerticalOffset;
        if (totalH > vpH)
        {
            double maxV = totalH - vpH;
            if (vOff > maxV)
            {
                vOff = maxV;
                OwningGrid.SetVerticalOffset(vOff);
            }
        }
        else
        {
            if (vOff != 0)
            {
                vOff = 0;
                OwningGrid.SetVerticalOffset(0);
            }
        }

        EnsureFrozenEdgeOverlay();

        for (int i = 0; i < Children.Count; i++)
        {
            if (Children[i] is DataGridRow row && row.IsVisible && !ReferenceEquals(row, OwningGrid.DragPreviewRow))
            {
                double y = row.Index * rowH - vOff;
                row.Arrange(new Rect(0, y, vpW, rowH));
            }
        }

        if (_frozenEdgeOverlay != null)
        {
            _frozenEdgeOverlay.Arrange(new Rect(finalSize));
            _frozenEdgeOverlay.InvalidateVisual();
        }

        foreach (var overlay in Children.OfType<DataGridSelectionOverlay>())
        {
            overlay.Arrange(new Rect(finalSize));
            overlay.InvalidateVisual();
        }

        OwningGrid.ArrangeDragPreview(this, finalSize, vOff);
        OwningGrid.ArrangeRowDragFeedback(this, finalSize);
        return finalSize;
    }

    internal void UpdateFrozenShadowVisibility(Size? panelSize = null)
    {
        _frozenEdgeOverlay?.InvalidateVisual();
    }

    private void EnsureFrozenEdgeOverlay()
    {
        _frozenEdgeOverlay ??= new DataGridFrozenEdgeOverlay(() => OwningGrid, isHeader: false);
        if (!Children.Contains(_frozenEdgeOverlay))
            Children.Add(_frozenEdgeOverlay);
    }
}

public class DataGridColumnEventArgs : EventArgs
{
    public DataGridColumn Column { get; }
    public DataGridColumnEventArgs(DataGridColumn c) => Column = c;
}

public class DataGridPreparingCellForEditEventArgs : RoutedEventArgs
{
    public DataGridColumn Column { get; }
    public DataGridRow Row { get; }
    public RoutedEventArgs EditingEventArgs { get; }
    public Control EditingElement { get; }

    public DataGridPreparingCellForEditEventArgs(
        DataGridColumn column,
        DataGridRow row,
        RoutedEventArgs editingEventArgs,
        Control editingElement,
        RoutedEvent? routedEvent = null,
        object? source = null)
        : base(routedEvent, source)
    {
        Column = column;
        Row = row;
        EditingEventArgs = editingEventArgs;
        EditingElement = editingElement;
    }
}

public sealed class DataGridRowReorderedEventArgs : EventArgs
{
    public object? Item { get; }
    public int OldIndex { get; }
    public int NewIndex { get; }
    public bool WasAppliedToItemsSource { get; }

    public DataGridRowReorderedEventArgs(object? item, int oldIndex, int newIndex, bool wasAppliedToItemsSource)
    {
        Item = item;
        OldIndex = oldIndex;
        NewIndex = newIndex;
        WasAppliedToItemsSource = wasAppliedToItemsSource;
    }
}

// Spreadsheet clipboard codec: quoted TSV plus UTF-8 HTML/CF_HTML; no reflection or external parser.
internal static class DataGridClipboardText
{
    public static string ToTsv(IReadOnlyList<IReadOnlyList<string>> matrix) =>
        string.Join("\n", matrix.Select(row => string.Join("\t", row.Select(value =>
            value.IndexOfAny(['\t', '\r', '\n', '"']) >= 0 ? "\"" + value.Replace("\"", "\"\"") + "\"" : value))));

    public static List<List<string>> ParseTsv(string text)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var cell = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (quoted)
            {
                if (ch == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"') { cell.Append('"'); i++; }
                    else quoted = false;
                }
                else cell.Append(ch);
                continue;
            }
            if (ch == '"' && cell.Length == 0) quoted = true;
            else if (ch == '\t') { row.Add(cell.ToString()); cell.Clear(); }
            else if (ch is '\n' or '\r')
            {
                if (ch == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                row.Add(cell.ToString()); cell.Clear(); rows.Add(row); row = new List<string>();
            }
            else cell.Append(ch);
        }
        if (row.Count > 0 || cell.Length > 0 || rows.Count == 0 || text.EndsWith('\t') || text.EndsWith('"'))
        { row.Add(cell.ToString()); rows.Add(row); }
        return rows;
    }

    public static string ToHtml(IReadOnlyList<IReadOnlyList<string>> matrix)
    {
        var fragment = "<meta charset=\"utf-8\"><table><tbody>" + string.Concat(matrix.Select(row =>
            "<tr>" + string.Concat(row.Select(cell => "<td style=\"white-space:pre-wrap\">" + WebUtility.HtmlEncode(cell)
                .Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", "<br>") + "</td>")) + "</tr>")) + "</tbody></table>";
        if (!OperatingSystem.IsWindows()) return fragment;
        const string header = "Version:0.9\r\nStartHTML:{0:D10}\r\nEndHTML:{1:D10}\r\nStartFragment:{2:D10}\r\nEndFragment:{3:D10}\r\n";
        const string prefix = "<html><body><!--StartFragment-->";
        const string suffix = "<!--EndFragment--></body></html>";
        var start = Encoding.UTF8.GetByteCount(string.Format(CultureInfo.InvariantCulture, header, 0, 0, 0, 0));
        var begin = start + Encoding.UTF8.GetByteCount(prefix);
        var end = begin + Encoding.UTF8.GetByteCount(fragment);
        return string.Format(CultureInfo.InvariantCulture, header, start, end + Encoding.UTF8.GetByteCount(suffix), begin, end) + prefix + fragment + suffix;
    }

    public static List<List<string>>? ParseHtml(string html)
    {
        // A bounded, non-executing tokenizer: ignore markup, preserve cell text and explicit line breaks.
        var rows = new List<List<string>>();
        List<string>? row = null;
        StringBuilder? cell = null;
        var depth = 0;
        var span = 1;
        for (var i = html.IndexOf("<table", StringComparison.OrdinalIgnoreCase); i >= 0 && i < html.Length;)
        {
            if (html[i] != '<')
            {
                var end = html.IndexOf('<', i);
                if (end < 0) end = html.Length;
                cell?.Append(WebUtility.HtmlDecode(html[i..end]));
                i = end; continue;
            }
            if (html.AsSpan(i).StartsWith("<!--"))
            {
                var end = html.IndexOf("-->", i + 4, StringComparison.Ordinal);
                i = end < 0 ? html.Length : end + 3; continue;
            }
            var close = html.IndexOf('>', i + 1);
            if (close < 0) break;
            var tag = html[(i + 1)..close].Trim();
            var closing = tag.StartsWith('/');
            var name = tag.TrimStart('/').Split([' ', '\t', '\r', '\n', '/'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.ToLowerInvariant();
            i = close + 1;
            if (name is "script" or "style" && !closing)
            {
                var end = html.IndexOf("</" + name, i, StringComparison.OrdinalIgnoreCase);
                i = end < 0 ? html.Length : end; continue;
            }
            if (name == "table")
            {
                depth += closing ? -1 : 1;
                if (depth == 0) break;
            }
            if (depth != 1) continue;
            if (name is "td" or "th" or "tr")
            {
                if (cell != null && row != null)
                {
                    row.Add(cell.ToString());
                    for (var c = 1; c < span; c++) row.Add(string.Empty);
                    cell = null;
                }
                if (name == "tr")
                {
                    if (row != null) rows.Add(row);
                    row = closing ? null : new List<string>();
                }
                else if (!closing)
                {
                    row ??= new List<string>(); cell = new StringBuilder(); span = 1;
                    var at = tag.IndexOf("colspan", StringComparison.OrdinalIgnoreCase);
                    if (at >= 0)
                    {
                        var value = tag[(at + 7)..].TrimStart(' ', '=', '\'', '"');
                        var digits = new string(value.TakeWhile(char.IsAsciiDigit).ToArray());
                        if (int.TryParse(digits, out var count)) span = Math.Clamp(count, 1, 1000);
                    }
                }
            }
            else if (name == "br") cell?.Append('\n');
        }
        if (cell != null && row != null) row.Add(cell.ToString());
        if (row != null) rows.Add(row);
        return rows.Count > 0 ? rows : null;
    }
}

public enum DataGridEditAction { Commit, Cancel }

public class DataGridCellEditEndingEventArgs : EventArgs
{
    public DataGridCell Cell { get; }
    public DataGridColumn? Column { get; }
    public DataGridEditAction EditAction { get; }
    public bool Cancel { get; set; }
    public DataGridCellEditEndingEventArgs(DataGridCell cell, DataGridColumn? column, DataGridEditAction action)
    { Cell = cell; Column = column; EditAction = action; }
}
