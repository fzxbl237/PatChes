using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace PatChes.Controls.DataGrid;

public partial class DataGrid
{
    private readonly HashSet<object> _selectedItems = new(ReferenceEqualityComparer.Instance);
    private readonly SelectedItemCollection _selectedItemsCollection = new();
    private readonly ReadOnlyObservableCollection<object> _selectedItemsView;
    private readonly HashSet<DataGridCellPosition> _selectedCells = new();

    private DataGridCellPosition? _currentPosition;
    private DataGridCellPosition? _cellSelectionAnchor;
    private int _selectionAnchorIndex = -1;
    private bool _isCellSelectionDragging;
    private bool _cellSelectionDidDrag;
    private bool _cellSelectionAppend;
    private Point _cellSelectionStartPoint;
    private IPointer? _cellSelectionPointer;
    private DataGridCellPosition? _pendingClickEditPosition;

    public IReadOnlyList<object> SelectedItems => _selectedItemsView;
    public IReadOnlyCollection<DataGridCellPosition> SelectedCells => _selectedCells;
    public DataGridCellPosition? CurrentCellPosition => _currentPosition;
    public DataGridCell? CurrentCell => _viewport?.EditorLayer.ActiveEditorCell;
    internal DataGridCellPosition? ActiveSelectionCell => _cellSelectionAnchor;
    internal bool IsCellSelectionDragging => _isCellSelectionDragging;

    internal bool IsItemSelected(object? item) => item is not null && _selectedItems.Contains(item);

    internal bool IsCellSelected(int rowIndex, int columnIndex) =>
        _selectedCells.Contains(new DataGridCellPosition(rowIndex, columnIndex));

    internal DataGridCellPosition? GetActiveOutlinePosition()
    {
        if (_viewport?.EditorLayer is { IsEditing: true } editor)
            return new DataGridCellPosition(editor.EditingRowIndex, editor.EditingColumnIndex);

        if (SelectionUnit == DataGridSelectionUnit.Cell)
        {
            if (_cellSelectionAnchor is { } anchor && _selectedCells.Contains(anchor))
                return anchor;
            return null;
        }

        if (_currentPosition is { } pos)
        {
            if (pos.RowIndex >= 0 && pos.RowIndex < GetItemCount() && IsItemSelected(GetRowItemAt(pos.RowIndex)))
                return pos;
        }

        return null;
    }

    internal bool? GetCheckBoxColumnState(DataGridCheckBoxColumn column)
    {
        var items = GetItemsList();
        if (items.Count == 0)
            return false;

        var selectedCount = 0;
        for (var i = 0; i < items.Count; i++)
        {
            if (_selectedItems.Contains(items[i]!))
                selectedCount++;
        }

        return selectedCount == 0 ? false : selectedCount == items.Count ? true : null;
    }

    internal void SetCheckBoxColumnValues(DataGridCheckBoxColumn column, bool isChecked)
    {
        var items = GetItemsList();
        if (isChecked)
        {
            for (var i = 0; i < items.Count; i++)
            {
                if (items[i] is { } item)
                    _selectedItems.Add(item);
            }
        }
        else
        {
            for (var i = 0; i < items.Count; i++)
            {
                if (items[i] is { } item)
                    _selectedItems.Remove(item);
            }
        }

        SyncSelectedItemsCollection();
        _headersPresenter?.SyncCheckBoxStates(column);
        _viewport?.InvalidateBodyLayers();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private void SyncSelectedItemsCollection()
    {
        if (_selectedItems.Count == 0)
        {
            while (_selectedItemsCollection.Count > 0)
                _selectedItemsCollection.RemoveAt(_selectedItemsCollection.Count - 1);
            return;
        }

        var ordered = new List<object>(_selectedItems.Count);
        var positions = new Dictionary<object, int>(_selectedItems.Count, ReferenceEqualityComparer.Instance);
        foreach (var item in ItemsSource?.Cast<object>() ?? Enumerable.Empty<object>())
        {
            if (!_selectedItems.Contains(item) || !positions.TryAdd(item, ordered.Count))
                continue;
            ordered.Add(item);
            if (ordered.Count == _selectedItems.Count)
                break;
        }
        _selectedItemsCollection.Sync(ordered, positions);
    }

    private sealed class SelectedItemCollection : ObservableCollection<object>
    {
        public void Sync(List<object> ordered, Dictionary<object, int> positions)
        {
            // Retain the common subsequence, including hidden selections. A source move
            // can change relative order, in which case reinsert the displaced item.
            var removed = new List<(int Index, object Item)>();
            var last = -1;
            for (var i = 0; i < Count; i++)
            {
                if (positions.TryGetValue(this[i], out var destination) && destination > last)
                {
                    positions.Remove(this[i]);
                    last = destination;
                }
                else
                    removed.Add((i, this[i]));
            }

            if (removed.Count == 0 && last == Count - 1)
            {
                for (var i = Count; i < ordered.Count; i++)
                    Add(ordered[i]);
                return;
            }

            // Scattered Insert/RemoveAt calls shift the suffix repeatedly. Compact once,
            // then publish the indexed delta in replay order without a Reset.
            CheckReentrancy();
            var previousCount = Count;
            for (var i = 0; i < ordered.Count; i++)
            {
                if (i < Count) Items[i] = ordered[i];
                else Items.Add(ordered[i]);
            }
            while (Count > ordered.Count)
                Items.RemoveAt(Count - 1);

            if (previousCount != Count)
                OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
            OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
            for (var i = removed.Count - 1; i >= 0; i--)
                OnCollectionChanged(new NotifyCollectionChangedEventArgs(
                    NotifyCollectionChangedAction.Remove, removed[i].Item, removed[i].Index));
            for (var i = 0; i < ordered.Count; i++)
                if (positions.ContainsKey(ordered[i]))
                    OnCollectionChanged(new NotifyCollectionChangedEventArgs(
                        NotifyCollectionChangedAction.Add, ordered[i], i));
        }
    }

    private void PruneSelectedItems()
    {
        var sourceItems = ItemsSource?.Cast<object>().ToHashSet(ReferenceEqualityComparer.Instance)
            ?? new HashSet<object>(ReferenceEqualityComparer.Instance);
        _selectedItems.RemoveWhere(item => !sourceItems.Contains(item));
        SyncSelectedItemsCollection();
    }

    private void SetRowSelection(object? item, bool clearOthers, bool selected = true)
    {
        if (clearOthers)
            _selectedItems.Clear();

        if (item is not null)
        {
            if (selected)
                _selectedItems.Add(item);
            else
                _selectedItems.Remove(item);
        }

        SyncSelectedItemsCollection();
        _headersPresenter?.SyncCheckBoxStates();
        _viewport?.InvalidateBodyLayers();
    }

    private void SelectItem(object item)
    {
        var index = FindItemIndex(item);
        _selectedItems.Clear();
        _selectedItems.Add(item);
        SyncSelectedItemsCollection();
        _headersPresenter?.SyncCheckBoxStates();
        SelectedItem = item;
        if (index >= 0)
        {
            SelectedIndex = index;
            _selectionAnchorIndex = index;
            var firstVisibleCol = GetFirstVisibleColumnIndex();
            if (firstVisibleCol >= 0)
                _currentPosition = new DataGridCellPosition(index, firstVisibleCol);
        }
        _viewport?.InvalidateBodyLayers();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private void SelectRowRange(int firstIndex, int lastIndex)
    {
        var items = GetItemsList();
        if (items.Count == 0)
            return;

        var start = Math.Clamp(Math.Min(firstIndex, lastIndex), 0, items.Count - 1);
        var end = Math.Clamp(Math.Max(firstIndex, lastIndex), 0, items.Count - 1);

        _selectedItems.Clear();
        for (var i = start; i <= end; i++)
        {
            if (items[i] is { } item)
                _selectedItems.Add(item);
        }

        SyncSelectedItemsCollection();
        _headersPresenter?.SyncCheckBoxStates();
        _viewport?.InvalidateBodyLayers();
    }

    internal void HandleViewportPointerPressed(DataGridBodyHit hit, PointerPressedEventArgs e)
    {
        var itemCount = GetItemCount();
        if (hit.RowIndex < 0 || hit.RowIndex >= itemCount || hit.ColumnIndex < 0 || hit.ColumnIndex >= Columns.Count)
            return;

        var item = GetRowItemAt(hit.RowIndex);
        if (item is null)
            return;
        var column = Columns[hit.ColumnIndex];
        var isPageLink = column is DataGridPagesColumn && DataGridPagesColumn.IsPageLinkSource(e.Source);

        if (IsEditing)
            CommitEdit();

        if (hit.IsValidationIndicator)
        {
            ShowValidationCard(hit.RowIndex, hit.ColumnIndex, immediate: true);
        }
        else
        {
            _validationCard?.Dismiss();
        }

        if (column is DataGridCheckBoxColumn)
        {
            var nextChecked = !IsItemSelected(item);
            SetRowSelection(item, clearOthers: false, selected: nextChecked);
            SelectedIndex = hit.RowIndex;
            SelectedItem = item;
            _selectionAnchorIndex = hit.RowIndex;
            _currentPosition = new DataGridCellPosition(hit.RowIndex, hit.ColumnIndex);
            SelectionChanged?.Invoke(this, EventArgs.Empty);
            FocusGridSurface();
            e.Handled = true;
            return;
        }

        if (SelectionUnit == DataGridSelectionUnit.Cell)
        {
            HandleCellPointerSelection(hit, item, column, e, isPageLink);
            e.Handled = !isPageLink;
            return;
        }

        // FullRow selection mode
        var modifiers = e.KeyModifiers;
        if (SelectionMode == DataGridSelectionMode.Extended && modifiers.HasFlag(KeyModifiers.Shift) && _selectionAnchorIndex >= 0)
        {
            SelectRowRange(_selectionAnchorIndex, hit.RowIndex);
        }
        else if (SelectionMode == DataGridSelectionMode.Extended && modifiers.HasFlag(KeyModifiers.Control))
        {
            SetRowSelection(item, clearOthers: false, selected: !IsItemSelected(item));
            _selectionAnchorIndex = hit.RowIndex;
        }
        else
        {
            SetRowSelection(item, clearOthers: true, selected: true);
            _selectionAnchorIndex = hit.RowIndex;
        }

        SelectedIndex = hit.RowIndex;
        SelectedItem = item;
        _currentPosition = new DataGridCellPosition(hit.RowIndex, hit.ColumnIndex);
        InvalidateCellOutline();
        SelectionChanged?.Invoke(this, EventArgs.Empty);

        if (!isPageLink && !hit.IsValidationIndicator &&
            e.ClickCount == 1 && !modifiers.HasFlag(KeyModifiers.Control) && !modifiers.HasFlag(KeyModifiers.Shift) &&
            column.ShouldBeginEditOnSingleClick(item, hit.CellLocalX, hit.CellWidth))
        {
            BeginEdit(hit.RowIndex, hit.ColumnIndex);
        }
        else if (!isPageLink)
        {
            FocusGridSurface();
        }

        e.Handled = !isPageLink;
    }

    private void HandleCellPointerSelection(
        DataGridBodyHit hit,
        object? item,
        DataGridColumn column,
        PointerPressedEventArgs e,
        bool isPageLink)
    {
        var position = new DataGridCellPosition(hit.RowIndex, hit.ColumnIndex);
        var modifiers = e.KeyModifiers;
        var isCtrl = modifiers.HasFlag(KeyModifiers.Control);
        var isShift = modifiers.HasFlag(KeyModifiers.Shift);
        var anchor = _cellSelectionAnchor ?? position;

        var wasSingleSelectedCurrentCell = !isCtrl && !isShift &&
            e.ClickCount == 1 &&
            _currentPosition == position &&
            _selectedCells.Count == 1 &&
            _selectedCells.Contains(position);

        var shouldSingleClickEdit = !isCtrl && !isShift &&
            e.ClickCount == 1 &&
            column.ShouldBeginEditOnSingleClick(item, hit.CellLocalX, hit.CellWidth);

        _pendingClickEditPosition = !isPageLink && !hit.IsValidationIndicator && (wasSingleSelectedCurrentCell || shouldSingleClickEdit)
            ? position
            : null;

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

        SelectedIndex = hit.RowIndex;
        SelectedItem = item;
        _currentPosition = position;
        InvalidateCellOutline();
        _viewport?.InvalidateBodyLayers();
        SelectionChanged?.Invoke(this, EventArgs.Empty);

        if (isPageLink)
            return;

        FocusGridSurface();
        if (_viewport is not null)
        {
            _isCellSelectionDragging = true;
            _cellSelectionDidDrag = false;
            _cellSelectionAppend = isCtrl;
            _cellSelectionStartPoint = e.GetPosition(_viewport);
            _cellSelectionPointer = e.Pointer;
        }
    }

    internal void UpdateCellSelectionDragFromViewport(PointerEventArgs e)
    {
        if (!_isCellSelectionDragging || !ReferenceEquals(e.Pointer, _cellSelectionPointer) || _viewport is null)
            return;
        if (!e.GetCurrentPoint(_viewport).Properties.IsLeftButtonPressed)
            return;

        var point = e.GetPosition(_viewport);
        if (Math.Abs(point.X - _cellSelectionStartPoint.X) < 3 &&
            Math.Abs(point.Y - _cellSelectionStartPoint.Y) < 3)
            return;

        _cellSelectionDidDrag = true;
        e.Pointer.Capture(_viewport);
        UpdateCellSelectionDragAtPoint(point);
        e.Handled = true;
    }

    internal void UpdateCellSelectionDragAtPoint(Point point)
    {
        if (!_isCellSelectionDragging || _viewport is null)
            return;

        if (_viewport.HitTestBody(point, clamp: true) is not { IsDragHandle: false } hit)
            return;

        var targetPos = new DataGridCellPosition(hit.RowIndex, hit.ColumnIndex);
        ApplyCellSelectionRange(_cellSelectionAnchor ?? targetPos, targetPos, append: _cellSelectionAppend);

        SelectedIndex = targetPos.RowIndex;
        SelectedItem = GetRowItemAt(targetPos.RowIndex);
        _currentPosition = targetPos;
        _viewport.InvalidateBodyLayers();
    }

    internal void CompleteCellSelectionDragFromViewport(PointerReleasedEventArgs e)
    {
        if (!_isCellSelectionDragging || !ReferenceEquals(e.Pointer, _cellSelectionPointer) || _viewport is null)
            return;

        var hit = _viewport.HitTestBody(e.GetPosition(_viewport), clamp: false);
        if (_cellSelectionDidDrag && hit is { IsDragHandle: false } draggedHit)
        {
            var targetPos = new DataGridCellPosition(draggedHit.RowIndex, draggedHit.ColumnIndex);
            ApplyCellSelectionRange(_cellSelectionAnchor ?? targetPos, targetPos, append: false);
        }

        var didDrag = _cellSelectionDidDrag;
        var pendingEdit = _pendingClickEditPosition;
        _pendingClickEditPosition = null;
        if (ReferenceEquals(e.Pointer.Captured, _viewport))
            e.Pointer.Capture(null);
        _viewport.StopDragAutoScroll();
        _cellSelectionPointer = null;
        _cellSelectionAppend = false;
        _isCellSelectionDragging = false;
        _cellSelectionDidDrag = false;

        if (didDrag)
        {
            e.Handled = true;
            return;
        }

        if (!IsEditing &&
            e.InitialPressMouseButton == MouseButton.Left &&
            pendingEdit is { } editPos &&
            hit is { IsDragHandle: false } releaseHit &&
            releaseHit.RowIndex == editPos.RowIndex &&
            releaseHit.ColumnIndex == editPos.ColumnIndex &&
            _currentPosition == editPos &&
            editPos.ColumnIndex >= 0 && editPos.ColumnIndex < Columns.Count &&
            Columns[editPos.ColumnIndex] is not DataGridCheckBoxColumn)
        {
            var items = GetItemsList();
            if (editPos.RowIndex >= 0 && editPos.RowIndex < items.Count &&
                Columns[editPos.ColumnIndex].CanEditItem(items[editPos.RowIndex]))
            {
                BeginEdit(editPos.RowIndex, editPos.ColumnIndex);
            }
        }
    }

    internal void CancelCellSelectionDragFromViewport(IPointer pointer)
    {
        if (!ReferenceEquals(pointer, _cellSelectionPointer))
            return;

        _viewport?.StopDragAutoScroll();
        _cellSelectionPointer = null;
        _pendingClickEditPosition = null;
        _cellSelectionAppend = false;
        _isCellSelectionDragging = false;
        _cellSelectionDidDrag = false;
    }

    internal void HandleViewportDoubleTapped(DataGridBodyHit hit, TappedEventArgs e)
    {
        if (IsEditing || hit.ColumnIndex < 0 || hit.ColumnIndex >= Columns.Count)
            return;

        var column = Columns[hit.ColumnIndex];
        if (column is DataGridCheckBoxColumn)
            return;

        var items = GetItemsList();
        if (hit.RowIndex < 0 || hit.RowIndex >= items.Count)
            return;

        if (column.CanEditItem(items[hit.RowIndex]))
        {
            BeginEdit(hit.RowIndex, hit.ColumnIndex);
            e.Handled = true;
        }
    }

    public void SelectCells(DataGridCellPosition anchor, DataGridCellPosition target, bool append = false)
    {
        ApplyCellSelectionRange(anchor, target, append);
        _cellSelectionAnchor = anchor;
        _currentPosition = anchor;
        _viewport?.SelectionOverlay.SelectionChanged();
    }

    public void ClearSelectedCells()
    {
        if (_selectedCells.Count == 0)
            return;
        _selectedCells.Clear();
        _viewport?.SelectionOverlay.SelectionChanged();
        _viewport?.InvalidateBodyLayers();
        SelectedCellsChanged?.Invoke(this, EventArgs.Empty);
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
        _viewport?.SelectionOverlay.SelectionChanged();
        _viewport?.InvalidateBodyLayers();
        SelectedCellsChanged?.Invoke(this, EventArgs.Empty);
    }

    public void FocusCell(int rowIndex, int columnIndex)
    {
        var items = GetItemsList();
        if (rowIndex < 0 || rowIndex >= items.Count || columnIndex < 0 || columnIndex >= Columns.Count)
            return;

        var pos = new DataGridCellPosition(rowIndex, columnIndex);
        _currentPosition = pos;
        SelectedIndex = rowIndex;
        SelectedItem = items[rowIndex];

        if (SelectionUnit == DataGridSelectionUnit.Cell)
        {
            ApplyCellSelectionRange(pos, pos, append: false);
            _cellSelectionAnchor = pos;
        }
        else
        {
            SetRowSelection(items[rowIndex], clearOthers: true, selected: true);
        }

        _viewport?.EnsureRowVisible(rowIndex);
        _viewport?.EnsureColumnVisible(columnIndex);
        InvalidateCellOutline();
        _viewport?.InvalidateBodyLayers();
        FocusGridSurface();
    }

    private void Navigate(int colDelta, int rowDelta)
    {
        var items = GetItemsList();
        if (items.Count == 0 || Columns.Count == 0)
            return;

        var currentRow = _currentPosition?.RowIndex ?? (SelectedIndex >= 0 ? SelectedIndex : 0);
        var currentCol = _currentPosition?.ColumnIndex ?? Math.Max(0, GetFirstVisibleColumnIndex());

        var newRow = Math.Clamp(currentRow + rowDelta, 0, items.Count - 1);
        var newCol = StepVisibleColumn(currentCol, colDelta);

        FocusCell(newRow, newCol);
    }

    private int GetFirstVisibleColumnIndex()
    {
        for (var i = 0; i < Columns.Count; i++)
        {
            if (Columns[i].IsVisible)
                return i;
        }
        return -1;
    }

    private int StepVisibleColumn(int startCol, int delta)
    {
        if (Columns.Count == 0)
            return 0;

        var col = Math.Clamp(startCol, 0, Columns.Count - 1);
        if (delta == 0)
            return col;

        var step = delta > 0 ? 1 : -1;
        var remaining = Math.Abs(delta);
        var candidate = col;
        while (remaining > 0)
        {
            var next = candidate + step;
            while (next >= 0 && next < Columns.Count && !Columns[next].IsVisible)
                next += step;
            if (next < 0 || next >= Columns.Count)
                break;
            candidate = next;
            remaining--;
        }
        return candidate;
    }

    private void EnsureRowVisible(int rowIndex) => _viewport?.EnsureRowVisible(rowIndex);

    private void EnsureHistoryColumnVisible(int columnIndex) => _viewport?.EnsureColumnVisible(columnIndex);

    public void ScrollIntoView(object? item)
    {
        if (item is null)
            return;

        void Scroll()
        {
            var items = GetItemsList();
            var index = items.IndexOf(item);
            if (index < 0)
                return;

            _viewport?.EnsureRowVisible(index);
            _viewport?.SyncVisibleRows();
            if (SelectScrollIntoViewItem)
                SelectItem(item);
        }

        Scroll();
        Dispatcher.UIThread.Post(Scroll, DispatcherPriority.Loaded);
    }

    private void ScrollToFirstSelectedItem(IEnumerable<object>? candidates)
    {
        var item = candidates?.FirstOrDefault(IsItemSelected)
            ?? (candidates is null ? GetItemsList().Cast<object>().FirstOrDefault(IsItemSelected) : null);
        if (item is not null)
            ScrollIntoView(item);
    }

    private bool IsGridClipboardSource(object? source)
    {
        if (ReferenceEquals(source, this) || ReferenceEquals(source, _viewport))
            return true;

        if (source is Visual visual)
        {
            if (_searchBarBorder is not null && _searchBarBorder.IsVisualAncestorOf(visual))
                return false;
            if (_headerClipper is not null && _headerClipper.IsVisualAncestorOf(visual))
                return false;
            if (IsValidationCardSource(visual) || FloatingBar.IsPopupSource(visual))
                return false;
            if (_viewport is not null && _viewport.IsVisualAncestorOf(visual))
                return true;
        }

        return false;
    }

    private bool IsEditorOrSearchSource(object? source) =>
        (_viewport?.EditorLayer.ContainsSource(source) == true)
        || (_searchBarBorder is not null && source is Visual v && (_searchBarBorder == v || _searchBarBorder.IsVisualAncestorOf(v)));

    private void OnKeyDownRouted(object? sender, KeyEventArgs e)
    {
        if (e.Handled || IsEditing || IsValidationCardSource(e.Source) || !IsGridClipboardSource(e.Source))
            return;

        if (!e.KeyModifiers.HasFlag(KeyModifiers.Control))
            return;

        if (e.Key is Key.Z or Key.Y)
        {
            if (e.Key == Key.Y || e.KeyModifiers.HasFlag(KeyModifiers.Shift))
                Redo();
            else
                Undo();
            e.Handled = true;
        }
    }

    internal void HandleGridKeyDown(KeyEventArgs e)
    {
        if (e.Handled || IsValidationCardSource(e.Source))
            return;

        if (IsEditing)
        {
            var editingColumn = _viewport?.EditorLayer.EditingColumnIndex is { } editCol && editCol >= 0 && editCol < Columns.Count
                ? Columns[editCol]
                : null;
            if (editingColumn is DataGridPopupColumn)
                return;

            if (e.Key == Key.Escape)
            {
                CancelEdit();
                FocusGridSurface();
                e.Handled = true;
            }
            else if (e.Key == Key.Enter)
            {
                CommitEdit();
                Navigate(0, 1);
                e.Handled = true;
            }
            else if (e.Key == Key.Tab)
            {
                CommitEdit();
                Navigate(e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1, 0);
                e.Handled = true;
            }
            return;
        }

        var isSearchInputFocused = _searchTextBox?.IsKeyboardFocusWithin == true;
        if (!isSearchInputFocused && IsKeyboardFocusWithin &&
            e.KeyModifiers.HasFlag(KeyModifiers.Control) && e.Key is Key.Z or Key.Y)
        {
            if (e.Key == Key.Y || e.KeyModifiers.HasFlag(KeyModifiers.Shift))
                Redo();
            else
                Undo();
            e.Handled = true;
            return;
        }

        if (isSearchInputFocused)
            return;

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
                if (_currentPosition is { } pos)
                {
                    var items = GetItemsList();
                    if (pos.RowIndex >= 0 && pos.RowIndex < items.Count &&
                        pos.ColumnIndex >= 0 && pos.ColumnIndex < Columns.Count &&
                        Columns[pos.ColumnIndex].CanEditItem(items[pos.RowIndex]))
                    {
                        BeginEdit(pos.RowIndex, pos.ColumnIndex);
                        e.Handled = true;
                    }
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
            case Key.Up:
                Navigate(0, -1);
                e.Handled = true;
                break;
            case Key.Down:
                Navigate(0, 1);
                e.Handled = true;
                break;
            case Key.Left:
                Navigate(-1, 0);
                e.Handled = true;
                break;
            case Key.Right:
                Navigate(1, 0);
                e.Handled = true;
                break;
            case Key.PageDown:
                Navigate(0, Math.Max(1, (int)((_viewport?.BodyHeight ?? Bounds.Height) / Math.Max(1d, RowHeight))));
                e.Handled = true;
                break;
            case Key.PageUp:
                Navigate(0, -Math.Max(1, (int)((_viewport?.BodyHeight ?? Bounds.Height) / Math.Max(1d, RowHeight))));
                e.Handled = true;
                break;
        }
    }
}
